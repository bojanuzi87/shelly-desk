using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShellyDesk;

internal static class RpcDigest
{
    public static object Create(string message, NetworkCredential credential)
    {
        var challenge = JsonNode.Parse(message);
        var nonce = challenge.At("nonce");
        var realm = challenge.Str("realm");
        if (nonce is null || realm is null) throw new LoginException();
        var cnonce = RandomNumberGenerator.GetInt32(1, int.MaxValue);
        const string nc = "00000001";
        var ha1 = Sha256($"{credential.UserName}:{realm}:{credential.Password}");
        var ha2 = Sha256("dummy_method:dummy_uri");
        return new { realm, username = credential.UserName, nonce, nc, cnonce,
            response = Sha256($"{ha1}:{nonce}:{nc}:{cnonce}:auth:{ha2}"), algorithm = "SHA-256" };
    }

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

internal sealed record FirmwareEvent(string Phase, int? Percent = null, string? Message = null);

internal sealed class FirmwareSocket(ShellyDevice device, Action<FirmwareEvent> show, Action<JsonNode?>? receive = null) : IDisposable
{
    private readonly ClientWebSocket socket = new();
    private readonly string source = $"shellydesk-{Guid.NewGuid():N}"[..20];

    public static async Task<FirmwareSocket?> TryConnectAsync(ShellyDevice device, Action<FirmwareEvent> show, CancellationToken token,
        Action<JsonNode?>? receive = null)
    {
        if (device.IsBluetooth || device.Info is not { Generation: > 1 }) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        var session = new FirmwareSocket(device, show, receive);
        try
        {
            session.socket.Options.Proxy = null;
            var endpoint = ShellyDevice.NormalizeIpv4Endpoint(device.Address);
            var url = new UriBuilder(endpoint) { Scheme = endpoint.Scheme == "https" ? "wss" : "ws", Path = "rpc" };
            await session.socket.ConnectAsync(url.Uri, limit.Token);
            await session.CallAsync("Shelly.GetStatus", new { }, limit.Token);
            return session;
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or JsonException or LoginException or InvalidOperationException)
        {
            session.Dispose();
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    public async Task StartAsync(CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        await CallAsync("Shelly.Update", new { stage = "stable" }, limit.Token);
    }

    public async Task ObserveAsync(CancellationToken token)
    {
        try
        {
            while (socket.State == WebSocketState.Open) await ReadAsync(token);
        }
        catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or JsonException) { }
    }

    private async Task CallAsync(string method, object parameters, CancellationToken token)
    {
        var id = Random.Shared.Next(1, int.MaxValue);
        var request = new Dictionary<string, object> { ["id"] = id, ["src"] = source, ["method"] = method, ["params"] = parameters };
        var reply = await ExchangeAsync(request, id, token);
        if (reply.At("error").Number("code") == 401 && device.Credential is { } credential &&
            reply.At("error").Str("message") is { } challenge)
        {
            request["auth"] = RpcDigest.Create(challenge, credential);
            reply = await ExchangeAsync(request, id, token);
        }
        ShellyDevice.ReadRpcResult(reply, id);
    }

    public async Task DiscoverAsync(CancellationToken token)
    {
        await CallAsync("Sys.StartDiscovery", new { duration = 6 }, token);
        await ObserveAsync(token);
    }

    private async Task<JsonNode?> ExchangeAsync(Dictionary<string, object> request, int id, CancellationToken token)
    {
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(request), WebSocketMessageType.Text, true, token);
        while (true)
        {
            var frame = await ReadAsync(token);
            if (frame.Number("id") == id) return frame;
        }
    }

    private async Task<JsonNode?> ReadAsync(CancellationToken token)
    {
        using var message = new MemoryStream();
        var block = new byte[4096];
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(block), token);
            if (result.MessageType == WebSocketMessageType.Close) throw new EndOfStreamException();
            message.Write(block, 0, result.Count);
            if (message.Length > 262144) throw new InvalidDataException("Prevelik RPC odgovor.");
        } while (!result.EndOfMessage);
        var frame = JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length));
        foreach (var progress in ParseEvents(frame)) show(progress);
        receive?.Invoke(frame);
        return frame;
    }

    public static IEnumerable<FirmwareEvent> ParseEvents(JsonNode? frame)
    {
        if (frame.Str("method") != "NotifyEvent" || frame.At("params").At("events") is not JsonArray events) yield break;
        foreach (var item in events)
        {
            if (item.Str("component") != "sys") continue;
            switch (item.Str("event"))
            {
                case "ota_begin": yield return new("install"); break;
                case "ota_progress": yield return new("install", item.Percent("progress_percent")); break;
                case "ota_success":
                case "scheduled_restart": yield return new("restart"); break;
                case "ota_error": yield return new("error", Message: item.Str("msg")); break;
            }
        }
    }

    public void Dispose() => socket.Dispose();
}
