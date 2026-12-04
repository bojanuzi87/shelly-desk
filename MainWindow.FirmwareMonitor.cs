using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ShellyDesk;

public partial class MainWindow
{
    private readonly DispatcherTimer firmwareTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly Dictionary<ShellyDevice, DateTimeOffset> nextFirmwareChecks = [];
    private readonly HashSet<ShellyDevice> manualFirmwareChecks = [];
    private CancellationTokenSource? activeFirmwareCheck;
    private bool automaticFirmware = true;

    private void StartFirmwareMonitor()
    {
        AutoFirmwareMenu.IsChecked = automaticFirmware;
        firmwareTimer.Tick += CheckNextFirmware;
        firmwareTimer.Start();
        RenderFirmwareList();
    }

    private void ToggleAutoFirmware(object sender, RoutedEventArgs e)
    {
        automaticFirmware = AutoFirmwareMenu.IsChecked;
        if (automaticFirmware) nextFirmwareChecks.Clear();
        else activeFirmwareCheck?.Cancel();
        RenderFirmwareList();
        SetStatus(automaticFirmware ? Lang.T("Automatska provera firmvera je uključena.") : Lang.T("Automatska provera firmvera je isključena."));
        SaveWorkspace();
    }

    private void CheckAllFirmware(object sender, RoutedEventArgs e)
    {
        foreach (var device in devices.Where(CanCheckInBackground)) manualFirmwareChecks.Add(device);
        RenderFirmwareList();
        if (manualFirmwareChecks.Count == 0)
        {
            SetStatus(Lang.T("Nema uređaja spremnih za proveru. Osvežite uređaj ako prvo zahteva prijavu."));
            return;
        }
        SetStatus(Lang.F($"Zakazana provera firmvera za {manualFirmwareChecks.Count} uređaja."));
        CheckNextFirmware(this, EventArgs.Empty);
    }

    private bool CanCheckInBackground(ShellyDevice device) => device.Info is not null && device.CanControl &&
        (device.IsCloud ? cloud.Configured : !device.Info.Locked || device.Credential is not null);

    private async void CheckNextFirmware(object? sender, EventArgs e)
    {
        if (busy || activeAvailability is not null || activeFirmwareCheck is not null || lifetime.IsCancellationRequested) return;
        var now = DateTimeOffset.UtcNow;
        manualFirmwareChecks.RemoveWhere(d => !devices.Contains(d) || !CanCheckInBackground(d));
        var device = manualFirmwareChecks.FirstOrDefault() ??
                     (automaticFirmware ? devices.FirstOrDefault(d => CanCheckInBackground(d) &&
                          nextFirmwareChecks.GetValueOrDefault(d) <= now) : null);
        if (device is null) return;
        var manuallyQueued = manualFirmwareChecks.Remove(device);
        using var check = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        activeFirmwareCheck = check;
        nextFirmwareChecks[device] = now.AddMinutes(30);
        try
        {
            FirmwareOffer? offer;
            if (device.IsCloud)
                offer = await device.CheckCloudFirmwareAsync(check.Token);
            else
            {
                await device.IdentifyAsync(check.Token);
                if (!check.IsCancellationRequested && devices.Contains(device)) ObserveDeviceFirmware(device);
                offer = await device.CheckFirmwareAsync(check.Token);
            }
            if (check.IsCancellationRequested || !devices.Contains(device)) return;
            var changed = offer is not null && offer != offers.GetValueOrDefault(device);
            SetFirmwareOffer(device, offer);
            if (changed) SetStatus(Lang.F($"Novi firmver za {device.Name} · {offer!.Label}"));
            else if (manuallyQueued) SetStatus(Lang.F($"Provera firmvera završena · {device.Name}"));
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested)
        {
            if (devices.Contains(device))
            {
                nextFirmwareChecks[device] = DateTimeOffset.UtcNow.AddSeconds(12);
                if (manuallyQueued) manualFirmwareChecks.Add(device);
            }
        }
        catch (Exception ex)
        {
            if (manuallyQueued && !busy) SetStatus(Lang.F($"Provera firmvera nije uspela · {device.Name}. {DeskErrors.Describe(ex)}"), true);
        }
        finally
        {
            activeFirmwareCheck = null;
            if (!lifetime.IsCancellationRequested) RenderFirmwareList();
        }
    }

    private void SetFirmwareOffer(ShellyDevice device, FirmwareOffer? offer)
    {
        if (offer is null) offers.Remove(device);
        else offers[device] = offer;
        device.ShowFirmware(offer?.Label);
        if (device == Selected)
        {
            if (!pendingUpdates.Contains(device)) FirmwareProgressRow.Visibility = Visibility.Collapsed;
            RenderFirmware(device);
        }
        RenderFirmwareList();
    }

    private void ForgetFirmwareState(ShellyDevice device)
    {
        nextFirmwareChecks.Remove(device);
        manualFirmwareChecks.Remove(device);
        pendingUpdates.Remove(device);
        SetFirmwareOffer(device, null);
    }

    private void RenderFirmwareList()
    {
        FirmwareTab.Header = offers.Count == 0 ? Lang.T("Firmver") : Lang.F($"Firmver ({offers.Count})");
        UpdateSummary.Text = manualFirmwareChecks.Count > 0
            ? Lang.F($"U redu za proveru: {manualFirmwareChecks.Count}.")
            : offers.Count == 0 ? Lang.T("Nema prijavljenih nadogradnji.")
            : Lang.F($"Uređaji sa dostupnom stabilnom verzijom: {offers.Count}.");
        AvailableUpdates.Children.Clear();
        foreach (var (device, offer) in offers.OrderBy(entry => entry.Key.Name))
        {
            var button = new Button
            {
                Content = $"{device.Name} · {offer.Label} · {device.Subtitle}",
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6)
            };
            button.Click += (_, _) =>
            {
                OnlyFavorites.IsChecked = false;
                SearchDevices.Clear();
                inventory?.Refresh();
                DeviceList.SelectedItem = device;
                WorkspaceTabs.SelectedItem = FirmwareTab;
            };
            AvailableUpdates.Children.Add(button);
        }
    }

    private void OpenBluetoothSettings(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { SetStatus(Lang.T("Otvorite Windows podešavanja i izaberite Bluetooth i uređaji."), true); }
    }
}
