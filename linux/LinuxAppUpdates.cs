using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace ShellyDesk;

internal enum LinuxPackageFormat { Deb, Rpm }

internal sealed record DownloadedLinuxUpdate(AppRelease Release, string File, string Directory, LinuxPackageFormat Format) : IDisposable
{
    public void Dispose()
    {
        try { System.IO.Directory.Delete(Directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

internal static class LinuxAppUpdates
{
    private const string InstallDirectory = "/usr/lib/shelly-desk";
    private const string Installer = InstallDirectory + "/apply-update";
    private const string Launcher = "/usr/bin/shelly-desk";
    private const string Authorization = "/usr/bin/pkexec";
    private static readonly Lazy<LinuxPackageFormat?> Format = new(DetectFormat);
    internal static LinuxPackageFormat? InstalledFormat => Format.Value;

    private static LinuxPackageFormat? DetectFormat()
    {
        if (!OperatingSystem.IsLinux() || Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory) != InstallDirectory ||
            !File.Exists(Launcher) || !File.Exists(Installer)) return null;
        try
        {
            return File.ReadAllText(InstallDirectory + "/linux-package").Trim() switch
            {
                "deb" => LinuxPackageFormat.Deb,
                "rpm" => LinuxPackageFormat.Rpm,
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static async Task<DownloadedLinuxUpdate> DownloadAsync(AppRelease release, LinuxPackageFormat format,
        Action<int> progress, CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("shelly-desk-update-").FullName;
        var update = new DownloadedLinuxUpdate(release, Path.Combine(folder, Path.GetFileName(release.Archive.AbsolutePath)), folder, format);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(6));
            await AppUpdates.DownloadAsync(release, update.File, progress, timeout.Token);
            return update;
        }
        catch { update.Dispose(); throw; }
    }

    internal static async Task<bool> InstallAsync(DownloadedLinuxUpdate update)
    {
        if (InstalledFormat != update.Format || !File.Exists(Authorization))
            throw new DeskOperationException(Lang.T("Linux ažuriranje zahteva sistemsku autorizaciju preko Polkit-a."));

        await using var package = File.OpenRead(update.File);
        var start = new ProcessStartInfo(Authorization)
        {
            UseShellExecute = false, RedirectStandardInput = true
        };
        foreach (var argument in new[] { "--disable-internal-agent", Installer,
            update.Format == LinuxPackageFormat.Deb ? "deb" : "rpm", update.Release.Digest,
            update.Release.Size.ToString(CultureInfo.InvariantCulture), update.Release.Version.ToString(3) })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ??
            throw new DeskOperationException(Lang.T("Instalacija Linux ažuriranja nije pokrenuta."));
        try
        {
            await package.CopyToAsync(process.StandardInput.BaseStream);
            await process.StandardInput.BaseStream.FlushAsync();
        }
        catch (IOException) { }
        finally
        {
            try { process.StandardInput.Close(); }
            catch (IOException) { }
        }
        await process.WaitForExitAsync();
        if (process.ExitCode == 126) return false;
        if (process.ExitCode == 127)
            throw new DeskOperationException(Lang.T("Linux ažuriranje zahteva sistemsku autorizaciju preko Polkit-a."));
        if (process.ExitCode != 0 || !File.Exists(Launcher) ||
            AssemblyName.GetAssemblyName(Path.Combine(InstallDirectory, "ShellyDesk.dll")).Version?.ToString(3) !=
            update.Release.Version.ToString(3))
            throw new DeskOperationException(Lang.T("Instalacija Linux ažuriranja nije potvrđena."));
        return true;
    }

    internal static void Restart() =>
        Process.Start(new ProcessStartInfo(Launcher) { UseShellExecute = false, ArgumentList = { "--linux-update-installed" } })?.Dispose();
}
