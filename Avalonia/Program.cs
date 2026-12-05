using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;

namespace ShellyDesk;

internal static class Program
{
    internal static string[]? ActivationArguments { get; private set; }
    internal static bool UpdateFailed { get; private set; }
    internal static bool LinuxRestartRequested { get; set; }
    internal static bool LinuxUpdateInstalled { get; private set; }
    private static string[]? restartPreviousArguments;

    [STAThread]
    public static void Main(string[] args)
    {
        AppContext.SetSwitch("System.Net.DisableIPv6", true);
        var activation = args.FirstOrDefault() is "--activate-update" or "--activate-and-exit";
        var activateAndExit = args.FirstOrDefault() == "--activate-and-exit";
        if (activation)
        {
            if (!AppUpdates.WaitForPreviousInstance(args)) return;
            ActivationArguments = args;
            args = args.Skip(3).ToArray();
        }
        var scope = args.Contains("--demo") ? AppUpdates.InstallationFolder : AvaloniaApp.Profile;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope.ToUpperInvariant())));
        using var instance = new Mutex(false, @"Local\ShellyDesk.Application." + key);
        bool acquired;
        try { acquired = instance.WaitOne(0); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) return;

        try
        {
            if (activateAndExit) AppUpdates.Activate();
            else
            {
                UpdateFailed = args.Contains("--update-failed");
                LinuxUpdateInstalled = OperatingSystem.IsLinux() && args.Contains("--linux-update-installed");
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
        }
        catch when (ActivationArguments is not null)
        {
            restartPreviousArguments = activateAndExit ? null : ActivationArguments;
        }
        finally { instance.ReleaseMutex(); }
        if (restartPreviousArguments is { } previous) AppUpdates.RestartPrevious(previous);
        else if (LinuxRestartRequested) LinuxAppUpdates.Restart();
    }

    internal static void CompleteActivation(IClassicDesktopStyleApplicationLifetime desktop, Window window)
    {
        if (ActivationArguments is not { } activation) return;
        window.Opened += (_, _) =>
        {
            if (ActivationArguments is null) return;
            if (AppUpdates.Activate())
            {
                ActivationArguments = null;
                return;
            }
            ActivationArguments = null;
            restartPreviousArguments = activation;
            desktop.Shutdown();
        };
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<AvaloniaApp>().UsePlatformDetect();
}

public sealed partial class AvaloniaApp : Application
{
    internal static readonly string Profile = Path.Combine(WorkspaceStore.UserDataDirectory, "Avalonia");
    internal static string Preference => Path.Combine(Profile, "language");
    internal static readonly (string Code, string Name, string Flag)[] Languages =
        [("sr-Latn-RS", "Srpski", "FlagSerbian"), ("en-GB", "English", "FlagEnglish"), ("de-DE", "Deutsch", "FlagGerman")];

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var demo = desktop.Args?.Contains("--demo", StringComparer.OrdinalIgnoreCase) == true;
            desktop.MainWindow = Lang.Load(Preference) || Lang.Load() || demo ? new DeskWindow(demo) : ChooseLanguage(desktop);
            Program.CompleteActivation(desktop, desktop.MainWindow);
        }
        base.OnFrameworkInitializationCompleted();
    }

    internal static StackPanel LanguageLabel(string name, string flag)
    {
        Current!.TryFindResource(flag, out var asset);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 9,
            Children =
            {
                new Image { Source = asset as IImage, Width = 25, Height = 17, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center }
            }
        };
    }

    internal static WindowIcon DeskIcon() => new(AssetLoader.Open(new Uri("avares://ShellyDesk/Assets/ShellyDesk.ico")));

    private static Window ChooseLanguage(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var window = new Window
        {
            Title = "Shelly Desk", Icon = DeskIcon(), Width = 410, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        var body = new StackPanel { Spacing = 10, Margin = new(25) };
        body.Children.Add(new TextBlock { Text = "Izaberite jezik", FontSize = 25, FontWeight = FontWeight.SemiBold });
        body.Children.Add(new TextBlock { Text = "Choose your language · Sprache wählen", Classes = { "muted" } });
        var error = new TextBlock { Classes = { "muted" }, IsVisible = false };
        foreach (var (code, name, flag) in Languages)
        {
            var button = new Button { Content = LanguageLabel(name, flag), HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) =>
            {
                try
                {
                    Lang.Save(code, Preference);
                    desktop.MainWindow = new DeskWindow();
                    desktop.MainWindow.Show();
                    window.Close();
                }
                catch (Exception ex) { error.Text = DeskErrors.Describe(ex); error.IsVisible = true; }
            };
            body.Children.Add(button);
        }
        body.Children.Add(error);
        window.Content = body;
        return window;
    }
}
