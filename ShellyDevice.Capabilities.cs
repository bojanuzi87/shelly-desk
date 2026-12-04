using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShellyDesk;

internal sealed record PhysicalInputSettings(string? Type, int? RelayId, string? RelayMode)
{
    public string? PowerOn { get; init; }

    public static bool IsDigital(string? type) => type is "switch" or "button";

    public static bool CanMatchInputOnPowerOn(string type, string? mode) =>
        type == "switch" && mode is not ("detached" or "flip");

    public static bool AllowsMode(string type, string mode) => mode switch
    {
        "detached" or "activate" => IsDigital(type),
        "follow" or "flip" => type == "switch",
        "momentary" or "cycle" => type == "button",
        _ => false
    };
}

internal sealed record DeviceScheduleClock(string? Clock, string? ZoneId, DateTimeOffset? LastSync, bool? Synchronized)
{
    public TimeZoneInfo? Zone => ZoneId is not null && TimeZoneInfo.TryFindSystemTimeZoneById(ZoneId, out var zone) ? zone : null;

    public static DeviceScheduleClock FromStatus(JsonNode? status, string? zone)
    {
        var clock = status.Str("time");
        var sync = ReadTimestamp(status, "last_sync_ts");
        return new(RelaySchedule.TryParseClock(clock ?? "", out _) ? clock : null, zone, sync,
            status is JsonObject fields && fields.ContainsKey("unixtime") ? ReadTimestamp(status, "unixtime") is not null : null);
    }

    private static DateTimeOffset? ReadTimestamp(JsonNode? status, string field) =>
        status.Number(field) is > 0 and <= 253402300799 and double seconds
            ? DateTimeOffset.FromUnixTimeSeconds((long)seconds) : null;
}

internal sealed partial class ShellyDevice
{
    private HashSet<string>? rpcMethods;
    private Dictionary<string, JsonNode?>? componentAttributes;

    public bool CanUseRpc(params string[] methods) => rpcMethods is null || methods.All(rpcMethods.Contains);
    public bool CanReadInputSettings => CanConfigure && Info?.Generation >= 2 && CanUseRpc("Input.GetConfig");
    public bool CanEditInputType => CanReadInputSettings && CanUseRpc("Input.SetConfig");
    public bool CanConfigureRelay => !IsCloud && !IsBluetooth &&
        (LegacyRelay || CanUseRpc("Switch.GetConfig", "Switch.SetConfig", "Switch.GetStatus", "Switch.Set"));
    public bool CanManageRelaySchedules => !IsCloud && !IsBluetooth &&
        (LegacyRelay || CanUseRpc("Schedule.List", "Schedule.Create", "Schedule.Update", "Schedule.Delete"));
    public bool CanScheduleFirmwareUpdate => Info?.Generation >= 2 && CanManageRelaySchedules && CanUseRpc("Shelly.Update");

    public async Task ReadCapabilitiesAsync(CancellationToken token)
    {
        if (!CanConfigure || Info?.Generation is not >= 2) return;
        var methods = await ReadOptionalRpcAsync("Shelly.ListMethods", null, token);
        rpcMethods = methods.At("methods") is JsonArray list
            ? list.Select(item => item is JsonValue value && value.TryGetValue<string>(out var name) ? name : null)
                .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;

        componentAttributes = null;
        if (!CanUseRpc("Shelly.GetComponents")) return;
        var items = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        for (var offset = 0; offset < 2048;)
        {
            var response = await ReadOptionalRpcAsync("Shelly.GetComponents", new { offset }, token);
            if (response.At("components") is not JsonArray page) return;
            foreach (var item in page)
                if (item.Str("key") is { } key) items[key] = item.At("attrs");

            offset += page.Count;
            if (response.Number("total") is not double total || offset >= total)
            {
                componentAttributes = items;
                return;
            }
            if (page.Count == 0) return;
        }
    }

