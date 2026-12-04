using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;

namespace ShellyDesk;

public partial class MainWindow
{
    private static readonly HttpClient CloudHttp = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly CloudClient cloud = new(CloudHttp);
    private readonly WorkspaceStore store = WorkspaceStore.ForCurrentUser();
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private ICollectionView? inventory;
    private string? cloudServer;
    private string? cloudSecret;
    private string? cloudGrantSecret;
    private CancellationTokenSource? cloudSignIn;
    private CloudSignIn? pendingCloudCallback;
    private bool waitingForCloudCallback;
    private bool cloudVerified;
    private bool cloudNeedsSignIn;
    private readonly HashSet<string> hiddenCloud = new(StringComparer.OrdinalIgnoreCase);
    private bool automaticRefresh;
    private bool workspaceLoaded;

    private void InitializeWorkspace()
    {
        inventory = CollectionViewSource.GetDefaultView(devices);
        inventory.Filter = MatchesFilter;
        using (inventory.DeferRefresh())
        {
            inventory.SortDescriptions.Add(new SortDescription(nameof(ShellyDevice.ConnectionGroupOrder), ListSortDirection.Ascending));
            inventory.SortDescriptions.Add(new SortDescription(nameof(ShellyDevice.Favorite), ListSortDirection.Descending));
            inventory.SortDescriptions.Add(new SortDescription(nameof(ShellyDevice.Name), ListSortDirection.Ascending));
            inventory.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ShellyDevice.ConnectionGroup)));
        }
        DeviceList.ItemsSource = inventory;
        try
        {
            var settings = store.Load();
            workspaceLoaded = true;
            foreach (var saved in settings.Devices ?? [])
                devices.Add(ShellyDevice.Restore(saved, cloud));
            activity.Restore(settings.Activity);
            foreach (var device in devices.Where(device => !device.IsCloud))
                activity.SeedFirmware(device.SceneKey, device.Info?.Firmware);
            automaticRefresh = AutoRefreshMenu.IsChecked = settings.AutoRefresh;
            automaticFirmware = settings.AutoFirmware;
            scenes.AddRange(settings.Scenes ?? []);
            CloudServerInput.Text = settings.CloudServer ?? "";
            cloudServer = settings.CloudServer;
            cloudSecret = settings.CloudSecret;
            cloudGrantSecret = settings.CloudGrant;
            hiddenCloud.UnionWith(settings.HiddenCloudDevices ?? []);
            foreach (var (key, backup) in settings.NativeBackups ?? []) nativeBackups[key] = backup;
            if (cloudGrantSecret is not null)
                cloud.ConfigureOAuth(CloudGrant.Parse(WorkspaceStore.UnprotectKey(cloudGrantSecret)));
            else if (cloudServer is not null && cloudSecret is not null)
                cloud.Configure(CloudClient.ServerAddress(cloudServer), WorkspaceStore.UnprotectKey(cloudSecret));
            if (devices.Count > 0) SetStatus(Lang.F($"Učitano zapamćenih veza: {devices.Count}."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException or FormatException or ArgumentException or InvalidOperationException)
        {
            SetStatus(Lang.T("Deo zapamćenih podešavanja nije mogao da se učita. Proverite Cloud vezu ili ponovo dodajte uređaje."), true);
        }
        refreshTimer.Tick += RefreshSelectedAutomatically;
        refreshTimer.Start();
        UpdateCloudState();
        UpdateCount();
        ResetSelection();
        RenderScenes();
        RenderDeviceActivity();
        StartFirmwareMonitor();
        Loaded += async (_, _) =>
        {
            if (cloud.OAuth is not null) await UpdateCloudInventoryAsync(showErrors: false);
            await RefreshAvailabilityAsync();
        };
    }

    private void SaveWorkspace()
    {
        try { WriteWorkspace(cloudServer, cloudSecret, cloudGrantSecret); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus(Lang.T("Windows nije mogao da sačuva podešavanja aplikacije."), true);
        }
    }

    private void WriteWorkspace(string? server, string? secret, string? grant) =>
        store.Save(new(devices.Select(d => d.Snapshot()).ToArray(), server, secret, automaticRefresh, scenes.ToArray(),
            automaticFirmware, grant, hiddenCloud.ToArray(), nativeBackups, activity.Snapshot()));

    private bool MatchesFilter(object item)
    {
        if (item is not ShellyDevice device || (OnlyFavorites.IsChecked == true && !device.Favorite)) return false;
        var term = SearchDevices.Text.Trim();
        return term.Length == 0 || new[] { device.Name, device.ModelLabel, device.Info?.Model, device.Address, device.Wifi?.Ip, device.ListConnection,
            device.Info?.Mac, device.Info?.Id, device.Subtitle }.Any(value => value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true);
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        inventory?.Refresh();
        if (inventory is not null) UpdateCount();
    }

    private void ToggleFavorite(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } device || busy) return;
        device.SetFavorite(!device.Favorite);
        RenderIdentity(device);
        inventory?.Refresh();
        UpdateCount();
        SetStatus(device.Favorite ? Lang.T("Uređaj je dodat u omiljene.") : Lang.T("Uređaj je uklonjen iz omiljenih."));
        SaveWorkspace();
    }

    private void ForgetDevice(object sender, RoutedEventArgs e)
    {
        var device = sender is System.Windows.Controls.MenuItem { CommandParameter: ShellyDevice row } ? row : Selected;
        if (device is null || busy || !devices.Contains(device)) return;
        if (!Confirm(Lang.T("Uklanjanje uređaja"), Lang.F($"Ukloniti „{device.Name}“ iz zapamćenih uređaja?"), Lang.T("Ukloni"))) return;
        if (device.IsCloud && cloudGrantSecret is not null) hiddenCloud.Add(device.Address);
        if (ReferenceEquals(Selected, device)) DeviceList.SelectedIndex = -1;
        devices.Remove(device);
        ForgetFirmwareState(device);
        observedChannels.Remove(device);
        UpdateCount();
        RenderScenes();
        UpdateCloudState();
        SetStatus(Lang.T("Uređaj je uklonjen iz liste."));
        SaveWorkspace();
    }

    private void FocusAddress(object sender, RoutedEventArgs e) => ManualAddress.Focus();
    private void OpenCloud(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedItem = CloudTab;

    private async void SaveCloud(object sender, RoutedEventArgs e)
    {
        await RunAsync(Lang.T("Čuvam Shelly Cloud vezu…"), token =>
        {
            var server = CloudClient.ServerAddress(CloudServerInput.Text);
            var key = CloudKeyInput.Password.Trim();
            if (string.IsNullOrWhiteSpace(key))
            {
                if (cloud.OAuth is null && cloud.Configured && cloudServer == server.AbsoluteUri)
                {
                    SetStatus(Lang.T("Cloud nalog je već podešen."));
                    return Task.CompletedTask;
                }
                throw new DeskInputException(Lang.T("Unesite autorizacioni ključ sa Shelly Cloud naloga."));
            }
            var secret = WorkspaceStore.ProtectKey(key);
            WriteWorkspace(server.AbsoluteUri, secret, null);
            cloud.Configure(server, key);
            cloudVerified = cloudNeedsSignIn = false;
            ClearCloudCallback();
            cloudServer = server.AbsoluteUri;
            cloudSecret = secret;
            cloudGrantSecret = null;
            CloudKeyInput.Clear();
            InvalidateCloudSelection();
            UpdateCloudState();
            SetStatus(Lang.T("Cloud podešavanja su sačuvana. Proverite vezu preko uređaja sa naloga."));
            return Task.CompletedTask;
        });
    }

    private async void DisconnectCloud(object sender, RoutedEventArgs e)
    {
        await RunAsync(Lang.T("Odvezujem Cloud nalog…"), token =>
        {
            WriteWorkspace(null, null, null);
            cloud.Disconnect();
            cloudVerified = cloudNeedsSignIn = false;
            ClearCloudCallback();
            cloudServer = cloudSecret = cloudGrantSecret = null;
            CloudKeyInput.Clear();
            CloudServerInput.Clear();
            InvalidateCloudSelection();
            UpdateCloudState();
            SetStatus(Lang.T("Cloud nalog je odvezan."));
            return Task.CompletedTask;
        });
    }

    private async void AddCloudDevice(object sender, RoutedEventArgs e)
    {
        ShellyDevice? added = null;
        await RunAsync(Lang.T("Proveravam uređaj preko Shelly Cloud-a…"), async token =>
        {
            var id = CloudClient.DeviceId(CloudIdInput.Text);
            var candidate = ShellyDevice.Cloud(id, cloud);
            var state = await candidate.StatusAsync(token);
            hiddenCloud.Remove(id);
            added = AddDevice(candidate);
            added.Online = candidate.Online;
            OnlyFavorites.IsChecked = false;
            SearchDevices.Clear();
            inventory?.Refresh();
            DeviceList.SelectedItem = added;
            RenderIdentity(added);
            if (state is not null) RenderChannels(added, state);
            CloudIdInput.Clear();
            UpdateCloudState(verified: true);
            SetStatus(Lang.F($"Cloud uređaj je dodat · {added.Name}"));
            SaveWorkspace();
        }, loadNewSelection: false);
        if (added is not null) WorkspaceTabs.SelectedItem = OverviewTab;
    }

    private void InvalidateCloudSelection()
    {
        cloudInventory = null;
        foreach (var device in devices.Where(d => d.IsCloud))
        {
            device.Online = null;
            ForgetFirmwareState(device);
        }
        if (Selected?.IsCloud == true) ResetSelection();
    }

    private void UpdateCloudState(bool verified = false)
    {
        if (verified)
        {
            cloudVerified = true;
            cloudNeedsSignIn = false;
        }
        var emailAccount = cloud.OAuth is not null;
        var showInventory = emailAccount && !cloudNeedsSignIn;
        var keyAccount = cloud.Configured && !emailAccount;
        var cloudDeviceCount = devices.Count(device => device.IsCloud);
        CloudState.Text = cloudNeedsSignIn ? Lang.T("Potrebna je nova prijava.")
            : showInventory ? cloudVerified ? (cloudDeviceCount == 0 ? Lang.T("Nalog je povezan. Cloud lista je prazna.") : Lang.F($"Nalog povezan · {cloudDeviceCount} u listi Cloud uređaja"))
                : Lang.T("Prijava je sačuvana. Veza sa nalogom čeka proveru.")
            : keyAccount ? cloudVerified ? Lang.T("Udaljeni pristup preko ključa je potvrđen.") : Lang.T("Podešen je pristup autorizacionim ključem.")
            : Lang.T("Nalog još nije povezan sa ovom aplikacijom.");
        CloudState.Foreground = Brush(cloudNeedsSignIn ? "Warning" : cloudVerified ? "Success" : "Ink");
        CloudAccountHint.Text = showInventory
            ? hiddenCloud.Count > 0
                ? Lang.T("Opcija „Prikaži uklonjene“ vraća uređaje koje si ranije uklonio iz Cloud prikaza aplikacije.")
                : Lang.T("Stavke sa oznakom Cloud služe za upravljanje van lokalne mreže.")
            : keyAccount ? Lang.T("Uređaje možeš ručno dodati pomoću Device ID-a ili preći na prijavu e‑poštom.")
            : Lang.T("Prijavi se na Shelly stranicu u pregledaču za upravljanje uređajima van lokalne mreže.");
        SignInCloudButton.Content = cloudNeedsSignIn ? Lang.T("Prijavi se ponovo") : keyAccount ? Lang.T("Pređi na prijavu e‑poštom") : Lang.T("Prijavi se e‑poštom");
        SignInCloudButton.Visibility = showInventory ? Visibility.Collapsed : Visibility.Visible;
        LoadCloudButton.Visibility = showInventory ? Visibility.Visible : Visibility.Collapsed;
        DisconnectCloudButton.Visibility = cloud.Configured || cloudSecret is not null || cloudGrantSecret is not null
            ? Visibility.Visible : Visibility.Collapsed;
        RestoreCloudButton.Visibility = showInventory && hiddenCloud.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CloudAdvancedCard.Visibility = showInventory ? Visibility.Collapsed : Visibility.Visible;
        if (Selected is { } device) RenderDeviceCloudAccess(device);
    }

    private async void SignInCloud(object sender, RoutedEventArgs e)
    {
        await RunAsync(Lang.T("Dovrši prijavu u pregledaču. Shelly Desk automatski preuzima potvrdu."), async token =>
        {
            ClearCloudCallback();
            using var signIn = new CloudSignIn();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            cloudSignIn = cancel;
            try
            {
                signIn.StartCallback();
                pendingCloudCallback = signIn;
                waitingForCloudCallback = true;
                CloudCallbackRecovery.Visibility = Visibility.Visible;
                CancelCloudSignIn.Visibility = Visibility.Visible;
                ReopenCloudBrowser.Visibility = Visibility.Visible;
                var receiving = signIn.WaitForGrantAsync(cancel.Token);
                OpenCloudSignInBrowser();
                var grant = await receiving;
                waitingForCloudCallback = false;
                await CompleteCloudSignInAsync(grant, cancel.Token);
                Activate();
            }
            catch (TimeoutException)
            {
                ClearCloudCallback();
                throw;
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested && !token.IsCancellationRequested)
            {
                ClearCloudCallback();
                SetStatus(Lang.T("Prijava je otkazana."));
            }
            finally
            {
                cloudSignIn = null;
                waitingForCloudCallback = false;
                ReopenCloudBrowser.Visibility = Visibility.Collapsed;
                CloudCallbackAddress.Clear();
            }
        }, loadNewSelection: false);
    }

    private void ReopenCloudSignIn(object sender, RoutedEventArgs e) => OpenCloudSignInBrowser();

    private void OpenCloudSignInBrowser()
    {
        if (!waitingForCloudCallback || pendingCloudCallback is not { } attempt) return;
        try
        {
            attempt.OpenBrowser();
            SetStatus(Lang.T("Dovrši prijavu u pregledaču. Shelly Desk automatski preuzima potvrdu."));
        }
        catch (Win32Exception)
        {
            SetStatus(Lang.T("Windows nije otvorio podrazumevani pregledač. Pokušaj ponovo dugmetom „Otvori pregledač“."), true);
        }
    }

    private async void SubmitCloudCallback(object sender, RoutedEventArgs e)
    {
        if (pendingCloudCallback is not { } attempt || (busy && !waitingForCloudCallback)) return;
        try
        {
            var grant = attempt.ReadPastedCallback(CloudCallbackAddress.Password);
            if (waitingForCloudCallback)
            {
                attempt.SubmitGrant(grant);
                return;
            }
            await RunAsync(Lang.T("Proveravam povratnu adresu i učitavam Cloud uređaje…"),
                token => CompleteCloudSignInAsync(grant, token), loadNewSelection: false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or UriFormatException)
        {
            ReportError(DeskErrors.Describe(ex));
        }
        finally { CloudCallbackAddress.Clear(); }
    }

    private async Task CompleteCloudSignInAsync(CloudGrant grant, CancellationToken token)
    {
        SetStatus(Lang.T("Učitavam uređaje sa prijavljenog Shelly Cloud naloga…"));
        var candidate = new CloudClient(CloudHttp);
        candidate.ConfigureOAuth(grant);
        var entries = await candidate.ListAsync(true, token);
        token.ThrowIfCancellationRequested();
        var secret = WorkspaceStore.ProtectKey(grant.Code);
        if (cloud.OAuth is { } original && (original.AccountId is null || original.AccountId != grant.AccountId)) hiddenCloud.Clear();
        cloud.ConfigureOAuth(grant);
        cloudVerified = cloudNeedsSignIn = false;
        cloudGrantSecret = secret;
        cloudServer = cloudSecret = null;
        CloudServerInput.Clear();
        CloudKeyInput.Clear();
        ClearCloudCallback();
        ApplyCloudInventory(entries);
    }

    private void CancelSignIn(object sender, RoutedEventArgs e)
    {
        if (cloudSignIn is not null) cloudSignIn.Cancel();
        else
        {
            ClearCloudCallback();
            SetStatus(Lang.T("Prijava je otkazana."));
        }
    }

    private void ClearCloudCallback()
    {
        pendingCloudCallback = null;
        CloudCallbackAddress.Clear();
        CloudCallbackRecovery.IsExpanded = false;
        CloudCallbackRecovery.Visibility = Visibility.Collapsed;
        CancelCloudSignIn.Visibility = Visibility.Collapsed;
        ReopenCloudBrowser.Visibility = Visibility.Collapsed;
    }

    private async void LoadCloudInventory(object sender, RoutedEventArgs e) => await UpdateCloudInventoryAsync();

    private async void RestoreCloudInventory(object sender, RoutedEventArgs e)
    {
        hiddenCloud.Clear();
        SaveWorkspace();
        await UpdateCloudInventoryAsync();
    }

    private async Task UpdateCloudInventoryAsync(bool showErrors = true)
    {
        await RunAsync(Lang.T("Učitavam uređaje sa Shelly Cloud naloga…"), async token =>
        {
            try { ApplyCloudInventory(await cloud.ListAsync(true, token)); }
            catch when (!token.IsCancellationRequested)
            {
                SetCloudInventoryStatus(null);
                throw;
            }
        }, loadNewSelection: false, showErrors: showErrors);
    }

    private void ApplyCloudInventory(JsonObject[] entries)
    {
        cloudInventory = entries;
        var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry.Str("id") is not { } id || hiddenCloud.Contains(id)) continue;
            current.Add(id);
            var candidate = ShellyDevice.Cloud(id, cloud);
            var state = candidate.ApplyCloudState(entry);
            var recorded = AddDevice(candidate);
            if (recorded.IsOffline) SetDeviceAvailability(recorded, false);
            if (ReferenceEquals(recorded, Selected))
            {
                recorded.ApplyCloudState(entry);
                RenderIdentity(recorded);
                RenderChannels(recorded, state);
            }
        }
        foreach (var missing in devices.Where(d => d.IsCloud && !current.Contains(d.Address)).ToArray())
        {
            devices.Remove(missing);
            ForgetFirmwareState(missing);
            observedChannels.Remove(missing);
        }
        inventory?.Refresh();
        UpdateCount();
        RenderScenes();
        UpdateCloudState(verified: true);
        SetStatus(Lang.F($"Cloud lista je učitana · {current.Count} uređaja."));
        SaveWorkspace();
    }

    private void ToggleAutoRefresh(object sender, RoutedEventArgs e)
    {
        automaticRefresh = AutoRefreshMenu.IsChecked;
        SetStatus(automaticRefresh ? Lang.T("Izabrani uređaj se automatski osvežava na 20 sekundi.") : Lang.T("Automatsko osvežavanje je isključeno."));
        SaveWorkspace();
    }

    private async void RefreshSelectedAutomatically(object? sender, EventArgs e)
    {
        await RefreshAvailabilityAsync();
        if (!automaticRefresh || busy || activeFirmwareCheck is not null || !IsActive || WorkspaceTabs.SelectedItem == CloudTab ||
            WorkspaceTabs.SelectedItem == ScenesTab || WorkspaceTabs.SelectedItem == SetupTab ||
            WorkspaceTabs.SelectedItem == WifiTab || WorkspaceTabs.SelectedItem == LightingTab || WorkspaceTabs.SelectedItem == PhysicalInputsTab ||
            IsRelayTabSelected || Channels.IsKeyboardFocusWithin ||
            Selected is not { CanControl: true } device ||
            device.Info is null || (!device.IsCloud && device.Info.Locked && device.Credential is null) ||
            (device.IsCloud && !cloud.Configured)) return;
        await RunAsync(Lang.T("Osvežavam stanje izabranog uređaja…"), async token =>
        {
            if (!device.IsCloud) await device.IdentifyAsync(token);
            await ReadStatusAsync(device, token);
            SetStatus(Lang.F($"Stanje osveženo · {device.Name} · {DateTime.Now:HH:mm:ss}"));
        }, showErrors: false);
    }
}
