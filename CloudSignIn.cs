using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShellyDesk;

internal sealed class CloudSignIn : IDisposable
{
    internal const string ClientId = "shelly-diy";
    private const string CallbackPath = "/shellydesk/oauth";
    private static readonly TimeSpan CallbackLifetime = TimeSpan.FromMinutes(20);
    private readonly string language = Lang.Current;
    private readonly string state = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly TaskCompletionSource<CloudGrant> pastedGrant = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DateTimeOffset expires;
    private Uri? authorizationAddress;
    internal Uri? CallbackAddress { get; private set; }

    internal Uri StartCallback()
    {
        if (authorizationAddress is not null) return authorizationAddress;
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        CallbackAddress = new Uri($"http://127.0.0.1:{port}{CallbackPath}");
        expires = DateTimeOffset.UtcNow.Add(CallbackLifetime);
        return authorizationAddress = AuthorizationUrl(port, state);
    }

    public void OpenBrowser() =>
        Process.Start(new ProcessStartInfo(StartCallback().AbsoluteUri) { UseShellExecute = true });

    internal static Uri AuthorizationUrl(int port, string state)
    {
        var callback = Uri.EscapeDataString($"http://127.0.0.1:{port}{CallbackPath}");
        return new($"https://my.shelly.cloud/oauth_login.html?client_id={ClientId}&redirect_uri={callback}&state={Uri.EscapeDataString(state)}");
    }

    public async Task<CloudGrant> WaitForGrantAsync(CancellationToken token, TimeSpan? wait = null)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        var remaining = expires - DateTimeOffset.UtcNow;
        limit.CancelAfter(wait ?? (remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero));
        var automatic = AcceptGrantAsync(limit.Token);
        try
        {
            return await (await Task.WhenAny(automatic, pastedGrant.Task));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(Lang.T("Vreme za automatski povratak je isteklo. Pokreni novu Cloud prijavu."));
        }
        finally
        {
            await limit.CancelAsync();
            try { await automatic; }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or InvalidOperationException or ArgumentException) { }
            finally { listener.Stop(); }
        }
    }

    public void SubmitGrant(CloudGrant grant) => pastedGrant.TrySetResult(grant);

    public CloudGrant ReadPastedCallback(string value)
    {
        if (DateTimeOffset.UtcNow >= expires || CallbackAddress is null)
            throw new DeskOperationException(Lang.T("Pokušaj prijave je istekao. Pokrenite novu prijavu e‑poštom."));
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") ||
            address.Host != CallbackAddress.Host || address.Port != CallbackAddress.Port ||
            address.AbsolutePath != CallbackPath || address.UserInfo.Length != 0)
            throw new DeskOperationException(Lang.T("Nalepite celu adresu 127.0.0.1 iz pregledača za ovaj pokušaj prijave."));
        if (CallbackCode(address.PathAndQuery, state) is not { } code)
            throw new DeskOperationException(Lang.T("Adresa ne sadrži potvrdu za ovaj pokušaj prijave. Kopirajte je iz kartice u kojoj ste se upravo prijavili."));
        return CloudGrant.Parse(code);
    }

    private async Task<CloudGrant> AcceptGrantAsync(CancellationToken token)
    {
        // Browsers can open idle connections before sending the actual redirect.
        var result = new TaskCompletionSource<CloudGrant>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var workers = Enumerable.Range(0, 4).Select(_ => ReadCallbacksAsync(result, stop.Token)).ToArray();
        var firstWorker = Task.WhenAny(workers).Unwrap();
        try
        {
            if (await Task.WhenAny(result.Task, firstWorker) == result.Task) return await result.Task;
            await firstWorker;
            throw new DeskOperationException(Lang.T("Prijem Cloud potvrde je prekinut."));
        }
        finally
        {
            await stop.CancelAsync();
            try { await Task.WhenAll(workers); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    private async Task ReadCallbacksAsync(TaskCompletionSource<CloudGrant> result, CancellationToken token)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            using var connection = CancellationTokenSource.CreateLinkedTokenSource(token);
            connection.CancelAfter(TimeSpan.FromSeconds(4));
            await using var stream = client.GetStream();
            try
            {
                var target = await ReadTargetAsync(stream, connection.Token);
                var code = target is null ? null : CallbackCode(target, state);
                if (code is null)
                {
                    await ReplyAsync(stream, "400 Bad Request", "Ova adresa ne sadrži potvrdu prijave za Shelly Desk.", connection.Token);
                    continue;
                }
                var grant = CloudGrant.Parse(code);
                try { await ReplyAsync(stream, "200 OK", "Shelly Desk je primio potvrdu. Vratite se u aplikaciju da završite prijavu.", connection.Token); }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or OperationCanceledException) { }
                result.TrySetResult(grant);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or OperationCanceledException) { }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                try { await ReplyAsync(stream, "400 Bad Request", "Shelly Desk nije mogao da potvrdi prijavu. Detalji su u aplikaciji.", connection.Token); }
                catch (Exception error) when (error is IOException or OperationCanceledException) { }
                throw;
            }
        }
    }

    internal static string? CallbackCode(string target, string expectedState)
    {
        if (!target.StartsWith($"{CallbackPath}?", StringComparison.Ordinal)) return null;
        var query = target[(CallbackPath.Length + 1)..].Split('&');
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query)
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2 || !values.TryAdd(parts[0], Uri.UnescapeDataString(parts[1]))) return null;
        }
        if (values.GetValueOrDefault("state") != expectedState) return null;
        if (values.ContainsKey("error")) throw new DeskOperationException(Lang.T("Shelly nije odobrio prijavu."));
        return values.GetValueOrDefault("code");
    }

    private static async Task<string?> ReadTargetAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[16384];
        var used = 0;
        while (used < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(used), token);
            if (count == 0) return null;
            used += count;
            var text = Encoding.ASCII.GetString(buffer, 0, used);
            if (!text.Contains("\r\n\r\n", StringComparison.Ordinal)) continue;
            var parts = text[..text.IndexOf("\r\n", StringComparison.Ordinal)].Split(' ', 3);
            return parts.Length == 3 && parts[0] == "GET" ? parts[1] : null;
        }
        return null;
    }

    private async Task ReplyAsync(NetworkStream stream, string status, string message, CancellationToken token)
    {
        var title = WebUtility.HtmlEncode(Lang.Translate(status == "200 OK" ? "Potvrda Cloud prijave" : "Cloud prijava", language));
        var details = WebUtility.HtmlEncode(Lang.Translate(message, language));
        var body = Encoding.UTF8.GetBytes($$"""
            <!doctype html>
            <html lang="{{language}}">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>{{title}} · Shelly Desk</title>
              <style>
                body { margin: 0; padding: 48px 20px; font: 16px/1.5 system-ui, sans-serif; color: #182d4d; background: #eaf2ff; }
                main { max-width: 430px; margin: auto; padding: 24px; border: 1px solid #cfddf0; border-radius: 14px; background: white; }
                h1 { margin: 0 0 10px; font-size: 1.4rem; }
                p { margin: 0; }
              </style>
            </head>
            <body><main><h1>{{title}}</h1><p>{{details}}</p></main></body>
            </html>
            """);
        var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\n" +
            $"Content-Language: {language}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\n" +
            "Referrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
            "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(headers, token);
        await stream.WriteAsync(body, token);
    }

    public void Dispose() => listener.Stop();
}

