using System.IO;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace ShellyDesk;

internal sealed record SavedNativeBackup(string ProtectedKey, double? PreviousCreated, double? ReadyCreated = null, string? DownloadedPath = null);

internal sealed record NativeBackupStatus(double? Created, bool Failed, bool RestartPending)
{
    public static NativeBackupStatus FromSystem(JsonNode? system)
    {
        var backup = system.At("backup");
        return new(backup.Number("created"),
            !string.IsNullOrWhiteSpace(backup.Str("error")), system.Bool("restart_required") == true);
    }

    public bool IsReady(SavedNativeBackup request) =>
        !Failed && Created is > 0 && (request.ReadyCreated is double expected ? Created == expected : Created != request.PreviousCreated);
}

internal sealed partial class ShellyDevice
{
    public bool CanCheckNativeBackup => !IsCloud && !IsBluetooth && Info is { Generation: > 1 };
    public bool? SupportsNativeBackup { get; private set; }

    public async Task<NativeBackupStatus> ReadNativeBackupAsync(CancellationToken token)
    {
        var system = await RpcAsync("Sys.GetStatus", null, token);
        if (system.At("backup") is JsonObject) SupportsNativeBackup = true;
        if (SupportsNativeBackup is null)
        {
            var methods = (await RpcAsync("Shelly.ListMethods", null, token)).At("methods") as JsonArray;
            SupportsNativeBackup = methods?.OfType<JsonValue>().Any(value =>
                value.TryGetValue<string>(out var method) && method.Equals("Sys.CreateBackup", StringComparison.OrdinalIgnoreCase)) == true;
        }
        RestartRequired = system.Bool("restart_required");
        return NativeBackupStatus.FromSystem(system);
    }

    public async Task<string> CreateEncryptedBackupAsync(CancellationToken token)
    {
        var result = await RpcAsync("Sys.CreateBackup", new { encrypt = true }, token);
        RestartRequired = result.Bool("restart_required") ?? RestartRequired;
        return result.Str("key") is { Length: > 0 and <= 256 } key ? key :
            throw new DeskOperationException(Lang.T("Uređaj nije vratio ključ za šifrovanu kopiju."));
    }

    public async Task<byte[]> DownloadEncryptedBackupAsync(Action<int> progress, CancellationToken token)
    {
        const int maxSize = 32 * 1024 * 1024;
        using var buffer = new MemoryStream();
        long? expected = null;
        while (true)
        {
            var part = await RpcAsync("Sys.DownloadBackup", new { offset = (int)buffer.Length, len = 1024 }, token);
            if (part.Str("data") is not { Length: > 0 and <= 4096 } encoded ||
                part.Number("left") is not double left || left is < 0 or > maxSize || left != Math.Truncate(left))
                throw InvalidArchive();
            byte[] data;
            try { data = Convert.FromBase64String(encoded); }
            catch (FormatException) { throw InvalidArchive(); }
            if (data.Length is < 1 or > 1024 || buffer.Length + data.Length + left > maxSize) throw InvalidArchive();
            buffer.Write(data);
            expected ??= buffer.Length + (long)left;
            if (buffer.Length + left != expected) throw InvalidArchive();
            progress((int)(buffer.Length * 100 / expected.Value));
            if (left == 0) break;
        }
        buffer.Position = 0;
        try
        {
            using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
            if (!archive.Entries.Any(entry => entry.IsEncrypted)) throw InvalidArchive();
        }
        catch (InvalidDataException) { throw InvalidArchive(); }
        return buffer.ToArray();

        static DeskOperationException InvalidArchive() => new(Lang.T("Uređaj nije vratio ispravnu šifrovanu ZIP kopiju."));
    }
}
