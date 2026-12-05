using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ShellyDesk;

internal sealed record AppRelease(Version Version, Uri Archive, string Digest, long Size, string? Notes);
internal sealed record PreparedAppUpdate(Version Version, string Directory, string? Notes);

internal static partial class AppUpdates
{
    private const string Repository = "bojanuzi87/shelly-desk";
    private const string VersionsDirectory = ".shellydesk-versions";
    private const string ActiveFile = "ShellyDesk.active";
    private const int MaximumArchiveBytes = 160 * 1024 * 1024;
    private const int MaximumExtractedBytes = 320 * 1024 * 1024;
    private static readonly HttpClient Http = new();
    public static Version InstalledVersion { get; } = typeof(AppUpdates).Assembly.GetName().Version!;

    static AppUpdates()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd($"ShellyDesk/{InstalledVersion.ToString(3)}");
    }

    private static string? ArchitectureName => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "x86",
        _ => null
    };

    private static DirectoryInfo RunningFolder => new(AppContext.BaseDirectory);
    private static DirectoryInfo Installation => RunningFolder.Parent is { Name: VersionsDirectory, Parent: { } root }
        ? root : RunningFolder;
    internal static string InstallationFolder => Installation.FullName;

    public static bool IsInstalled => OperatingSystem.IsWindows() && File.Exists(Path.Combine(Installation.FullName, "ShellyDesk.App.exe")) &&
        File.Exists(Path.Combine(Installation.FullName, "ShellyDesk.exe")) && ArchitectureName is not null;
    internal static bool CanCheckLinux => OperatingSystem.IsLinux() && LinuxArchitecture is not null;
    private static string? LinuxArchitecture => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        _ => null
    };

    internal static async Task<AppRelease?> FindLatestAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Http.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var linux = OperatingSystem.IsLinux();
        return ParsePlatformRelease(JsonNode.Parse(await response.Content.ReadAsStringAsync(token)), InstalledVersion,
            linux ? LinuxArchitecture : ArchitectureName, linux, LinuxAppUpdates.InstalledFormat);
    }

    internal static AppRelease? ParseRelease(JsonNode? metadata, Version current, string? architecture) =>
        ParsePlatformRelease(metadata, current, architecture, false);

    internal static AppRelease? ParsePlatformRelease(JsonNode? metadata, Version current, string? architecture, bool linux,
        LinuxPackageFormat? format = null)
    {
        var tag = metadata.Str("tag_name");
        if ((linux ? architecture is not ("x64" or "arm64") : architecture is not ("x86" or "x64")) ||
            metadata.Bool("prerelease") == true || metadata.Bool("draft") == true ||
            tag is null || !ReleaseTag().IsMatch(tag) || !Version.TryParse(tag[1..], out var version) ||
            new Version(version.Major, version.Minor, version.Build, 0) <= current) return null;

        var file = format switch
        {
            LinuxPackageFormat.Deb => $"shelly-desk_{tag[1..]}_{(architecture == "x64" ? "amd64" : "arm64")}.deb",
            LinuxPackageFormat.Rpm => $"shelly-desk-{tag[1..]}-1.{(architecture == "x64" ? "x86_64" : "aarch64")}.rpm",
            _ when linux => $"ShellyDesk-{tag[1..]}-linux-{architecture}.tar.gz",
            _ => $"ShellyDesk-{tag[1..]}-win-{architecture}.zip"
        };
        var expected = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{file}");
        var entry = (metadata.At("assets") as JsonArray)?.FirstOrDefault(item => item.Str("name") == file && item.Str("state") == "uploaded");
        if (linux && entry is null) return null;
        if (entry.Str("browser_download_url") != expected.AbsoluteUri ||
            entry.Str("digest") is not { } digest || !Sha256Digest().IsMatch(digest) ||
            entry.At("size") is not JsonValue jsonSize || !jsonSize.TryGetValue<long>(out var size) ||
            size is <= 0 or > MaximumArchiveBytes)
            throw InvalidPackage();
        var notes = metadata.Str("body")?.Trim();
        return new(version, expected, digest[7..], size, notes is { Length: > 4000 } ? notes[..4000] + "…" : notes);
    }

    internal static async Task<PreparedAppUpdate> PrepareAsync(AppRelease release, Action<int> progress, CancellationToken token)
    {
        var versions = Path.Combine(Installation.FullName, VersionsDirectory);
        Directory.CreateDirectory(versions);
        var key = Guid.NewGuid().ToString("N");
        var temporary = Path.Combine(versions, ".download-" + key);
        var destination = Path.Combine(versions, $"v{release.Version}-{key}");
        Directory.CreateDirectory(temporary);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(6));
            var zip = Path.Combine(temporary, "package.zip");
            await DownloadAsync(release, zip, progress, timeout.Token);
            var app = Path.Combine(temporary, "app");
            Directory.CreateDirectory(app);
            await Task.Run(() => ExtractVerifiedPackage(zip, app, release.Version, timeout.Token), timeout.Token);
            token.ThrowIfCancellationRequested();
            Directory.Move(app, destination);
            return new(release.Version, destination, release.Notes);
        }
        finally
        {
            try { Directory.Delete(temporary, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static async Task DownloadAsync(AppRelease release, string destination, Action<int> progress, CancellationToken token)
    {
        using var response = await Http.GetAsync(release.Archive, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        var location = response.RequestMessage?.RequestUri;
        if (location?.Scheme != Uri.UriSchemeHttps ||
            location.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
            throw InvalidPackage();
        if (response.Content.Headers.ContentLength is long length && length != release.Size) throw InvalidPackage();

        await using var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await using var download = await response.Content.ReadAsStreamAsync(token);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long received = 0;
        var lastPercent = -1;
        while (true)
        {
            var bytes = await download.ReadAsync(buffer, token);
            if (bytes == 0) break;
            received += bytes;
            if (received > release.Size) throw InvalidPackage();
            sha.AppendData(buffer, 0, bytes);
            await target.WriteAsync(buffer.AsMemory(0, bytes), token);
            var percent = (int)(100 * received / release.Size);
            if (percent != lastPercent) progress(lastPercent = percent);
        }
        if (received != release.Size ||
            !CryptographicOperations.FixedTimeEquals(sha.GetHashAndReset(), Convert.FromHexString(release.Digest)))
            throw InvalidPackage();
    }

    internal static void ExtractVerifiedPackage(string zip, string folder, Version version, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(zip);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        if (archive.Entries.Count is 0 or > 150) throw InvalidPackage();
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName;
            if (!PackageFileName().IsMatch(name) || Path.GetFileName(name) != name || !names.Add(name) ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000 || entry.Length > MaximumExtractedBytes - total)
                throw InvalidPackage();
            total += entry.Length;
            entry.ExtractToFile(Path.Combine(folder, name), overwrite: false);
        }
        if (!new[] { "ShellyDesk.exe", "ShellyDesk.App.exe", "ShellyDesk.dll", "ShellyDesk.runtimeconfig.json",
                "ShellyDesk.deps.json", "Avalonia.Controls.dll", "Bluetooth.ps1" }.All(names.Contains) ||
            AssemblyName.GetAssemblyName(Path.Combine(folder, "ShellyDesk.dll")).Version?.ToString(3) != version.ToString(3) ||
            !MatchesProcessArchitecture(Path.Combine(folder, "ShellyDesk.exe")) ||
            !MatchesProcessArchitecture(Path.Combine(folder, "ShellyDesk.App.exe")))
            throw InvalidPackage();
    }

    private static bool MatchesProcessArchitecture(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (reader.BaseStream.Length < 64 || reader.ReadUInt16() != 0x5a4d) return false;
        reader.BaseStream.Position = 60;
        var address = reader.ReadInt32();
        if (address < 64 || address > reader.BaseStream.Length - 6) return false;
        reader.BaseStream.Position = address;
        return reader.ReadUInt32() == 0x4550 && reader.ReadUInt16() == (ArchitectureName == "x64" ? 0x8664 : 0x014c);
    }

    public static void StartPreparedUpdate(PreparedAppUpdate update, bool demo, bool reopen)
    {
        var startup = new ProcessStartInfo(Path.Combine(update.Directory, "ShellyDesk.App.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = update.Directory
        };
        startup.ArgumentList.Add(reopen ? "--activate-update" : "--activate-and-exit");
        startup.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startup.ArgumentList.Add(RunningFolder.FullName);
        if (demo) startup.ArgumentList.Add("--demo");
        using var process = Process.Start(startup) ?? throw new DeskOperationException(Lang.T("Nova verzija nije mogla da se pokrene."));
    }

    public static bool WaitForPreviousInstance(string[] args)
    {
        if (args.Length < 3 || !int.TryParse(args[1], out var processId) ||
            processId == Environment.ProcessId || !ValidPreviousFolder(args[2])) return false;
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.WaitForExit(30000);
        }
        catch (ArgumentException) { return true; }
    }

    public static bool Activate()
    {
        var running = RunningFolder;
        if (running.Parent?.Name != VersionsDirectory || !InstalledFolder().IsMatch(running.Name)) return false;
        var root = Installation.FullName;
        var marker = Path.Combine(root, ActiveFile);
        var temporary = Path.Combine(root, $".shellydesk-active-{Guid.NewGuid():N}.tmp");
        using var mutex = new Mutex(false, "Local\\ShellyDesk.Update." +
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant()))));
        bool locked;
        try { locked = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
        catch (AbandonedMutexException) { locked = true; }
        if (!locked) return false;
        try
        {
            if (File.Exists(marker) && new FileInfo(marker).Length <= 100)
            {
                var old = File.ReadAllText(marker).Trim();
                if (old == running.Name) return true;
                if (InstalledFolder().IsMatch(old) && Version.TryParse(old[1..old.IndexOf('-')], out var active) &&
                    active >= new Version(InstalledVersion.Major, InstalledVersion.Minor, InstalledVersion.Build))
                    return false;
            }
            File.WriteAllText(temporary, running.Name);
            File.Move(temporary, marker, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            mutex.ReleaseMutex();
        }
    }

    public static void RestartPrevious(string[] args)
    {
        if (args.Length < 3 || !ValidPreviousFolder(args[2])) return;
        try
        {
            var start = new ProcessStartInfo(Path.Combine(args[2], "ShellyDesk.exe"))
            {
                UseShellExecute = false,
                WorkingDirectory = args[2]
            };
            start.ArgumentList.Add("--update-failed");
            if (args.Contains("--demo")) start.ArgumentList.Add("--demo");
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { }
    }

    private static bool ValidPreviousFolder(string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || RunningFolder.Parent?.Name != VersionsDirectory ||
            !InstalledFolder().IsMatch(RunningFolder.Name)) return false;
        var previous = new DirectoryInfo(folder);
        var root = Installation.FullName;
        return File.Exists(Path.Combine(previous.FullName, "ShellyDesk.exe")) &&
            (SameDirectory(previous.FullName, root) ||
             InstalledFolder().IsMatch(previous.Name) && previous.Name != RunningFolder.Name &&
             SameDirectory(previous.Parent?.FullName, Path.Combine(root, VersionsDirectory)));
    }

    private static bool SameDirectory(string? first, string second) =>
        first is not null && string.Equals(Path.TrimEndingDirectorySeparator(first),
            Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    private static DeskOperationException InvalidPackage() =>
        new(Lang.T("GitHub paket nije prošao proveru."));

    [GeneratedRegex(@"\Av[0-9]+\.[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTag();
    [GeneratedRegex(@"\Asha256:[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Digest();
    [GeneratedRegex(@"\Av[0-9]+\.[0-9]+\.[0-9]+-[0-9a-f]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex InstalledFolder();
    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]*\.(dll|exe|json|pdb|ps1)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PackageFileName();
}
