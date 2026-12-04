using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private void RenderSchedules()
    {
        if (selected is not { } device) return;
        var relays = device.Channels(state).Where(item => item.Kind == "switch").ToArray();
        if (relays.Length == 0) return;
        var relay = relays[0];
        var legacy = device.Info?.Generation == 1;
        var panel = Card("Rasporedi na uređaju", "Rasporedi koriste vremensku zonu podešenu na uređaju.");
        var summary = Text("", 13, "muted");
        var entries = new StackPanel { Spacing = 6 };
        var jobs = Array.Empty<RelaySchedule>();
        var editor = new StackPanel { Spacing = 9 };
        panel.Children.Add(summary);
        if (legacy)
        {
            var output = Options(relays.Select(item => new Choice(item.Id.ToString(), item.Name)));
            output.SelectionChanged += (_, _) =>
            {
                if (output.SelectedIndex < 0 || busy) return;
                relay = relays[output.SelectedIndex];
                _ = Reload();
            };
            panel.Children.Add(output);
        }
        panel.Children.Add(Button(Lang.T("Osveži rasporede"), () => _ = Reload()));
        panel.Children.Add(entries);
        panel.Children.Add(Button(Lang.T("Obriši sve"), () => _ = Run(async token =>
        {
            if (jobs.Length == 0 || !await Confirm(Lang.T("Brisanje rasporeda"), Text(Lang.T("Obriši sve")), Lang.T("Obriši"))) return;
            if (!demo) await WithDeviceLogin(device, async () => { await device.DeleteRelayScheduleAsync(relay.Id, null, token); });
            TrackSettings(device, relay.Name, jobs.Select(job => (Field: "Raspored", Before: (string?)job.ToString(), After: (string?)null)).ToArray());
            Dispatcher.UIThread.Post(() => _ = Reload());
        }, issueDevice: device)));
        panel.Children.Add(editor);
        DeviceScheduleClock? clock = null;
        _ = Reload();

        Task Reload() => Run(token => WithDeviceLogin(device, async () =>
        {
            if (demo)
            {
                jobs = [new(1, true, "0 30 3 * * SUN", [RelaySchedule.StableFirmwareUpdateCall()], null)];
                clock = new("13:30", "Europe/Belgrade", DateTimeOffset.UtcNow, true);
            }
            else
            {
                jobs = (await device.ReadRelaySchedulesAsync(relay.Id, token)).ToArray();
                clock = await device.ReadScheduleClockAsync(token);
            }
            summary.Text = $"{Lang.T("Sat uređaja")}   ·   {clock?.Clock ?? "—"}   ·   {clock?.ZoneId ?? "—"}";
            entries.Children.Clear();
            if (legacy)
            {
                var active = demo ? true : (await device.ReadRelaySettingsAsync(relay.Id, token)).LegacyScheduleEnabled == true;
                var enabled = Switch(active);
                var commands = Row();
                commands.Children.Add(enabled);
                commands.Children.Add(Button(Lang.T("Sačuvaj"), () => _ = Run(async inner =>
                {
                    if (!demo) await device.SetScheduleEnabledAsync(relay.Id, null, enabled.IsChecked == true, inner);
                    TrackSettings(device, relay.Name, ("Rasporedi", SettingTime(active, null), SettingTime(enabled.IsChecked, null)));
                    Dispatcher.UIThread.Post(() => _ = Reload());
                }, issueDevice: device)));
                entries.Children.Add(commands);
            }
            foreach (var job in jobs)
                entries.Children.Add(Button($"{job.TimeLabel}  ·  {job.DaysLabel}  ·  {job.ActionLabel}  ·  {job.StateLabel}", () => Edit(job)));
            entries.Children.Add(Button(Lang.T("Novi raspored"), () => Edit(null)));
            Edit(null);
        }));

        void Edit(RelaySchedule? previous)
        {
            editor.Children.Clear();
            var title = Text(previous is null ? Lang.T("Novi raspored") : $"{Lang.T("Rasporedi")} #{previous.Id}", 17, "heading");
            editor.Children.Add(title);
            var time = new TimeOnly(8, 0);
            var selectedDays = RelaySchedule.DayCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var weekly = previous is null || RelaySchedule.TryReadWeeklyTime(previous.Time, out time, out selectedDays);
            var timeInput = new TextBox { Text = time.ToString("HH:mm", CultureInfo.InvariantCulture), Width = 90, PlaceholderText = "HH:mm" };
            var cron = new TextBox { Text = weekly ? "" : previous?.Time, PlaceholderText = "cron", IsVisible = !legacy };
            var weekdays = Row();
            var checks = RelaySchedule.DayCodes.Select((day, index) => new CheckBox { Content = RelaySchedule.DayLabels[index], IsChecked = selectedDays.Contains(day) }).ToArray();
            foreach (var check in checks) weekdays.Children.Add(check);
            var calls = new List<Choice> { new("on", "Uključi"), new("off", "Isključi") };
            if (!legacy) calls.Add(new("toggle", "Promeni stanje"));
            if (device.CanScheduleFirmwareUpdate) calls.Add(new("firmware", "Ažuriraj firmver"));
            var oldCall = previous?.Calls.Count == 1 ? previous.Calls[0] : null;
            var oldAction = RelaySchedule.IsStableFirmwareUpdate(oldCall) ? "firmware" : RelaySchedule.RelayAction(oldCall);
            var preserve = previous is not null && (oldAction is null ||
                (oldAction != "firmware" && (oldCall is not JsonObject { Count: 2 } ||
                    oldCall.At("params") is not JsonObject parameters || parameters.Any(pair => pair.Key is not ("id" or "on")))));
            var action = Options(calls, oldAction);
            var output = Options(device.Channels(state).Where(item => item.Kind == "switch").Select(item => new Choice(item.Id.ToString(), item.Name)),
                oldCall.At("params").Number("id")?.ToString(CultureInfo.InvariantCulture) ?? relay.Id.ToString());
            if (legacy) output.IsEnabled = false;
            var request = Row();
            request.Children.Add(timeInput); request.Children.Add(action); request.Children.Add(output);
            action.SelectionChanged += (_, _) => output.IsVisible = Value(action) != "firmware";
            action.IsVisible = output.IsVisible = !preserve;
            if (Value(action) == "firmware") output.IsVisible = false;
            var enabled = Switch(previous?.Enabled ?? true);
            editor.Children.Add(request);
            editor.Children.Add(weekdays);
            if (!legacy) { editor.Children.Add(cron); editor.Children.Add(enabled); }
            if (preserve) editor.Children.Add(Text(Lang.T("Postojeće radnje rasporeda biće zadržane."), 13, "muted"));
            var buttons = Row();
            buttons.Children.Add(Button(Lang.T("Sačuvaj raspored"), () => _ = Run(async token =>
            {
                var which = Value(action);
                var timeSpec = cron.Text?.Trim() ?? "";
                var legacyTime = "";
                if (timeSpec.Length == 0 || legacy)
                {
                    if (!RelaySchedule.TryParseClock(timeInput.Text ?? "", out var parsed))
                        throw new DeskInputException(Lang.T("Unesi vreme od 00:00 do 23:59. Za osam minuta posle ponoći unesi 00:08."));
                    var days = checks.Select((box, index) => (box, index)).Where(item => item.box.IsChecked == true).Select(item => item.index).ToArray();
                    if (days.Length == 0) throw new DeskInputException(Lang.T("Izaberi bar jedan dan u nedelji."));
                    (timeSpec, legacyTime) = RelaySchedule.FormatWeekly(parsed, days);
                }
                var target = int.TryParse(Value(output), out var channelId) ? channelId : relay.Id;
                JsonArray? actions = preserve || (which == "firmware" && RelaySchedule.IsStableFirmwareUpdate(oldCall)) ? null : which switch
                {
                    "firmware" => [RelaySchedule.StableFirmwareUpdateCall()],
                    "toggle" => [new JsonObject { ["method"] = "Switch.Toggle", ["params"] = new JsonObject { ["id"] = target } }],
                    _ => [new JsonObject { ["method"] = "Switch.Set", ["params"] = new JsonObject { ["id"] = target, ["on"] = which == "on" } }]
                };
                var proposed = new RelaySchedule(previous?.Id ?? -1, enabled.IsChecked == true, timeSpec, actions ?? previous?.Calls ?? [], null);
                var notices = new List<string>();
                if (clock?.Synchronized == false) notices.Add(Lang.T("Sat uređaja nije sinhronizovan. Raspored možda neće biti izvršen u očekivano vreme."));
                var now = DateTimeOffset.UtcNow;
                if (proposed.Enabled && clock?.Zone is { } zone)
                {
                    var dates = ScheduleOccurrence.WeeklyTimes(proposed, zone, now, now.AddDays(7)).ToHashSet();
                    foreach (var job in jobs.Where(job => job.Enabled && job.Id != proposed.Id))
                        if (ScheduleConflicts.Reason(proposed, job) is { } reason &&
                            dates.Overlaps(ScheduleOccurrence.WeeklyTimes(job, zone, now, now.AddDays(7)))) notices.Add(Lang.T(reason));
                }
                if (notices.Count > 0 && !await Confirm(Lang.T("Provera rasporeda"), Text(string.Join(Environment.NewLine, notices.Distinct())), Lang.T("Nastavi"))) return;
                if (!demo)
                {
                    if (legacy) await device.WriteLegacyScheduleAsync(relay.Id, previous, $"{legacyTime}-{which}", token);
                    else await device.SaveRelayScheduleAsync(previous, enabled.IsChecked == true, timeSpec, actions, token);
                }
                TrackSettings(device, relay.Name, ("Raspored", previous?.ToString(), proposed.ToString()));
                Status(Lang.T("Raspored je sačuvan. Učitaj listu za potvrdu termina."));
                Dispatcher.UIThread.Post(() => _ = Reload());
            }, issueDevice: device), "primary"));
            if (previous is not null)
                buttons.Children.Add(Button(Lang.T("Obriši izabrani"), () => _ = Run(async token =>
                {
                    if (!await Confirm(Lang.T("Brisanje rasporeda"), Text(previous.ToString()), Lang.T("Obriši"))) return;
                    if (!demo) await device.DeleteRelayScheduleAsync(relay.Id, previous, token);
                    TrackSettings(device, relay.Name, ("Raspored", previous.ToString(), null));
                    Dispatcher.UIThread.Post(() => _ = Reload());
                }, issueDevice: device)));
            if (!legacy)
                buttons.Children.Add(Button(Lang.T("Proveri sledeći termin"), () => _ = Run(async token =>
                {
                    var input = cron.Text?.Trim() ?? "";
                    if (input.Length == 0)
                    {
                        if (!RelaySchedule.TryParseClock(timeInput.Text ?? "", out var parsed))
                            throw new DeskInputException(Lang.T("Unesi vreme u formatu HH:mm."));
                        var days = checks.Select((box, index) => (box, index)).Where(item => item.box.IsChecked == true).Select(item => item.index).ToArray();
                        if (days.Length == 0) throw new DeskInputException(Lang.T("Izaberi bar jedan dan u nedelji."));
                        input = RelaySchedule.FormatWeekly(parsed, days).Item1;
                    }
                    var result = demo ? null : await device.EvaluateRelayScheduleAsync(input, token);
                    var next = result.Number("next");
                    Status(next is double instant
                        ? DateTimeOffset.FromUnixTimeSeconds((long)instant).ToLocalTime().ToString("ddd, d MMM HH:mm:ss", Lang.Culture)
                        : Lang.T("Nema sledećeg termina."));
                })));
            editor.Children.Add(buttons);
        }
    }

    private void RenderFirmware()
    {
        if (selected is not { } device) return;
        var panel = Card("Nadogradnja firmvera", device.Info?.Firmware);
        var info = Text("", 14, "muted");
        var buttons = Row();
        var offer = firmwareOffers.GetValueOrDefault(device);
        var bar = new ProgressBar { Height = 8, IsVisible = false, Maximum = 100 };
        if (offer is not null) info.Text = Lang.F($"Novi firmver · {offer.Label}");
        var install = new Button { Content = Lang.T("Instaliraj nadogradnju"), Classes = { "primary" } };
        install.Click += (_, _) => _ = Install();
        install.IsEnabled = offer is not null && !device.IsCloud;
        buttons.Children.Add(Button(Lang.T("Proveri verziju"), () => _ = Run(async token =>
        {
            offer = await CheckFirmware(device, token);
            info.Text = offer is null ? Lang.T("Nema prijavljenih nadogradnji.") : Lang.F($"Novi firmver · {offer.Label}");
            install.IsEnabled = offer is not null && !device.IsCloud;
        })));
        buttons.Children.Add(install);
        buttons.Children.Add(Button(Lang.T("Proveri zapamćene uređaje"), () => _ = Run(async token =>
        {
            var issues = new List<string>();
            foreach (var target in devices.Where(item => item.CanControl && !item.IsOffline && item.Info is not null))
            {
                try { await CheckFirmware(target, token); }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    issues.Add($"{target.Name}: {DeskErrors.Describe(ex)}");
                }
            }
            RenderPage();
            Status(issues.Count == 0 ? Lang.T("Provera je završena.") : string.Join(" · ", issues), issues.Count > 0);
        })));
        if (!device.IsCloud)
            buttons.Children.Add(Button(Lang.T("Ponovo pokreni uređaj"), () => _ = Run(async token =>
            {
                if (await Confirm(device.Name, Text(Lang.T("Ponovo pokreni uređaj")), Lang.T("Nastavi")) && !demo)
                    await device.RebootAsync(token);
            })));
        panel.Children.Add(buttons);
        panel.Children.Add(info);
        panel.Children.Add(bar);
        if (firmwareOffers.Count > 0)
        {
            var available = Card("Dostupne nadogradnje");
            foreach (var candidate in firmwareOffers.Where(item => devices.Contains(item.Key)))
                available.Children.Add(Text($"{candidate.Key.Name} · {candidate.Value.Label}"));
        }
        var log = Card("Istorija firmvera");
        if (activity.Firmware.Count == 0) log.Children.Add(Text(Lang.T("Još nema zabeleženih promena firmvera."), 13, "muted"));
        foreach (var entry in activity.Firmware.Take(50))
            log.Children.Add(Text($"{entry.When}   ·   {entry.Device}   ·   {entry.Before} → {entry.After}   ·   {entry.Result}"));

        Task Install() => Run(async token =>
        {
            if (offer is not { } update || !await Confirm(Lang.T("Nadogradnja firmvera"),
                Text($"{device.Name} · {update.Label}" + Environment.NewLine + Lang.T("Uređaj može privremeno da prekine rad i ponovo se pokrene. Ostavite napajanje uključeno.")),
                Lang.T("Instaliraj"))) return;
            if (demo) return;
            var before = device.Info?.Firmware;
            var progress = new FirmwareProgress(update.ExpectedVersion, update.StepsRemaining > 0, device.SystemStatus?.Uptime?.TotalSeconds);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            info.Text = Lang.T("Čekam da uređaj završi instalaciju i ponovo se javi…");
            bar.IsVisible = bar.IsIndeterminate = true;
            install.IsEnabled = false;
            FirmwareEvent? latest = null;
            var requestSent = false;
            var completed = false;
            using var socket = await FirmwareSocket.TryConnectAsync(device, report => Dispatcher.UIThread.Post(() =>
            {
                if (!bar.IsVisible || completed) return;
                latest = report;
                bar.IsIndeterminate = report.Percent is null;
                if (report.Percent is int percent) bar.Value = percent;
                info.Text = report.Percent is int value ? $"{Lang.T("Nadogradnja firmvera")} · {value}%" :
                    Lang.T("Čekam da uređaj završi instalaciju i ponovo se javi…");
            }), timeout.Token);
            try
            {
                try
                {
                    await WithDeviceLogin(device, async () =>
                    {
                        var verified = await device.CheckFirmwareAsync(timeout.Token);
                        if (verified?.ExpectedVersion != update.ExpectedVersion)
                            throw new DeskOperationException(Lang.T("Dostupna verzija se promenila. Proverite firmver ponovo."));
                        requestSent = true;
                        if (socket is null) await device.StartFirmwareAsync(timeout.Token);
                        else await socket.StartAsync(timeout.Token);
                    });
                }
                catch (Exception ex) when (requestSent && !timeout.IsCancellationRequested && ex is
                    HttpRequestException { StatusCode: null } or System.Net.WebSockets.WebSocketException or EndOfStreamException or BluetoothTransportException)
                {
                    progress.LostContact();
                }
                if (!requestSent) { bar.IsVisible = false; install.IsEnabled = true; return; }
                var observation = socket?.ObserveAsync(timeout.Token) ?? Task.CompletedTask;
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), timeout.Token);
                    if (latest?.Phase == "error") throw new DeskOperationException(Lang.T("Uređaj je prijavio grešku pri nadogradnji firmvera."));
                    try
                    {
                        var installed = (await device.IdentifyAsync(timeout.Token)).Firmware;
                        var stage = await device.TryReadFirmwareStageAsync(timeout.Token);
                        var phase = progress.Observe(installed, stage);
                        if (phase != FirmwarePhase.Confirmed)
                        {
                            info.Text = phase switch
                            {
                                FirmwarePhase.BetweenSteps => Lang.T("Prvi korak završen · čekam nastavak nadogradnje."),
                                FirmwarePhase.FinalStep => Lang.T("Završni korak nadogradnje je u toku…"),
                                _ => info.Text
                            };
                            continue;
                        }
                        completed = true;
                        await timeout.CancelAsync();
                        await observation;
                        bar.IsIndeterminate = false;
                        bar.Value = 100;
                        firmwareOffers.Remove(device);
                        device.ShowFirmware(null);
                        RefreshList();
                        activity.RecordFirmware(device.SceneKey, device.Name, before, installed, "confirmed", DateTimeOffset.UtcNow);
                        info.Text = Lang.F($"Instalirana verzija {installed}. Uređaj se ponovo javio.");
                        try
                        {
                            await ReadDevice(device, token, false, false);
                            if (device.RestartRequired == true)
                                info.Text = Lang.F($"Instalirana verzija {installed}. Uređaj traži ponovno pokretanje.");
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or LoginException or BluetoothTransportException or OperationCanceledException) { }
                        Save();
                        break;
                    }
                    catch (HttpRequestException ex) when (ex.StatusCode is null) { progress.LostContact(); bar.IsIndeterminate = true; }
                    catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { progress.LostContact(); bar.IsIndeterminate = true; }
                }
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                await timeout.CancelAsync();
                bar.IsVisible = false;
                install.IsEnabled = true;
                activity.RecordFirmware(device.SceneKey, device.Name, before, update.ExpectedVersion, "unconfirmed", DateTimeOffset.UtcNow);
                Save();
                throw;
            }
        });
    }

    private void RenderCloud()
    {
        var panel = Card("Shelly Cloud", cloud.Configured ? "Cloud nalog je povezan." : "Prijavi se e‑poštom");
        var buttons = Row();
        buttons.Children.Add(Button(Lang.T("Prijavi se e‑poštom"), () => _ = Run(async token =>
        {
            if (demo) return;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var flow = new CloudSignIn();
            cloudSignInCancellation = cancellation;
            flow.OpenBrowser();
            activeSignIn = flow;
            Status(Lang.T("Završi prijavu u pregledaču. Shelly Desk automatski prima potvrdu."));
            CloudGrant grant;
            try { grant = await flow.WaitForGrantAsync(cancellation.Token); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested && !token.IsCancellationRequested) { return; }
            finally { activeSignIn = null; cloudSignInCancellation = null; }
            var secret = WorkspaceStore.ProtectKey(grant.Code);
            cloud.ConfigureOAuth(grant);
            saved = saved with { CloudGrant = secret, CloudServer = null, CloudSecret = null };
            Save();
            RenderHero();
            RenderPage();
            await LoadCloud(token);
        }), "primary"));
        buttons.Children.Add(Button(Lang.T("Osveži Cloud uređaje"), () => _ = Run(LoadCloud)));
        buttons.Children.Add(Button(Lang.T("Ručno nalepi adresu"), () => _ = PasteCloudCallback()));
        buttons.Children.Add(Button(Lang.T("Otkaži prijavu"), () => cloudSignInCancellation?.Cancel()));
        buttons.Children.Add(Button(Lang.T("Pristupni ključ"), () => _ = Run(ConfigureCloudKey)));
        if (cloud.OAuth is not null && saved.HiddenCloudDevices is { Length: > 0 })
            buttons.Children.Add(Button(Lang.T("Prikaži uklonjene"), () => _ = Run(async token =>
            {
                saved = saved with { HiddenCloudDevices = [] };
                Save();
                await LoadCloud(token);
                RenderPage();
            })));
        if (cloud.Configured)
        {
            buttons.Children.Add(Button(Lang.T("Odjavi se"), () => _ = Run(async _ =>
            {
                if (!await Confirm("Shelly Cloud", Text(Lang.T("Odjaviti Cloud nalog?")), Lang.T("Odjavi se"))) return;
                cloud.Disconnect();
                foreach (var device in devices.Where(item => item.IsCloud)) device.Online = false;
                saved = saved with { CloudGrant = null, CloudSecret = null, CloudServer = null };
                Save();
                RefreshWorkspace();
            })));
        }
        panel.Children.Add(buttons);
    }

    private CloudSignIn? activeSignIn;
    private CancellationTokenSource? cloudSignInCancellation;

    private async Task PasteCloudCallback()
    {
        if (activeSignIn is not { } flow)
        {
            Status(Lang.T("Pokreni Cloud prijavu e‑poštom."));
            return;
        }
        var input = new TextBox { PlaceholderText = "http://127.0.0.1:…" };
        if (!await Confirm("Shelly Cloud", input, Lang.T("Nastavi"))) return;
        try { flow.SubmitGrant(flow.ReadPastedCallback(input.Text ?? "")); }
        catch (Exception ex) { Status(DeskErrors.Describe(ex), true); }
    }

    private async Task ConfigureCloudKey(CancellationToken token)
    {
        if (demo) return;
        var server = new TextBox { Text = saved.CloudServer, PlaceholderText = "shelly-12-eu.shelly.cloud" };
        var id = new TextBox { PlaceholderText = "Device ID" };
        var key = new TextBox { PasswordChar = '●', PlaceholderText = Lang.T("Pristupni ključ") };
        if (!await Confirm("Shelly Cloud", new StackPanel { Spacing = 7, Children = { server, id, key } }, Lang.T("Poveži"))) return;
        var host = CloudClient.ServerAddress(server.Text ?? "");
        var address = CloudClient.DeviceId(id.Text ?? "");
        if (string.IsNullOrWhiteSpace(key.Text)) throw new DeskInputException(Lang.T("Unesite pristupni ključ."));
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var test = new CloudClient(http);
        test.Configure(host, key.Text.Trim());
        var report = await test.ReadAsync(address, token);
        var secret = WorkspaceStore.ProtectKey(key.Text.Trim());
        cloud.Configure(host, key.Text.Trim());
        key.Clear();
        var device = ShellyDevice.Cloud(address, cloud);
        device.ApplyCloudState(report);
        AddDevice(device).ApplyCloudState(report);
        saved = saved with { CloudGrant = null, CloudServer = host.AbsoluteUri, CloudSecret = secret };
        Save();
        RefreshWorkspace();
    }
    private async Task LoadCloud(CancellationToken token)
    {
        if (demo || !cloud.Configured) return;
        if (cloud.OAuth is null)
        {
            foreach (var device in devices.Where(item => item.IsCloud))
                await ReadDevice(device, token, false);
            return;
        }
        var list = await cloud.ListAsync(true, token);
        var count = ApplyCloudInventory(list);
        Status(Lang.F($"Cloud lista je učitana · {count} uređaja."));
    }

    private int ApplyCloudInventory(JsonObject[] list, bool refreshWorkspace = true)
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in list)
        {
            if (entry.Str("id") is not { } id || saved.HiddenCloudDevices?.Contains(id, StringComparer.OrdinalIgnoreCase) == true) continue;
            present.Add(id);
            var candidate = ShellyDevice.Cloud(id, cloud);
            var report = candidate.ApplyCloudState(entry);
            var device = AddDevice(candidate);
            if (device != candidate) report = device.ApplyCloudState(entry);
            if (report is JsonObject status)
            {
                samples[device] = status;
                if (selected == device) state = status;
                ObserveMonitoring(device, status);
            }
        }
        foreach (var device in devices.Where(item => item.IsCloud && !present.Contains(item.Address)))
        {
            device.Online = false;
            ObserveMonitoring(device);
        }
        Save();
        if (refreshWorkspace) RefreshWorkspace();
        else
        {
            RefreshList();
            foreach (var device in liveDevicePanels.Keys.Where(device => device.IsCloud).ToArray())
                RefreshLiveDevice(device);
        }
        return present.Count;
    }

    private void RenderScenes()
    {
        var panel = Card("Scene");
        foreach (var scene in scenes)
        {
            var row = Row();
            row.Children.Add(Text(scene.Name, 15, "heading"));
            row.Children.Add(Button(Lang.T("Pokreni"), () => _ = Run(token => RunScene(scene, token))));
            row.Children.Add(Button(Lang.T("Proveri scenu"), () => _ = Run(token => PreviewScene(scene, token))));
            row.Children.Add(Button(Lang.T("Izmeni"), () => _ = EditScene(scene)));
            row.Children.Add(Button(Lang.T("Obriši"), () => _ = Run(async _ =>
            {
                if (!await Confirm(Lang.T("Scene"), Text(scene.Name), Lang.T("Obriši"))) return;
                scenes.Remove(scene);
                Save();
                RenderPage();
            })));
            panel.Children.Add(row);
        }
        panel.Children.Add(Button(Lang.T("Nova scena"), () => _ = EditScene(null), "primary"));
    }

    private async Task RunScene(SavedScene scene, CancellationToken token)
    {
        var plan = await CheckScene(scene, token);
        if (plan.Length == 0) throw new DeskOperationException(Lang.T("Scena nema radnji."));
        if (plan.FirstOrDefault(item => item.Error is not null) is { } blocked)
            throw new DeskOperationException($"{blocked.DeviceName} · {blocked.Error}");

        var commands = plan.Select(item => (Func<CancellationToken, Task>)(async inner =>
        {
            var device = item.Device!;
            var channel = item.Channel!;
            var step = item.Step;
            if (!demo) await device.ControlAsync(channel, step.Action, step.Value, inner);
            else if (samples[device].At($"{channel.Kind}:{channel.Id}") is JsonObject sample)
            {
                if (step.Action is "on" or "off") sample["output"] = step.Action == "on";
                else if (step.Action == "level" && channel.LevelParameter is { } level) sample[level] = step.Value;
            }
        })).ToArray();
        var targets = plan.Select(item => item.Device!).Distinct().ToArray();
        var execution = await SceneExecution.SendAsync(commands, token);
        if (!demo)
            foreach (var target in targets)
                try { await ReadDevice(target, token, false, false); }
                catch (Exception) when (!token.IsCancellationRequested) { }
        if (demo)
            foreach (var target in targets) RefreshLiveDevice(target);
        Status(execution.Failure is null ? scene.Name : $"{scene.Name} · {execution.Confirmed}/{commands.Length} · {DeskErrors.Describe(execution.Failure)}",
            execution.Failure is not null);
    }

    private async Task EditScene(SavedScene? previous)
    {
        try
        {
            var name = new TextBox { Text = previous?.Name, PlaceholderText = Lang.T("Naziv nove scene") };
            var steps = (previous?.Steps ?? []).ToList();
            var list = new StackPanel { Spacing = 5 };
            var targets = devices.Where(item => item.CanControl).ToArray();
            var devicePicker = new ComboBox { ItemsSource = targets.Select(item => $"{item.Name} · {item.ConnectionGroup}").ToArray(), SelectedIndex = 0 };
            var outputs = Array.Empty<Channel>();
            var channelPicker = new ComboBox();
            var actionPicker = new ComboBox();
            var level = new NumericUpDown { Minimum = 0, Maximum = 100, Value = 50, Increment = 1 };
            var add = Button(Lang.T("Dodaj radnju"), () =>
            {
                if (devicePicker.SelectedIndex < 0 || channelPicker.SelectedIndex < 0 || actionPicker.SelectedItem is not Choice action) return;
                var target = targets[devicePicker.SelectedIndex];
                var channel = outputs[channelPicker.SelectedIndex];
                steps.Add(new(target.TransportKey, target.SceneKey, target.Name, channel.Kind, channel.Id, action.Key,
                    action.Key == "level" ? (int?)level.Value : null));
                RenderSteps();
            });
            devicePicker.SelectionChanged += (_, _) => UpdateOutputs();
            channelPicker.SelectionChanged += (_, _) => UpdateActions();
            actionPicker.SelectionChanged += (_, _) => level.IsVisible = Value(actionPicker) == "level";
            UpdateOutputs();
            RenderSteps();
            var form = new StackPanel
            {
                Spacing = 8,
                Children = { name, list, devicePicker, channelPicker, actionPicker, level, add }
            };
            var viewport = new ScrollViewer { MaxHeight = 520, Content = form };
            if (!await Confirm(Lang.T("Scene"), viewport, Lang.T("Sačuvaj"))) return;
            var label = name.Text?.Trim() ?? "";
            if (label.Length == 0 || steps.Count == 0) throw new DeskInputException(Lang.T("Unesi naziv i dodaj bar jednu radnju."));
            if (scenes.Any(scene => scene != previous && string.Equals(scene.Name, label, StringComparison.OrdinalIgnoreCase)))
                throw new DeskInputException(Lang.T("Scena sa ovim nazivom već postoji."));
            var updated = new SavedScene(label, steps.ToArray());
            if (previous is null) scenes.Add(updated);
            else scenes[scenes.IndexOf(previous)] = updated;
            Save();
            RenderPage();

            void UpdateOutputs()
            {
                var target = devicePicker.SelectedIndex >= 0 ? targets[devicePicker.SelectedIndex] : null;
                outputs = target?.Channels(samples.GetValueOrDefault(target))
                    .Where(item => item.Kind is "switch" or "cover" or "light" or "rgb" or "rgbw").ToArray() ?? [];
                channelPicker.ItemsSource = outputs.Select(item => item.Name).ToArray();
                channelPicker.SelectedIndex = outputs.Length > 0 ? 0 : -1;
                UpdateActions();
            }

            void UpdateActions()
            {
                var choices = channelPicker.SelectedIndex < 0 ? [] : outputs[channelPicker.SelectedIndex].Kind switch
                {
                    "switch" => new Choice[] { new("on", "Uključi"), new("off", "Isključi") },
                    "cover" => [new("open", "Otvori"), new("close", "Zatvori"), new("stop", "Zaustavi"), new("level", "Položaj (%)")],
                    _ => [new("on", "Uključi"), new("off", "Isključi"), new("level", "Jačina (%)")]
                };
                actionPicker.ItemsSource = choices;
                actionPicker.SelectedIndex = choices.Length == 0 ? -1 : 0;
                level.IsVisible = Value(actionPicker) == "level";
                add.IsEnabled = choices.Length > 0;
            }

            void RenderSteps()
            {
                list.Children.Clear();
                for (int index = 0; index < steps.Count; index++)
                {
                    var position = index;
                    var step = steps[index];
                    var row = Row();
                    row.Children.Add(Text($"{index + 1}. {step.DeviceName} · {step.Kind} {step.ChannelId + 1} · {SceneVerb(step.Action)} {step.Value}"));
                    if (index > 0) row.Children.Add(Button("↑", () => Move(-1)));
                    if (index + 1 < steps.Count) row.Children.Add(Button("↓", () => Move(1)));
                    row.Children.Add(Button(Lang.T("Ukloni"), () => { steps.RemoveAt(position); RenderSteps(); }));
                    list.Children.Add(row);

                    void Move(int offset)
                    {
                        (steps[position], steps[position + offset]) = (steps[position + offset], steps[position]);
                        RenderSteps();
                    }
                }
            }
        }
        catch (Exception ex) { Status(DeskErrors.Describe(ex), true); }
    }

    private static string SceneVerb(string action) => Lang.T(action switch
    {
        "on" => "Uključi", "off" => "Isključi", "open" => "Otvori", "close" => "Zatvori",
        "stop" => "Zaustavi", _ => "Postavi"
    });
}
