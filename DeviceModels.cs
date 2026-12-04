using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace ShellyDesk;

internal static class DeviceModels
{
    // Product photographs from the corresponding official shelly.com product pages.
    private static readonly Dictionary<string, string> Images = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Shelly 1 Gen3"] = "shelly-1-gen3.png",
        ["Shelly 1PM Gen3"] = "shelly-1pm-gen3.png",
        ["Shelly 2PM Gen3"] = "shelly-2pm-gen3.png",
        ["Shelly 1 Mini Gen3"] = "shelly-1-mini-gen3.png",
        ["Shelly 1PM Mini Gen3"] = "shelly-1pm-mini-gen3.png",
        ["Shelly 1 Gen4"] = "shelly-1-gen4.png",
        ["Shelly 1PM Gen4"] = "shelly-1pm-gen4.png"
    };

    public static string? ImagePath(string? model) => model is not null && Images.TryGetValue(model, out var file)
        ? $"pack://application:,,,/ShellyDesk;component/Assets/Devices/{file}" : null;

    // Product names and model codes from the Device identification pages in the Shelly Knowledge Base.
    private static readonly Dictionary<string, string> ByCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SHSW-1"] = "Shelly 1", ["SHSW-PM"] = "Shelly 1PM", ["SHSW-L"] = "Shelly 1L",
        ["SHSW-21"] = "Shelly 2", ["SHSW-25"] = "Shelly 2.5", ["SHSW-44"] = "Shelly 4Pro",
        ["SHPLG-1"] = "Shelly Plug", ["SHPLG2-1"] = "Shelly Plug", ["SHPLG-S"] = "Shelly Plug S",
        ["SHRGBW2"] = "Shelly RGBW2", ["SHDM-1"] = "Shelly Dimmer", ["SHDM-2"] = "Shelly Dimmer 2",
        ["SNSN-0031Z"] = "Shelly Plus Smoke", ["SNDM-00100WW"] = "Shelly Plus 0-10V Dimmer",
        ["SPDM-001PE01EU"] = "Shelly Pro Dimmer 1PM", ["SPDM-002PE01EU"] = "Shelly Pro Dimmer 2PM",
        ["S3DM-0A101WWL"] = "Shelly Dimmer Gen3", ["S3DM-0010WW"] = "Shelly Dimmer 0/1-10V PM Gen3",
        ["S3DM-0A1WW"] = "Shelly DALI Dimmer Gen3", ["S4DM-0A101WWL"] = "Shelly Dimmer Gen4",
        ["S4DM-0A102US"] = "Shelly Dimmer Gen4 US", ["S4DM-0010WW"] = "Shelly Dimmer 0/1-10V PM Gen4",
        ["SHEM"] = "Shelly EM", ["SHEM-3"] = "Shelly 3EM", ["SHHT-1"] = "Shelly H&T",
        ["SHBTN-1"] = "Shelly Button1", ["SHDW-1"] = "Shelly Door/Window", ["SHDW-2"] = "Shelly Door/Window 2",
        ["SHMOS-01"] = "Shelly Motion", ["SHMOS-02"] = "Shelly Motion 2", ["SHWT-1"] = "Shelly Flood",
        ["SNSW-001X16EU"] = "Shelly Plus 1", ["SNSW-001P16EU"] = "Shelly Plus 1PM", ["SNSW-002P16EU"] = "Shelly Plus 2PM",
        ["SNSW-001X8EU"] = "Shelly Plus 1 Mini", ["SNSW-001P8EU"] = "Shelly Plus 1PM Mini", ["SNPM-001PCEU16"] = "Shelly Plus PM Mini",
        ["SNPL-00110EU"] = "Shelly Plus Plug S", ["SNPL-00112EU"] = "Shelly Plus Plug S",
        ["SPSW-004PE16EU"] = "Shelly Pro 4PM", ["SPSW-104PE16EU"] = "Shelly Pro 4PM V2",
        ["S3SW-001X16EU"] = "Shelly 1 Gen3", ["S3SW-001P16EU"] = "Shelly 1PM Gen3", ["S3SW-002P16EU"] = "Shelly 2PM Gen3",
        ["S3SW-001X8EU"] = "Shelly 1 Mini Gen3", ["S3SW-001P8EU"] = "Shelly 1PM Mini Gen3",
        ["S3SW-0A1X1EUL"] = "Shelly 1L Gen3", ["S3SW-0A2X4EUL"] = "Shelly 2L Gen3",
        ["S3PM-001PCEU16"] = "Shelly PM Mini Gen3", ["S3SN-0024X"] = "Shelly i4 Gen3",
        ["S3SN-0U12A"] = "Shelly H&T Gen3", ["S3EM-002CXCEU"] = "Shelly EM Gen3",
        ["S3EM-003CXCEU63"] = "Shelly 3EM-63 Gen3", ["S3PL-00112EU"] = "Shelly Plug S Gen3",
        ["S4SW-001X16EU"] = "Shelly 1 Gen4", ["S4SW-001P16EU"] = "Shelly 1PM Gen4", ["S4SW-002P16EU"] = "Shelly 2PM Gen4",
        ["S4SW-001X8EU"] = "Shelly 1 Mini Gen4", ["S4SW-001P8EU"] = "Shelly 1PM Mini Gen4"
    };

    private static readonly Dictionary<string, string> ByAppOrHost = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1G3"] = "Shelly 1 Gen3", ["1PMG3"] = "Shelly 1PM Gen3", ["2PMG3"] = "Shelly 2PM Gen3",
        ["Plus1G3"] = "Shelly 1 Gen3", ["Plus1PMG3"] = "Shelly 1PM Gen3", ["Plus2PMG3"] = "Shelly 2PM Gen3",
        ["1MiniG3"] = "Shelly 1 Mini Gen3", ["1PMMiniG3"] = "Shelly 1PM Mini Gen3", ["PMMiniG3"] = "Shelly PM Mini Gen3",
        ["1LG3"] = "Shelly 1L Gen3", ["2LG3"] = "Shelly 2L Gen3",
        ["1G4"] = "Shelly 1 Gen4", ["1PMG4"] = "Shelly 1PM Gen4", ["2PMG4"] = "Shelly 2PM Gen4",
        ["1MiniG4"] = "Shelly 1 Mini Gen4", ["1PMMiniG4"] = "Shelly 1PM Mini Gen4",
        ["Plus1"] = "Shelly Plus 1", ["Plus1PM"] = "Shelly Plus 1PM", ["Plus2PM"] = "Shelly Plus 2PM",
        ["PlusI4"] = "Shelly Plus i4", ["PlusHT"] = "Shelly Plus H&T", ["PlusPlugS"] = "Shelly Plus Plug S",
        ["Dimmer"] = "Shelly Dimmer", ["Dimmer2"] = "Shelly Dimmer 2", ["RGBW2"] = "Shelly RGBW2",
        ["PlusSmoke"] = "Shelly Plus Smoke", ["Plus010V"] = "Shelly Plus 0-10V Dimmer",
        ["ProDM1PM"] = "Shelly Pro Dimmer 1PM", ["ProDM2PM"] = "Shelly Pro Dimmer 2PM",
        ["DimmerG3"] = "Shelly Dimmer Gen3", ["0110DimG3"] = "Shelly Dimmer 0/1-10V PM Gen3",
        ["DDimmerG3"] = "Shelly DALI Dimmer Gen3", ["DimmerG4"] = "Shelly Dimmer Gen4",
        ["DimmerG4US"] = "Shelly Dimmer Gen4 US", ["0110DimG4"] = "Shelly Dimmer 0/1-10V PM Gen4",
        ["Pro1"] = "Shelly Pro 1", ["Pro1PM"] = "Shelly Pro 1PM", ["Pro2"] = "Shelly Pro 2", ["Pro2PM"] = "Shelly Pro 2PM",
        ["Pro4PM"] = "Shelly Pro 4PM", ["FourPro"] = "Shelly Pro 4PM",
        ["Pro3EM"] = "Shelly Pro 3EM", ["ProEM"] = "Shelly Pro EM-50"
    };

    public static string? DisplayName(DeviceInfo? info, string? advertisedName)
    {
        if (info is not null && ByCode.TryGetValue(info.Model, out var model)) return model;
        if (info is not null && ByAppOrHost.TryGetValue(info.Model, out model)) return model;
        if (info?.Product is { } app && ByAppOrHost.TryGetValue(app, out model)) return model;
        return FromHostname(info?.Id) ?? FromHostname(advertisedName);
    }

    public static string? IconType(string? product)
    {
        if (product is null) return null;
        if (product.Contains("Smoke", StringComparison.OrdinalIgnoreCase)) return "smoke";
        if (product.Contains("Dimmer", StringComparison.OrdinalIgnoreCase) ||
            product.Contains("RGBW", StringComparison.OrdinalIgnoreCase)) return "light";
        if (product.Contains("Plug", StringComparison.OrdinalIgnoreCase)) return "plug";
        if (product.Contains("H&T", StringComparison.OrdinalIgnoreCase) ||
            product.Contains("Motion", StringComparison.OrdinalIgnoreCase) ||
            product.Contains("Door/Window", StringComparison.OrdinalIgnoreCase) ||
            product.Contains("Flood", StringComparison.OrdinalIgnoreCase)) return "sensor";
        return null;
    }

    public static string? StatusIconType(JsonNode? state)
    {
        if (state.At("smoke:0") is JsonObject) return "smoke";
        if (state.At("lights") is JsonArray { Count: > 0 } || HasComponent("light:", "rgb:", "rgbw:", "cct:", "rgbcct:"))
            return "light";
        if ((state.At("rollers") is JsonArray { Count: > 0 } && state.Str("mode") != "relay") || HasComponent("cover:"))
            return "cover";
        if (state.At("relays") is JsonArray { Count: > 0 } || HasComponent("switch:")) return "relay";
        if (HasComponent("pm1:", "em:", "em1:")) return "meter";
        return HasComponent("temperature:", "humidity:", "devicepower:") ? "sensor" : null;

        bool HasComponent(params string[] prefixes) => state is JsonObject components &&
            components.Any(pair => pair.Value is JsonObject && prefixes.Any(prefix => pair.Key.StartsWith(prefix, StringComparison.Ordinal)));
    }

    public static string IconPath(string? type) => type switch
    {
        "light" => "M9,18 L15,18 M10,21 L14,21 M9,16 C9,13 5,13 5,8 A7,7 0 0 1 19,8 C19,13 15,13 15,16",
        "smoke" => "M2,6 L22,6 L20,11 L4,11 Z M9,8.5 L15,8.5 M6,21 C3,17 10,17 7,14 M12,21 C9,17 16,17 13,14 M18,21 C15,17 22,17 19,14",
        "plug" => "M8,3 L8,9 M16,3 L16,9 M5,9 L19,9 L19,12 A7,7 0 0 1 5,12 Z M12,19 L12,22",
        "cover" => "M3,3 L21,3 L21,21 L3,21 Z M3,8 L21,8 M3,12 L21,12 M3,16 L21,16",
        "relay" => "M2,8 L22,8 L22,16 L2,16 Z M7,12 A2,2 0 1 0 11,12 A2,2 0 1 0 7,12 M15,12 L19,12",
        "meter" => "M14,2 L5,14 L11,14 L10,22 L19,10 L13,10 Z",
        "sensor" => "M10,12 A2,2 0 1 0 14,12 A2,2 0 1 0 10,12 M6,7 Q1,12 6,17 M18,7 Q23,12 18,17",
        _ => "M4,4 L20,4 L20,20 L4,20 Z M8,8 L16,8 L16,16 L8,16 Z M8,1 L8,4 M16,1 L16,4 M8,20 L8,23 M16,20 L16,23"
    };

    private static string? FromHostname(string? value)
    {
        if (value is null || !value.StartsWith("shelly", StringComparison.OrdinalIgnoreCase)) return null;
        var host = Regex.Replace(value[6..], @"-[0-9a-f]{6}(?:[0-9a-f]{6})?(?:\.local)?$", "", RegexOptions.IgnoreCase);
        return ByAppOrHost.GetValueOrDefault(host);
    }
}
