using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Launcher
{
    private const string AppName = "Shelly Desk";
    private const string InstallLocationKey = @"SOFTWARE\dotnet\Setup\InstalledVersions\x64";
    private const string MicrosoftHost = "builds.dotnet.microsoft.com";
    private const string DesktopFramework = "Microsoft.WindowsDesktop.App";
    private const string CoreFramework = "Microsoft.NETCore.App";
    private static readonly string AppDirectory = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 12 * 1024 * 1024 };
    private static string language;

    [STAThread]
    private static void Main(string[] args)
    {
        language = ReadLanguage();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var executable = Path.Combine(AppDirectory, "ShellyDesk.App.exe");
        var appAssembly = Path.Combine(AppDirectory, "ShellyDesk.dll");
        RuntimeConfiguration config;
        try
        {
            if (!File.Exists(executable) || !File.Exists(appAssembly) ||
                !File.Exists(Path.Combine(AppDirectory, "ShellyDesk.deps.json")))
                throw new IOException();
            var raw = File.ReadAllText(Path.Combine(AppDirectory, "ShellyDesk.runtimeconfig.json"));
            config = Json.Deserialize<RuntimeConfiguration>(raw);
            if (config == null || config.runtimeOptions == null || config.runtimeOptions.frameworks == null ||
                config.runtimeOptions.frameworks.Any(framework => framework == null || string.IsNullOrEmpty(framework.name)) ||
                !config.runtimeOptions.frameworks.Any(framework => framework.name == DesktopFramework) ||
                !config.runtimeOptions.frameworks.Any(framework => framework.name == CoreFramework))
                throw new InvalidDataException();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
            ex is InvalidOperationException || ex is InvalidDataException)
        {
            Show(T("Nedostaju fajlovi aplikacije ili su oštećeni. Kopiraj ceo folder Shelly Desk-a pa pokušaj ponovo.",
                "Some application files are missing or damaged. Copy the full Shelly Desk folder and try again.",
                "Anwendungsdateien fehlen oder sind beschädigt. Kopiere den vollständigen Shelly-Desk-Ordner und versuche es erneut."), MessageBoxIcon.Error);
            return;
        }

        var root = FindRuntime(config.runtimeOptions.frameworks);
        if (root == null)
            root = OfferInstallation(config.runtimeOptions.frameworks);
        if (root == null) return;

        try
        {
            var start = new ProcessStartInfo(executable, string.Join(" ", args.Select(QuoteArgument)))
            {
                WorkingDirectory = AppDirectory,
                UseShellExecute = false
            };
            start.EnvironmentVariables["DOTNET_ROOT_X64"] = root;
            using (Process.Start(start)) { }
        }
        catch (Win32Exception)
        {
            Show(T("Windows nije mogao da pokrene Shelly Desk.", "Windows could not start Shelly Desk.",
                "Windows konnte Shelly Desk nicht starten."), MessageBoxIcon.Error);
        }
    }

    internal static string FindRuntime(Framework[] frameworks)
    {
        string registered = null;
        try
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = machine.OpenSubKey(InstallLocationKey))
                if (key != null) registered = key.GetValue("InstallLocation") as string;
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var roots = new[]
        {
            Environment.GetEnvironmentVariable("DOTNET_ROOT_X64"),
            Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            registered,
            Path.Combine(programFiles, "dotnet"),
            Path.Combine(programFiles, "dotnet", "x64")
        };
        return roots.Where(root => !string.IsNullOrWhiteSpace(root)).Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(root => RuntimeSatisfies(root, frameworks));
    }

    internal static bool RuntimeSatisfies(string root, Framework[] frameworks)
    {
        if (!Path.IsPathRooted(root)) return false;
        try
        {
            var host = Path.Combine(root, "dotnet.exe");
            var hostFxr = Path.Combine(root, "host", "fxr");
            return File.Exists(host) && IsX64Executable(host) && Directory.Exists(hostFxr) &&
                Directory.EnumerateDirectories(hostFxr).Any(folder => File.Exists(Path.Combine(folder, "hostfxr.dll"))) &&
                frameworks.All(framework =>
            {
                Version required;
                var location = Path.Combine(root, "shared", framework.name);
                return Version.TryParse(framework.version, out required) && Directory.Exists(location) &&
                    Directory.EnumerateDirectories(location).Any(folder =>
                    {
                        Version installed;
                        return Version.TryParse(Path.GetFileName(folder), out installed) &&
                            installed.Major == required.Major && installed >= required &&
                            File.Exists(Path.Combine(folder, framework.name + ".deps.json"));
                    });
            });
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool IsX64Executable(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var binary = new BinaryReader(stream))
        {
            if (stream.Length < 64 || binary.ReadUInt16() != 0x5A4D) return false;
            stream.Position = 60;
            var header = binary.ReadInt32();
            if (header < 64 || header > stream.Length - 6) return false;
            stream.Position = header;
            return binary.ReadUInt32() == 0x4550 && binary.ReadUInt16() == 0x8664;
        }
    }

    private static string OfferInstallation(Framework[] frameworks)
    {
        var desktop = frameworks.First(framework => framework.name == DesktopFramework);
        Version required;
        if (!Version.TryParse(desktop.version, out required))
        {
            Show(T("Verzija .NET paketa u podešavanjima aplikacije nije ispravna.",
                "The .NET version in the application configuration is invalid.",
                "Die .NET-Version in der Anwendungskonfiguration ist ungültig."), MessageBoxIcon.Error);
            return null;
        }
        using (var installation = new Mutex(false, @"Local\ShellyDesk.InstallDesktopRuntime.x64"))
        {
            bool owns;
            try { owns = installation.WaitOne(0); }
            catch (AbandonedMutexException) { owns = true; }
            if (!owns)
            {
                Show(T("Instalacija .NET paketa je već pokrenuta.", "The .NET installer is already running.",
                    "Die .NET-Installation läuft bereits."), MessageBoxIcon.Information);
                return null;
            }
            try
            {
                var prompt = T(
                    "Shelly Desk zahteva .NET Desktop Runtime " + required.ToString(2) + " (x64).\n\nŽeliš li da se paket preuzme sa Microsofta i instalira?",
                    "Shelly Desk requires .NET Desktop Runtime " + required.ToString(2) + " (x64).\n\nDownload and install it from Microsoft?",
                    "Shelly Desk benötigt .NET Desktop Runtime " + required.ToString(2) + " (x64).\n\nJetzt von Microsoft herunterladen und installieren?");
                if (!ConfirmInstallation(prompt))
                    return null;
                return InstallWithProgress(required, frameworks);
            }
            finally { installation.ReleaseMutex(); }
        }
    }

    private static bool ConfirmInstallation(string prompt)
    {
        using (var window = new Form
        {
            Text = AppName, ClientSize = new System.Drawing.Size(440, 142), StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            AutoScaleMode = AutoScaleMode.Dpi
        })
        using (var details = new Label { Left = 18, Top = 17, Width = 407, Height = 75, Text = prompt })
        using (var install = new Button
        {
            Left = 206, Top = 97, Width = 137, Height = 29, DialogResult = DialogResult.Yes,
            Text = T("Preuzmi i instaliraj", "Download and install", "Herunterladen")
        })
        using (var cancel = new Button
        {
            Left = 350, Top = 97, Width = 75, Height = 29, DialogResult = DialogResult.Cancel,
            Text = T("Otkaži", "Cancel", "Abbrechen")
        })
        {
            window.Controls.AddRange(new Control[] { details, install, cancel });
            window.AcceptButton = cancel;
            window.CancelButton = cancel;
            window.ActiveControl = cancel;
            return window.ShowDialog() == DialogResult.Yes;
        }
    }

    private static string InstallWithProgress(Version required, Framework[] frameworks)
    {
        string found = null;
        var channel = required.ToString(2);
        var temporaryFolder = Path.Combine(Path.GetTempPath(), "ShellyDesk-" + Guid.NewGuid().ToString("N"));
        using (var window = new Form
        {
            Text = AppName, ClientSize = new System.Drawing.Size(435, 100), StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ControlBox = false,
            AutoScaleMode = AutoScaleMode.Dpi
        })
        using (var message = new Label { Left = 18, Top = 14, Width = 400, Height = 35, AutoEllipsis = true })
        using (var progress = new ProgressBar { Left = 18, Top = 58, Width = 398, Height = 18, Style = ProgressBarStyle.Marquee })
        {
            message.Text = T("Preuzimam .NET Desktop Runtime sa Microsofta…", "Downloading .NET Desktop Runtime from Microsoft…",
                ".NET Desktop Runtime wird von Microsoft heruntergeladen…");
            window.Controls.Add(message);
            window.Controls.Add(progress);
            var finished = false;
            window.FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (!finished && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            };
            window.Shown += async delegate
            {
                try
                {
                    Directory.CreateDirectory(temporaryFolder);
                    var installer = Path.Combine(temporaryFolder, "windowsdesktop-runtime-win-x64.exe");
                    await DownloadInstallerAsync(required, installer);
                    message.Text = T("Pokrećem Microsoft instalaciju…", "Starting the Microsoft installer…", "Das Microsoft-Installationsprogramm wird gestartet…");
                    var exitCode = await Task.Run(() => RunInstaller(installer));
                    if (exitCode == 0)
                        found = FindRuntime(frameworks);
                    if (exitCode == 3010 || exitCode == 1641)
                        Show(T("Instalacija traži ponovno pokretanje računara. Posle toga pokreni Shelly Desk.",
                            "Setup requires a restart. Start Shelly Desk after restarting Windows.",
                            "Die Installation verlangt einen Neustart. Starte Shelly Desk nach dem Windows-Neustart."), MessageBoxIcon.Information);
                    else if (exitCode == 1602)
                        InstallationCancelled();
                    else if (found == null)
                        Show(T("Kompatibilan .NET paket nije potvrđen posle instalacije. Kôd instalacije: ",
                            "A compatible .NET runtime was not found after setup. Setup code: ",
                            "Nach der Installation wurde keine kompatible .NET-Laufzeit gefunden. Installationscode: ") +
                            exitCode.ToString(CultureInfo.InvariantCulture), MessageBoxIcon.Error);
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { InstallationCancelled(); }
                catch (InvalidDataException)
                {
                    Show(T("Microsoft paket nije prošao proveru. Instalacija je zaustavljena.",
                        "The Microsoft package failed verification. Setup was stopped.",
                        "Das Microsoft-Paket konnte nicht verifiziert werden. Die Installation wurde gestoppt."), MessageBoxIcon.Error);
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is UnauthorizedAccessException ||
                    ex is TaskCanceledException || ex is Win32Exception || ex is ArgumentException || ex is InvalidOperationException)
                {
                    var detail = T("Preuzimanje ili instalacija .NET paketa nije uspela. Želiš li da otvoriš Microsoft stranicu za ručno preuzimanje?",
                        "The .NET download or installation failed. Open the Microsoft download page?",
                        "Download oder Installation von .NET ist fehlgeschlagen. Die Microsoft-Downloadseite öffnen?");
                    if (MessageBox.Show(window, detail, AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    {
                        try { using (Process.Start("https://dotnet.microsoft.com/download/dotnet/" + channel)) { } }
                        catch (Win32Exception) { }
                    }
                }
                finally
                {
                    try { if (Directory.Exists(temporaryFolder)) Directory.Delete(temporaryFolder, true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    finished = true;
                    window.Close();
                }
            };
            window.ShowDialog();
        }
        return found;
    }

    private static async Task DownloadInstallerAsync(Version required, string destination)
    {
        using (var handler = new HttpClientHandler { AllowAutoRedirect = false })
        using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(8), MaxResponseContentBufferSize = 128 * 1024 * 1024 })
        {
            var channel = required.ToString(2);
            var feed = await client.GetStringAsync("https://" + MicrosoftHost + "/dotnet/release-metadata/" + channel + "/releases.json");
            var package = ReadPackage(feed, required);
            var bytes = await client.GetByteArrayAsync(package.url);
            using (var hash = SHA512.Create())
                if (!HashMatches(hash.ComputeHash(bytes), package.hash)) throw new InvalidDataException();
            using (var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await file.WriteAsync(bytes, 0, bytes.Length);
        }
    }

    internal static Package ReadPackage(string feed, Version required)
    {
        var metadata = Json.Deserialize<ReleaseFeed>(feed);
        var release = (metadata == null ? null : metadata.releases) ?? new Release[0];
        foreach (var item in release)
        {
            Version version;
            var desktop = item == null ? null : item.windowsdesktop;
            if (desktop == null || !Version.TryParse(desktop.version, out version) ||
                version.Major != required.Major || version < required || desktop.files == null) continue;
            var package = desktop.files.FirstOrDefault(file => file != null && file.rid == "win-x64" &&
                file.name == "windowsdesktop-runtime-win-x64.exe");
            if (package == null) continue;
            Uri url;
            if (!Uri.TryCreate(package.url, UriKind.Absolute, out url) || url.Scheme != Uri.UriSchemeHttps ||
                url.Host != MicrosoftHost || !url.IsDefaultPort || !string.IsNullOrEmpty(url.UserInfo) ||
                !url.AbsolutePath.StartsWith("/dotnet/WindowsDesktop/", StringComparison.Ordinal) ||
                package.hash == null || package.hash.Length != 128 || !package.hash.All(Uri.IsHexDigit))
                throw new InvalidDataException();
            return package;
        }
        throw new InvalidDataException();
    }

    internal static bool HashMatches(byte[] computed, string expected) =>
        string.Equals(BitConverter.ToString(computed).Replace("-", ""), expected, StringComparison.OrdinalIgnoreCase);

    private static int RunInstaller(string installer)
    {
        using (var process = Process.Start(new ProcessStartInfo(installer, "/install /passive /norestart") { UseShellExecute = true }))
        {
            if (process == null) throw new InvalidOperationException();
            process.WaitForExit();
            return process.ExitCode;
        }
    }

    private static string QuoteArgument(string value) =>
        "\"" + System.Text.RegularExpressions.Regex.Replace(value, "(\\\\*)(\"|$)", match =>
            match.Groups[1].Value + match.Groups[1].Value + (match.Groups[2].Value.Length == 0 ? "" : "\\\"")) + "\"";

    private static string ReadLanguage()
    {
        try { return File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShellyDesk", "language")).Trim(); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static void InstallationCancelled() =>
        Show(T("Instalacija .NET paketa je otkazana.", "The .NET installation was cancelled.", "Die .NET-Installation wurde abgebrochen."),
            MessageBoxIcon.Information);

    private static void Show(string message, MessageBoxIcon icon) => MessageBox.Show(message, AppName, MessageBoxButtons.OK, icon);
    private static string T(string sr, string en, string de) => language == "en-GB" ? en : language == "de-DE" ? de : sr;

    public sealed class RuntimeConfiguration { public RuntimeOptions runtimeOptions { get; set; } }
    public sealed class RuntimeOptions { public Framework[] frameworks { get; set; } }
    public sealed class Framework
    {
        public string name { get; set; }
        public string version { get; set; }
    }
    public sealed class ReleaseFeed { public Release[] releases { get; set; } }
    public sealed class Release { public DesktopRuntime windowsdesktop { get; set; } }
    public sealed class DesktopRuntime
    {
        public string version { get; set; }
        public Package[] files { get; set; }
    }
    public sealed class Package
    {
        public string name { get; set; }
        public string rid { get; set; }
        public string url { get; set; }
        public string hash { get; set; }
    }
}
