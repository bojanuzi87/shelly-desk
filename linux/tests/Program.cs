using System.Reflection;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ShellyDesk;

internal static class DeviceListSmoke
{
    [STAThread]
    private static void Main()
    {
        AppBuilder.Configure<AvaloniaApp>().UsePlatformDetect().SetupWithoutStarting();
        var window = (DeskWindow)Activator.CreateInstance(typeof(DeskWindow),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [true], null)!;
        var list = window.FindControl<ListBox>("Devices")!;
        var filters = window.FindControl<StackPanel>("Filters")!;
        var count = window.FindControl<TextBlock>("DeviceCount")!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var stage = 0;
        Exception? error = null;
        window.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            try
            {
                switch (stage++)
                {
                    case 0:
                        RequireRows();
                        Click("BLE");
                        break;
                    case 1:
                        if (list.ItemCount != 0 || count.Text != "4")
                            throw new InvalidOperationException("The BLE filter must hide rows without removing saved devices.");
                        Click("Svi");
                        break;
                    case 2:
                        RequireRows();
                        Click("BLE");
                        break;
                    case 3:
                        Click("Svi");
                        break;
                    case 4:
                        RequireRows();
                        if (list.ContainerFromIndex(0) is not ListBoxItem { IsEnabled: false } ||
                            list.ContainerFromIndex(1) is not ListBoxItem { IsEnabled: true })
                            throw new InvalidOperationException("Group headings must stay disabled and device rows selectable.");
                        list.SelectedIndex = 1;
                        if (window.FindControl<TextBlock>("ViewTitle")?.Text != "Upravljanje uređajem" ||
                            window.FindControl<TextBlock>("HeroTitle")?.Text != "Hodnik")
                            throw new InvalidOperationException("Selecting a restored device did not open its details.");
                        timer.Stop();
                        window.Close();
                        limit.Cancel();
                        break;
                }
            }
            catch (Exception ex) { error = ex; limit.Cancel(); }
        };
        timer.Start();
        Dispatcher.UIThread.MainLoop(limit.Token);
        if (error is not null) ExceptionDispatchInfo.Throw(error);
        if (stage < 5) throw new TimeoutException("Device list verification timed out.");
        Console.WriteLine("All saved device rows render again after returning from the empty BLE filter.");

        void Click(string label) => filters.Children.OfType<Button>()
            .Single(button => Equals(button.Content, label))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        void RequireRows()
        {
            var names = list.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible && text.Bounds.Height > 0)
                .Select(text => text.Text).ToHashSet();
            if (list.ItemCount != 5 || count.Text != "4" || !names.Contains("Hodnik") || !names.Contains("Kuhinja"))
                throw new InvalidOperationException($"Saved device rows did not render. Visible labels: {string.Join(", ", names)}");
        }
    }
}
