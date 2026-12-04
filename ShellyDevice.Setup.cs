using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ShellyDesk;

internal sealed record WifiNetwork(string Ssid, int? Rssi, int? Auth, int? Channel = null)
{
    public string Signal => Rssi is int dbm ? $"{dbm} dBm" : "—";
    public int? SignalPercent => Rssi is int dbm ? (Math.Clamp(dbm, -100, -50) + 100) * 2 : null;
    public string SignalPercentLabel => SignalPercent is int percent ? $"{percent}%" : "—";
    public string Security => Auth switch
    {
        0 => Lang.T("Otvorena"), 1 => "WEP", 2 => "WPA", 3 => "WPA2", 4 => "WPA / WPA2",
        5 => "WPA2 Enterprise", null => "—", _ => Lang.T("Zaštićena")
    };
}

internal sealed record WifiConnection(string? Ssid, string? Ip, bool Connected)
{
    public string? Phase { get; init; }
    public int? Rssi { get; init; }
    public bool? ClientEnabled { get; init; }
    public bool HasIp => Connected && IPAddress.TryParse(Ip, out var address) &&
        !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any);
    public bool Matches(string target) => HasIp && Ssid == target;
}

internal sealed record SystemDiagnostics(DateTimeOffset ReadAt, TimeSpan? Uptime,
    long? FreeRam, long? TotalRam, long? FreeStorage, long? TotalStorage)
{
    public static SystemDiagnostics? FromStatus(JsonNode? status)
    {
        var system = status.At("sys") as JsonObject ?? status;
        var uptimeSeconds = ReadCount(system, "uptime");
        var uptime = uptimeSeconds is long seconds && seconds <= TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond
            ? TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond) : (TimeSpan?)null;
        var freeRam = ReadCount(system, "ram_free");
        var totalRam = ReadCount(system, "ram_size") ?? ReadCount(system, "ram_total");
        var freeStorage = ReadCount(system, "fs_free");
        var totalStorage = ReadCount(system, "fs_size");
        return uptime is null && freeRam is null && totalRam is null && freeStorage is null && totalStorage is null
            ? null : new(DateTimeOffset.UtcNow, uptime, freeRam, totalRam, freeStorage, totalStorage);
    }

    private static long? ReadCount(JsonNode? system, string key) =>
        system.At(key) is JsonValue value && value.TryGetValue<long>(out var count) && count >= 0 ? count : null;
}

internal sealed partial class ShellyDevice
{
    public bool CanConfigure => !IsCloud && CanControl;
    public WifiConnection? Wifi { get; private set; }
    public SystemDiagnostics? SystemStatus { get; private set; }

    public async Task ReadCloudConnectionAsync(CancellationToken token)
    {
        var legacy = Info?.Generation == 1;
        var status = legacy ? await HttpAsync("settings/cloud", null, token) : await RpcAsync("Cloud.GetConfig", null, token);
        CloudEnabled = status.Bool(legacy ? "enabled" : "enable");
        var deviceStatus = legacy ? (await HttpAsync("status", null, token)).At("cloud") : await RpcAsync("Cloud.GetStatus", null, token);
        CloudConnected = deviceStatus.Bool("connected");
    }

    public async Task EnableCloudConnectionAsync(CancellationToken token)
    {
        await IdentifyAsync(token);
        var result = Info?.Generation == 1
            ? await HttpAsync("settings/cloud?enabled=1", null, token)
            : await RpcAsync("Cloud.SetConfig", new { config = new { enable = true } }, token);
        if (result.Bool("restart_required") == true) RestartRequired = true;
        await ReadCloudConnectionAsync(token);
        if (CloudEnabled != true && CloudConnected != true && RestartRequired != true)
            throw new DeskOperationException(Lang.T("Uređaj nije potvrdio uključivanje Cloud veze."));
    }

