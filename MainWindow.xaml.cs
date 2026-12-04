using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;

namespace ShellyDesk;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ShellyDevice> devices = [];
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<ShellyDevice, FirmwareOffer> offers = [];
    private readonly HashSet<ShellyDevice> pendingUpdates = [];
    private bool busy;
    private ShellyDevice? Selected => DeviceList.SelectedItem as ShellyDevice;

    public MainWindow()
    {
        InitializeComponent();
        WorkspaceTabs.SelectionChanged += ScheduleOverviewSelected;
        WorkspaceTabs.SelectionChanged += PhysicalInputsTabSelected;
        InitialiseLanguage();
        InitializeRelayTimers();
        InitializeStatusBar();
        InitializeWorkspace();
        Closed += (_, _) => { refreshTimer.Stop(); firmwareTimer.Stop(); lifetime.Cancel(); };
        Closing += (_, _) => { if (IsLoaded && workspaceLoaded) SaveWorkspace(); };
    }

    private async void ScanLan(object sender, RoutedEventArgs e) =>
        await ScanAsync(Lang.T("Tražim Shelly uređaje na lokalnoj mreži…"), ScanLanWithFallbackAsync, Lang.T("Uređaji na mreži"),
            Lang.T("Nema odgovora preko mDNS-a. Proverite da li je Shelly na istoj mreži ili ga dodajte po IP adresi."));

    private async void ScanLanThroughShelly(object sender, RoutedEventArgs e) =>
        await ScanAsync(Lang.T("Tražim uređaje preko dostupnog Shelly-ja…"), ScanUsingShellyAsync, Lang.T("Uređaji na mreži"),
            Lang.T("Pretraga preko Shelly-ja nije vratila uređaje. Za tu funkciju je potreban dostupan lokalni Shelly sa podrškom za mrežnu pretragu."));

    private async Task<ShellyDevice[]> ScanLanWithFallbackAsync(CancellationToken token)
    {
        ShellyDevice[] found;
        try { found = await Discovery.ScanAsync(token); }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is System.Net.Sockets.SocketException or DeskOperationException)
        {
            var fallback = await ScanUsingShellyAsync(token);
            if (fallback.Length == 0) throw;
            return fallback;
        }
        if (found.Length > 0 && !devices.Any(saved => !saved.IsCloud && !saved.IsBluetooth && saved.IsOffline &&
            !found.Any(candidate => candidate.SceneKey == saved.SceneKey))) return found;
        return found.Concat(await ScanUsingShellyAsync(token)).DistinctBy(device => device.SceneKey, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async Task<ShellyDevice[]> ScanUsingShellyAsync(CancellationToken token)
    {
        var peers = devices.Where(device => !device.IsCloud && !device.IsBluetooth && !device.IsOffline &&
            device.Info is { Generation: > 1 } && (!device.Info.Locked || device.Credential is not null))
            .OrderByDescending(device => device.Online == true).ThenByDescending(device => ReferenceEquals(device, Selected)).Take(3).ToArray();
        foreach (var peer in peers)
        {
            try
            {
                await peer.IdentifyAsync(token, probe: true);
                SetStatus(Lang.F($"Tražim uređaje preko Shelly-ja „{peer.Name}“…"));
                var found = await Discovery.ScanThroughPeerAsync(peer, token);
                if (found.Length > 0) return found;
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                (CanLoseConnection(ex) || ex is WebSocketException or EndOfStreamException)) { }
        }
        return [];
    }

    private async void ScanBluetooth(object sender, RoutedEventArgs e) =>
        await ScanAsync(Lang.T("Proveravam Bluetooth adapter i tražim Shelly uređaje…"), Bluetooth.ScanAsync, Lang.T("Bluetooth uređaji"),
            Lang.T("Pretraga je završena. Nema Shelly Bluetooth oglasa u dometu."));

    private async Task ScanAsync(string message, Func<CancellationToken, Task<ShellyDevice[]>> scan, string label, string emptyMessage)
    {
        ShellyDevice? setup = null;
        await RunAsync(message, async token =>
        {
            var found = await scan(token);
            foreach (var device in found)
            {
                var known = devices.Any(previous => previous.TransportKey == device.TransportKey && previous.SceneKey == device.SceneKey);
                var added = AddDevice(device);
                if (found.Length == 1 && !known && added.CanConfigure && added.Info is { AssignedName: null, Locked: false }) setup = added;
            }
            SetStatus(found.Length == 0 ? emptyMessage : Lang.F($"{label} · pronađeno {found.Length}."));
            if (found.Length > 0) SaveWorkspace();
        });
        if (setup is not null && Selected is null && inventory?.Contains(setup) == true)
        {
            DeviceList.SelectedItem = setup;
            WorkspaceTabs.SelectedItem = SetupTab;
        }
    }

    private async void AddAddress(object sender, RoutedEventArgs e) => await AddAddressAsync();

    private async void AddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await AddAddressAsync();
    }

    private async Task AddAddressAsync()
    {
        ShellyDevice? added = null;
        await RunAsync(Lang.T("Proveravam adresu…"), async token =>
        {
            var uri = ShellyDevice.NormalizeAddress(ManualAddress.Text);
            var device = new ShellyDevice(uri.Scheme == "https" ? uri.GetLeftPart(UriPartial.Authority) : uri.Authority);
            await device.IdentifyAsync(token);
            if (device.Info?.Locked == false) await TryReadNameAsync(device, token);
            added = AddDevice(device);
            ManualAddress.Clear();
            SetStatus(Lang.F($"Dodat je uređaj {added.Name}."));
            SaveWorkspace();
        });
        if (added is not null)
        {
            OnlyFavorites.IsChecked = false;
            SearchDevices.Clear();
            inventory?.Refresh();
            DeviceList.SelectedItem = added;
            if (added.CanConfigure && added.Info is { AssignedName: null }) WorkspaceTabs.SelectedItem = SetupTab;
        }
    }

    private ShellyDevice AddDevice(ShellyDevice candidate)
    {
        var existing = devices.FirstOrDefault(d => candidate.TransportKey == d.TransportKey &&
            (string.Equals(candidate.Address, d.Address, StringComparison.OrdinalIgnoreCase) ||
             (candidate.Info is { } info && string.Equals(info.Mac, d.Info?.Mac, StringComparison.OrdinalIgnoreCase))));
        if (existing is not null)
        {
            if (string.Equals(existing.Address, candidate.Address, StringComparison.OrdinalIgnoreCase))
            {
                if (!existing.IsBluetooth && !existing.IsCloud &&
                    !string.Equals(existing.Info?.Mac, candidate.Info?.Mac, StringComparison.OrdinalIgnoreCase))
                {
                    if (ReferenceEquals(Selected, existing)) DeviceList.SelectedIndex = -1;
                    devices[devices.IndexOf(existing)] = candidate;
                    ForgetFirmwareState(existing);
                    observedChannels.Remove(existing);
                    return candidate;
                }
                if (!existing.IsBluetooth || existing.CanControl == candidate.CanControl)
                {
                    if (existing.Info?.Firmware != candidate.Info?.Firmware && candidate.Info is not null) SetFirmwareOffer(existing, null);
                    existing.ApplyDiscoveryInfo(candidate);
                    existing.Credential ??= candidate.Credential;
                    if (candidate.Online.HasValue) SetDeviceAvailability(existing, candidate.Online);
                    if (ReferenceEquals(Selected, existing)) RenderIdentity(existing);
                    return existing;
                }
            }
            if (existing.Info?.Mac == candidate.Info?.Mac)
            {
                candidate.Credential ??= existing.Credential;
                candidate.SetFavorite(existing.Favorite);
            }
            var wasSelected = ReferenceEquals(Selected, existing);
            devices[devices.IndexOf(existing)] = candidate;
            ForgetFirmwareState(existing);
            observedChannels.Remove(existing);
            if (wasSelected) DeviceList.SelectedItem = candidate;
            return candidate;
        }
        devices.Add(candidate);
        UpdateCount();
        return candidate;
    }

    private void UpdateCount() => DeviceCount.Text = DeviceList.Items.Count == devices.Count
        ? devices.Count.ToString() : $"{DeviceList.Items.Count} / {devices.Count}";

    private async void SelectDevice(object sender, SelectionChangedEventArgs e)
    {
        if (Selected?.IsOffline == true)
        {
            DeviceList.SelectedIndex = -1;
            return;
        }
        ResetSelection();
        if (busy || Selected is not { CanControl: true } device) return;
        await LoadDeviceAsync(device);
    }

    private async void RefreshDevice(object sender, RoutedEventArgs e)
    {
        if (Selected is { CanControl: true } device) await LoadDeviceAsync(device);
    }

    private async Task LoadDeviceAsync(ShellyDevice device)
    {
        await RunAsync(Lang.T("Čitam identitet i stanje uređaja…"), async token =>
        {
            await WithLoginAsync(device, async () =>
            {
                try
                {
                    if (!device.IsCloud)
                    {
                        await device.IdentifyAsync(token);
                        await TryReadNameAsync(device, token);
                        await device.ReadCapabilitiesAsync(token);
                        if (string.IsNullOrEmpty(DeviceNameInput.Text)) DeviceNameInput.Text = device.Info?.AssignedName ?? "";
                    }
                    await ReadStatusAsync(device, token);
                    await TryReadDeviceCloudSettingAsync(device, token);
                }
                catch (Exception ex) when (!device.IsCloud && !token.IsCancellationRequested && IsConnectionFailure(ex))
                {
                    SetDeviceAvailability(device, false);
                    throw;
                }
            });
            if (device.IsBluetooth && device.Wifi is { HasIp: true } wifi &&
                !devices.Any(saved => !saved.IsBluetooth && !saved.IsCloud && saved.SceneKey == device.SceneKey &&
                    saved.ListConnection == wifi.Ip && saved.Online == true))
                await RegisterBluetoothLanAsync(device, wifi, token);
            if (device.IsOffline) SetDeviceAvailability(device, false);
            SetStatus(Lang.F($"Stanje osveženo · {device.Name} · {DateTime.Now:HH:mm:ss}"));
            SaveWorkspace();
        });
        if (ReferenceEquals(Selected, device) && IsRelayTabSelected && !relayWorkspaceLoaded)
            await LoadRelayTimersAsync();
        if (ReferenceEquals(Selected, device) && WorkspaceTabs.SelectedItem == PhysicalInputsTab)
            await LoadPhysicalInputAsync();
    }

    private static async Task TryReadNameAsync(ShellyDevice device, CancellationToken token)
    {
        try { await device.ReadNameAsync(token); }
        catch (Exception ex) when (!token.IsCancellationRequested &&
             ex is HttpRequestException or BluetoothTransportException or InvalidOperationException or JsonException or OperationCanceledException) { }
    }

    private async void PairDevice(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsBluetooth: true, CanControl: true } device) return;
        var paired = false;
        await RunAsync(Lang.T("Uparujem uređaj sa Windows računarom…"), async token =>
        {
            await Bluetooth.PairAsync(device.Address, token);
            paired = true;
            SetStatus(Lang.F($"Bluetooth uparivanje je završeno · {device.Name}"));
        });
        if (paired && ReferenceEquals(Selected, device)) await LoadDeviceAsync(device);
    }

    private async void CheckFirmware(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanControl: true } device) return;
        FirmwareProgressRow.Visibility = Visibility.Collapsed;
        SetFirmwareOffer(device, null);
        await RunAsync(Lang.T("Proveravam da li je dostupan stabilan firmver…"), async token =>
        {
            FirmwareOffer? offer = null;
            await WithLoginAsync(device, async () =>
            {
                if (device.IsCloud) offer = await device.CheckCloudFirmwareAsync(token);
                else
                {
                    await device.IdentifyAsync(token);
                    offer = await device.CheckFirmwareAsync(token);
                }
            });
            nextFirmwareChecks[device] = DateTimeOffset.UtcNow.AddMinutes(30);
            SetFirmwareOffer(device, offer);
            RenderIdentity(device);
            if (offer is null) FirmwareStatus.Text = Lang.T("Uređaj ne prijavljuje noviju stabilnu verziju.");
            SetStatus(Lang.F($"Provera firmvera završena · {device.Name}"));
        });
    }

    private async void UpdateFirmware(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsCloud: false } device || !offers.TryGetValue(device, out var selectedOffer)) return;
        var prompt = Lang.F($"Instalirati firmver {selectedOffer.Label} na uređaj „{device.Name}“?\n\n") +
                     Lang.T("Uređaj može privremeno da prekine rad i ponovo se pokrene. Ostavite napajanje uključeno.");
        if (selectedOffer.StepsRemaining > 0)
            prompt += "\n\n" + Lang.T("Uređaj je najavio nadogradnju u dva koraka.");
        if (!Confirm(Lang.T("Nadogradnja firmvera"), prompt, Lang.T("Instaliraj")))
            return;

        WorkspaceTabs.SelectedItem = FirmwareTab;
        await RunAsync(Lang.T("Proveravam uređaj i verziju pre instalacije…"), async token =>
        {
            var before = device.Info?.Firmware;
            var requestSent = false;
            FirmwareSocket? socket = null;
            FirmwareEvent? latest = null;
            var progress = new FirmwareProgress(selectedOffer.ExpectedVersion, selectedOffer.StepsRemaining > 0, null);
            void ShowEvent(FirmwareEvent update)
            {
                latest = update;
                if (update.Phase == "install")
                    ShowFirmwareProgress(progress.Phase == FirmwarePhase.FinalStep ? Lang.T("Završni korak nadogradnje je u toku…") :
                        Lang.T("Uređaj preuzima i instalira firmver…"), update.Percent);
                else if (update.Phase == "restart") ShowFirmwareProgress(Lang.T("Uređaj je najavio ponovno pokretanje. Čekam da se javi…"));
            }
            try
            {
                try
                {
                    ShowFirmwareProgress(Lang.T("Proveravam ciljnu verziju firmvera…"));
                    await WithLoginAsync(device, async () =>
                    {
                        before = (await device.IdentifyAsync(token)).Firmware;
                        var verifiedOffer = await device.CheckFirmwareAsync(token);
                        if (verifiedOffer?.ExpectedVersion != selectedOffer.ExpectedVersion)
                        {
                            SetFirmwareOffer(device, null);
                            throw new DeskOperationException(Lang.T("Dostupna verzija se promenila. Proverite firmver ponovo."));
                        }
                        var stage = await device.TryReadFirmwareStageAsync(token);
                        progress = new(selectedOffer.ExpectedVersion,
                            verifiedOffer.StepsRemaining > 0 || selectedOffer.StepsRemaining > 0 ||
                            (stage?.Version == selectedOffer.ExpectedVersion && stage.StepsRemaining > 0), stage?.Uptime);
                        socket?.Dispose();
                        socket = await FirmwareSocket.TryConnectAsync(device, ShowEvent, token);
                        try
                        {
                            requestSent = true;
                            ShowFirmwareProgress(Lang.T("Šaljem zahtev za instalaciju…"));
                            if (socket is null) await device.StartFirmwareAsync(token);
                            else await socket.StartAsync(token);
                        }
                        catch (LoginException)
                        {
                            requestSent = false;
                            throw;
                        }
                    });
                }
                catch (Exception ex) when (requestSent && !token.IsCancellationRequested &&
                    ex is HttpRequestException { StatusCode: null } or OperationCanceledException or BluetoothTransportException
                    or WebSocketException or EndOfStreamException or JsonException)
                {
                    // The device can restart before replying to the update call.
                }

                pendingUpdates.Add(device);
                SetFirmwareOffer(device, null);
                if (latest is null) ShowFirmwareProgress(Lang.T("Čekam da uređaj završi instalaciju i ponovo se javi…"));
                SetStatus(Lang.F($"Nadogradnja firmvera je u toku · {device.Name}"));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(progress.MultipleSteps ? 10 : 5));
                var observation = socket?.ObserveAsync(timeout.Token) ?? Task.CompletedTask;
                try
                {
                    while (true)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), timeout.Token);
                        if (latest is { Phase: "error" })
                            throw new DeskOperationException(Lang.T("Uređaj je prijavio grešku pri nadogradnji firmvera."));
                        try
                        {
                            var current = await device.IdentifyAsync(timeout.Token);
                            var previousPhase = progress.Phase;
                            var phase = progress.Observe(current.Firmware, null);
                            if (current.Firmware != before && phase == FirmwarePhase.Confirmed)
                            {
                                timeout.Cancel();
                                await observation;
                                try { await ReadStatusAsync(device, token); }
                                catch (Exception ex) when (!token.IsCancellationRequested &&
                                    ex is HttpRequestException or LoginException or BluetoothTransportException or InvalidOperationException or OperationCanceledException or JsonException) { }
                                RenderIdentity(device);
                                ShowFirmwareProgress(device.RestartRequired == true
                                    ? Lang.F($"Instalirana verzija {current.Firmware}. Uređaj traži ponovno pokretanje.")
                                    : Lang.F($"Instalirana verzija {current.Firmware}. Uređaj se ponovo javio."), 100);
                                SetStatus(Lang.F($"Nadogradnja potvrđena · {device.Name}"));
                                RecordFirmwareResult(device, before, current.Firmware, "confirmed");
                                return;
                            }
                            var previouslyMultiple = progress.MultipleSteps;
                            var stage = await device.TryReadFirmwareStageAsync(timeout.Token);
                            phase = progress.Observe(current.Firmware, stage);
                            if (!previouslyMultiple && progress.MultipleSteps) timeout.CancelAfter(TimeSpan.FromMinutes(10));
                            if (phase != previousPhase || observation.IsCompleted)
                            {
                                if (phase == FirmwarePhase.BetweenSteps)
                                    ShowFirmwareProgress(Lang.T("Prvi korak završen · čekam nastavak nadogradnje"));
                                if (phase == FirmwarePhase.FinalStep)
                                    ShowFirmwareProgress(Lang.T("Završni korak nadogradnje je u toku…"),
                                        latest is { Phase: "install" } && previousPhase == phase ? latest.Percent : null);
                                if (phase != previousPhase && phase is FirmwarePhase.BetweenSteps or FirmwarePhase.FinalStep)
                                    SetStatus(FirmwareStatus.Text);
                            }
                            if (progress.MultipleSteps && observation.IsCompleted && !device.IsBluetooth)
                            {
                                socket?.Dispose();
                                socket = await FirmwareSocket.TryConnectAsync(device, ShowEvent, timeout.Token);
                                observation = socket?.ObserveAsync(timeout.Token) ?? Task.CompletedTask;
                            }
                            if (latest is null && await device.IsGen1UpdatingAsync(timeout.Token))
                                ShowFirmwareProgress(Lang.T("Uređaj prijavljuje da je instalacija u toku…"));
                        }
                        catch (Exception ex) when (!timeout.IsCancellationRequested &&
                            ex is HttpRequestException or BluetoothTransportException or InvalidOperationException or OperationCanceledException or JsonException or LoginException)
                        {
                            progress.LostContact();
                            if (progress.Phase != FirmwarePhase.BetweenSteps)
                                ShowFirmwareProgress(Lang.T("Čekam uređaj nakon prekida veze…"), progress.MultipleSteps ? null : latest?.Percent);
                        }
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    try { await ReadStatusAsync(device, token); }
                    catch (Exception ex) when (!token.IsCancellationRequested &&
                        ex is HttpRequestException or LoginException or BluetoothTransportException or InvalidOperationException or OperationCanceledException or JsonException) { }
                    FirmwareProgressRow.Visibility = Visibility.Collapsed;
                    FirmwareStatus.Text = device.RestartRequired == true
                        ? Lang.T("Nova verzija još nije potvrđena. Uređaj prijavljuje da je potrebno ponovno pokretanje.")
                        : Lang.T("Nova verzija još nije potvrđena. Osvežite uređaj kada se ponovo poveže.");
                    SetStatus(Lang.T("Isteklo je vreme za potvrdu instalacije."), true);
                    RecordFirmwareResult(device, before, selectedOffer.ExpectedVersion, "unconfirmed");
                }
                finally { await timeout.CancelAsync(); await observation; }
            }
            catch (Exception ex)
            {
                FirmwareProgressRow.Visibility = Visibility.Collapsed;
                FirmwareStatus.Text = Lang.T("Instalacija nije potvrđena.");
                if (requestSent && !token.IsCancellationRequested)
                    RecordFirmwareResult(device, before, selectedOffer.ExpectedVersion,
                        latest is { Phase: "error" } || ex is DeskOperationException ? "failed" : "unconfirmed");
                throw;
            }
            finally
            {
                pendingUpdates.Remove(device);
                socket?.Dispose();
            }
        });
    }

    private void ShowFirmwareProgress(string message, int? percent = null)
    {
        FirmwareStatus.Text = message;
        FirmwareProgressRow.Visibility = Visibility.Visible;
        FirmwareProgress.IsIndeterminate = percent is null;
        FirmwareProgress.Value = percent ?? 0;
        FirmwarePercent.Text = percent.HasValue ? $"{percent}%" : "";
        FirmwarePercent.Visibility = percent.HasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RestartDevice(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsCloud: false, RestartRequired: true } device ||
            !Confirm(Lang.T("Ponovno pokretanje"), Lang.F($"Ponovo pokrenuti „{device.Name}“?"), Lang.T("Ponovo pokreni"))) return;
        await RunAsync(Lang.T("Šaljem zahtev za ponovno pokretanje…"), async token =>
        {
            double? uptime = null;
            await WithLoginAsync(device, async () =>
            {
                await device.IdentifyAsync(token);
                var state = await device.StatusAsync(token);
                uptime = state.At("sys").Number("uptime") ?? state.Number("uptime");
                if (device.RestartRequired != true) return;
                try { await device.RebootAsync(token); }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is HttpRequestException { StatusCode: null } or OperationCanceledException or BluetoothTransportException) { }
            });
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromSeconds(65));
            ShowFirmwareProgress(Lang.T("Čekam da se uređaj ponovo javi…"));
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), wait.Token);
                    try
                    {
                        await device.IdentifyAsync(wait.Token);
                        var state = await device.StatusAsync(wait.Token);
                        var current = state.At("sys").Number("uptime") ?? state.Number("uptime");
                        if (device.RestartRequired != false && !(current < uptime)) continue;
                        RenderIdentity(device);
                        if (state is not null) RenderChannels(device, state);
                        FirmwareStatus.Text = Lang.T("Uređaj se ponovo javio i spreman je za rad.");
                        SetStatus(Lang.F($"Uređaj je dostupan · {device.Name}"));
                        return;
                    }
                    catch (Exception ex) when (!wait.IsCancellationRequested &&
                        ex is HttpRequestException or LoginException or BluetoothTransportException or OperationCanceledException or InvalidOperationException or JsonException) { }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                FirmwareStatus.Text = Lang.T("Ponovno pokretanje još nije potvrđeno. Osvežite stanje uređaja.");
                SetStatus(FirmwareStatus.Text, true);
            }
            finally { FirmwareProgressRow.Visibility = Visibility.Collapsed; }
        });
    }

    private async Task WithLoginAsync(ShellyDevice device, Func<Task> action)
    {
        try { await action(); }
        catch (LoginException)
        {
            var password = new PasswordBox { Margin = new Thickness(0, 7, 0, 13), Padding = new Thickness(8) };
            System.Windows.Automation.AutomationProperties.SetName(password, Lang.T("Lozinka uređaja"));
            var username = new TextBox { Text = device.Credential?.UserName ?? "admin", Margin = new Thickness(0, 7, 0, 12) };
            var dialog = CreateDeskDialog(Lang.T("Prijava na Shelly"), 405);
            var form = DialogContent(Lang.T("Prijava na uređaj"), device.Name, "\uE72E", "Accent");
            dialog.Content = form;
            form.Children.Add(new Label { Content = Lang.T("Korisničko ime"), Target = username, Foreground = Brush("Muted"), Padding = new Thickness(0), Margin = new(0, 14, 0, 0) });
            form.Children.Add(username);
            form.Children.Add(new Label { Content = Lang.T("Lozinka uređaja"), Target = password, Foreground = Brush("Muted"), Padding = new Thickness(0) });
            form.Children.Add(password);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            actions.Children.Add(new Button { Content = Lang.T("Otkaži"), IsCancel = true, Margin = new(0, 0, 8, 0) });
            var submit = new Button { Content = Lang.T("Prijavi se"), IsDefault = true, Style = (Style)FindResource("Primary") };
            submit.Click += (_, _) => dialog.DialogResult = true;
            actions.Children.Add(submit);
            form.Children.Add(actions);
            dialog.Loaded += (_, _) => password.Focus();
            if (dialog.ShowDialog() != true) throw new DialogCanceledException();
            device.Credential = new NetworkCredential(username.Text.Trim(), password.Password);
            password.Clear();
            try { await action(); }
            catch (LoginException) { device.Credential = null; throw; }
        }
    }

    private async Task ReadStatusAsync(ShellyDevice device, CancellationToken token, int? appCommandRelay = null)
    {
        var state = await device.StatusAsync(token);
        if (state is not JsonObject) throw new InvalidDataException(Lang.T("Uređaj nije vratio status."));
        ObserveDeviceFirmware(device);
        ObserveRelayActivity(device, state, appCommandRelay);
        if (device.CanCheckNativeBackup && state.At("sys").At("backup") is JsonObject)
            ObserveNativeBackup(device, NativeBackupStatus.FromSystem(state.At("sys")));
        RenderIdentity(device, firmware: false);
        if (device.IsCloud) UpdateCloudState(verified: true);
        RenderChannels(device, state);
    }

    private void ResetSelection()
    {
        var device = Selected;
        EmptyView.Visibility = device is null ? Visibility.Visible : Visibility.Collapsed;
        OverviewDetails.Visibility = device is null ? Visibility.Collapsed : Visibility.Visible;
        Details.Visibility = device is null ? Visibility.Collapsed : Visibility.Visible;
        ChannelsTab.IsEnabled = DiagnosticsTab.IsEnabled = device is not null;
        RibbonRefresh.IsEnabled = device?.CanControl == true;
        RibbonForget.IsEnabled = device is not null;
        FirmwareCard.Visibility = device is null ? Visibility.Collapsed : Visibility.Visible;
        if (device is null && (WorkspaceTabs.SelectedItem == ChannelsTab || WorkspaceTabs.SelectedItem == DiagnosticsTab))
            WorkspaceTabs.SelectedItem = OverviewTab;
        Channels.Children.Clear();
        RawStatus.Clear();
        TechnicalModel.Text = "";
        FirmwareProgressRow.Visibility = Visibility.Collapsed;
        ResetSetup(device);
        ResetRelayTimers(device);
        ResetLighting();
        UpdateInputChoices(null, []);
        RenderStatusTransport(device);
        RenderLinkDiagnostics(device);
        RenderNativeBackup(device);
        if (device is null)
        {
            RenderDeviceWebAddress(null);
            return;
        }
        RenderIdentity(device);
        if (!device.CanControl)
            Channels.Children.Add(new TextBlock { Text = Lang.T("Pronađen je Bluetooth oglas. Za ovaj uređaj nije utvrđena podrška za direktne BLE RPC komande."), Foreground = Brush("Muted") });
    }

    private void RenderIdentity(ShellyDevice device, bool firmware = true)
    {
        if (!ReferenceEquals(Selected, device)) return;
        RenderStatusTransport(device);
        RenderLinkDiagnostics(device);
        RenderNativeBackup(device);
        Transport.Text = device.Subtitle;
        DeviceName.Text = device.Name;
        var address = device.IsBluetooth ? device.Address.Split('/')[0] : device.Address;
        var addressLabel = device.IsCloud ? "Cloud ID" : device.IsBluetooth ? Lang.T("BLE adresa") : Lang.T("Adresa");
        DeviceMetadata.Text = RenderDeviceWebAddress(device)
            ? device.ModelLabel : $"{device.ModelLabel}  ·  {addressLabel} {address}";
        TechnicalModel.Text = device.Info is { } info ? Lang.F($"Šifra modela · {info.Model}") : "";
        DeviceIdentity.Text = device.Info is { } identity ? $"ID {identity.Id}  ·  MAC {identity.Mac}" : "";
        DeviceIdentity.Visibility = device.Info is null ? Visibility.Collapsed : Visibility.Visible;
        FavoriteButton.Content = device.Favorite ? Lang.T("★ Omiljeni") : Lang.T("☆ Omiljeni");
        ConnectionState.Text = device.Online switch
        {
            true => Lang.T("Uređaj je dostupan"),
            false => Lang.T("Uređaj je van mreže ili nije dostupan"),
            _ => Lang.T("Stanje veze još nije provereno")
        };
        var restart = device.RestartRequired == true;
        RestartState.Text = restart ? Lang.T("Uređaj prijavljuje da je potrebno ponovno pokretanje.") : "";
        RestartState.Visibility = restart ? Visibility.Visible : Visibility.Collapsed;
        RestartButton.Visibility = restart && !device.IsCloud ? Visibility.Visible : Visibility.Collapsed;
        PairButton.Visibility = device.IsBluetooth && device.CanControl ? Visibility.Visible : Visibility.Collapsed;
        ConfigureDeviceButton.Visibility = device.CanConfigure ? Visibility.Visible : Visibility.Collapsed;
        RenderWifi(device);
        RenderDeviceCloudAccess(device);
        RefreshButton.Visibility = device.CanControl ? Visibility.Visible : Visibility.Collapsed;
        if (firmware) RenderFirmware(device);
        else
        {
            FirmwareActions.Visibility = device.CanControl && device.Info is not null ? Visibility.Visible : Visibility.Collapsed;
            FirmwareVersion.Text = Lang.F($"Instalirana verzija · {device.Info?.Firmware ?? Lang.T("Nepoznato")}");
        }
    }

    private void RenderFirmware(ShellyDevice device)
    {
        FirmwareVersion.Text = Lang.F($"Instalirana verzija · {device.Info?.Firmware ?? Lang.T("Nepoznato")}");
        FirmwareActions.Visibility = device.CanControl && device.Info is not null ? Visibility.Visible : Visibility.Collapsed;
        var available = offers.TryGetValue(device, out var offer);
        UpdateButton.Visibility = available && !device.IsCloud ? Visibility.Visible : Visibility.Collapsed;
        FirmwareStatus.Text = available ? Lang.F($"Dostupna stabilna verzija · {offer!.Label}")
            + (device.IsCloud ? Lang.T(" · za instalaciju izaberite LAN ili Bluetooth vezu") : "")
            : pendingUpdates.Contains(device) ? Lang.T("Provera instalacije je u toku…")
            : device.IsCloud ? Lang.T("Za lokalnu nadogradnju izaberite LAN ili Bluetooth vezu ovog uređaja.")
            : !device.CanControl ? Lang.T("Za nadogradnju je potrebna podržana Shelly veza.") : "";
    }

    private void RenderChannels(ShellyDevice device, JsonNode state)
    {
        if (!ReferenceEquals(Selected, device)) return;
        Channels.Children.Clear();
        var channels = device.Channels(state);
        observedChannels[device] = channels;
        UpdateRelayChoices(device, channels);
        UpdateLightingChoices(channels);
        UpdateInputChoices(device, channels);
        RefreshSceneChannels();
        if (channels.Count == 0)
            Channels.Children.Add(new TextBlock { Text = Lang.T("Dostupan je odgovor uređaja u tabu Dijagnostika."), Foreground = Brush("Muted") });
        foreach (var channel in channels) Channels.Children.Add(CreateChannelCard(device, channel));
        RawStatus.Text = state.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private bool RenderDeviceWebAddress(ShellyDevice? device)
    {
        var address = LocalDeviceWebAddress(device);
        DeviceWebAddress.Visibility = address is null ? Visibility.Collapsed : Visibility.Visible;
        DeviceWebLink.NavigateUri = address;
        DeviceWebLink.ToolTip = address?.AbsoluteUri;
        DeviceWebAddressText.Text = address?.Authority ?? "";
        DeviceWebAddressLabel.Text = address?.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            ? Lang.T("IP adresa · ") : Lang.T("Adresa uređaja · ");
        return address is not null;
    }

    private static Uri? LocalDeviceWebAddress(ShellyDevice? device)
    {
        if (device is not { IsCloud: false, IsBluetooth: false }) return null;
        try
        {
            var address = ShellyDevice.NormalizeAddress(device.Address);
            if (address.Scheme == Uri.UriSchemeHttp && address.HostNameType == UriHostNameType.Dns &&
                IPAddress.TryParse(device.LanIp ?? device.Wifi?.Ip, out var ip))
                return new UriBuilder(address) { Host = ip.ToString() }.Uri;
            return address;
        }
        catch (ArgumentException) { return null; }
    }

    private void OpenDeviceWebAddress(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        if (LocalDeviceWebAddress(Selected) is not { } address || address != e.Uri) return;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            SetStatus(Lang.T("Windows nije mogao da otvori adresu uređaja u pregledaču."), true);
        }
    }

    private Border CreateChannelCard(ShellyDevice device, Channel channel, bool compact = false)
    {
        var content = new StackPanel();
        if (!compact) content.Children.Add(new TextBlock { Text = channel.Name, FontSize = 16, FontWeight = FontWeights.SemiBold });
        content.Children.Add(new TextBlock { Text = channel.Details, Foreground = Brush("Muted"), Margin = new Thickness(0, 3, 0, 0) });
        var commands = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (channel.Kind == "cover")
        {
            AddCommand(Lang.T("Otvori"), "open");
            AddCommand(Lang.T("Zaustavi"), "stop");
            AddCommand(Lang.T("Zatvori"), "close");
        }
        if (channel.Kind is "switch" or "light" or "rgb" or "rgbw")
        {
            AddCommand(Lang.T("Uključi"), "on", channel.On == true);
            AddCommand(Lang.T("Isključi"), "off", channel.On == false);
        }
        if (commands.Children.Count != 0) content.Children.Add(commands);
        if (channel.Level is int level)
        {
            var label = channel.Kind == "cover" ? Lang.T("Položaj") : Lang.T("Jačina svetla");
            var row = new DockPanel { Margin = new Thickness(0, 9, 0, 0) };
            var slider = new Slider { Minimum = channel.Kind == "cover" || channel.Endpoint is not null ? 0 : 1,
                Maximum = 100, Value = level, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(slider, label);
            var percentage = new TextBlock { Text = $"{label} {level}%", Width = 150, VerticalAlignment = VerticalAlignment.Center };
            slider.ValueChanged += (_, e) => percentage.Text = $"{label} {(int)e.NewValue}%";
            var set = new Button { Content = Lang.T("Primeni"), Margin = new Thickness(12, 0, 0, 0) };
            set.Click += async (_, _) => await SendCommandAsync(device, channel, "level", (int)slider.Value);
            DockPanel.SetDock(set, Dock.Right);
            row.Children.Add(set);
            row.Children.Add(percentage);
            row.Children.Add(slider);
            content.Children.Add(row);
        }
        if (device.IsCloud && device.Online != true)
        {
            foreach (var control in content.Children.OfType<Panel>()) control.IsEnabled = false;
        }
        return compact ? new Border { Child = content }
            : new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(16), Child = content };

        void AddCommand(string label, string action, bool active = false)
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 0, 7, 3) };
            if (active) button.Style = (Style)FindResource("Primary");
            button.Click += async (_, _) => await SendCommandAsync(device, channel, action, null);
            commands.Children.Add(button);
        }
    }

    private async Task SendCommandAsync(ShellyDevice device, Channel channel, string action, int? value)
    {
        await RunAsync(Lang.F($"{channel.Name} · šaljem komandu…"), async token =>
        {
            await WithLoginAsync(device, async () =>
            {
                if (!device.IsCloud) await device.IdentifyAsync(token);
                await device.ControlAsync(channel, action, value, token);
            });
            try
            {
                await ReadStatusAsync(device, token, channel.Kind == "switch" ? channel.Id : null);
                SetStatus(Lang.F($"Komanda poslata · {device.Name} · {channel.Name}"));
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                ReportError(Lang.F($"Uređaj je prihvatio komandu. Osvežavanje stanja nije uspelo. {DeskErrors.Describe(ex)}"));
            }
        });
    }

    private async Task RunAsync(string message, Func<CancellationToken, Task> work, bool loadNewSelection = true, bool showErrors = true)
    {
        if (busy || lifetime.IsCancellationRequested) return;
        activeFirmwareCheck?.Cancel();
        activeAvailability?.Cancel();
        var originalSelection = Selected;
        busy = true;
        SetBusy(true);
        SetStatus(message);
        try { await work(lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (DialogCanceledException ex) { SetStatus(DeskErrors.Describe(ex)); }
        catch (CloudSessionException ex)
        {
            cloudNeedsSignIn = cloud.OAuth is not null;
            UpdateCloudState();
            ReportError(DeskErrors.Describe(ex), showErrors);
        }
        catch (Exception ex) { ReportError(DeskErrors.Describe(ex), showErrors); }
        finally
        {
            busy = false;
            SetBusy(false);
        }
        if (loadNewSelection && !lifetime.IsCancellationRequested && originalSelection != Selected && Selected is { CanControl: true } selected)
            await LoadDeviceAsync(selected);
    }

    private void SetBusy(bool active)
    {
        DiscoveryActions.IsEnabled = ManualActions.IsEnabled = DeviceList.IsEnabled = DetailActions.IsEnabled = !active;
        AppMenu.IsEnabled = SearchDevices.IsEnabled = OnlyFavorites.IsEnabled = !active;
        BusyBar.Opacity = active ? 1 : 0;
        BusyBar.IsIndeterminate = active;
    }

    private void SetStatus(string message, bool error = false)
    {
        StatusLine.Text = message;
        StatusLine.Foreground = Brush(error ? "Error" : "Muted");
        StatusGlyph.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
    }

    private Brush Brush(string key) => (Brush)FindResource(key);

    private bool Confirm(string title, string message, string action)
    {
        var dialog = CreateDeskDialog(title);
        var content = DialogContent(title, message, "\uE7BA", "Warning");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 18, 0, 0) };
        var cancel = new Button { Content = Lang.T("Otkaži"), IsCancel = true, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var accept = new Button { Content = action, Style = (Style)FindResource("Primary") };
        accept.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(cancel);
        actions.Children.Add(accept);
        content.Children.Add(actions);
        dialog.Content = content;
        return dialog.ShowDialog() == true;
    }
}
