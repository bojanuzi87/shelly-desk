using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private sealed record Choice(string Key, string Label)
    {
        public override string ToString() => Lang.T(Label);
    }

    private static ComboBox Options(IEnumerable<Choice> choices, string? current = null)
    {
        var items = choices.ToArray();
        return new ComboBox { ItemsSource = items, SelectedItem = items.FirstOrDefault(item => item.Key == current) ?? items.FirstOrDefault(), MinWidth = 160 };
    }
    private static string? Value(ComboBox options) => (options.SelectedItem as Choice)?.Key;
    private static ToggleSwitch Switch(bool value) =>
        new() { IsChecked = value, OnContent = Lang.T("Uključeno"), OffContent = Lang.T("Isključeno") };

    private void RenderWifi()
    {
        if (selected is not { } device) return;
        var panel = Card("Wi‑Fi", device.Wifi?.HasIp == true ? $"{device.Wifi.Ssid} · {device.Wifi.Ip}" : null);
        var networks = new ListBox { MaxHeight = 250 };
        var ssid = new TextBox { PlaceholderText = "SSID" };
        var password = new TextBox { PlaceholderText = Lang.T("Lozinka"), PasswordChar = '●' };
        networks.SelectionChanged += (_, _) =>
        {
            if (networks.SelectedItem is ListBoxItem { Tag: WifiNetwork network }) ssid.Text = network.Ssid;
        };
        panel.Children.Add(Button(Lang.T("Pronađi mreže"), () => _ = Run(async token =>
        {
            WifiNetwork[] found = demo ? [new("Kućna mreža", -52, 4, 6), new("Gosti", -75, 4, 11)] : [];
            if (!demo)
            {
                await VerifyLanDevice(device, token);
                var read = false;
                await WithDeviceLogin(device, async () =>
                {
                    found = await device.ScanWifiAsync(token);
                    read = true;
                });
                if (!read) return;
            }
            networks.ItemsSource = found.Select(network =>
            {
                var signal = network.SignalPercent;
                var strength = Row();
                strength.Children.Add(new ProgressBar
                {
                    Width = 75, Height = 7, Value = signal ?? 0,
                    VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
                    Foreground = WifiSignalColor(signal ?? 0)
                });
                strength.Children.Add(Text(network.SignalPercentLabel, 13));
                ToolTip.SetTip(strength, network.Signal);
                var line = WifiRow(new TextBlock { Text = network.Ssid, TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis },
                    strength, Text(network.Channel?.ToString() ?? "—", 13), Text(network.Security, 13));
                return new ListBoxItem { Content = line, Tag = network };
            }).ToArray();
            Status(Lang.F($"Pronađeno Wi‑Fi mreža: {found.Length}"));
        }, message: "Tražim Wi‑Fi mreže…", issueDevice: device), "primary"));
        panel.Children.Add(WifiRow(Text(Lang.T("Mreža (SSID)"), 12, "eyebrow"),
            Text(Lang.T("Jačina signala"), 12, "eyebrow"), Text(Lang.T("Kanal"), 12, "eyebrow"),
            Text(Lang.T("Zaštita"), 12, "eyebrow")));
        panel.Children.Add(networks);
        panel.Children.Add(ssid);
        panel.Children.Add(password);
        panel.Children.Add(Button(Lang.T("Sačuvaj i poveži"), () => _ = Run(token => WithDeviceLogin(device, async () =>
        {
            if (demo) return;
            var target = ssid.Text?.Trim() ?? "";
            var secret = password.Text ?? "";
            ShellyDevice.ValidateWifi(target, secret, (networks.SelectedItem as ListBoxItem)?.Tag as WifiNetwork);
            await VerifyLanDevice(device, token);
            var oldSsid = device.Wifi?.Ssid;
            await device.SetWifiAsync(target, secret, token);
            password.Text = "";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(24));
            try
            {
                while (true)
                {
                    try
                    {
                        var link = await device.ReadWifiAsync(timeout.Token);
                        if (link.Matches(target))
                        {
                            TrackSettings(device, "Wi‑Fi", ("Mreža (SSID)", oldSsid, link.Ssid));
                            if (device.IsBluetooth && await device.FindWifiLanAsync(link, timeout.Token) is { } local)
                            {
                                selected = AddDevice(local);
                                filter = "lan";
                                state = null;
                                page = "device";
                                Save();
                                RefreshWorkspace();
                                if (selected.Online == true)
                                    await ReadDevice(selected, timeout.Token, false);
                            }
                            Save();
                            RefreshWorkspace();
                            Status($"{Lang.T("Povezan")} · {link.Ip}");
                            return;
                        }
                    }
                    catch (HttpRequestException) { }
                    await Task.Delay(1500, timeout.Token);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                Status(Lang.T("Uređaj još nije potvrdio vezu sa izabranom Wi‑Fi mrežom."), true);
            }
        }), issueDevice: device), "primary"));
        var settings = Card("Ime Shelly uređaja");
        var name = new TextBox { Text = device.Info?.AssignedName, MaxLength = 64 };
        settings.Children.Add(name);
        settings.Children.Add(Button(Lang.T("Sačuvaj ime"), () => _ = Run(token => WithDeviceLogin(device, async () =>
        {
            if (demo || string.IsNullOrWhiteSpace(name.Text)) return;
            var previous = device.Info?.AssignedName;
            await device.SetDeviceNameAsync(name.Text.Trim(), token);
            TrackSettings(device, Lang.T("Podešavanje"), ("Ime Shelly uređaja", previous, device.Info?.AssignedName));
            Save();
            RenderHero();
            RefreshList();
        }), issueDevice: device)));
    }

    private static Grid WifiRow(params Control[] cells)
    {
        var row = new Grid { ColumnDefinitions = new("*,145,55,115"), ColumnSpacing = 8, Margin = new(6, 1) };
        for (int index = 0; index < cells.Length; index++)
        {
            Grid.SetColumn(cells[index], index);
            row.Children.Add(cells[index]);
        }
        return row;
    }

    private static global::Avalonia.Media.IBrush WifiSignalColor(int signal)
    {
        var hue = Math.Clamp(signal, 0, 100) * 1.2;
        return new global::Avalonia.Media.SolidColorBrush(new global::Avalonia.Media.HsvColor(1, hue, .82, .72).ToRgb());
    }
    private void RenderInputs()
    {
        if (selected is not { } device) return;
        var channels = device.Channels(state);
        var panel = Card("Podešavanje fizičkog ulaza");
        var inputs = Options(channels.Where(item => item.Kind == "input").Select(item => new Choice(item.Id.ToString(), item.Name)));
        var editor = new StackPanel { Spacing = 9 };
        panel.Children.Add(inputs);
        panel.Children.Add(Button(Lang.T("Osveži"), () => _ = LoadInput()));
        panel.Children.Add(editor);
        inputs.SelectionChanged += (_, _) => _ = LoadInput();
        _ = LoadInput();

        Task LoadInput() => Run(token => WithDeviceLogin(device, async () =>
        {
            if (!int.TryParse(Value(inputs), out var id)) return;
            var relays = channels.Where(item => item.Kind == "switch").Select(item => item.Id).ToArray();
            var input = demo ? new PhysicalInputSettings("switch", id, relays.Length > 0 ? "follow" : null) { PowerOn = "restore_last" }
                : await device.ReadPhysicalInputAsync(id, relays, token);
            editor.Children.Clear();
            if (!PhysicalInputSettings.IsDigital(input.Type)) return;
            var type = Options([new("switch", "Prekidač"), new("button", "Taster")], input.Type);
            var mode = new ComboBox { MinWidth = 160, IsVisible = input.RelayMode is not null };
            var recovery = new ComboBox { MinWidth = 160, IsVisible = input.PowerOn is not null };
            type.IsEnabled = device.CanEditInputType;
            mode.IsEnabled = recovery.IsEnabled = device.CanUseRpc("Switch.SetConfig");
            void PowerOptions()
            {
                var choices = new List<Choice> { new("restore_last", "Vrati prethodno stanje"), new("off", "Isključen"), new("on", "Uključen") };
                if (PhysicalInputSettings.CanMatchInputOnPowerOn(Value(type) ?? "", Value(mode)))
                    choices.Add(new("match_input", "Prati fizički ulaz"));
                var prior = Value(recovery) ?? input.PowerOn;
                recovery.ItemsSource = choices;
                recovery.SelectedItem = choices.FirstOrDefault(item => item.Key == prior);
            }
            void Modes()
            {
                if (input.RelayMode is null) return;
                var choices = new List<Choice> { new("detached", "Odvojen · ulaz ne upravlja relejem") };
                if (Value(type) == "button") choices.Add(new("momentary", "Promeni stanje pritiskom tastera"));
                else { choices.Add(new("follow", "Prati položaj prekidača")); choices.Add(new("flip", "Promeni stanje pri svakoj promeni prekidača")); }
                if (input.RelayMode is { } original && choices.All(item => item.Key != original) &&
                    (Value(type) == input.Type || PhysicalInputSettings.AllowsMode(Value(type) ?? "", original)))
                    choices.Add(new(original, original));
                var prior = Value(mode) ?? input.RelayMode;
                mode.ItemsSource = choices;
                mode.SelectedItem = choices.FirstOrDefault(item => item.Key == prior);
                PowerOptions();
            }
            Modes();
            type.SelectionChanged += (_, _) => Modes();
            mode.SelectionChanged += (_, _) => PowerOptions();
            editor.Children.Add(Text(Lang.T("Tip ulaza"), 13, "muted")); editor.Children.Add(type);
            if (mode.IsVisible) { editor.Children.Add(Text(Lang.T("Način rada releja"), 13, "muted")); editor.Children.Add(mode); }
            if (recovery.IsVisible) { editor.Children.Add(Text(Lang.T("Posle povratka struje"), 13, "muted")); editor.Children.Add(recovery); }
            editor.Children.Add(Button(Lang.T("Sačuvaj"), () => _ = Run(async inner =>
            {
                var verified = demo ? input with { Type = Value(type), RelayMode = Value(mode), PowerOn = Value(recovery) } :
                    await device.SavePhysicalInputAsync(id, relays, input, Value(type) ?? "", Value(mode), inner, Value(recovery));
                TrackSettings(device, Lang.F($"Ulaz {id + 1}"),
                    ("Tip ulaza", KnownSettingLabel(input.Type), KnownSettingLabel(verified.Type)),
                    ("Način rada releja", KnownSettingLabel(input.RelayMode), KnownSettingLabel(verified.RelayMode)),
                    ("Posle povratka struje", KnownSettingLabel(input.PowerOn), KnownSettingLabel(verified.PowerOn)));
                Status(Lang.T("Podešavanja ulaza su sačuvana."));
                Dispatcher.UIThread.Post(() => _ = LoadInput());
            }, issueDevice: device), "primary"));
        }));
    }

    private void RenderRelaySettings()
    {
        if (selected is not { } device) return;
        var panel = Card("Relej i tajmeri");
        var relays = Options(device.Channels(state).Where(item => item.Kind == "switch").Select(item => new Choice(item.Id.ToString(), item.Name)));
        var editor = new StackPanel { Spacing = 9 };
        panel.Children.Add(relays);
        panel.Children.Add(Button(Lang.T("Učitaj sa uređaja"), () => _ = LoadRelay()));
        panel.Children.Add(editor);
        relays.SelectionChanged += (_, _) => _ = LoadRelay();
        _ = LoadRelay();

        Task LoadRelay() => Run(token => WithDeviceLogin(device, async () =>
        {
            if (!int.TryParse(Value(relays), out var id)) return;
            var legacy = device.Info?.Generation == 1;
            var settings = demo ? new RelaySettings("restore_last", false, 30, true, 120, false, 60, null) : await device.ReadRelaySettingsAsync(id, token);
            var power = new List<Choice> { new("off", "Isključen"), new("on", "Uključen"), new(legacy ? "last" : "restore_last", "Vrati prethodno stanje") };
            if (settings.PowerOn is not null && power.All(item => item.Key != settings.PowerOn))
                power.Add(new(settings.PowerOn, "Prati fizički ulaz"));
            var startup = Options(power, settings.PowerOn);
            var autoOn = Switch(settings.AutoOn);
            var autoOff = Switch(settings.AutoOff);
            var onDelay = Seconds(settings.AutoOnDelay);
            var offDelay = Seconds(settings.AutoOffDelay);
            editor.Children.Clear();
            editor.Children.Add(Text(Lang.T("Posle povratka struje"), 14, "heading"));
            editor.Children.Add(startup);
            var restoreDelay = Switch(settings.RestoreDelayEnabled == true);
            var delay = Seconds(settings.RestoreDelay ?? 0);
            if (settings.RestoreDelayEnabled.HasValue)
                editor.Children.Add(TimerRow("Odloži primenu stanja", restoreDelay, delay));
            editor.Children.Add(Button(Lang.T("Sačuvaj"), () => _ = Run(async inner =>
            {
                var previous = demo ? settings : await device.ReadRelaySettingsAsync(id, inner);
                bool? delayed = previous.RestoreDelayEnabled.HasValue ? restoreDelay.IsChecked : null;
                double? seconds = delayed.HasValue ? ReadSeconds(delay) : null;
                var start = Value(startup)!;
                if (!demo) await device.SaveRelayPowerAsync(id, start, delayed, seconds, inner);
                var verified = demo ? previous with { PowerOn = start, RestoreDelayEnabled = delayed, RestoreDelay = seconds } :
                    await device.ReadRelaySettingsAsync(id, inner);
                TrackSettings(device, Lang.F($"Relej {id + 1}"),
                    ("Posle povratka struje", KnownSettingLabel(previous.PowerOn), KnownSettingLabel(verified.PowerOn)),
                    ("Odloži primenu stanja", SettingTime(previous.RestoreDelayEnabled, previous.RestoreDelay),
                        SettingTime(verified.RestoreDelayEnabled, verified.RestoreDelay)));
                Status(Lang.T("Stanje releja posle povratka struje sačuvano je na uređaju."));
            }, issueDevice: device)));
            editor.Children.Add(TimerRow("Automatsko uključivanje", autoOn, onDelay));
            editor.Children.Add(TimerRow("Automatsko isključivanje", autoOff, offDelay));
            editor.Children.Add(Button(Lang.T("Sačuvaj automatske tajmere"), () => _ = Run(async inner =>
            {
                var on = ReadSeconds(onDelay); var off = ReadSeconds(offDelay);
                if ((autoOn.IsChecked == true && on <= 0) || (autoOff.IsChecked == true && off <= 0))
                    throw new DeskInputException(Lang.T("Unesi trajanje u sekundama. Uključen automatski tajmer mora imati trajanje veće od nule."));
                var previous = demo ? settings : await device.ReadRelaySettingsAsync(id, inner);
                var turnOn = autoOn.IsChecked == true;
                var turnOff = autoOff.IsChecked == true;
                if (!demo) await device.SaveRelayAutoAsync(id, turnOn, on, turnOff, off, inner);
                var verified = demo ? previous with { AutoOn = turnOn, AutoOnDelay = on, AutoOff = turnOff, AutoOffDelay = off } :
                    await device.ReadRelaySettingsAsync(id, inner);
                TrackSettings(device, Lang.F($"Relej {id + 1}"),
                    ("Automatsko uključivanje", SettingTime(previous.AutoOn, previous.AutoOnDelay), SettingTime(verified.AutoOn, verified.AutoOnDelay)),
                    ("Automatsko isključivanje", SettingTime(previous.AutoOff, previous.AutoOffDelay), SettingTime(verified.AutoOff, verified.AutoOffDelay)));
                Status(Lang.T("Automatski tajmeri sačuvani su na uređaju."));
            }, issueDevice: device), "primary"));
            var countdown = Text("", 13, "muted");
            var duration = Seconds(30);
            var oneShot = Row();
            oneShot.Children.Add(duration);
            foreach (var action in new[] { true, false })
                oneShot.Children.Add(Button(Lang.T(action ? "Uključi" : "Isključi"), () => _ = Run(async inner =>
                {
                    var seconds = ReadSeconds(duration);
                    if (seconds <= 0) return;
                    if (!demo) await device.StartRelayCountdownAsync(id, action, seconds, inner);
                    await RefreshCountdown(inner);
                })));
            oneShot.Children.Add(Button(Lang.T("Otkaži tajmer"), () => _ = Run(async inner =>
            {
                if (!demo) await device.CancelRelayCountdownAsync(id, inner);
                await RefreshCountdown(inner);
            })));
            editor.Children.Add(Text(Lang.T("Jednokratni tajmer"), 14, "heading"));
            editor.Children.Add(countdown);
            oneShot.Children.Add(Button(Lang.T("Osveži tajmer"), () => _ = Run(RefreshCountdown)));
            editor.Children.Add(oneShot);
            await RefreshCountdown(token);

            async Task RefreshCountdown(CancellationToken inner)
            {
                var current = demo ? new RelayCountdown(true, 23, null) : await device.ReadRelayCountdownAsync(id, inner);
                countdown.Text = current.Seconds > 0
                    ? Lang.F($"Preostalo: {Math.Ceiling(current.Seconds):0} s")
                    : Lang.T("Nema aktivnog jednokratnog tajmera.");
            }
        }));
    }

    private static TextBox Seconds(double value) => new() { Text = value.ToString(CultureInfo.InvariantCulture), Width = 90, PlaceholderText = "s" };
    private static double ReadSeconds(TextBox box) => double.TryParse(box.Text?.Replace(',', '.'), CultureInfo.InvariantCulture, out var value) &&
        double.IsFinite(value) && value >= 0 ? value : throw new DeskInputException(Lang.T("Unesi trajanje radnje veće od nule ili ostavi polje prazno."));
    private static Control TimerRow(string label, ToggleSwitch toggle, TextBox seconds)
    {
        var row = Row();
        row.Children.Add(Text(Lang.T(label)));
        row.Children.Add(toggle);
        row.Children.Add(seconds);
        return row;
    }
}
