using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShellyDesk;

internal sealed record WorkspaceBackup(int Version, SavedDevice[] Devices, SavedScene[] Scenes, DeviceScheduleSet[] Schedules)
{
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, MaxDepth = 32 };

    public static WorkspaceBackup Load(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 8 * 1024 * 1024) throw InvalidBackup();
        var backup = JsonSerializer.Deserialize<WorkspaceBackup>(file, Format);
        if (backup is not { Version: 1, Devices: not null, Scenes: not null, Schedules: not null } ||
            backup.Devices.Any(device => device is null || !ValidDevice(device)) ||
            backup.Scenes.Any(scene => scene is null || string.IsNullOrWhiteSpace(scene.Name) || scene.Steps is null ||
                scene.Steps.Any(step => step is null || string.IsNullOrWhiteSpace(step.DeviceKey) ||
                    step.Transport is not ("lan" or "bluetooth" or "cloud") || step.ChannelId < 0 ||
                    step.Kind is not ("switch" or "cover" or "light" or "rgb" or "rgbw") ||
                    step.Action is not ("on" or "off" or "stop" or "open" or "close" or "level") ||
                    (step.Action == "level" && step.Value is not (>= 0 and <= 100)))) ||
            backup.Schedules.Any(set => set is null || string.IsNullOrWhiteSpace(set.DeviceKey) || set.Jobs is null ||
                set.Generation is < 1 or > 4 || (set.Generation == 1 ? set.LegacyChannel is not >= 0 : set.LegacyChannel is not null) ||
                set.Jobs.Any(job => job is null || !IsPortable(set.Generation, job))))
            throw InvalidBackup();
        return backup;
    }

    private static DeskOperationException InvalidBackup() => new(Lang.T("Datoteka nije važeća rezervna kopija Shelly Desk-a."));

    public void Save(string path)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, Format));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool ValidDevice(SavedDevice device)
    {
        if (string.IsNullOrWhiteSpace(device.Address) || device.Info is { } info &&
            (string.IsNullOrWhiteSpace(info.Id) || string.IsNullOrWhiteSpace(info.Mac) || string.IsNullOrWhiteSpace(info.Model))) return false;
        if (device.Transport == "bluetooth")
            return Regex.IsMatch(device.Address, @"\A[0-9a-fA-F]{12}/(Public|Random|Unspecified)\z");
        if (device.Transport == "cloud")
            return Regex.IsMatch(device.Address, @"\A[A-Za-z0-9._-]{1,80}\z");
        if (device.Transport != "lan") return false;
        try { ShellyDevice.NormalizeAddress(device.Address); return true; }
        catch (ArgumentException) { return false; }
    }

    public static bool IsPortable(int generation, RelaySchedule job)
    {
        if (generation == 1)
            return job.Calls is not null && job.LegacyRule is { } rule &&
                Regex.IsMatch(rule, @"\A(?:(?:[01][0-9]|2[0-3])[0-5][0-9]|sunrise|sunset)-[0-6]{1,7}-(?:on|off)\z");
        return job.LegacyRule is null && job.Time is { Length: > 0 and <= 256 } && job.Calls is { Count: > 0 } &&
            job.Calls.All(call => RelaySchedule.RelayAction(call) is not null &&
                call.At("params").Number("id") is >= 0 and <= int.MaxValue and var id && id == Math.Truncate(id));
    }
}
