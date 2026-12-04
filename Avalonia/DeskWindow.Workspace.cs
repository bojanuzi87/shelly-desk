using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private ShellyDevice[] ScheduleDevices() => devices.Where(device =>
        device.CanManageRelaySchedules && !device.IsCloud && !device.IsBluetooth).ToArray();

    private void RenderWorkspaceSettings()
    {
        var settings = Card("Podešavanje");
        var refresh = Switch(saved.AutoRefresh);
        var firmware = Switch(saved.AutoFirmware);
        settings.Children.Add(TimerRow(Lang.T("Automatsko osvežavanje"), refresh, new TextBox { IsVisible = false }));
        settings.Children.Add(TimerRow(Lang.T("Automatska provera firmvera"), firmware, new TextBox { IsVisible = false }));
        settings.Children.Add(Button(Lang.T("Sačuvaj"), () => _ = Run(_ =>
        {
            saved = saved with
            {
                AutoRefresh = refresh.IsChecked == true, AutoRefreshInitialized = true, AutoFirmware = firmware.IsChecked == true
            };
            firmwareChecks.Clear();
            Save();
            Status(Lang.T("Podešavanja su sačuvana."));
            return Task.CompletedTask;
        }), "primary"));

        var notices = Card("Obaveštenja za uređaj", "Obaveštenja se uključuju na kartici pojedinačnog uređaja.");
        notices.Children.Add(Button(Lang.T("Pošalji probno obaveštenje"), () =>
        {
            var message = Lang.T("Shelly Desk obaveštenja su spremna.");
            var sent = TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle &&
                windowsAlerts.Show(handle.Handle, "Shelly Desk", message, false);
            Status(sent ? message : Lang.T("Windows nije prihvatio probno obaveštenje."), !sent);
        }));

        var network = Card("Mreža");
        var tools = Row();
        tools.Children.Add(Button(Lang.T("Bluetooth podešavanja Windowsa"), () => OpenBrowser("ms-settings:bluetooth")));
        tools.Children.Add(Button(Lang.T("Pretraži mrežu preko Shelly-ja"), () =>
        {
            var peer = selected is { IsCloud: false, IsBluetooth: false, IsOffline: false, Info.Generation: > 1 }
                ? selected : devices.FirstOrDefault(item => !item.IsCloud && !item.IsBluetooth && item.Online == true && item.Info?.Generation > 1);
            if (peer is not null) _ = Scan(token => Discovery.ScanThroughPeerAsync(peer, token));
            else Status(Lang.T("Izaberi dostupan lokalni Shelly uređaj."), true);
        }));
        network.Children.Add(tools);
        var backup = Card("Rezervna kopija Shelly Desk-a");
        var actions = Row();
        actions.Children.Add(Button(Lang.T("Izvezi"), () => _ = Run(ExportWorkspace)));
        actions.Children.Add(Button(Lang.T("Uvezi"), () => _ = Run(ImportWorkspace)));
        backup.Children.Add(actions);
    }

    private async Task ExportWorkspace(CancellationToken token)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = Lang.T("Rezervna kopija Shelly Desk-a"),
            SuggestedFileName = "ShellyDesk-backup.json",
            DefaultExtension = "json"
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        var schedules = new List<DeviceScheduleSet>();
        var errors = new List<string>();
        foreach (var device in ScheduleDevices())
        {
            try
            {
                foreach (var set in await device.ReadDeviceSchedulesAsync(token))
                    schedules.Add(set with { Jobs = set.Jobs.Where(job => WorkspaceBackup.IsPortable(set.Generation, job)).ToArray() });
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                errors.Add($"{device.Name}: {DeskErrors.Describe(ex)}");
            }
        }
        new WorkspaceBackup(1, devices.Select(device => device.Snapshot()).ToArray(), scenes.ToArray(), schedules.ToArray()).Save(path);
        Status(errors.Count == 0 ? path : $"{path} · {string.Join(" · ", errors)}", errors.Count > 0);
    }

    private async Task ImportWorkspace(CancellationToken token)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = Lang.T("Rezervna kopija Shelly Desk-a"),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        var backup = WorkspaceBackup.Load(path);
        var from = new ComboBox { ItemsSource = backup.Schedules, PlaceholderText = Lang.T("Rasporedi iz kopije") };
        var targets = ScheduleDevices();
        var to = new ComboBox { ItemsSource = targets, PlaceholderText = Lang.T("Ciljni uređaj") };
        var includeDevices = new CheckBox { Content = Lang.T("Uređaji"), IsChecked = true };
        var includeScenes = new CheckBox { Content = Lang.T("Scene"), IsChecked = true };
        var remap = new CheckBox { Content = Lang.T("Poveži scene sa ciljnim uređajem") };
        var form = new StackPanel { Spacing = 8, Children = { includeDevices, includeScenes, from, to, remap } };
        if (!await Confirm(Lang.T("Rezervna kopija Shelly Desk-a"), form, Lang.T("Uvezi"))) return;
        var source = from.SelectedItem as DeviceScheduleSet;
        var target = to.SelectedItem as ShellyDevice;
        if ((source is null) != (target is null))
            throw new DeskOperationException(Lang.T("Izaberi raspored iz kopije i ciljni uređaj."));
        if (source is not null && target is not null)
        {
            if (source.Generation == 1 != (target.Info?.Generation == 1))
                throw new DeskOperationException(Lang.T("Ciljni uređaj nema odgovarajući relej ili raspored."));
            if (!await Confirm(Lang.T("Vraćanje rasporeda"), Text(Lang.F($"Dodati rasporede iz kopije na „{target.Name}“? Aktivni rasporedi će se izvršavati na uređaju.")), Lang.T("Uvezi"))) return;
        }
        if (includeDevices.IsChecked == true)
            foreach (var row in backup.Devices)
            {
                var item = ShellyDevice.Restore(row, cloud);
                if (!devices.Any(existing => existing.TransportKey == item.TransportKey &&
                    (string.Equals(existing.Address, item.Address, StringComparison.OrdinalIgnoreCase) || existing.SceneKey == item.SceneKey)))
                    AddDevice(item);
            }
        if (includeScenes.IsChecked == true)
            foreach (var scene in backup.Scenes)
                if (!scenes.Any(existing => string.Equals(existing.Name, scene.Name, StringComparison.OrdinalIgnoreCase)))
                    scenes.Add(remap.IsChecked == true && source is not null && target is not null
                        ? scene with { Steps = scene.Steps.Select(step => step.Transport == "lan" && step.DeviceKey == source.DeviceKey
                            ? step with { DeviceKey = target.SceneKey, DeviceName = target.Name } : step).ToArray() }
                        : scene);
        Save();
        RefreshWorkspace();
        if (source is not null && target is not null)
        {
            await WithDeviceLogin(target, async () =>
            {
                var current = (await target.ReadDeviceSchedulesAsync(token)).FirstOrDefault(set => set.LegacyChannel == source.LegacyChannel)
                    ?? throw new DeskOperationException(Lang.T("Ciljni uređaj nema odgovarajući relej ili raspored."));
                if (current.LegacyChannel is int channel)
                {
                    await target.MergeLegacySchedulesAsync(channel, source, token);
                    return;
                }
                var supported = target.Channels(await target.StatusAsync(token)).Where(item => item.Kind == "switch").Select(item => item.Id).ToHashSet();
                foreach (var job in source.Jobs)
                    if (job.Calls.Any(call => !supported.Contains((int)call.At("params").Number("id")!.Value)))
                        throw new DeskOperationException(Lang.T("Ciljni uređaj nema odgovarajući relej ili raspored."));
                foreach (var job in source.Jobs.DistinctBy(Signature).ExceptBy(current.Jobs.Select(Signature), Signature))
                    await target.SaveRelayScheduleAsync(null, job.Enabled, job.Time, job.Calls, token);
            });
        }
        Status(path);

        static string Signature(RelaySchedule job) =>
            $"{job.Enabled}:{job.Time}:{string.Join(',', job.Calls.Select(call => call?.ToJsonString()))}";
    }

    private void RenderScheduleOverview()
    {
        var panel = Card("Pregled rasporeda", "Narednih 7 dana");
        var results = new StackPanel { Spacing = 5 };
        panel.Children.Add(Button(Lang.T("Osveži"), () => _ = Run(async token =>
        {
            results.Children.Clear();
            var now = DateTimeOffset.UtcNow;
            var until = now.AddDays(7);
            var events = new List<ScheduleOccurrence>();
            foreach (var device in ScheduleDevices())
            {
                try
                {
                    foreach (var set in await device.ReadDeviceSchedulesAsync(token))
                        foreach (var job in set.Jobs.Where(job => job.Enabled))
                        {
                            var times = new List<DateTimeOffset>();
                            if (set.Generation == 1)
                            {
                                if (await device.ReadScheduleZoneAsync(token) is { } zone)
                                    times.AddRange(ScheduleOccurrence.WeeklyTimes(job, zone, now, until));
                            }
                            else
                            {
                                var cursor = now.ToUnixTimeSeconds();
                                for (var index = 0; index < 20; index++)
                                {
                                    var response = await device.EvaluateRelayScheduleAsync(job.Time, token, cursor);
                                    if (response.Number("next") is not double next || next <= cursor || next >= until.ToUnixTimeSeconds()) break;
                                    cursor = (long)next;
                                    times.Add(DateTimeOffset.FromUnixTimeSeconds(cursor));
                                }
                            }
                            foreach (var time in times)
                            {
                                if (job.Calls.Count == 0) events.Add(new(device.SceneKey, device.Name, job.Id, null, null, job.Time, time));
                                foreach (var call in job.Calls)
                                {
                                    var id = call.At("params").Number("id");
                                    var action = RelaySchedule.RelayAction(call);
                                    var verb = action == "on" ? Lang.T("Uključi") : action == "off" ? Lang.T("Isključi") : call.Str("method") ?? job.Time;
                                    events.Add(new(device.SceneKey, device.Name, job.Id, id is null ? null : (int)id.Value, action, verb, time));
                                }
                            }
                        }
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    results.Children.Add(Text($"{device.Name} · {DeskErrors.Describe(ex)}", 13, "muted"));
                }
            }
            ScheduleOccurrence.MarkConflicts(events);
            foreach (var row in events.OrderBy(item => item.Time))
                results.Children.Add(Text($"{row.When}   ·   {row.Device}   ·   {row.Description} {row.Warning}"));
            if (events.Count == 0) results.Children.Add(Text(Lang.T("Nema rasporeda."), 13, "muted"));
        }), "primary"));
        panel.Children.Add(results);
    }

    private void RenderLighting()
    {
        if (selected is not { } device) return;
        var panel = Card("Osvetljenje");
        var outputs = device.Channels(state).Where(device.CanConfigureLighting).ToArray();
        var choice = new ComboBox { ItemsSource = outputs.Select(channel => channel.Name).ToArray(), SelectedIndex = 0 };
        var fields = new StackPanel { Spacing = 10 };
        panel.Children.Add(choice);
        panel.Children.Add(Button(Lang.T("Učitaj podešavanja"), () => _ = Run(token => WithDeviceLogin(device, async () =>
        {
            if (choice.SelectedIndex < 0 || demo) return;
            var channel = outputs[choice.SelectedIndex];
            var (dimming, night) = await device.ReadLightingAsync(channel, token);
            fields.Children.Clear();
            var legacy = device.IsLegacyDimmer;
            MakeForm("Zatamnjenje", false, dimming, [
                (legacy ? "transition" : "transition_duration", legacy ? "Trajanje prelaza (ms)" : "Trajanje prelaza (s)"),
                (legacy ? "min_brightness" : "min_brightness_on_toggle", "Minimalna jačina (%)"),
                (legacy ? "fade_rate" : "button_fade_rate", "Brzina zatamnjenja držanjem tastera (1–5)")]);
            MakeForm("Noćni režim", true, night, [("brightness", "Noćna jačina (%)"), ("start_time", "Od (HH:mm)"), ("end_time", "Do (HH:mm)")]);
            if (fields.Children.Count == 0) fields.Children.Add(Text(Lang.T("Uređaj nije prijavio dodatna podešavanja za ovaj izlaz."), 13, "muted"));

            void MakeForm(string title, bool isNight, JsonObject original, (string Key, string Label)[] options)
            {
                if (original.Count == 0) return;
                var form = new StackPanel { Spacing = 7 };
                form.Children.Add(Text(Lang.T(title), 18, "heading"));
                var inputs = new List<(string Key, TextBox Box)>();
                var switchKey = legacy ? "enabled" : "enable";
                var enabled = original.Bool(switchKey) is bool on ? Switch(on) : null;
                if (enabled is not null) form.Children.Add(TimerRow(Lang.T("Uključi noćni režim"), enabled, new TextBox { IsVisible = false }));
                foreach (var (key, label) in options)
                    if (original[key] is { } value)
                    {
                        var field = new TextBox { Text = value.ToString() };
                        inputs.Add((key, field));
                        form.Children.Add(new StackPanel { Children = { Text(Lang.T(label)), field } });
                    }
                TextBox? start = null, end = null;
                if (original["active_between"] is JsonArray { Count: 2 } period)
                {
                    start = new TextBox { Text = period[0]?.ToString(), PlaceholderText = Lang.T("Od (HH:mm)") };
                    end = new TextBox { Text = period[1]?.ToString(), PlaceholderText = Lang.T("Do (HH:mm)") };
                    form.Children.Add(start);
                    form.Children.Add(end);
                }
                form.Children.Add(Button(Lang.T("Sačuvaj"), () => _ = Run(inner => WithDeviceLogin(device, async () =>
                {
                    var changed = new JsonObject();
                    if (enabled?.IsChecked is bool active && active != original.Bool(switchKey)) changed[switchKey] = active;
                    foreach (var (key, box) in inputs)
                    {
                        var text = box.Text?.Trim() ?? "";
                        if (text == original[key]?.ToString()) continue;
                        if (key is "start_time" or "end_time") changed[key] = LightTime(text);
                        else if (double.TryParse(text.Replace(',', '.'), CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) && number >= 0)
                            changed[key] = number;
                        else throw new DeskOperationException(Lang.T("Vrednost nije ispravna."));
                    }
                    if (start is not null && end is not null && original["active_between"] is JsonArray before &&
                        (start.Text != before[0]?.ToString() || end.Text != before[1]?.ToString()))
                        changed["active_between"] = new JsonArray(LightTime(start.Text), LightTime(end.Text));
                    if (changed.Count > 0)
                    {
                        await device.WriteLightingAsync(channel, isNight, changed, inner);
                        TrackSettings(device, channel.Name, changed.Select(pair =>
                        {
                            var label = pair.Key switch
                            {
                                "active_between" => "Period noćnog režima",
                                _ when pair.Key == switchKey => "Noćni režim",
                                _ => options.First(option => option.Key == pair.Key).Label
                            };
                            return (label, original[pair.Key]?.ToString(), pair.Value?.ToString());
                        }).ToArray());
                        foreach (var pair in changed) original[pair.Key] = pair.Value?.DeepClone();
                    }
                    Status(Lang.T("Podešavanja su sačuvana."));
                }), issueDevice: device), "primary"));
                fields.Children.Add(form);
            }
        }))));
        panel.Children.Add(fields);
    }

    private static string LightTime(string? text) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
            ? value.ToString("HH:mm", CultureInfo.InvariantCulture)
            : throw new DeskOperationException(Lang.T("Unesi vreme u formatu HH:mm."));
}
