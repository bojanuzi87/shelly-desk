namespace ShellyDesk;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        if (!Lang.Load() && new LanguageSelectionWindow().ShowDialog() != true)
        {
            Shutdown();
            return;
        }

        MainWindow = new MainWindow();
        ShutdownMode = System.Windows.ShutdownMode.OnLastWindowClose;
        MainWindow.Show();
    }
}