    private async Task<JsonNode?> ReadOptionalRpcAsync(string method, object? args, CancellationToken token)
    {
        try { return await RpcAsync(method, args, token, IsBluetooth ? 7 : 3); }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is
            DeskOperationException or HttpRequestException or InvalidDataException or JsonException or OperationCanceledException or BluetoothTransportException)
        {
            return null;
        }
    }

    public async Task<PhysicalInputSettings> ReadPhysicalInputAsync(int id, IReadOnlyList<int> relays, CancellationToken token)
    {
        var config = await RpcAsync("Input.GetConfig", new { id }, token);
        if (config is not JsonObject) throw new InvalidDataException(Lang.T("Uređaj nije vratio podešavanja ulaza."));
        var type = config.Str("type");
        if (PhysicalInputSettings.IsDigital(type) && CanUseRpc("Switch.GetConfig"))
        {
            foreach (var relayId in relays)
            {
                var relay = await RelayConfigAsync(relayId, token);
                var key = $"switch:{relayId}";
                var inputs = componentAttributes?.GetValueOrDefault(key).At("inputs") as JsonArray;
                var bound = relay.Number("input_id") is double configuredInput ? configuredInput == id
                    : inputs is { Count: > 0 } ? inputs.Count == 1 && inputs[0] is JsonValue input &&
                        input.TryGetValue<int>(out var inputId) && inputId == id : relayId == id;
                if (bound && relay.Str("in_mode") is { } mode)
                    return new(type, relayId, mode) { PowerOn = relay.Str("initial_state") };
            }
        }
        return new(type, null, null);
    }

    public async Task<PhysicalInputSettings> SavePhysicalInputAsync(int id, IReadOnlyList<int> relays,
        PhysicalInputSettings original, string type, string? mode, CancellationToken token, string? powerOn = null)
    {
        var current = await ReadPhysicalInputAsync(id, relays, token);
        if (current != original)
            throw new DeskOperationException(Lang.T("Podešavanja ulaza su promenjena. Osveži ih i pokušaj ponovo."));
        var changeType = current.Type != type;
        var changeMode = mode is not null && mode != current.RelayMode;
        var canSetMode = current.RelayId.HasValue && CanUseRpc("Switch.SetConfig");
        if (!PhysicalInputSettings.IsDigital(type) || !PhysicalInputSettings.IsDigital(current.Type) ||
            (changeType && !CanEditInputType) || (changeMode && (!canSetMode || !PhysicalInputSettings.AllowsMode(type, mode!))))
            throw new DeskInputException(Lang.T("Izaberi podržani tip i način rada ulaza."));

        var canMatchInput = PhysicalInputSettings.CanMatchInputOnPowerOn(type, mode ?? current.RelayMode);
        var replacePowerOn = (changeType || changeMode) && current.PowerOn == "match_input" && !canMatchInput;
        var newPowerOn = powerOn != current.PowerOn ? powerOn : null;
        if ((replacePowerOn && newPowerOn is null) ||
            (newPowerOn is not null && (!canSetMode || current.PowerOn is null ||
                (newPowerOn is not ("off" or "on" or "restore_last") && !(newPowerOn == "match_input" && canMatchInput)))))
            throw new DeskInputException(Lang.T("Izaberi stanje releja posle povratka struje za ovaj režim ulaza."));
        var detach = changeType && current.RelayMode is { } oldMode && !PhysicalInputSettings.AllowsMode(type, oldMode);
        if (detach && (!canSetMode || !changeMode))
            throw new DeskInputException(Lang.T("Izaberi način rada releja koji odgovara novom tipu ulaza."));
        // The transition to a new input type may require moving the relay to a compatible mode first.
        var earlyPowerOn = changeType && current.PowerOn == "match_input" && (detach || replacePowerOn);
        if (earlyPowerOn && newPowerOn is null)
            throw new DeskInputException(Lang.T("Izaberi stanje releja posle povratka struje za ovaj režim ulaza."));
        if (detach || earlyPowerOn)
            await SetPhysicalRelayConfigAsync(current.RelayId!.Value, detach ? "detached" : null, earlyPowerOn ? newPowerOn : null, token);
        if (changeType)
            ObserveInputRestart(await RpcAsync("Input.SetConfig", new { id, config = new { type } }, token));
        var finalMode = canSetMode && (changeType || changeMode) ? mode : null;
        var finalPowerOn = earlyPowerOn ? null : newPowerOn;
        if (finalMode is not null || finalPowerOn is not null)
            await SetPhysicalRelayConfigAsync(current.RelayId!.Value, finalMode, finalPowerOn, token);
        var verified = await ReadPhysicalInputAsync(id, relays, token);
        if (verified.Type != type || (mode is not null && verified.RelayMode != mode) ||
            (newPowerOn is not null && verified.PowerOn != newPowerOn))
            throw new DeskOperationException(Lang.T("Uređaj još nije potvrdio sva podešavanja ulaza."));
        return verified;
    }

    private async Task SetPhysicalRelayConfigAsync(int id, string? mode, string? powerOn, CancellationToken token)
    {
        var changes = new JsonObject();
        if (mode is not null) changes["in_mode"] = mode;
        if (powerOn is not null) changes["initial_state"] = powerOn;
        ObserveInputRestart(await RpcAsync("Switch.SetConfig", new { id, config = changes }, token));
    }

    private void ObserveInputRestart(JsonNode? response)
    {
        if (response is not JsonObject) throw new InvalidDataException(Lang.T("Uređaj nije potvrdio izmenu ulaza."));
        if (response.Bool("restart_required") == true) RestartRequired = true;
    }

    public async Task<DeviceScheduleClock?> ReadScheduleClockAsync(CancellationToken token)
    {
        var status = LegacyRelay ? await HttpAsync("status", null, token, 4)
            : await ReadOptionalRpcAsync("Sys.GetStatus", null, token);
        if (status is not JsonObject) return null;
        var zone = LegacyRelay ? await ReadScheduleZoneIdAsync(token)
            : (await ReadOptionalRpcAsync("Sys.GetConfig", null, token)).At("location").Str("tz");
        return DeviceScheduleClock.FromStatus(status, zone);
    }
}