    public async Task<(bool? Available, string? Reason)> ProbeAvailabilityAsync(CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(IsBluetooth ? 8 : 4));
        var probe = new ShellyDevice(Address, bluetoothName, bluetoothRpc) { Info = Info, Credential = Credential };
        try
        {
            await probe.IdentifyAsync(limit.Token, probe: true);
            return (true, null);
        }
        catch (LoginException) { return (true, "login"); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or BluetoothTransportException or
            System.IO.InvalidDataException or System.Text.Json.JsonException or OperationCanceledException or InvalidOperationException or ArgumentException)
        {
            if (token.IsCancellationRequested) return (null, null);
            return (false, ex switch
            {
                OperationCanceledException => "timeout",
                BluetoothTransportException => "bluetooth",
                System.IO.InvalidDataException or System.Text.Json.JsonException => "identity",
                _ => "network"
            });
        }
    }

    public async Task<ShellyDevice?> FindWifiLanAsync(WifiConnection connection, CancellationToken token)
    {
        if (!IsBluetooth || Info is not { } identity || !connection.HasIp ||
            !IPAddress.TryParse(connection.Ip, out var address) || IPAddress.IsLoopback(address)) return null;

        var local = new ShellyDevice(new UriBuilder("http", address.ToString()).Uri.Authority)
        {
            Info = identity, nameRead = nameRead, Wifi = connection, LanIp = address.ToString(), Credential = Credential
        };
        try
        {
            await local.IdentifyAsync(token, probe: true);
            local.Online = true;
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is System.Net.Http.HttpRequestException { StatusCode: null } or OperationCanceledException)
        {
            // DHCP was confirmed over Bluetooth. The PC may be on a different network.
            local.Online = false;
        }
        catch (Exception ex) when (ex is System.IO.InvalidDataException or System.Text.Json.JsonException or
            System.Net.Http.HttpRequestException { StatusCode: not null } or LoginException)
        {
            return null;
        }
        return local;
    }

    public async Task SetDeviceNameAsync(string name, CancellationToken token)
    {
        JsonNode? result;
        if (Info?.Generation == 1) result = await HttpAsync($"settings?name={Uri.EscapeDataString(name)}", null, token);
        else result = await RpcAsync("Sys.SetConfig", new { config = new { device = new { name } } }, token);
        if (result.Bool("restart_required") == true) RestartRequired = true;
        await ReadNameAsync(token);
        if (Info?.AssignedName != name)
            throw new DeskOperationException(Lang.T("Uređaj nije potvrdio novo ime. Proverite podešavanja uređaja."));
    }

    public async Task<WifiNetwork[]> ScanWifiAsync(CancellationToken token)
    {
        JsonNode? result;
        if (Info?.Generation == 1)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(18));
            do
            {
                result = await HttpAsync("wifiscan", null, limit.Token);
                var phase = result.Str("wifiscan");
                if (phase == "not AP mode") throw new DeskOperationException(Lang.T("Ovaj Gen1 uređaj može da skenira dok je u AP režimu. Naziv mreže možete uneti ručno."));
                if (phase == "failed") throw new DeskOperationException(Lang.T("Shelly nije uspeo da završi Wi‑Fi pretragu."));
                if (phase is not ("started" or "inprogress")) break;
                await Task.Delay(750, limit.Token);
            } while (true);
        }
        else result = await RpcAsync("WiFi.Scan", null, token, 25);
        return (result.At("results") as JsonArray ?? [])
            .Select(item => new WifiNetwork(item.Str("ssid") ?? "", (int?)item.Number("rssi"),
                (int?)item.Number("auth"), (int?)item.Number("channel")))
            .Where(item => !string.IsNullOrEmpty(item.Ssid))
            .OrderByDescending(item => item.Rssi ?? int.MinValue)
            .DistinctBy(item => item.Ssid, StringComparer.Ordinal).ToArray();
    }

    public async Task SetWifiAsync(string ssid, string password, CancellationToken token)
    {
        if (Info?.Generation == 1)
        {
            var query = $"settings/sta?enabled=1&ssid={Uri.EscapeDataString(ssid)}&key={Uri.EscapeDataString(password)}";
            await HttpAsync(query, null, token, 10);
        }
        else
        {
            await RpcAsync("WiFi.SetConfig", new { config = new { sta = new { ssid, pass = password, enable = true } } }, token, 10);
        }
    }

    public async Task<WifiConnection> ReadWifiAsync(CancellationToken token)
    {
        var state = Info?.Generation == 1
            ? (await HttpAsync("status", null, token, 4)).At("wifi_sta")
            : await RpcAsync("WiFi.GetStatus", null, token, 5);
        return Wifi = ConnectionFrom(state, Info?.Generation == 1);
    }

    public async Task ReadLocalDiagnosticsAsync(CancellationToken token)
    {
        if (IsCloud || Info is null) return;
        await StatusAsync(token);
        if (Wifi is not { } link) return;
        if (link.Connected || link.Phase == "connecting") return;
        var config = Info.Generation == 1
            ? await HttpAsync("settings", null, token, 4)
            : await RpcAsync("WiFi.GetConfig", null, token, 4);
        var first = config.At(Info.Generation == 1 ? "wifi_sta" : "sta").Bool("enable") ??
                    config.At("wifi_sta").Bool("enabled");
        var second = config.At(Info.Generation == 1 ? "wifi_sta1" : "sta1").Bool("enable") ??
                     config.At("wifi_sta1").Bool("enabled");
        Wifi = link with { ClientEnabled = first == true || second == true ? true : first == false ? false : null };
    }

    internal static WifiConnection ConnectionFrom(JsonNode? state, bool gen1)
    {
        var phase = gen1 ? state.Bool("connected") switch { true => "connected", false => "disconnected", _ => null }
            : state.Str("status");
        return new(state.Str("ssid"), state.Str(gen1 ? "ip" : "sta_ip"), phase is "connected" or "got ip")
        {
            Phase = phase,
            Rssi = state.Number("rssi") is double rssi && rssi is < 0 and >= -127 ? (int)rssi : null
        };
    }

    public static void ValidateWifi(string ssid, string password, WifiNetwork? network)
    {
        if (Encoding.UTF8.GetByteCount(ssid) is < 1 or > 32 || ssid.Contains('\0'))
            throw new DeskInputException(Lang.T("Naziv Wi‑Fi mreže mora imati između 1 i 32 bajta."));
        if (network?.Auth == 5)
            throw new DeskInputException(Lang.T("Izabrana mreža koristi WPA2 Enterprise. Ovo podešavanje podržava otvorene mreže i mreže sa zajedničkom lozinkom."));
        var bytes = Encoding.UTF8.GetByteCount(password);
        if (password.Contains('\0') || bytes > 64 || (bytes == 64 && !Regex.IsMatch(password, "^[0-9a-fA-F]{64}$")) ||
            (network?.Auth is >= 2 && bytes < 8) || (network?.Auth == 0 && bytes != 0))
            throw new DeskInputException(network?.Auth == 0 ? Lang.T("Otvorena mreža ne koristi lozinku.")
                : Lang.T("Za zaštićenu mrežu unesite validnu Wi‑Fi lozinku."));
    }
}
