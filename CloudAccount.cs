using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ShellyDesk;

internal sealed class CloudSessionException() : InvalidOperationException(Lang.T("Shelly Cloud traži da se ponovo prijaviš."));

internal sealed partial class CloudClient
{
    public CloudGrant? OAuth { get; private set; }
    private JsonObject[]? inventory;
    private DateTimeOffset inventoryAt;

    public void ConfigureOAuth(CloudGrant grant)
    {
        Disconnect();
        OAuth = grant;
    }

    private async Task PaceAsync(CancellationToken token)
    {
        if (lastRequest is long started)
        {
            var delay = TimeSpan.FromMilliseconds(1050) - Stopwatch.GetElapsedTime(started);
            if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
        }
        lastRequest = Stopwatch.GetTimestamp();
    }

    public async Task<JsonObject[]> ListAsync(bool force, CancellationToken token)
    {
        var grant = OAuth ?? throw new DeskOperationException(Lang.T("Prijavite se na Shelly Cloud da biste preuzeli listu uređaja."));
        await gate.WaitAsync(token);
        try
        {
            if (!force && inventory is not null && DateTimeOffset.UtcNow - inventoryAt < TimeSpan.FromSeconds(4)) return inventory;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            for (var attempt = 0; ; attempt++)
            {
                var bearer = await grant.AccessAsync(http, timeout.Token);
                await PaceAsync(timeout.Token);
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    new Uri(grant.Server, "device/all_status?show_info=true&no_shared=true"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                using var response = await http.SendAsync(request, timeout.Token);
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    grant.Invalidate();
                    continue;
                }
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    throw new CloudSessionException();
                if (!response.IsSuccessStatusCode)
                    throw new DeskOperationException(Lang.F($"Shelly Cloud nije učitao listu uređaja (HTTP {(int)response.StatusCode})."));
                inventory = ParseInventory(JsonNode.Parse(await response.Content.ReadAsStringAsync(timeout.Token)));
                inventoryAt = DateTimeOffset.UtcNow;
                return inventory;
            }
        }
        catch (HttpRequestException)
        {
            throw new DeskOperationException(Lang.T("Veza sa Shelly Cloud serverom nije uspostavljena."));
        }
        finally { gate.Release(); }
    }

    internal static JsonObject[] ParseInventory(JsonNode? response)
    {
        if (response.Bool("isok") != true || response.At("data").At("devices_status") is not JsonObject devices)
            throw new DeskOperationException(Lang.T("Shelly Cloud nije vratio ispravnu listu uređaja."));
        return devices.Select(entry =>
        {
            var status = entry.Value;
            var info = status.At("_dev_info");
            var id = info.Str("id") ?? info.Number("id")?.ToString("0", CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(id) || id.Length > 80 || id.Any(char.IsControl)) return null;
            var normalized = Regex.IsMatch(id, "^(?:[0-9a-f]{6}|[0-9a-f]{12})$", RegexOptions.IgnoreCase)
                ? id.ToLowerInvariant() : id;
            return new JsonObject
            {
                ["id"] = normalized, ["gen"] = info.Str("gen"), ["code"] = info.Str("code"),
                ["name"] = info.Str("name") ?? status.At("sys").At("device").Str("name") ?? status.Str("name"),
                ["online"] = info.Bool("online") ?? (info.Number("online") is double online ? online == 1 : null),
                ["status"] = status?.DeepClone()
            };
        }).OfType<JsonObject>().DistinctBy(device => device.Str("id"), StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static object CommandFrame(string id, Channel channel, string action, int? value, int transaction)
    {
        var deviceId = id;
        if (Regex.IsMatch(id, "^(?:[0-9a-f]{6}|[0-9a-f]{12})$", RegexOptions.IgnoreCase) &&
            ulong.TryParse(id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var decimalId))
            deviceId = decimalId.ToString(CultureInfo.InvariantCulture);

        var cmd = channel.Kind switch
        {
            "switch" => "relay",
            "cover" => action == "level" ? "roller_to_pos" : "roller",
            "rgb" or "rgbw" or "light" => "light",
            _ => throw new DeskOperationException(Lang.T("Ovaj kanal nema Cloud komandu."))
        };
        var parameters = new Dictionary<string, object> { ["id"] = channel.Id };
        if (action == "level" && value is int percent)
            parameters[cmd == "roller_to_pos" ? "pos" : channel.LevelParameter == "gain" ? "gain" : "brightness"] = percent;
        else if (cmd == "roller")
            parameters["go"] = action switch { "open" => "up", "close" => "down", _ => "stop" };
        else
            parameters["turn"] = action;
        return new { @event = "Shelly:CommandRequest", trid = transaction, deviceId, data = new { cmd, @params = parameters } };
    }

    private async Task<JsonNode?> CommandOAuthAsync(CloudGrant grant, string id, Channel channel, string action, int? value, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(16));
            var bearer = await grant.AccessAsync(http, timeout.Token);
            var url = new UriBuilder(grant.Server) { Scheme = "wss", Port = 6113, Path = "shelly/wss/hk_sock", Query = $"t={Uri.EscapeDataString(bearer)}" };
            using var socket = new ClientWebSocket();
            await PaceAsync(timeout.Token);
            await socket.ConnectAsync(url.Uri, timeout.Token);
            var transaction = Random.Shared.Next(1, int.MaxValue);
            var frame = CommandFrame(id, channel, action, value, transaction);
            inventory = null;
            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(frame), WebSocketMessageType.Text, true, timeout.Token);
            var buffer = new byte[4096];
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                        throw new DeskOperationException(Lang.T("Shelly Cloud je zatvorio vezu pre potvrde komande. Osvežite stanje uređaja."));
                    message.Write(buffer, 0, result.Count);
                    if (message.Length > 512 * 1024) throw new DeskOperationException(Lang.T("Shelly Cloud je vratio prevelik odgovor."));
                } while (!result.EndOfMessage);
                var reply = JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length));
                if (reply.Str("event") != "Shelly:CommandResponse" ||
                    (reply.Number("trid") != transaction && reply.Str("trid") != transaction.ToString(CultureInfo.InvariantCulture))) continue;
                var data = reply.At("data");
                if (reply.At("error") is not null || data.At("error") is not null || data.Bool("isok") == false ||
                    (data is JsonValue scalar && (scalar.TryGetValue<bool>(out var state) && !state ||
                        scalar.TryGetValue<int>(out var errorCode) && errorCode != 0 ||
                        scalar.TryGetValue<string>(out var text) && !string.Equals(text, "ok", StringComparison.OrdinalIgnoreCase))))
                    throw new DeskOperationException(Lang.T("Shelly Cloud je odbio komandu. Proverite stanje uređaja i kanala."));
                return data;
            }
        }
        catch (WebSocketException)
        {
            throw new DeskOperationException(Lang.T("Cloud veza je prekinuta pre potvrde komande. Proverite vezu i osvežite stanje."));
        }
        catch (HttpRequestException)
        {
            throw new DeskOperationException(Lang.T("Veza sa Shelly Cloud serverom nije uspostavljena."));
        }
        finally { gate.Release(); }
    }
}
