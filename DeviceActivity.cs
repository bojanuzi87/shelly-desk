using System.Text.Json.Serialization;

namespace ShellyDesk;

internal sealed record FirmwareHistoryEntry(string Key, string Device, string Before, string After, string Outcome, DateTimeOffset At)
{
    [JsonIgnore] public string When => At.ToLocalTime().ToString("dd.MM.yyyy. HH:mm", Lang.Culture);
    [JsonIgnore]
    public string Result => Lang.T(Outcome switch
    {
        "confirmed" => "Instalacija potvrđena",
        "failed" => "Instalacija nije uspela",
        "unconfirmed" => "Instalacija nije potvrđena",
        _ => "Primećena promena verzije"
    });
}

internal sealed record RelayActivityEntry(string Device, int Id, bool On, string? Origin, DateTimeOffset At)
{
    [JsonIgnore] public string When => At.ToLocalTime().ToString("dd.MM.yyyy. HH:mm:ss", Lang.Culture);
    [JsonIgnore] public string Relay => Lang.F($"Relej {Id + 1}");
    [JsonIgnore] public string State => Lang.T(On ? "Uključeno" : "Isključeno");
    [JsonIgnore]
    public string Source => Origin?.ToLowerInvariant() switch
    {
        "input" or "switch" or "button" => Lang.T("Fizički ulaz"),
        "schedule" => Lang.T("Raspored"),
        "timer" or "auto_on" or "auto_off" => Lang.T("Tajmer"),
        "init" => Lang.T("Pokretanje uređaja"),
        "shellydesk" => "Shelly Desk",
        "http" or "http_in" => Lang.T("HTTP komanda"),
        "ws_in" or "ws" => Lang.T("Mrežna komanda"),
        _ => string.IsNullOrWhiteSpace(Origin) ? "—" : Origin
    };
}

internal sealed record SavedActivity(Dictionary<string, string> Versions, FirmwareHistoryEntry[] Firmware, RelayActivityEntry[] Relays);

internal sealed class DeviceActivity
{
    private const int FirmwareLimit = 200;
    private const int RelayLimit = 500;
    private readonly Dictionary<string, string> versions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Key, int Id), bool> outputs = [];
    public List<FirmwareHistoryEntry> Firmware { get; } = [];
    public List<RelayActivityEntry> Relays { get; } = [];

    public void Restore(SavedActivity? saved)
    {
        if (saved is null) return;
        foreach (var (key, version) in saved.Versions ?? []) SeedFirmware(key, version);
        Firmware.AddRange((saved.Firmware ?? []).Take(FirmwareLimit));
        Relays.AddRange((saved.Relays ?? []).Take(RelayLimit));
    }

    public SavedActivity Snapshot() => new(new(versions, versions.Comparer), Firmware.ToArray(), Relays.ToArray());

    public void SeedFirmware(string key, string? version)
    {
        if (KnownVersion(version)) versions.TryAdd(key, version!);
    }

    public bool ObserveFirmware(string key, string name, string? current, DateTimeOffset at)
    {
        if (!KnownVersion(current)) return false;
        if (!versions.TryGetValue(key, out var previous))
        {
            versions[key] = current!;
            return true;
        }
        if (string.Equals(previous, current, StringComparison.OrdinalIgnoreCase)) return false;
        RecordFirmware(key, name, previous, current!, "observed", at);
        return true;
    }

    public void RecordFirmware(string key, string name, string? before, string target, string outcome, DateTimeOffset at)
    {
        if (outcome is "confirmed" or "observed") versions[key] = target;
        Firmware.Insert(0, new(key, name, before ?? "—", target, outcome, at));
        if (Firmware.Count > FirmwareLimit) Firmware.RemoveAt(FirmwareLimit);
    }

    public bool ObserveRelay(string key, string name, int id, bool on, string? source, DateTimeOffset at)
    {
        var channel = (key.ToUpperInvariant(), id);
        var changed = outputs.TryGetValue(channel, out var before) && before != on;
        outputs[channel] = on;
        if (!changed) return false;
        Relays.Insert(0, new(name, id, on, source, at));
        if (Relays.Count > RelayLimit) Relays.RemoveAt(RelayLimit);
        return true;
    }

    private static bool KnownVersion(string? version) => !string.IsNullOrWhiteSpace(version) &&
        version.Any(char.IsAsciiDigit);
}
