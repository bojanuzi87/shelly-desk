using System.Windows;
using System.Windows.Threading;

namespace ShellyDesk;

public partial class MainWindow
{
    private readonly DispatcherTimer statusClockTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private void InitializeStatusBar()
    {
        statusClockTimer.Tick += (_, _) => RenderStatusClock();
        RenderStatusClock();
        statusClockTimer.Start();
        Closed += (_, _) => statusClockTimer.Stop();
    }

    private void RenderStatusClock()
    {
        var now = DateTimeOffset.Now;
        StatusClock.Text = $"{now.ToString("d", Lang.Culture)}  {now:HH:mm:ss}";
    }

    private void RenderStatusTransport(ShellyDevice? device)
    {
        StatusTransport.Visibility = device is null ? Visibility.Collapsed : Visibility.Visible;
        if (device is null) return;
        var availability = device.Online switch { true => Lang.T("Dostupan"), false => Lang.T("Van mreže"), _ => Lang.T("Stanje nepoznato") };
        StatusTransport.Text = $"{device.ConnectionGroup} · {availability}";
        StatusTransport.Foreground = Brush(device.Online == true ? "Success" : "Muted");
    }
}
