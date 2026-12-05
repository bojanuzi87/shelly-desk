using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace ShellyDesk;

public sealed partial class DeskWindow : Window
{
    private readonly CloudClient cloud = new(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }));
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<ShellyDevice> devices = [];
    private readonly DeviceActivity activity = new();
    private readonly Dictionary<string, Bitmap> photos = new(StringComparer.Ordinal);
    private readonly Dictionary<ShellyDevice, JsonObject> samples = [];
    private readonly List<SavedScene> scenes = [];
    private readonly string profile = AvaloniaApp.Profile;
    private readonly bool demo;
    private DeskSettings saved = new([]);
    private ShellyDevice? selected;
    private JsonObject? state;
    private string page = "home", filter = "all";
    private bool rendering, busy;
    private bool pendingDeviceRefresh;
    private int ticks;

    public DeskWindow() : this(false) { }
    internal DeskWindow(bool demo)
    {
        this.demo = demo;
        InitializeComponent();
        if (Design.IsDesignMode) return;
        Icon = AvaloniaApp.DeskIcon();
        Devices.ItemTemplate = new FuncDataTemplate<DeviceListEntry>((entry, _) => entry is null ? null : BuildDeviceListEntry(entry));
        Load();
        if (!demo) WindowState = WindowState.Maximized;
        rendering = true;
        LanguagePicker.ItemsSource = AvaloniaApp.Languages.Select(item => new ComboBoxItem { Content = AvaloniaApp.LanguageLabel(item.Name, item.Flag) }).ToArray();
        LanguagePicker.SelectedIndex = Lang.Current switch { "en-GB" => 1, "de-DE" => 2, _ => 0 };
        rendering = false;
        RefreshWorkspace();
        var wide = Bounds.Width >= 1180;
        SizeChanged += (_, e) =>
        {
            var next = e.NewSize.Width >= 1180;
            if (wide == next) return;
            wide = next;
            if (page is "device" or "home") RenderPage();
        };
        timer.Tick += Tick;
        timer.Start();
        Closing += InstallAppUpdateOnClose;
        Closed += (_, _) =>
        {
            timer.Stop();
            lifetime.Cancel();
            downloadedLinuxUpdate?.Dispose();
            StopTray();
            windowsAlerts.Dispose();
        };
        Opened += async (_, _) =>
        {
            StartTray();
            StartAppUpdateChecks();
            if (demo) return;
            if (selected is not null) await RefreshCurrent();
            if (cloud.OAuth is not null) await Run(LoadCloud, false);
            await RefreshFavourites();
        };
    }

    private void Load()
    {
        if (demo) { LoadDemo(); return; }
        try
        {
            saved = File.Exists(Path.Combine(profile, "workspace.json")) ? new WorkspaceStore(profile).Load() : WorkspaceStore.ForCurrentUser().Load();
            if (saved.CloudGrant is not null) cloud.ConfigureOAuth(CloudGrant.Parse(WorkspaceStore.UnprotectKey(saved.CloudGrant)));
            else if (saved.CloudServer is not null && saved.CloudSecret is not null)
                cloud.Configure(CloudClient.ServerAddress(saved.CloudServer), WorkspaceStore.UnprotectKey(saved.CloudSecret));
        }
        catch (Exception ex) { Status(DeskErrors.Describe(ex), true); }
        devices.AddRange((saved.Devices ?? []).Select(item => ShellyDevice.Restore(item, cloud)));
        scenes.AddRange(saved.Scenes ?? []);
        activity.Restore(saved.Activity);
        LoadPowerHistory();
        selected = devices.OrderBy(device => device.LastCheckResult == false)
            .ThenBy(device => device.ConnectionGroupOrder).ThenByDescending(device => device.Favorite).FirstOrDefault();
    }

    private void Save()
    {
        RefreshTrayMenu();
        if (demo) return;
        saved = saved with { Devices = devices.Select(device => device.Snapshot()).ToArray(), Activity = activity.Snapshot(), Scenes = scenes.ToArray() };
        new WorkspaceStore(profile).Save(saved);
    }

    private void LoadDemo()
    {
        foreach (var (name, model, address, data) in new[]
        {
            ("Hodnik", "S3SW-001X16EU", "192.168.1.41", """{"switch:0":{"output":true,"source":"input"},"input:0":{"state":true},"wifi":{"sta_ip":"192.168.1.41","status":"got ip","rssi":-54},"sys":{"uptime":147011,"ram_size":260100,"ram_free":146300,"fs_size":458752,"fs_free":247500}}"""),
            ("Kuhinja", "S3SW-002P16EU", "192.168.1.42", """{"switch:0":{"output":false,"apower":0},"switch:1":{"output":true,"apower":17.4},"input:0":{"state":false},"input:1":{"state":true}}"""),
            ("Radna soba", "S3DM-0A101WWL", "192.168.1.43", """{"light:0":{"output":true,"brightness":65}}"""),
            ("Detektor dima", "SNSN-0031Z", "192.168.1.44", """{"smoke:0":{"alarm":false}}""")
        })
        {
            var mac = "EEAABB1122" + address[^2..];
            var device = ShellyDevice.Restore(new("lan", address, null, null, null, true,
                new($"shelly-{mac}", mac, name, model, null, 3, "2.2.0", false), name == "Hodnik", address), cloud);
            device.Online = true;
            devices.Add(device);
            samples[device] = JsonNode.Parse(data)!.AsObject();
        }
        selected = devices[0];
        state = samples[selected];
        activity.RecordFirmware(selected.SceneKey, selected.Name, "2.1.0", "2.2.0", "confirmed", DateTimeOffset.UtcNow.AddDays(-2));
        activity.ObserveRelay(selected.SceneKey, selected.Name, 0, false, null, DateTimeOffset.UtcNow);
        activity.ObserveRelay(selected.SceneKey, selected.Name, 0, true, "input", DateTimeOffset.UtcNow.AddMinutes(-14));
        LoadPowerDemo();
        scenes.Add(new("Večernje svetlo", [new("lan", selected.SceneKey, selected.Name, "switch", 0, "on")]));
        TrackSettings(selected, Lang.F($"Relej {1}"),
            ("Posle povratka struje", KnownSettingLabel("on"), KnownSettingLabel("restore_last")));
        Status(Lang.T("Probni podaci"));
    }

    private void Tick(object? sender, EventArgs e)
    {
        Clock.Text = DateTime.Now.ToString("ddd, dd MMM  ·  HH:mm:ss", Lang.Culture);
        PollAppUpdates();
        if (demo || busy) return;
        ticks++;
        if (ticks % 8 == 0 || ticks % 20 == 0)
            _ = Run(MonitorDevices, false, lockDeviceList: false);
    }

    private async Task Run(Func<CancellationToken, Task> work, bool showErrors = true, string? message = null,
        bool lockDeviceList = true, ShellyDevice? issueDevice = null)
    {
        if (busy || lifetime.IsCancellationRequested) return;
        busy = true;
        Busy.IsVisible = showErrors || lockDeviceList;
        if (lockDeviceList) Devices.IsEnabled = false;
        if (message is not null) Status(Lang.T(message));
        try { await work(lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (showErrors)
        {
            if (issueDevice is not null) RecordDeviceIssue(issueDevice, ex);
            var messageText = DeskErrors.Describe(ex);
            Status(messageText, true);
            await Confirm(Lang.T("Greška"), Text(messageText), Lang.T("U redu"), false);
        }
        catch (Exception) when (!showErrors) { }
        finally
        {
            busy = false;
            Busy.IsVisible = false;
            if (lockDeviceList) Devices.IsEnabled = true;
            if (pendingDeviceRefresh)
            {
                pendingDeviceRefresh = false;
                _ = RefreshCurrent();
            }
        }
    }

    private void Status(string text, bool error = false)
    {
        StatusLine.Text = text;
        StatusLine.Foreground = Color(error ? "#AC3042" : "#516987");
    }

    private void RefreshWorkspace()
    {
        RenderHero();
        RenderNavigation();
        RefreshList();
        RenderPage();
    }

    private sealed class DeviceListEntry(string group, ShellyDevice? device = null)
    {
        public string Group { get; } = group;
        public ShellyDevice? Device { get; } = device;
        public bool IsDevice => Device is not null;
        public Action? Refresh { get; set; }
    }

    private readonly Dictionary<ShellyDevice, DeviceListEntry> deviceRows = [];
    private readonly Dictionary<string, DeviceListEntry> groupRows = [];
    private DeviceListEntry[] visibleDeviceRows = [];
    private string? renderedFilter;

    private void RefreshList()
    {
        if (rendering || Devices is null || Search is null || Filters is null) return;
        rendering = true;
        try
        {
            foreach (var removed in deviceRows.Keys.Where(device => !devices.Contains(device)).ToArray())
                deviceRows.Remove(removed);
            var term = Search.Text?.Trim() ?? "";
            var matches = devices.Where(device => (filter == "all" || device.TransportKey == filter) &&
                (term.Length == 0 || $"{device.Name} {device.ModelLabel} {device.ListConnection}".Contains(term, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(item => item.ConnectionGroupOrder).ThenByDescending(item => item.Favorite).ThenBy(item => item.Name);
            var visible = new List<DeviceListEntry>();
            foreach (var group in matches.GroupBy(item => item.ConnectionGroup))
            {
                if (!groupRows.TryGetValue(group.Key, out var heading))
                {
                    heading = new DeviceListEntry(group.Key);
                    groupRows[group.Key] = heading;
                }
                visible.Add(heading);
                foreach (var device in group)
                {
                    if (!deviceRows.TryGetValue(device, out var row))
                        deviceRows[device] = row = new DeviceListEntry(group.Key, device);
                    row.Refresh?.Invoke();
                    visible.Add(row);
                }
            }

            if (!visibleDeviceRows.SequenceEqual(visible))
            {
                visibleDeviceRows = visible.ToArray();
                Devices.ItemsSource = visibleDeviceRows;
            }
            Devices.SelectedItem = TabBand.IsVisible && selected is not null
                ? visibleDeviceRows.FirstOrDefault(row => row.Device == selected) : null;
            DeviceCount.Text = devices.Count.ToString(CultureInfo.InvariantCulture);
            if (renderedFilter == filter) return;
            renderedFilter = filter;
            Filters.Children.Clear();
            foreach (var (key, label) in new[] { ("all", Lang.T("Svi")), ("lan", "LAN"), ("bluetooth", "BLE"), ("cloud", "Cloud") })
            {
                var button = Button(label, () => { filter = key; RefreshList(); }, "nav");
                if (filter == key) button.Classes.Add("current");
                Filters.Children.Add(button);
            }
        }
        finally { rendering = false; }
    }

    private Control BuildDeviceListEntry(DeviceListEntry entry)
    {
        if (entry.Device is not { } device)
            return new TextBlock { Text = entry.Group, Classes = { "eyebrow" }, Margin = new(4, 8, 0, 0) };
        var row = new Grid { ColumnDefinitions = new("43,*,12"), ColumnSpacing = 9, Margin = new(4), MinHeight = 50 };
        var panel = new Border { Background = Color("#EAF0FB"), CornerRadius = new(10), Width = 43, Height = 43 };
        var text = new StackPanel { Spacing = 3 };
        var title = Text(device.Name); title.FontWeight = FontWeight.SemiBold; title.TextTrimming = TextTrimming.CharacterEllipsis;
        var model = Text("", 12, "muted");
        var connection = Text("", 12, "muted");
        var firmware = Text("", 11, "muted");
        text.Children.Add(title);
        text.Children.Add(model);
        text.Children.Add(connection);
        text.Children.Add(firmware);
        Grid.SetColumn(text, 1);
        var dot = new Border { Width = 8, Height = 8, CornerRadius = new(4), VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center };
        Grid.SetColumn(dot, 2);
        row.Children.Add(panel); row.Children.Add(text); row.Children.Add(dot);
        (string?, string)? icon = null;
        bool? online = null;

        entry.Refresh = Update;
        Update();
        return row;

        void Update()
        {
            var nextIcon = (device.ModelImage, device.ModelIcon);
            if (icon != nextIcon)
            {
                icon = nextIcon;
                if (Photo(device) is { } photo) panel.Child = new Image { Source = photo, Margin = new(3) };
                else panel.Child = new PathIcon { Data = Geometry.Parse(nextIcon.ModelIcon), Width = 20, Height = 20, Foreground = Color("#235FD9") };
            }
            title.Text = device.Name;
            model.Text = device.ModelLabel;
            model.IsVisible = device.ShowModelInList;
            connection.Text = device.ListConnection;
            firmware.Text = device.AvailableFirmwareLabel;
            firmware.IsVisible = firmware.Text is not null;
            if (dot.Background is null || online != device.Online)
            {
                online = device.Online;
                dot.Background = Color(online == true ? "#18A47F" : online == false ? "#D16673" : "#A7B8CF");
                row.Opacity = device.IsOffline ? .65 : 1;
            }
        }
    }
    private Bitmap? Photo(ShellyDevice device)
    {
        var path = device.ModelImage;
        if (path is null) return null;
        var file = path[(path.LastIndexOf('/') + 1)..];
        if (photos.TryGetValue(file, out var savedPhoto)) return savedPhoto;
        var uri = new Uri($"avares://ShellyDesk/Assets/Devices/{file}");
        if (!AssetLoader.Exists(uri)) return null;
        using var stream = AssetLoader.Open(uri);
        return photos[file] = new Bitmap(stream);
    }

    private async void SelectDevice(object? sender, SelectionChangedEventArgs e)
    {
        if (rendering || Devices.SelectedItem is not DeviceListEntry { Device: { } device }) return;
        selected = device;
        state = samples.GetValueOrDefault(device);
        page = "device";
        RefreshWorkspace();
        if (demo) return;
        if (busy) pendingDeviceRefresh = true;
        else await RefreshCurrent();
    }

    private void FilterDevices(object? sender, TextChangedEventArgs e) => RefreshList();
    private async Task RefreshCurrent()
    {
        if (selected is not { CanControl: true } device || demo) return;
        await Run(async token =>
        {
            try { await WithDeviceLogin(device, () => ReadDevice(device, token, true)); }
            catch (Exception ex) when (!device.IsCloud && !token.IsCancellationRequested &&
                ex is HttpRequestException { StatusCode: null } or OperationCanceledException or BluetoothTransportException)
            {
                device.Online = false;
                if (selected == device) RenderHero();
                RefreshList();
                RefreshLiveDevice(device);
                throw;
            }
        }, message: "Čitam identitet i stanje uređaja…", lockDeviceList: false, issueDevice: device);
    }

    private async Task ReadDevice(ShellyDevice device, CancellationToken token, bool identify, bool reportStatus = true)
    {
        var oldChannels = device.Channels(samples.GetValueOrDefault(device));
        if (identify && !device.IsCloud)
        {
            if (device.IsBluetooth) await device.IdentifyAsync(token);
            else await VerifyLanDevice(device, token);
            await device.ReadNameAsync(token);
            await device.ReadCapabilitiesAsync(token);
            try { await device.ReadCloudSettingAsync(token); }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or DeskOperationException) { }
        }
        else if (device.NeedsIpv4Recovery) await RequireLanIpv4(device, token);
        if (await device.StatusAsync(token) is not JsonObject report)
            throw new DeskOperationException(Lang.T("Uređaj nije vratio status."));
        samples[device] = report;
        ObserveMonitoring(device, report);
        if (!device.IsCloud)
        {
            activity.ObserveFirmware(device.SceneKey, device.Name, device.Info?.Firmware, DateTimeOffset.UtcNow);
            foreach (var channel in device.Channels(report).Where(item => item.Kind == "switch" && item.On.HasValue))
                activity.ObserveRelay(device.SceneKey, device.Name, channel.Id, channel.On!.Value,
                    report.At($"switch:{channel.Id}").Str("source"), DateTimeOffset.UtcNow);
        }
        if (selected == device)
        {
            state = report;
            if (identify || !oldChannels.Select(item => (item.Kind, item.Id)).SequenceEqual(
                    device.Channels(report).Select(item => (item.Kind, item.Id))))
            {
                RenderHero();
                RenderNavigation();
            }
            if (reportStatus && page is "diagnostics" or "power") RenderPage();
        }
        RefreshLiveDevice(device);
        RefreshList();
        Save();
        if (reportStatus) Status(Lang.F($"Stanje osveženo · {device.Name} · {DateTime.Now:HH:mm:ss}"));
    }

    private async Task WithDeviceLogin(ShellyDevice device, Func<Task> command)
    {
        try { await command(); }
        catch (LoginException)
        {
            var user = new TextBox { Text = device.Credential?.UserName ?? "admin", PlaceholderText = Lang.T("Korisničko ime") };
            var password = new TextBox { PasswordChar = '●', PlaceholderText = Lang.T("Lozinka uređaja") };
            var credentials = new StackPanel { Spacing = 8, Children = { user, password } };
            if (!await Confirm(device.Name, credentials, Lang.T("Prijavi se"))) return;
            if (string.IsNullOrEmpty(password.Text) || string.IsNullOrWhiteSpace(user.Text)) return;
            device.Credential = new NetworkCredential(user.Text.Trim(), password.Text);
            password.Text = "";
            try { await command(); }
            catch (LoginException) { device.Credential = null; throw; }
        }
    }

    private async void ScanLan(object? sender, RoutedEventArgs e) => await Scan(async token =>
    {
        var found = await Discovery.ScanAsync(token);
        if (found.Length > 0) return found;
        var peer = devices.FirstOrDefault(item => !item.IsCloud && !item.IsBluetooth && item.Online == true && item.Info?.Generation > 1);
        return peer is null ? [] : await Discovery.ScanThroughPeerAsync(peer, token);
    });
    private async void ScanBluetooth(object? sender, RoutedEventArgs e) => await Scan(Bluetooth.ScanAsync);

    private Task Scan(Func<CancellationToken, Task<ShellyDevice[]>> discover)
    {
        if (demo) return Task.CompletedTask;
        return Run(async token =>
        {
            var found = await discover(token);
            if (found.Length == 0)
            {
                Status(Lang.F($"Pronađeno uređaja: {0}"));
                return;
            }
            var newDevices = found.Where(candidate => !devices.Any(item => item.TransportKey == candidate.TransportKey &&
                (string.Equals(item.Address, candidate.Address, StringComparison.OrdinalIgnoreCase) || item.SceneKey == candidate.SceneKey))).ToHashSet();
            foreach (var device in found)
            {
                var added = AddDevice(device);
                if (newDevices.Contains(device) && added.NeedsName && !added.IsBluetooth)
                    await OfferName(added, token);
            }
            Save();
            RefreshWorkspace();
            Status(Lang.F($"Pronađeno uređaja: {found.Length}"));
        }, message: "Tražim uređaje…");
    }

    private ShellyDevice AddDevice(ShellyDevice candidate)
    {
        var existing = devices.FirstOrDefault(item => item.TransportKey == candidate.TransportKey &&
            (string.Equals(item.Address, candidate.Address, StringComparison.OrdinalIgnoreCase) ||
             (candidate.Info is { } info && string.Equals(info.Mac, item.Info?.Mac, StringComparison.OrdinalIgnoreCase))));
        if (existing is null) { devices.Add(candidate); return candidate; }
        if (existing.NeedsIpv4Recovery && existing.TryRecoverLanAddress(candidate)) return existing;
        if (existing.Address == candidate.Address)
        {
            existing.ApplyDiscoveryInfo(candidate);
            if (candidate.Online.HasValue) existing.Online = candidate.Online;
            return existing;
        }
        candidate.Credential ??= existing.Credential;
        candidate.SetFavorite(existing.Favorite);
        devices[devices.IndexOf(existing)] = candidate;
        if (selected == existing) { selected = candidate; state = null; }
        return candidate;
    }

    private async void AddAddress(object? sender, RoutedEventArgs e)
    {
        if (demo || string.IsNullOrWhiteSpace(NewAddress.Text)) return;
        await Run(async token =>
        {
            var device = new ShellyDevice(ShellyDevice.NormalizeIpv4Endpoint(NewAddress.Text!).AbsoluteUri);
            await device.IdentifyAsync(token);
            selected = AddDevice(device);
            state = null;
            page = "device";
            NewAddress.Clear();
            Save();
            RefreshWorkspace();
            await WithDeviceLogin(selected, () => ReadDevice(selected, token, true));
            if (selected.NeedsName) await OfferName(selected, token);
        });
    }

    private async Task OfferName(ShellyDevice device, CancellationToken token)
    {
        var name = new TextBox { PlaceholderText = Lang.T("Ime Shelly uređaja"), MaxLength = 64 };
        if (await Confirm(device.ModelLabel, name, Lang.T("Sačuvaj")) && !string.IsNullOrWhiteSpace(name.Text))
            await WithDeviceLogin(device, async () =>
            {
                var previous = device.Info?.AssignedName;
                await device.SetDeviceNameAsync(name.Text.Trim(), token);
                TrackSettings(device, Lang.T("Podešavanje"), ("Ime Shelly uređaja", previous, device.Info?.AssignedName));
                Save();
                RefreshWorkspace();
            });
    }
    private void ChangeLanguage(object? sender, SelectionChangedEventArgs e)
    {
        if (rendering || busy || LanguagePicker.SelectedIndex < 0 || !IsVisible) return;
        var language = AvaloniaApp.Languages[LanguagePicker.SelectedIndex].Code;
        try { if (!demo) Lang.Save(language, AvaloniaApp.Preference); else return; }
        catch (Exception ex) { Status(DeskErrors.Describe(ex), true); return; }
        if (Application.Current?.ApplicationLifetime is not global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop) return;
        var next = new DeskWindow { WindowState = WindowState };
        desktop.MainWindow = next;
        next.Show();
        Close();
    }
}
