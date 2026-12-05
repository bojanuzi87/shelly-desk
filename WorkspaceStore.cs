using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShellyDesk;

internal sealed record SavedDevice(
    string Transport, string Address, string? AdvertisedName, string? HostName, string? AdvertisedModel,
    bool BluetoothRpc, DeviceInfo? Info, bool Favorite, string? LanIp = null, string? ObservedIcon = null,
    DateTimeOffset? LastSeen = null, DateTimeOffset? LastCheck = null, bool? LastResult = null, string? LastCheckReason = null);

internal sealed record DeskSettings(
    SavedDevice[] Devices, string? CloudServer = null, string? CloudSecret = null,
    bool AutoRefresh = true, SavedScene[]? Scenes = null, bool AutoFirmware = true,
    string? CloudGrant = null, string[]? HiddenCloudDevices = null, Dictionary<string, SavedNativeBackup>? NativeBackups = null,
    SavedActivity? Activity = null, string[]? DeviceAlerts = null, bool AutoRefreshInitialized = false,
    DeviceSettingChange[]? SettingHistory = null, DeviceIssue[]? DeviceIssues = null);

internal sealed class WorkspaceStore(string directory)
{
    private readonly string file = Path.Combine(directory, "workspace.json");
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };
    internal static string UserDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "ShellyDesk");
    public static WorkspaceStore ForCurrentUser() => new(UserDataDirectory);

    public DeskSettings Load()
    {
        var saved = File.Exists(file) ? JsonSerializer.Deserialize<DeskSettings>(File.ReadAllText(file)) ?? new([]) : new([]);
        return saved.AutoRefreshInitialized ? saved : saved with { AutoRefresh = true, AutoRefreshInitialized = true };
    }

    public void Save(DeskSettings state) => Write(file, state);

    internal static void Write<T>(string file, T state)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(file))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(state, Format));
            File.Move(temporary, file, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static string ProtectKey(string key)
    {
        var bytes = Encoding.UTF8.GetBytes(key);
        try
        {
            if (OperatingSystem.IsWindows()) return Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            if (OperatingSystem.IsLinux()) return LinuxSecrets.Protect(bytes);
            throw new PlatformNotSupportedException();
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static string UnprotectKey(string protectedKey)
    {
        var bytes = OperatingSystem.IsWindows()
            ? ProtectedData.Unprotect(Convert.FromBase64String(protectedKey), null, DataProtectionScope.CurrentUser)
            : OperatingSystem.IsLinux() ? LinuxSecrets.Unprotect(protectedKey) : throw new PlatformNotSupportedException();
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