internal sealed class CloudGrant(string code, Uri server, string? accountId)
{
    private string? bearer;
    private DateTimeOffset expires;
    internal string Code { get; } = code;
    public Uri Server { get; } = server;
    public string? AccountId { get; private set; } = accountId;

    public static CloudGrant Parse(string code)
    {
        code = Uri.UnescapeDataString(code.Trim());
        var claims = Claims(code, Lang.T("Kod iz povratne adrese nije u Shelly formatu."));
        if (claims.Str("user_api_url") is not { Length: > 0 } server)
            throw new DeskOperationException(Lang.T("Kod nema adresu Shelly Cloud servera. Pokrenite novu prijavu."));
        return new(code, CloudClient.ServerAddress(server), ReadAccountId(claims));
    }

    public void Invalidate() => bearer = null;

    public async Task<string> AccessAsync(HttpClient client, CancellationToken token)
    {
        if (bearer is not null && expires > DateTimeOffset.UtcNow.AddSeconds(30)) return bearer;
        using var response = await client.GetAsync(new Uri(Server,
            $"oauth/auth?client_id={CloudSignIn.ClientId}&grant_type=code&code={Uri.EscapeDataString(Code)}"), token);
        if ((int)response.StatusCode is 400 or 401 or 403) throw new CloudSessionException();
        if (!response.IsSuccessStatusCode)
            throw new DeskOperationException(Lang.F($"Shelly Cloud prijava je vratila HTTP {(int)response.StatusCode}."));
        var result = JsonNode.Parse(await response.Content.ReadAsStringAsync(token));
        if (result.Str("access_token") is not { } access) throw new DeskOperationException(Lang.T("Shelly nije vratio token za pristup."));
        var claims = Claims(access, Lang.T("Shelly server je vratio nečitljiv pristupni token."));
        var tokenAccount = ReadAccountId(claims);
        var expiration = claims.Number("exp");
        if (AccountId is not null && tokenAccount is not null && AccountId != tokenAccount)
            throw new DeskOperationException(Lang.T("Shelly server je vratio pristup za drugi nalog."));
        if (claims.Str("user_api_url") is { } host && CloudClient.ServerAddress(host) != Server)
            throw new DeskOperationException(Lang.T("Shelly server je vratio pristup za drugu adresu."));
        if (expiration is null || expiration is < 0 or > 253402300799)
            throw new DeskOperationException(Lang.T("Pristupni token sa Shelly servera nema važeći rok."));
        expires = DateTimeOffset.FromUnixTimeSeconds((long)expiration.Value);
        if (expires <= DateTimeOffset.UtcNow) throw new CloudSessionException();
        AccountId ??= tokenAccount;
        return bearer = access;
    }

    private static string? ReadAccountId(JsonNode claims)
    {
        if (claims.Str("user_id") is { Length: > 0 } id) return id;
        return claims.At("user_id") is JsonValue value && value.TryGetValue<long>(out var numericId)
            ? numericId.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static JsonNode Claims(string value, string error)
    {
        try
        {
            var parts = value.Split('.');
            if (parts.Length != 3 || parts.Any(string.IsNullOrEmpty)) throw new FormatException();
            var encoded = parts[1].Replace('-', '+').Replace('_', '/');
            encoded = encoded.PadRight((encoded.Length + 3) / 4 * 4, '=');
            return JsonNode.Parse(Convert.FromBase64String(encoded)) as JsonObject ?? throw new FormatException();
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new DeskOperationException(error);
        }
    }
}
