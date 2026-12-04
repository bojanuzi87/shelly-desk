using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShellyDesk;

public partial class MainWindow
{
    private void OpenDeviceSetup(object sender, RoutedEventArgs e)
    {
        if (Selected?.CanConfigure == true) WorkspaceTabs.SelectedItem = SetupTab;
    }

    private void ResetSetup(ShellyDevice? device)
    {
        SetupTab.IsEnabled = WifiTab.IsEnabled = device?.CanConfigure == true;
        if (!SetupTab.IsEnabled && (WorkspaceTabs.SelectedItem == SetupTab || WorkspaceTabs.SelectedItem == WifiTab))
            WorkspaceTabs.SelectedItem = OverviewTab;
        DeviceNameInput.Text = device?.Info?.AssignedName ?? "";
        WifiNetworkList.ItemsSource = null;
        WifiEmptyState.Text = Lang.T("Klikni na „Pronađi mreže“ ili unesi SSID ručno.");
        WifiEmptyState.Visibility = Visibility.Visible;
        WifiSsid.Clear();
        WifiPassword.Clear();
        SetupNameResult.Text = SetupWifiResult.Text = "";
        RenderWifi(device);
    }

    private void RenderWifi(ShellyDevice? device)
    {
        var wifi = device?.Wifi;
        var address = wifi?.HasIp == true ? Lang.F($"Wi‑Fi IP adresa {wifi.Ip}") : "";
        OverviewWifiIp.Text = address;
        var linkedHost = LocalDeviceWebAddress(device)?.IdnHost;
        OverviewWifiIp.Visibility = address.Length > 0 && !string.Equals(linkedHost, wifi?.Ip, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;
        CurrentWifi.Text = wifi switch
        {
            { HasIp: true } => Lang.F($"Povezan · {wifi.Ssid ?? "Wi‑Fi"} · IP adresa {wifi.Ip}"),
            { Connected: true } => Lang.F($"Povezan · {wifi.Ssid ?? "Wi‑Fi"} · IP adresa još nije dodeljena"),
            null => Lang.T("Trenutna Wi‑Fi veza još nije očitana."),
            _ => Lang.T("Uređaj ne prijavljuje aktivnu Wi‑Fi vezu.")
        };
    }

    private async void ScanDeviceWifi(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanConfigure: true } device) return;
        await RunAsync(Lang.T("Shelly pretražuje Wi‑Fi mreže u svom dometu…"), async token =>
        {
            try
            {
                await WithLoginAsync(device, async () =>
                {
                    if (device.Info is null) await device.IdentifyAsync(token);
                    var networks = await device.ScanWifiAsync(token);
                    WifiNetworkList.ItemsSource = networks;
                    WifiEmptyState.Text = Lang.T("Nema pronađenih mreža. Možeš uneti SSID ručno.");
                    WifiEmptyState.Visibility = networks.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                    ShowWifiResult(networks.Length == 0 ? Lang.T("Uređaj nije pronašao mreže. SSID možete uneti ručno.")
                        : Lang.F($"Pronađeno mreža: {networks.Length}. Izaberite mrežu ili unesite SSID ručno."));
                    SetStatus(SetupWifiResult.Text);
                });
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                ShowWifiResult(ex is OperationCanceledException ? Lang.T("Wi‑Fi pretraga je istekla.") : DeskErrors.Describe(ex), true);
                throw;
            }
        });
    }

    private void SelectWifi(object sender, SelectionChangedEventArgs e)
    {
        if (WifiNetworkList.SelectedItem is not WifiNetwork network) return;
        WifiSsid.Text = network.Ssid;
        WifiPassword.Clear();
    }

    private void ResizeWifiTable(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var metadataWidths = WifiSignalColumn.Width.Value + WifiChannelColumn.Width.Value + WifiSecurityColumn.Width.Value;
        WifiSsidColumn.Width = Math.Max(105, e.NewSize.Width - metadataWidths - 18);
    }

    private async void SaveDeviceName(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanConfigure: true } device || busy) return;
        var name = DeviceNameInput.Text.Trim();
        await RunAsync(Lang.T("Čuvam ime na Shelly uređaju…"), async token =>
        {
            try
            {
                if (name.Length == 0 || Encoding.UTF8.GetByteCount(name) > 64 || name.Any(char.IsControl))
                    throw new DeskInputException(Lang.T("Unesite ime od 1 do 64 UTF‑8 bajta."));
                await WithLoginAsync(device, async () =>
                {
                    await device.IdentifyAsync(token);
                    if (name != device.Info?.AssignedName) await device.SetDeviceNameAsync(name, token);
                });
                RenderIdentity(device);
                inventory?.Refresh();
                SetupNameResult.Foreground = Brush("Accent");
                SetupNameResult.Text = Lang.F($"Uređaj je potvrdio ime „{name}“.");
                SetStatus(SetupNameResult.Text);
                SaveWorkspace();
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                SetupNameResult.Foreground = Brush("Error");
                SetupNameResult.Text = DeskErrors.Describe(ex);
                throw;
            }
        });
    }

    private async void ConnectDeviceWifi(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanConfigure: true } device || busy) return;
        var ssid = WifiSsid.Text;
        var password = WifiPassword.Password;
        var network = WifiNetworkList.SelectedItem as WifiNetwork;
        if (network?.Ssid != ssid) network = null;
        SetupWifiResult.Text = "";
        if (ssid.Length > 0 && device.Wifi is { Connected: true, Ssid: var current } && current != ssid &&
            !Confirm(Lang.T("Promena Wi‑Fi mreže"), Lang.F($"Prebaciti „{device.Name}“ sa mreže „{current}“ na „{ssid}“? Uređaj može dobiti novu IP adresu."), Lang.T("Poveži"))) return;

        await RunAsync(Lang.T("Šaljem Wi‑Fi podešavanja uređaju…"), async token =>
        {
            try
            {
                ShellyDevice.ValidateWifi(ssid, password, network);
                await WithLoginAsync(device, async () =>
                {
                    await device.IdentifyAsync(token);
                    try { await device.SetWifiAsync(ssid, password, token); }
                    catch (Exception ex) when (!token.IsCancellationRequested &&
                        ex is HttpRequestException { StatusCode: null } or BluetoothTransportException or OperationCanceledException)
                    {
                        // The configuration call can interrupt the connection before its reply reaches the app.
                    }
                    catch (InvalidOperationException)
                    {
                        throw new DeskOperationException(Lang.T("Shelly je odbio Wi‑Fi podešavanja. Proverite naziv mreže i lozinku."));
                    }
                });
                WifiPassword.Clear();
                ShowWifiResult(Lang.F($"Čekam da se uređaj poveže sa mrežom „{ssid}“…"));
                SetStatus(SetupWifiResult.Text);
                var (reachable, connection) = await VerifyWifiAsync(device, ssid, token);
                if (reachable is null)
                {
                    var message = connection is null
                        ? Lang.T("Wi‑Fi veza nije potvrđena. Uređaj se ne javlja na staroj adresi niti je pronađen na ovoj mreži.")
                        : Lang.F($"Uređaj još nije prijavio uspešnu vezu sa mrežom „{ssid}“. Proverite domet, lozinku i podešavanja rutera.");
                    ShowWifiResult(message, true);
                    SetStatus(message, true);
                    return;
                }

                var registered = reachable.IsBluetooth
                    ? await RegisterBluetoothLanAsync(reachable, connection!, token)
                    : reachable;
                if (registered is { IsOffline: false } && !ReferenceEquals(registered, device))
                {
                    registered.Credential ??= device.Credential;
                    var saved = ReferenceEquals(registered, reachable) ? AddDevice(registered) : registered;
                    if (!DeviceList.Items.Contains(saved))
                    {
                        SearchDevices.Clear();
                        OnlyFavorites.IsChecked = false;
                        inventory?.Refresh();
                    }
                    DeviceList.SelectedItem = saved;
                    WorkspaceTabs.SelectedItem = WifiTab;
                    WifiSsid.Text = ssid;
                    RenderIdentity(saved);
                    if (!saved.IsBluetooth) await ReadHandoffStatusAsync(saved, token);
                }
                else RenderIdentity(device);
                var lanResult = registered switch
                {
                    null => Lang.T(" Adresa nije mogla da se potvrdi za ovaj Shelly sa računara."),
                    { IsOffline: true } => Lang.T(" Uređaj je dodat u „Lokalna mreža“, ali trenutno nije dostupan sa računara."),
                    _ => ""
                };
                ShowWifiResult(Lang.F($"Uspešno povezivanje sa mrežom „{ssid}“ · IP {connection!.Ip}.{lanResult}"));
                SetStatus(SetupWifiResult.Text);
                SaveWorkspace();
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                ShowWifiResult(DeskErrors.Describe(ex), true);
                throw;
            }
        }, loadNewSelection: false);
    }

    private async Task<ShellyDevice?> RegisterBluetoothLanAsync(ShellyDevice device, WifiConnection connection, CancellationToken token)
    {
        var local = await device.FindWifiLanAsync(connection, token);
        if (local is null) return null;
        if (local.IsOffline && devices.Any(saved => !saved.IsBluetooth && !saved.IsCloud &&
            string.Equals(saved.Address, local.Address, StringComparison.OrdinalIgnoreCase) && saved.SceneKey != local.SceneKey))
            return null;
        return AddDevice(local);
    }

    private async Task ReadHandoffStatusAsync(ShellyDevice device, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        try { await ReadStatusAsync(device, limit.Token); }
        catch (Exception ex) when (!token.IsCancellationRequested && CanLoseConnection(ex)) { }
    }

    private static async Task<(ShellyDevice? Device, WifiConnection? Last)> VerifyWifiAsync(ShellyDevice device, string ssid, CancellationToken token)
    {
        var matchingMac = device.Info?.Mac;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(65));
        WifiConnection? last = null;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), limit.Token);
                try
                {
                    await device.IdentifyAsync(limit.Token, probe: true);
                    last = await device.ReadWifiAsync(limit.Token);
                    if (last.Matches(ssid)) return (device, last);
                }
                catch (Exception ex) when (!limit.IsCancellationRequested && CanLoseConnection(ex)) { }

                if (attempt % 2 == 0 || matchingMac is null) continue;
                try
                {
                    var found = await Discovery.ScanAsync(limit.Token);
                    var moved = found.FirstOrDefault(candidate => string.Equals(candidate.Info?.Mac, matchingMac, StringComparison.OrdinalIgnoreCase));
                    if (moved is null) continue;
                    moved.Credential = device.Credential;
                    last = await moved.ReadWifiAsync(limit.Token);
                    if (last.Matches(ssid)) return (moved, last);
                }
                catch (Exception ex) when (!limit.IsCancellationRequested && CanLoseConnection(ex)) { }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return (null, last); }
    }

    private static bool CanLoseConnection(Exception ex) =>
        ex is HttpRequestException or BluetoothTransportException or LoginException or InvalidOperationException or
              OperationCanceledException or InvalidDataException or JsonException;

    private void ShowWifiResult(string message, bool failure = false)
    {
        SetupWifiResult.Text = message;
        SetupWifiResult.Foreground = Brush(failure ? "Error" : "Accent");
    }
}
