using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private void RenderHero()
    {
        HeroActions.Children.Clear();
        HeroImage.Source = selected is null ? null : Photo(selected);
        HeroImage.IsVisible = HeroImage.Source is not null;
        HeroSymbol.IsVisible = !HeroImage.IsVisible;
        HeroSymbol.Data = Geometry.Parse(selected?.ModelIcon ?? "M11,0 L1,14 H9 L7,23 L20,9 H12 L14,0 Z");
        HeroContext.Text = selected?.ConnectionGroup ?? Lang.T("Lokalna mreža");
        HeroTitle.Text = selected?.Name ?? Lang.T("Izaberi Shelly uređaj");
        HeroDetail.Text = selected is { } device
            ? $"{device.ModelLabel}   ·   {device.ListConnection}" + (device.IsOffline ? $"   ·   {Lang.T("Nedostupan")}" : "")
            : Lang.T("Pretraži lokalnu mrežu, pokreni Bluetooth pretragu ili poveži Shelly Cloud nalog.");
        CloudCommand.Content = cloud.Configured ? "Cloud  ✓" : "Shelly Cloud";
        if (selected is not { } target) return;
        HeroActions.Children.Add(Button(Lang.T("Osveži"), () => _ = RefreshCurrent(), "onblue"));
        var favorite = Button(target.Favorite ? "★" : "☆", () =>
        {
            target.SetFavorite(!target.Favorite);
            try { Save(); } catch (Exception ex) { Status(DeskErrors.Describe(ex), true); }
            RefreshWorkspace();
        }, "onblue");
        ToolTip.SetTip(favorite, Lang.T("Omiljeni"));
        HeroActions.Children.Add(favorite);
    }

    private void RenderNavigation()
    {
        Navigation.Children.Clear();
        var channels = selected?.Channels(state) ?? [];
        const string calendar = "M2,4 H5 V1 H7 V4 H17 V1 H19 V4 H22 V23 H2 Z M4,10 V21 H20 V10 Z M7,13 H11 V17 H7 Z";
        AddPage("device", "Pregled", "M2,3 H22 V18 H13 V21 H17 V23 H7 V21 H11 V18 H2 Z M4,5 V16 H20 V5 Z");
        if (selected is { } meter && HasPowerMeter(meter))
            AddPage("power", "Potrošnja", "M2,2 H4 V20 H22 V22 H2 Z M7,12 H10 V18 H7 Z M12,7 H15 V18 H12 Z M17,3 H20 V18 H17 Z");
        if (selected?.CanConfigure == true)
            AddPage("wifi", "Wi‑Fi", "M1,7 A16,16 0 0 1 23,7 L21.5,8.5 A14,14 0 0 0 2.5,8.5 Z M4.5,11 A11,11 0 0 1 19.5,11 L18,12.5 A9,9 0 0 0 6,12.5 Z M8,15 A6,6 0 0 1 16,15 L14.5,16.5 A4,4 0 0 0 9.5,16.5 Z M12,18 A1.5,1.5 0 1 1 11.99,18 Z");
        if (selected?.CanReadInputSettings == true && channels.Any(item => item.Kind == "input"))
            AddPage("input", "Fizički ulazi", "M4,2 H20 V22 H4 Z M6,4 V20 H18 V4 Z M8,7 H16 V17 H8 Z M10,9 V12 H14 V9 Z");
        if (selected?.CanConfigureRelay == true && channels.Any(item => item.Kind == "switch"))
            AddPage("relay", "Relej i tajmeri", "M10,1 H14 V3 H10 Z M12,4 A9,9 0 1 1 11.99,4 Z M12,6 A7,7 0 1 0 12.01,6 Z M11,8 H13 V12 H16 V14 H11 Z");
        if (selected?.CanManageRelaySchedules == true && channels.Any(item => item.Kind == "switch"))
            AddPage("schedules", "Rasporedi", calendar);
        if (selected is { } light && channels.Any(light.CanConfigureLighting))
            AddPage("lighting", "Osvetljenje", "M12,1 A7,7 0 0 1 17,13 L15,16 H9 L7,13 A7,7 0 0 1 12,1 Z M12,3 A5,5 0 0 0 8.5,12 L10,14 H14 L15.5,12 A5,5 0 0 0 12,3 Z M9,18 H15 V20 H9 Z M10,21 H14 V23 H10 Z");
        if (selected?.CanControl == true)
            AddPage("firmware", firmwareOffers.Count == 0 ? "Firmver" : Lang.F($"Firmver ({firmwareOffers.Count})"),
                "M3,13 H5 V20 H19 V13 H21 V22 H3 Z M11,2 H13 V12 L17,8 L18.5,9.5 L12,16 L5.5,9.5 L7,8 L11,12 Z");
        if (selected is not null)
            AddPage("diagnostics", "Dijagnostika", "M2,12 H6 L9,5 L13,17 L16,10 H22 V12 H17 L13,22 L9,10 L7,14 H2 Z");
        var sections = new (string Key, string Label, string Icon)[]
        {
            ("home", "Početna tabla", "M1,10 L12,1 L23,10 H20 V22 H14 V15 H10 V22 H4 V10 Z M6,9 V20 H8 V13 H16 V20 H18 V9 L12,4 Z"),
            ("device", "Uređaji", "M2,2 H10 V10 H2 Z M14,2 H22 V10 H14 Z M2,14 H10 V22 H2 Z M14,14 H22 V22 H14 Z"),
            ("scenes", "Scene", "M12,1 L15,8 L23,12 L15,16 L12,23 L8,16 L1,12 L8,8 Z M12,6 L10,10 L6,12 L10,14 L12,18 L14,14 L18,12 L14,10 Z"),
            ("overview", "Pregled rasporeda", calendar),
            ("cloud", "Shelly Cloud", "M6,21 A5,5 0 0 1 4,11 A8,8 0 0 1 19,8 A7,7 0 0 1 19,21 Z"),
            ("log", "Dnevnik", "M3,2 H21 V22 H3 Z M5,4 V20 H19 V4 Z M7,7 H17 V9 H7 Z M7,11 H17 V13 H7 Z M7,15 H14 V17 H7 Z"),
            ("workspace", "Podešavanje", "M10,1 H14 L15,4 L18,5 L21,4 L23,8 L21,10 V14 L23,16 L21,20 L18,19 L15,20 L14,23 H10 L9,20 L6,19 L3,20 L1,16 L3,14 V10 L1,8 L3,4 L6,5 L9,4 Z M12,8 A4,4 0 1 0 12.01,8")
        };
        var section = sections.FirstOrDefault(item => item.Key == page);
        if (section.Key is null && !Navigation.Children.OfType<Button>().Any(item => Equals(item.Tag, page)))
            page = "device";
        var isDevice = section.Key is null || page == "device";
        Hero.IsVisible = isDevice;
        TabBand.IsVisible = isDevice;
        ViewContext.Text = isDevice ? Lang.T("Uređaji") : "Shelly Desk";
        ViewTitle.Text = isDevice ? Lang.T("Upravljanje uređajem") : Lang.T(section.Label);
        Rail.Children.Clear();
        foreach (var item in sections)
        {
            var label = Lang.T(item.Label);
            var button = Button(label, () => SwitchPage(item.Key), "rail");
            button.Content = new PathIcon { Width = 21, Height = 21, Data = Geometry.Parse(item.Icon) };
            AutomationProperties.SetName(button, label);
            ToolTip.SetTip(button, label);
            if (item.Key == (isDevice ? "device" : page)) button.Classes.Add("current");
            Rail.Children.Add(button);
        }

        void AddPage(string key, string label, string icon)
        {
            var caption = Lang.T(label);
            var button = Button(caption, () => SwitchPage(key), "nav");
            button.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    new PathIcon { Width = 15, Height = 15, Data = Geometry.Parse(icon), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center }
                }
            };
            AutomationProperties.SetName(button, caption);
            button.Tag = key;
            if (page == key) button.Classes.Add("current");
            Navigation.Children.Add(button);
        }
    }

    private void SwitchPage(string next)
    {
        if (busy) return;
        page = next;
        RenderNavigation();
        RefreshList();
        RenderPage();
        if (next == "home") _ = RefreshFavourites();
    }

    private void RenderPage()
    {
        liveDevicePanels.Clear();
        Surface.Children.Clear();
        switch (page)
        {
            case "home": RenderHome(); break;
            case "power": RenderPowerHistory(); break;
            case "wifi": RenderWifi(); break;
            case "input": RenderInputs(); break;
            case "relay": RenderRelaySettings(); break;
            case "schedules": RenderSchedules(); break;
            case "firmware": RenderFirmware(); break;
            case "diagnostics": RenderDiagnostics(); break;
            case "cloud": RenderCloud(); break;
            case "scenes": RenderScenes(); break;
            case "log": RenderLog(); break;
            case "lighting": RenderLighting(); break;
            case "overview": RenderScheduleOverview(); break;
            case "workspace": RenderWorkspaceSettings(); break;
            default: RenderDevice(); break;
        }
    }

    private void RenderDevice()
    {
        if (selected is not { } device)
        {
            var empty = Card("Izaberi Shelly uređaj", "Pretraži lokalnu mrežu, pokreni Bluetooth pretragu ili poveži Shelly Cloud nalog.");
            empty.Children.Add(Button(Lang.T("Pretraži lokalnu mrežu"), () => _ = Scan(Discovery.ScanAsync), "primary"));
            return;
        }
        var metadata = new UniformGrid { Columns = 3 };
        metadata.Children.Add(Metric("Veza", device.ConnectionGroup));
        metadata.Children.Add(Metric("Firmver", device.Info?.Firmware ?? "—", out var firmwareValue));
        metadata.Children.Add(Metric("Status", DeviceAvailability(device), out var statusValue));
        Surface.Children.Add(metadata);
        var wide = Bounds.Width >= 1180;
        var dashboard = new Grid
        {
            ColumnDefinitions = new(wide ? "*,294" : "*"),
            RowDefinitions = new(wide ? "Auto" : "Auto,Auto"),
            ColumnSpacing = 12, RowSpacing = 12
        };
        Surface.Children.Add(dashboard);
        var main = new StackPanel { Spacing = 12 };
        var side = new StackPanel { Spacing = 12 };
        Grid.SetColumn(side, wide ? 1 : 0);
        Grid.SetRow(side, wide ? 0 : 1);
        dashboard.Children.Add(main);
        dashboard.Children.Add(side);
        var controls = Card("Kontrole", target: main);
        var channelRows = new StackPanel { Spacing = 8 };
        controls.Children.Add(channelRows);
        var refreshChannels = BindChannels(device, channelRows, _ => true);
        var identityState = DeviceIdentity(device);
        RenderDeviceIdentity(device, side);
        liveDevicePanels[device] = () =>
        {
            refreshChannels();
            firmwareValue.Text = device.Info?.Firmware ?? "—";
            statusValue.Text = DeviceAvailability(device);
            var nextIdentity = DeviceIdentity(device);
            if (nextIdentity == identityState) return;
            identityState = nextIdentity;
            side.Children.Clear();
            RenderDeviceIdentity(device, side);
        };
    }

    private static string DeviceAvailability(ShellyDevice device) =>
        device.Online switch { true => Lang.T("Dostupan"), false => Lang.T("Nedostupan"), _ => "—" };

    private static (DeviceInfo?, string, WifiConnection?, bool?, bool?, bool?, bool) DeviceIdentity(ShellyDevice device) =>
        (device.Info, device.ListConnection, device.Wifi, device.CloudConnected, device.CloudEnabled, device.RestartRequired, device.IsOffline);

    private void RenderDeviceIdentity(ShellyDevice device, Panel side)
    {
        var identity = Card("Identitet uređaja", target: side);
        identity.Children.Add(Text(device.ModelLabel, 16));
        if (device.Info is { } info)
        {
            identity.Children.Add(Text($"ID  ·  {info.Id}", 12, "muted"));
            identity.Children.Add(Text($"MAC  ·  {info.Mac}", 12, "muted"));
        }
        if (device.LocalWebAddress is { } web)
        {
            var link = Button(device.ListConnection, () => OpenBrowser(web.AbsoluteUri), "quiet");
            link.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 7,
                Children = { Text(device.ListConnection), new PathIcon { Width = 12, Height = 12, Data = Geometry.Parse("M2,2 H9 V4 H4 V16 H16 V11 H18 V18 H2 Z M11,2 H18 V9 H16 V5.4 L8,13.4 L6.6,12 L14.6,4 H11 Z") } }
            };
            AutomationProperties.SetName(link, device.ListConnection);
            ToolTip.SetTip(link, Lang.T("Otvori uređaj u pregledaču"));
            identity.Children.Add(link);
        }
        if (device.CloudConnected.HasValue || device.CloudEnabled.HasValue)
            identity.Children.Add(Text(Lang.T(device.CloudConnected == true ? "Povezan sa Cloud-om" :
                device.CloudEnabled == true ? "Cloud je uključen na uređaju" : "Cloud je isključen na uređaju"), 13, "muted"));
        if (!device.IsCloud && !device.IsBluetooth && !device.IsOffline && device.Info?.Generation >= 1)
            identity.Children.Add(Button(Lang.T("Dodaj na Shelly Cloud"), () => _ = Run(token => GuideCloudSetup(device, token)), "primary"));
        if (device.Wifi is { HasIp: true } wifi)
            identity.Children.Add(Text($"{wifi.Ssid} · {wifi.Ip}" + (wifi.Rssi is int rssi ? $" · {rssi} dBm" : ""), 13, "muted"));
        if (device.IsBluetooth)
            identity.Children.Add(Button(Lang.T("Upari uređaj"), () => _ = Run(async token =>
            {
                if (demo) return;
                await Bluetooth.PairAsync(device.Address, token);
                Status(Lang.T("Bluetooth uređaj je uparen."));
            })));
        if (device.RestartRequired == true && device.CanConfigure && !device.IsOffline)
            identity.Children.Add(Button(Lang.T("Potreban je restart"), () => _ = Run(async token =>
            {
                if (!demo && await Confirm(device.Name, Text(Lang.T("Ponovo pokreni uređaj")), Lang.T("Nastavi")))
                    await WithDeviceLogin(device, async () => { await device.RebootAsync(token); });
            })));
        if (device.CanControl)
            AddDeviceAlerts(identity, device);
        identity.Children.Add(Button(Lang.T("Ukloni sa liste"), () => _ = Run(_ => RemoveDevice(device)), "quiet"));
    }
    private async Task RemoveDevice(ShellyDevice device)
    {
        if (!await Confirm(device.Name, Text(Lang.T("Ukloni sa liste")), Lang.T("Ukloni"))) return;
        if (device.IsCloud)
            saved = saved with { HiddenCloudDevices = (saved.HiddenCloudDevices ?? []).Append(device.Address).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() };
        devices.Remove(device);
        samples.Remove(device);
        firmwareOffers.Remove(device);
        firmwareChecks.Remove(device);
        selected = devices.FirstOrDefault();
        state = selected is null ? null : samples.GetValueOrDefault(selected);
        Save();
        RefreshWorkspace();
    }

    private readonly Dictionary<ShellyDevice, Action> liveDevicePanels = [];

    private void RefreshLiveDevice(ShellyDevice device)
    {
        if (liveDevicePanels.TryGetValue(device, out var refresh)) refresh();
    }

    private Action BindChannels(ShellyDevice device, StackPanel host, Func<Channel, bool> include)
    {
        var rows = new Dictionary<(string Kind, int Id), (Control View, Action<Channel> Update)>();
        var empty = Text("", 13, "muted");
        Refresh();
        return Refresh;

        void Refresh()
        {
            var channels = device.Channels(samples.GetValueOrDefault(device)).Where(include).ToArray();
            var keys = channels.Select(channel => (channel.Kind, channel.Id)).ToHashSet();
            foreach (var key in rows.Keys.Where(key => !keys.Contains(key)).ToArray())
            {
                host.Children.Remove(rows[key].View);
                rows.Remove(key);
            }
            if (channels.Length == 0)
            {
                empty.Text = Lang.T(device.IsOffline ? "Uređaj trenutno nije dostupan." :
                    "Dostupan je odgovor uređaja u tabu Dijagnostika.");
                if (host.Children.Count == 0) host.Children.Add(empty);
                return;
            }
            host.Children.Remove(empty);
            for (var index = 0; index < channels.Length; index++)
            {
                var channel = channels[index];
                var key = (channel.Kind, channel.Id);
                if (!rows.TryGetValue(key, out var row))
                {
                    row = ChannelControl(device, channel);
                    rows.Add(key, row);
                    host.Children.Insert(index, row.View);
                }
                else
                {
                    if (host.Children.IndexOf(row.View) != index)
                    {
                        host.Children.Remove(row.View);
                        host.Children.Insert(index, row.View);
                    }
                    row.Update(channel);
                }
            }
        }
    }

    private (Control View, Action<Channel> Update) ChannelControl(ShellyDevice device, Channel channel)
    {
        var body = new Grid { ColumnDefinitions = new("40,*,Auto"), ColumnSpacing = 13 };
        var icon = new Border { Width = 38, Height = 38, CornerRadius = new(10), Background = Color("#DDE9FF"),
            Child = new PathIcon { Width = 17, Height = 17, Foreground = Color("#235FD9"),
                Data = Geometry.Parse(DeviceModels.IconPath(channel.Kind == "switch" ? "relay" : channel.Kind)) } };
        body.Children.Add(icon);
        var text = new StackPanel { Spacing = 3 };
        var headline = Text(channel.Name, 16); headline.FontWeight = FontWeight.SemiBold;
        var details = Text(channel.Details, 13, "muted");
        text.Children.Add(headline);
        text.Children.Add(details);
        Grid.SetColumn(text, 1); body.Children.Add(text);
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(commands, 2); body.Children.Add(commands);
        ToggleSwitch? toggle = null;
        Slider? slider = null;
        WrapPanel? sliderRow = null;
        var current = channel;
        var synchronizing = false;
        var sending = false;
        int? lastSliderReading = null;

        if (channel.Kind is "switch" or "light" or "rgb" or "rgbw")
        {
            toggle = new ToggleSwitch { OnContent = Lang.T("Uključeno"), OffContent = Lang.T("Isključeno") };
            AutomationProperties.SetName(toggle, channel.Name);
            toggle.IsCheckedChanged += async (_, _) =>
            {
                if (synchronizing || toggle.IsChecked is not bool desired || desired == current.On) return;
                if (!busy && !sending && !device.IsOffline)
                {
                    sending = true;
                    toggle.IsEnabled = false;
                    try
                    {
                        if (demo)
                        {
                            samples[device][$"{current.Kind}:{current.Id}"]!["output"] = desired;
                            if (current.Kind == "switch")
                                activity.ObserveRelay(device.SceneKey, device.Name, current.Id, desired, "shellydesk", DateTimeOffset.UtcNow);
                            RefreshLiveDevice(device);
                        }
                        else await Run(token => WithDeviceLogin(device, async () =>
                        {
                            await device.ControlAsync(current, desired ? "on" : "off", null, token);
                            await ReadDevice(device, token, false);
                        }), message: "Šaljem komandu…", lockDeviceList: false);
                    }
                    finally { sending = false; }
                }
                Update(current);
            };
            commands.Children.Add(toggle);
        }
        if (channel.Kind == "cover")
            foreach (var (label, action) in new[] { ("Otvori", "open"), ("Zaustavi", "stop"), ("Zatvori", "close") })
                commands.Children.Add(Button(Lang.T(label), () => _ = SetChannel(device, current, action, null)));
        if (channel.Kind is "light" or "rgb" or "rgbw" or "cover")
        {
            sliderRow = Row();
            slider = new Slider { Minimum = 0, Maximum = 100, Width = 118 };
            sliderRow.Children.Add(slider);
            sliderRow.Children.Add(Button(Lang.T("Primeni"), () => _ = SetChannel(device, current, "level", (int)slider.Value)));
            text.Children.Add(sliderRow);
        }

        Update(channel);
        return (new Border { Background = Color("#F5F8FE"), CornerRadius = new(12), Padding = new(13), Child = body }, Update);

        void Update(Channel next)
        {
            current = next;
            headline.Text = next.Name;
            details.Text = next.Details;
            var available = device.CanControl && !device.IsOffline;
            commands.IsEnabled = available;
            if (toggle is not null)
            {
                synchronizing = true;
                try
                {
                    toggle.IsEnabled = available && next.On.HasValue && !sending;
                    if (next.On is bool on) toggle.IsChecked = on;
                }
                finally { synchronizing = false; }
            }
            if (slider is not null && sliderRow is not null)
            {
                sliderRow.IsVisible = next.Level.HasValue;
                sliderRow.IsEnabled = available;
                if (next.Level is int level && (lastSliderReading is null || slider.Value == lastSliderReading.Value || slider.Value == level))
                {
                    slider.Value = level;
                    lastSliderReading = level;
                }
            }
        }
    }
    private Task SetChannel(ShellyDevice device, Channel channel, string action, int? value)
    {
        if (!device.CanControl || device.IsOffline) return Task.CompletedTask;
        if (demo)
        {
            if (value.HasValue && channel.LevelParameter is { } parameter) samples[device][$"{channel.Kind}:{channel.Id}"]![parameter] = value.Value;
            RenderPage();
            return Task.CompletedTask;
        }
        return Run(token => WithDeviceLogin(device, async () =>
        {
            await device.ControlAsync(channel, action, value, token);
            await ReadDevice(device, token, false);
            RefreshLiveDevice(device);
        }));
    }

    private static Border Metric(string label, string value) => Metric(label, value, out _);

    private static Border Metric(string label, string value, out TextBlock amount)
    {
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(Text(Lang.T(label), 13, "muted"));
        amount = Text(value, 20); amount.FontWeight = FontWeight.SemiBold;
        body.Children.Add(amount);
        return new Border { Classes = { "card" }, Margin = new(0, 0, 7, 0), Child = body };
    }

    private void RenderDiagnostics()
    {
        var details = Card("Dijagnostika veze");
        if (selected is not { } device) return;
        details.Children.Add(Button(Lang.T("Dijagnostički izveštaj"), () => _ = Run(token => ExportDeviceReport(device, token)), "primary"));
        details.Children.Add(Button(Lang.T("Proveri vezu"), () => _ = Run(async token =>
        {
            if (demo) return;
            if (device.IsCloud) await ReadDevice(device, token, false);
            else
            {
                var check = await device.ProbeAvailabilityAsync(token);
                if (check.Available is not null) device.Online = check.Available;
                device.LastCheckReason = check.Reason;
                Save();
                RefreshList();
                RenderHero();
                Status(check.Available == true ? Lang.T("Dostupan") : Lang.T("Nedostupan"), check.Available == false);
            }
        }, issueDevice: device)));
        RenderNativeBackup(device);
        var stats = device.SystemStatus ?? SystemDiagnostics.FromStatus(state);
        var row = Row();
        row.Children.Add(Metric("Vreme rada od pokretanja", stats?.Uptime?.ToString("c") ?? "—"));
        row.Children.Add(Metric("Slobodan RAM", Capacity(stats?.FreeRam, stats?.TotalRam)));
        row.Children.Add(Metric("Slobodan prostor", Capacity(stats?.FreeStorage, stats?.TotalStorage)));
        details.Children.Add(row);
        if (device.Wifi is { HasIp: true } wifi)
        {
            details.Children.Add(Text($"{wifi.Ssid} · {wifi.Ip}" + (wifi.Rssi is int rssi ? $" · {rssi} dBm · {Lang.T(rssi >= -60 ? "Jak signal" : rssi >= -74 ? "Dobar signal" : "Slab signal")}" : "")));
        }
        else if (device.Wifi is { } link)
        {
            details.Children.Add(Text(Lang.T(link.ClientEnabled == false || link.Phase == "disabled" ? "Wi‑Fi je isključen." :
                link.Phase == "connecting" ? "Uređaj se povezuje na Wi‑Fi…" : "Wi‑Fi nema dodeljenu IP adresu.")));
        }
        details.Children.Add(Text($"{device.Info?.Id}   ·   {device.Info?.Mac}", 13, "muted"));
        if (state is not null)
            Card("Odgovor sa statusom uređaja").Children.Add(new TextBox
            {
                Text = state.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), IsReadOnly = true,
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 340
            });
        static string Capacity(long? free, long? total) => free is null ? "—" : $"{free / 1024d:N0} / {total / 1024d:N0} KiB";
    }

    private void RenderLog()
    {
        var log = Card("Dnevnik releja");
        if (activity.Relays.Count == 0) log.Children.Add(Text(Lang.T("Još nema zabeleženih promena releja."), 13, "muted"));
        foreach (var entry in activity.Relays.Take(60))
            log.Children.Add(Text($"{entry.When}   ·   {entry.Device}   ·   {entry.Relay}   ·   {entry.State}   ·   {entry.Source}"));
        RenderSettingHistory();
    }

    private void ShowCloud(object? sender, RoutedEventArgs e) => SwitchPage("cloud");
    private async void ShowAbout(object? sender, RoutedEventArgs e) =>
        await Confirm("Shelly Desk", Text($"{typeof(DeskWindow).Assembly.GetName().Version?.ToString(3)} · Avalonia" +
            Environment.NewLine + Lang.T("Kreirao Bojan Uzelac"), 16), Lang.T("U redu"), false);

    private static IBrush Color(string hex) => Brush.Parse(hex);
    private static TextBlock Text(string text, double size = 14, string? style = null)
    {
        var result = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        if (style is not null) result.Classes.Add(style);
        return result;
    }
    private static Button Button(string label, Action click, string? style = null)
    {
        var result = new Button { Content = label };
        if (style is not null) result.Classes.Add(style);
        result.Click += (_, _) => click();
        return result;
    }
    private static WrapPanel Row() => new() { ItemSpacing = 8, LineSpacing = 7 };
    private StackPanel Card(string title, string? description = null, Panel? target = null)
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Text(Lang.T(title), 20, "heading"));
        if (description is not null) body.Children.Add(Text(Lang.T(description), 13, "muted"));
        (target ?? Surface).Children.Add(new Border { Classes = { "card" }, Child = body });
        return body;
    }

    private async Task<bool> Confirm(string title, Control content, string label, bool cancel = true)
    {
        if (WindowState == WindowState.Minimized) BringMainWindow();
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window { Title = "Shelly Desk", Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        if (cancel) footer.Children.Add(Button(Lang.T("Otkaži"), () => dialog.Close(false)));
        footer.Children.Add(Button(label, () => dialog.Close(true), "primary"));
        dialog.Content = new Border { Classes = { "card" }, Child = new StackPanel
        {
            Spacing = 16, Children = { Text(title, 21, "heading"), content, footer }
        } };
        return await dialog.ShowDialog<bool>(this);
    }

    private static void OpenBrowser(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
}
