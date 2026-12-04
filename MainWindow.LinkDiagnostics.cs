using System.Windows;
using System.Windows.Controls;

namespace ShellyDesk;

public partial class MainWindow
{
    private static string ObservationAt(DateTimeOffset? time) =>
        time?.ToLocalTime().ToString("g", Lang.Culture) ?? Lang.T("Još nema podataka");

    private static string DescribeLink(ShellyDevice device) =>
        Lang.F($"Veza: {device.ConnectionGroup}\nPoslednja poznata IP adresa: {device.LanIp ?? device.Wifi?.Ip ?? "—"}\nPoslednji odgovor: {ObservationAt(device.LastSeen)}\nPoslednja provera: {ObservationAt(device.LastCheck)}") +
        "\n" + Lang.F($"Rezultat: {device.LastCheckResult switch { true => Lang.T("Dostupan"), false => Lang.T("Nedostupan"), _ => Lang.T("Nije provereno") }}") +
        (device.LastCheckReason switch
        {
            "timeout" => "\n" + Lang.T("Uređaj nije odgovorio u predviđenom roku."),
            "bluetooth" => "\n" + Lang.T("Bluetooth veza nije uspostavljena."),
            "identity" => "\n" + Lang.T("Identitet uređaja na ovoj adresi nije potvrđen."),
            "network" => "\n" + Lang.T("Mrežna veza nije uspostavljena."),
            "login" => "\n" + Lang.T("Uređaj odgovara i traži prijavu."),
            _ => ""
        }) + DescribeWifiDiagnostics(device.Wifi);

    private static string DescribeWifiDiagnostics(WifiConnection? wifi)
    {
        var phase = wifi switch
        {
            { ClientEnabled: false } => Lang.T("Wi‑Fi klijent je isključen"),
            { HasIp: true } => Lang.T("Dodeljena IP adresa"),
            { Phase: "connecting" } => Lang.T("Povezivanje sa Wi‑Fi mrežom"),
            { Connected: true } => Lang.T("Povezan · čeka IP adresu"),
            { Phase: "disconnected" } => Lang.T("Nema Wi‑Fi veze"),
            _ => Lang.T("Wi‑Fi stanje nije očitano")
        };
        var description = "\n\n" + Lang.F($"Wi‑Fi: {phase}");
        if (!string.IsNullOrWhiteSpace(wifi?.Ssid)) description += "\n" + Lang.F($"SSID: {wifi.Ssid}");
        if (wifi is { Rssi: int rssi, Connected: true })
        {
            var quality = Lang.T(rssi switch
            {
                >= -55 => "Veoma dobar signal", >= -67 => "Dobar signal", >= -75 => "Srednji signal",
                >= -85 => "Slab signal", _ => "Veoma slab signal"
            });
            description += "\n" + Lang.F($"Signal: {rssi} dBm · {quality}");
        }
        return description;
    }

    private void RenderLinkDiagnostics(ShellyDevice? device)
    {
        LinkDiagnosticsSummary.Text = device is null ? "" : DescribeLink(device);
        SystemDiagnosticsCard.Visibility = device?.CanControl == true ? Visibility.Visible : Visibility.Collapsed;
        var sample = device?.SystemStatus;
        SystemUptime.Text = FormatUptime(sample?.Uptime);
        SystemRam.Text = FormatCapacity(sample?.FreeRam, sample?.TotalRam);
        SystemStorage.Text = FormatCapacity(sample?.FreeStorage, sample?.TotalStorage);
        SystemDiagnosticsReadAt.Text = FormatSystemReadAt(sample);
    }

    private static string FormatUptime(TimeSpan? value)
    {
        if (value is not TimeSpan uptime) return "—";
        var clock = uptime.ToString(@"hh\:mm\:ss", Lang.Culture);
        return uptime.Days > 0 ? Lang.F($"{uptime.Days} d {clock}") : clock;
    }

    private static string FormatCapacity(long? free, long? total)
    {
        var available = free is long bytes ? FormatBytes(bytes) : "—";
        return total is > 0 ? $"{available} / {FormatBytes(total.Value)}" : available;
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024 * 1024 => Lang.F($"{bytes / (1024d * 1024d):N1} MiB"),
        >= 1024 => Lang.F($"{bytes / 1024d:N1} KiB"),
        _ => Lang.F($"{bytes:N0} B")
    };

    private static string FormatSystemReadAt(SystemDiagnostics? sample) => sample is null
        ? Lang.T("Još nema podataka")
        : Lang.F($"Poslednje očitavanje: {sample.ReadAt.LocalDateTime.ToString("G", Lang.Culture)}");

    private void ShowLinkDiagnostics(ShellyDevice device)
    {
        var summary = DescribeLink(device);
        if (device.SystemStatus is { } sample)
        {
            summary += "\n\n" + Lang.F($"Vreme rada: {FormatUptime(sample.Uptime)}\nSlobodan RAM: {FormatCapacity(sample.FreeRam, sample.TotalRam)}\nSlobodan prostor: {FormatCapacity(sample.FreeStorage, sample.TotalStorage)}")
                + "\n" + FormatSystemReadAt(sample);
        }
        var dialog = CreateDeskDialog(Lang.T("Dijagnostika veze"));
        var panel = DialogContent(device.Name, summary, "\uE9D9", "Accent");
        panel.Children.Add(CloseDialogButton(dialog, Lang.T("Zatvori")));
        dialog.Content = panel;
        dialog.ShowDialog();
    }

    private void OpenLinkDiagnostics(object sender, RoutedEventArgs e)
    {
        var device = sender is MenuItem { CommandParameter: ShellyDevice row } ? row : Selected;
        if (device is not null && !busy) ShowLinkDiagnostics(device);
    }

    private async void CheckDiagnosticLink(object sender, RoutedEventArgs e)
    {
        var device = sender is MenuItem { CommandParameter: ShellyDevice row } ? row : Selected;
        if (device is null || !device.CanControl) return;
        await RunAsync(Lang.T("Proveravam vezu sa uređajem…"), async token =>
        {
            if (device.IsCloud)
            {
                await device.StatusAsync(token);
                SetDeviceAvailability(device, device.Online);
            }
            else
            {
                var (available, reason) = await device.ProbeAvailabilityAsync(token);
                SetDeviceAvailability(device, available, reason);
                if (available == true)
                {
                    try { await WithLoginAsync(device, () => device.ReadLocalDiagnosticsAsync(token)); }
                    finally
                    {
                        if (ReferenceEquals(device, Selected)) RenderLinkDiagnostics(device);
                    }
                }
            }
            SaveWorkspace();
            if (ReferenceEquals(device, Selected)) RenderLinkDiagnostics(device);
            SetStatus(device.IsOffline ? Lang.T("Nedostupan") : Lang.T("Provera veze je završena."), device.IsOffline);
            if (device.IsOffline || sender is MenuItem) ShowLinkDiagnostics(device);
        });
    }
}
