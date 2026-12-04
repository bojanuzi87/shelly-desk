using System.IO;
using System.Text.Json.Nodes;

namespace ShellyDesk;

internal sealed partial class ShellyDevice
{
    public bool IsLegacyDimmer => Info is { Generation: 1, Model: "SHDM-1" or "SHDM-2" };

    public bool CanConfigureLighting(Channel channel) =>
        !IsCloud && CanControl && channel.Kind == "light" &&
        (IsLegacyDimmer || (Info?.Generation >= 2 && CanUseRpc("Light.GetConfig", "Light.SetConfig")));

    public async Task<(JsonObject Dimming, JsonObject Night)> ReadLightingAsync(Channel channel, CancellationToken token)
    {
        if (!CanConfigureLighting(channel)) throw new DeskOperationException(Lang.T("Podešavanja ovog izlaza nisu dostupna."));
        if (IsLegacyDimmer)
        {
            var dimming = RequireConfig(await HttpAsync("settings", null, token));
            var night = RequireConfig(await HttpAsync("settings/night_mode", null, token));
            return (dimming, night);
        }

        var config = RequireConfig(await RpcAsync("Light.GetConfig", new { id = channel.Id }, token));
        return (config, config.At("night_mode") as JsonObject ?? new());
    }

    public async Task WriteLightingAsync(Channel channel, bool night, JsonObject changes, CancellationToken token)
    {
        await IdentifyAsync(token);
        if (!CanConfigureLighting(channel)) throw new DeskOperationException(Lang.T("Podešavanja ovog izlaza nisu dostupna."));
        if (IsLegacyDimmer)
        {
            var endpoint = night ? "settings/night_mode" : "settings";
            var query = string.Join("&", changes.Select(pair =>
                $"{pair.Key}={Uri.EscapeDataString(pair.Value is JsonValue value && value.TryGetValue<string>(out var word) ? word : pair.Value!.ToJsonString())}"));
            RequireConfig(await HttpAsync($"{endpoint}?{query}", null, token));
            return;
        }

        var config = night ? new JsonObject { ["night_mode"] = changes } : changes;
        var result = await RpcAsync("Light.SetConfig", new { id = channel.Id, config }, token);
        if (result.Bool("restart_required") == true) RestartRequired = true;
    }

    private static JsonObject RequireConfig(JsonNode? response) => response as JsonObject ??
        throw new InvalidDataException(Lang.T("Uređaj nije vratio podešavanja rasvete."));
}
