using System.Text.Json.Nodes;
using Avalonia.Controls;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private readonly WindowsAlerts windowsAlerts = new();
    private readonly Dictionary<string, DeviceAlertState> monitoredDevices = new(StringComparer.OrdinalIgnoreCase);
    private sealed record DeviceAlertState(DateTimeOffset? OfflineSince = null, bool NotifiedOffline = false, bool? Alarm = null);

    private bool HasDeviceAlerts(ShellyDevice device) =>
        saved.DeviceAlerts?.Contains(MonitorKey(device), StringComparer.OrdinalIgnoreCase) == true;

    private static string MonitorKey(ShellyDevice device) => $"{device.TransportKey}/{device.SceneKey}";

    private void AddDeviceAlerts(StackPanel card, ShellyDevice device)
    {
        var control = Switch(HasDeviceAlerts(device));
        control.OnContent = Lang.T("Obaveštenja uključena");
        control.OffContent = Lang.T("Obaveštenja isključena");
        Avalonia.Automation.AutomationProperties.SetName(control, Lang.T("Obaveštenja za uređaj"));
        control.IsCheckedChanged += (_, _) =>
        {
            var key = MonitorKey(device);
            var prior = saved;
            var keys = (saved.DeviceAlerts ?? []).Where(item => !item.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (control.IsChecked == true) keys = keys.Append(key);
            saved = saved with { DeviceAlerts = keys.ToArray() };
            monitoredDevices.Remove(key);
            try { Save(); }
            catch (Exception ex) { saved = prior; Status(DeskErrors.Describe(ex), true); }
        };
        card.Children.Add(control);
    }

    private void ObserveMonitoring(ShellyDevice device, JsonObject? report = null)
    {
        if (device.IsOffline)
        {
            var identifier = MonitorKey(device);
            liveWatts.Remove(identifier);
            lastPowerSamples.Remove(identifier);
        }
        else if (report is not null) RecordPower(device, report);
        if (!HasDeviceAlerts(device) || device.Online is not bool online) return;

        var now = DateTimeOffset.UtcNow;
        var key = MonitorKey(device);
        var previous = monitoredDevices.GetValueOrDefault(key) ?? new();
        var next = previous;
        if (online)
        {
            if (previous.NotifiedOffline) NotifyDevice(device, "Uređaj je ponovo dostupan.");
            next = next with { OfflineSince = null, NotifiedOffline = false };
            if (report is not null && ReadAlarm(report) is bool alarm)
            {
                if (alarm && previous.Alarm != true) NotifyDevice(device, "Uređaj prijavljuje alarm.", warning: true);
                next = next with { Alarm = alarm };
            }
        }
        else
        {
            var since = previous.OfflineSince ?? now;
            next = next with { OfflineSince = since };
            if (!previous.NotifiedOffline && now - since >= TimeSpan.FromMinutes(2))
            {
                NotifyDevice(device, "Uređaj je nedostupan više od dva minuta.", warning: true);
                next = next with { NotifiedOffline = true };
            }
        }
        monitoredDevices[key] = next;
    }

    private static bool? ReadAlarm(JsonObject report)
    {
        var alarms = report.Where(entry => entry.Key.StartsWith("smoke:", StringComparison.Ordinal))
            .Select(entry => entry.Value.Bool("alarm")).OfType<bool>().ToArray();
        if (alarms.Length > 0) return alarms.Any(alarm => alarm);
        return report.Bool("smoke") ?? report.Bool("flood");
    }

    private void NotifyDevice(ShellyDevice device, string message, bool warning = false)
    {
        var text = Lang.T(message);
        if (!demo) _ = ShowDesktopNotification(device.Name, text, warning);
        Status($"{device.Name} · {text}", warning);
    }

    private Task<bool> ShowDesktopNotification(string title, string message, bool warning)
    {
        if (OperatingSystem.IsLinux()) return LinuxDesktop.NotifyAsync(title, message, warning, lifetime.Token);
        return Task.FromResult(TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle &&
            windowsAlerts.Show(handle.Handle, title, message, warning));
    }
}
