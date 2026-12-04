using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ShellyDesk;

internal sealed partial class CloudClient(HttpClient http)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private long? lastRequest;
    private (Uri Server, string Key)? account;
    public bool Configured => account is not null || OAuth is not null;

    public void Configure(Uri server, string key)
    {
        Disconnect();
        account = (server, key);
    }

    public void Disconnect()
    {
        account = null;
        OAuth = null;
        inventory = null;
    }

    public static Uri ServerAddress(string text)
    {
        text = text.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = $"https://{text}";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var address) ||
            address.Scheme != "https" || !address.IsDefaultPort || address.UserInfo.Length != 0 ||
            address.AbsolutePath != "/" || address.Query.Length != 0 || address.Fragment.Length != 0 ||
            !address.IdnHost.EndsWith(".shelly.cloud", StringComparison.OrdinalIgnoreCase))
            throw new DeskInputException(Lang.T("Unesite HTTPS server iz Shelly naloga, na primer shelly-12-eu.shelly.cloud."));
        return address;
    }

    public static string DeviceId(string input)
    {
        var id = input.Trim().Replace(":", "").Replace("-", "").ToLowerInvariant();
        if (!Regex.IsMatch(id, @"^(?:[0-9a-f]{6}|[0-9a-f]{12})$"))
            throw new DeskInputException(Lang.T("Unesite Device ID iz Shelly Smart Control aplikacije (6 ili 12 heksadecimalnih znakova)."));
        return id;
    }

    public async Task<JsonObject> ReadAsync(string id, CancellationToken token)
    {
        if (OAuth is not null)
        {
            var known = await ListAsync(false, token);
            return known.FirstOrDefault(d => string.Equals(d.Str("id"), id, StringComparison.OrdinalIgnoreCase))
                ?? throw new DeskOperationException(Lang.T("Uređaj više nije na listi prijavljenog Shelly Cloud naloga."));
        }
        var result = await PostAsync("get", new { ids = new[] { id }, select = new[] { "status", "settings" } }, true, token);
        if (result is not JsonArray devices)
            throw new DeskOperationException(Lang.T("Shelly Cloud je vratio neočekivan status uređaja."));
        return devices.OfType<JsonObject>().FirstOrDefault(d => string.Equals(d.Str("id"), id, StringComparison.OrdinalIgnoreCase))
            ?? throw new DeskOperationException(Lang.T("Shelly Cloud nije vratio uređaj sa tim ID-jem. Proverite nalog i Device ID."));
    }

    public Task<JsonNode?> ControlAsync(string id, Channel channel, string action, int? value, CancellationToken token)
    {
        if (OAuth is { } grant) return CommandOAuthAsync(grant, id, channel, action, value, token);
        var kind = channel.Kind is "rgb" or "rgbw" ? "light" : channel.Kind;
        var body = new Dictionary<string, object> { ["id"] = id, ["channel"] = channel.Id };
        if (kind == "cover")
            body["position"] = action == "level" && value.HasValue ? value.Value : action;
        else if (action == "level" && value.HasValue)
            body[channel.LevelParameter == "gain" ? "gain" : "brightness"] = value.Value;
        else
            body["on"] = action == "on";
        return PostAsync($"set/{kind}", body, false, token);
    }

    private async Task<JsonNode?> PostAsync(string action, object body, bool read, CancellationToken token)
    {
        var connection = account ?? throw new DeskOperationException(Lang.T("Podesite server i autorizacioni ključ u tabu Shelly Cloud."));
        await gate.WaitAsync(token);
        try
        {
            await PaceAsync(token);
            var url = new Uri(connection.Server, $"v2/devices/api/{action}?auth_key={Uri.EscapeDataString(connection.Key)}");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
            using var response = await http.SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode;
                var message = response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => Lang.T("Shelly Cloud je odbio ključ. Proverite ključ i server naloga."),
                    HttpStatusCode.TooManyRequests => Lang.T("Shelly Cloud je dostigao ograničenje zahteva. Pokušajte ponovo za nekoliko sekundi."),
                    _ => await ErrorMessageAsync(response, code, timeout.Token)
                };
                throw new DeskOperationException(message);
            }
            return read ? JsonNode.Parse(await response.Content.ReadAsStringAsync(timeout.Token)) : null;
        }
        catch (HttpRequestException)
        {
            throw new DeskOperationException(Lang.T("Veza sa Shelly Cloud serverom nije uspostavljena."));
        }
        finally { gate.Release(); }
    }

    private static async Task<string> ErrorMessageAsync(HttpResponseMessage response, int code, CancellationToken token)
    {
        string? error = null;
        try { error = JsonNode.Parse(await response.Content.ReadAsStringAsync(token)).Str("error"); }
        catch (JsonException) { }
        return error switch
        {
            "DEVICE_OFFLINE" => Lang.T("Uređaj je van mreže u Shelly Cloud-u."),
            "DEVICE_INVALID_MODE" => Lang.T("Trenutni režim uređaja ne podržava ovu komandu."),
            "DEVICE_INVALID_CHANNEL" => Lang.T("Shelly Cloud ne prepoznaje ovaj kanal."),
            "DEVICE_NOT_FOUND" or "INSTANCE_NOT_FOUND" => Lang.T("Proverite Device ID i Cloud server svog naloga."),
            _ => Lang.F($"Shelly Cloud je vratio HTTP {code.ToString(CultureInfo.InvariantCulture)}.")
        };
    }
}
