using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace ShellyDesk;

internal static class Discovery
{
    private const string ShellyService = "_shelly._tcp.local";
    private const string HttpService = "_http._tcp.local";
    private static readonly IPEndPoint Group = new(IPAddress.Parse("224.0.0.251"), 5353);

    internal static IEnumerable<(IPAddress Ip, string? Mac)> PeerEndpoints(JsonNode? frame)
    {
        if (frame.Str("method") != "NotifyEvent" || frame.At("params").At("events") is not JsonArray events) yield break;
        foreach (var item in events)
        {
            if (item.Str("component") != "sys" || item.Str("event") != "discovery_results" ||
                item.At("results") is not JsonArray entries) continue;
            foreach (var entry in entries)
            {
                var match = System.Text.RegularExpressions.Regex.Match(entry.Str("host") ?? "",
                    @"-([0-9a-f]{12})(?:\.local\.?)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var mac = match.Success ? match.Groups[1].Value : null;
                var addresses = new[] { entry.At("ipv4") as JsonArray, entry.At("ipv6") as JsonArray };
                foreach (var address in addresses.OfType<JsonArray>().SelectMany(list => list))
                    if (address is JsonValue value && value.TryGetValue<string>(out var text) && IPAddress.TryParse(text, out var ip) &&
                        !IPAddress.IsLoopback(ip) && !ip.IsIPv6Multicast && !ip.IsIPv6LinkLocal &&
                        !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any))
                        yield return (ip, mac);
            }
        }
    }

    public static async Task<ShellyDevice[]> ScanThroughPeerAsync(ShellyDevice peer, CancellationToken token)
    {
        var local = NetworkInterface.GetAllNetworkInterfaces().Where(nic => nic.OperationalStatus == OperationalStatus.Up)
            .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
            .Where(item => !IPAddress.IsLoopback(item.Address)).ToArray();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        var endpoints = new HashSet<(IPAddress Ip, string? Mac)>();
        bool done = false;
        void Receive(JsonNode? frame)
        {
            foreach (var endpoint in PeerEndpoints(frame))
                if (endpoints.Count < 256 && local.Any(adapter => OnSubnet(adapter.Address, adapter.PrefixLength, endpoint.Ip)))
                    endpoints.Add(endpoint);
            if (frame.At("params").At("events") is JsonArray events &&
                events.Any(item => item.Str("component") == "sys" && item.Str("event") == "discovery_done"))
            {
                done = true;
                limit.Cancel();
            }
        }
        using var socket = await FirmwareSocket.TryConnectAsync(peer, _ => { }, token, Receive);
        if (socket is null) return [];
        try { await socket.DiscoverAsync(limit.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && (done || limit.IsCancellationRequested)) { }
        token.ThrowIfCancellationRequested();

        var found = new ConcurrentBag<ShellyDevice>();
        await Parallel.ForEachAsync(endpoints.GroupBy(row => row.Ip),
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 8 }, async (group, ct) =>
        {
            var candidate = new ShellyDevice(new UriBuilder("http", group.Key.ToString()).Uri.Authority);
            try
            {
                var identity = await candidate.IdentifyAsync(ct, probe: true);
                if (group.Any(row => row.Mac is not null) && !group.Any(row => string.Equals(row.Mac,
                    identity.Mac.Replace(":", "").Replace("-", ""), StringComparison.OrdinalIgnoreCase))) return;
                candidate.Online = true;
                found.Add(candidate);
                if (!identity.Locked) await candidate.ReadNameAsync(ct, probe: true);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is System.Net.Http.HttpRequestException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException or LoginException) { }
        });
        return found.DistinctBy(device => device.SceneKey, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static bool OnSubnet(IPAddress local, int prefix, IPAddress candidate)
    {
        if (local.AddressFamily != candidate.AddressFamily || prefix <= 0) return false;
        var a = local.GetAddressBytes();
        var b = candidate.GetAddressBytes();
        if (prefix > a.Length * 8 || b[0] is >= 224 and <= 239 && b.Length == 4) return false;
        var whole = prefix / 8;
        if (!a.AsSpan(0, whole).SequenceEqual(b.AsSpan(0, whole))) return false;
        var bits = prefix % 8;
        return bits == 0 || ((a[whole] ^ b[whole]) >> (8 - bits)) == 0;
    }

    public static async Task<ShellyDevice[]> ScanAsync(CancellationToken token)
    {
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
            .Select(entry => entry.Address).Where(address => address.AddressFamily == AddressFamily.InterNetwork)
            .Distinct().ToArray();
        if (addresses.Length == 0)
            throw new DeskOperationException(Lang.T("Windows nema aktivnu IPv4 mrežnu vezu. Povežite računar na Wi‑Fi ili Ethernet i ponovite pretragu."));

        var records = new ConcurrentBag<DnsRecord>();
        await Task.WhenAll(addresses.Select(address => ListenAsync(address, records, token)));

        var services = records.Where(r => r.Type == 12 && (Equal(r.Name, ShellyService) ||
            (Equal(r.Name, HttpService) && r.Target.StartsWith("shelly", StringComparison.OrdinalIgnoreCase))))
            .Select(r => r.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var endpoints = records.Where(r => r.Type == 33 && services.Contains(r.Name) && r.Port != 0)
            .SelectMany(r =>
            {
                var ips = records.Where(a => a.Type == 1 && Equal(a.Name, r.Target)).Select(a => a.Target).Distinct().ToArray();
                return (ips.Length == 0 ? new[] { r.Target } : ips)
                    .Select(host => (Address: r.Port == 80 ? host : $"{host}:{r.Port}", Host: r.Target.Split('.')[0]));
            }).Where(endpoint => Uri.CheckHostName(endpoint.Address.Split(':')[0]) != UriHostNameType.Unknown)
            .DistinctBy(endpoint => endpoint.Address, StringComparer.OrdinalIgnoreCase);

        var found = new ConcurrentBag<ShellyDevice>();
        await Parallel.ForEachAsync(endpoints, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 12 },
            async (endpoint, ct) =>
            {
                var device = new ShellyDevice(endpoint.Address, hostName: endpoint.Host);
                try
                {
                    await device.IdentifyAsync(ct, probe: true);
                    device.Online = true;
                    found.Add(device);
                    if (device.Info?.Locked == false) await device.ReadNameAsync(ct, probe: true);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested &&
                    ex is System.Net.Http.HttpRequestException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException or LoginException) { }
            });
        return found.DistinctBy(d => d.Info!.Mac, StringComparer.OrdinalIgnoreCase).OrderBy(d => d.Name).ToArray();
    }

    private static async Task ListenAsync(IPAddress local, ConcurrentBag<DnsRecord> records, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        using var query = new UdpClient(new IPEndPoint(local, 0));
        using var multicast = new UdpClient(AddressFamily.InterNetwork);
        Task multicastRead = Task.CompletedTask;
        try
        {
            multicast.ExclusiveAddressUse = false;
            multicast.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            multicast.Client.Bind(new IPEndPoint(IPAddress.Any, Group.Port));
            multicast.JoinMulticastGroup(Group.Address, local);
            multicastRead = ReceiveAsync(multicast, records, limit.Token);
        }
        catch (SocketException) { }

        var directRead = ReceiveAsync(query, records, limit.Token);
        try
        {
            query.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
            for (var attempt = 0; attempt < 2; attempt++)
            {
                foreach (var service in new[] { ShellyService, HttpService })
                    await query.SendAsync(MakeQuery(service), Group, limit.Token);
                if (attempt == 0) await Task.Delay(750, limit.Token);
            }
        }
        catch (SocketException) { }
        finally
        {
            await Task.WhenAll(directRead, multicastRead);
        }
        token.ThrowIfCancellationRequested();
    }

    private static async Task ReceiveAsync(UdpClient socket, ConcurrentBag<DnsRecord> records, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var packet = await socket.ReceiveAsync(token);
                foreach (var record in ParsePacket(packet.Buffer)) records.Add(record);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException) { }
            catch (SocketException) { break; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
        }
    }

    private static byte[] MakeQuery(string name)
    {
        using var buffer = new System.IO.MemoryStream();
        buffer.Write(new byte[] { 0x53, 0x44, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
        foreach (var label in name.Split('.'))
        {
            buffer.WriteByte((byte)label.Length);
            buffer.Write(Encoding.ASCII.GetBytes(label));
        }
        buffer.Write(new byte[] { 0, 0, 12, 0, 1 });
        return buffer.ToArray();
    }

    internal sealed record DnsRecord(int Type, string Name, string Target, int Port = 0);

    internal static IReadOnlyList<DnsRecord> ParsePacket(byte[] packet)
    {
        var records = new List<DnsRecord>();
        if (packet.Length < 12 || (packet[2] & 0x80) == 0) return records;
        int U16(int position) => BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(position, 2));
        var position = 12;
        for (var i = 0; i < U16(4); i++)
        {
            ReadName(packet, ref position);
            position += 4;
        }

        var count = U16(6) + U16(8) + U16(10);
        for (var i = 0; i < count; i++)
        {
            var name = ReadName(packet, ref position);
            var type = U16(position);
            var length = U16(position + 8);
            var data = position + 10;
            position = data + length;
            if (position > packet.Length) throw new InvalidDataException("Nevažeći mDNS zapis.");
            if (type == 12 && length > 0) records.Add(new(type, name, ReadName(packet, ref data)));
            if (type == 33 && length >= 7)
            {
                var port = U16(data + 4);
                data += 6;
                records.Add(new(type, name, ReadName(packet, ref data), port));
            }
            if (type == 1 && length == 4) records.Add(new(type, name, new IPAddress(packet.AsSpan(data, 4)).ToString()));
        }
        return records;
    }

    private static string ReadName(byte[] packet, ref int position)
    {
        var labels = new List<string>();
        var cursor = position;
        var jumped = false;
        for (var step = 0; step < 128 && cursor < packet.Length; step++)
        {
            var length = packet[cursor++];
            if (length == 0)
            {
                if (!jumped) position = cursor;
                return string.Join('.', labels);
            }
            if ((length & 0xc0) == 0xc0 && cursor < packet.Length)
            {
                if (!jumped) position = cursor + 1;
                jumped = true;
                cursor = ((length & 0x3f) << 8) | packet[cursor];
                continue;
            }
            if (length > 63 || cursor + length > packet.Length) break;
            labels.Add(Encoding.UTF8.GetString(packet, cursor, length));
            cursor += length;
        }
        throw new InvalidDataException("Nevažeće mDNS ime.");
    }

    private static bool Equal(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
