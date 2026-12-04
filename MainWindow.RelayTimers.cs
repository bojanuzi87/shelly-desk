using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ShellyDesk;

public partial class MainWindow
{
    private sealed record TimerChoice(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly DispatcherTimer countdownDisplayTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private RelaySettings? loadedRelaySettings;
    private RelayCountdown? countdown;
    private long countdownReadAt;
    private bool updatingRelayChoices;
    private bool legacySchedules;
    private RelaySchedule? editingRelaySchedule;
    private bool preserveScheduleCalls;
    private DeviceScheduleClock? scheduleClock;
    private bool relayWorkspaceLoaded;
    private bool IsRelayTabSelected => WorkspaceTabs.SelectedItem == TimersTab || WorkspaceTabs.SelectedItem == SchedulesTab;

    private void InitializeRelayTimers()
    {
        foreach (var label in RelaySchedule.DayLabels)
            ScheduleDays.Children.Add(new CheckBox
            {
                Content = label, Foreground = Brush("Ink"), MinWidth = 0, Margin = new Thickness(0, 0, 4, 4)
            });
        countdownDisplayTimer.Tick += (_, _) => RenderRelayCountdown();
        WorkspaceTabs.SelectionChanged += async (_, e) =>
        {
            if (!ReferenceEquals(e.Source, WorkspaceTabs) || !IsRelayTabSelected) return;
            if (!relayWorkspaceLoaded) await LoadRelayTimersAsync();
            else if (WorkspaceTabs.SelectedItem == SchedulesTab)
                await RunRelayOperationAsync(Lang.T("Čitam sat uređaja…"), async (device, _, token) =>
                {
                    await UpdateScheduleClockAsync(device, token);
                    SetStatus(scheduleClock is null ? Lang.T("Sat uređaja još nije očitan.") : Lang.T("Sat uređaja je očitan."));
                });
            else if (WorkspaceTabs.SelectedItem == TimersTab) await ReadCurrentCountdownAsync();
        };
        Closed += (_, _) => countdownDisplayTimer.Stop();
    }

    private void ResetRelayTimers(ShellyDevice? device)
    {
        updatingRelayChoices = true;
        TimerRelay.ItemsSource = null;
        updatingRelayChoices = false;
        UpdateRelayTabs(null, false);
        ClearRelayTimerPanel();
    }

    private void ClearRelayTimerPanel()
    {
        loadedRelaySettings = null;
        relayWorkspaceLoaded = false;
        scheduleClock = null;
        RenderScheduleClock();
        countdown = null;
        countdownDisplayTimer.Stop();
        RelayTimerSettings.Visibility = RelayScheduleCard.Visibility = Visibility.Collapsed;
        var hasRelay = TimerRelay.SelectedItem is Channel;
        ReloadTimersButton.IsEnabled = hasRelay;
        RelayTimerHint.Text = hasRelay
            ? Lang.T("Učitaj podešavanja i rasporede sa izabranog releja.")
            : Lang.T("Čekam stanje uređaja ili uređaj nema relejni izlaz.");
        ScheduleReloadButton.IsEnabled = hasRelay;
        ScheduleLoadHint.Text = RelayTimerHint.Text;
    }

    private void UpdateRelayChoices(ShellyDevice device, IReadOnlyList<Channel> channels)
    {
        // Status reads temporarily disable the entire details panel, including this tab.
        if (device.IsCloud || device.IsBluetooth) return;
        var oldId = (TimerRelay.SelectedItem as Channel)?.Id;
        var relays = channels.Where(channel => channel.Kind == "switch").OrderBy(channel => channel.Id).ToArray();
        UpdateRelayTabs(device, relays.Length > 0);
        if (TimerRelay.ItemsSource is IEnumerable<Channel> current && current.Select(channel => channel.Id).SequenceEqual(relays.Select(channel => channel.Id)))
            return;
        updatingRelayChoices = true;
        TimerRelay.ItemsSource = relays;
        TimerRelay.SelectedItem = relays.FirstOrDefault(channel => channel.Id == oldId) ?? relays.FirstOrDefault();
        updatingRelayChoices = false;
        ClearRelayTimerPanel();
        if (relays.Length == 0) RelayTimerHint.Text = ScheduleLoadHint.Text = Lang.T("Uređaj u trenutnom režimu nema relejni izlaz.");
    }

    private void UpdateRelayTabs(ShellyDevice? device, bool hasRelay)
    {
        var timers = hasRelay && device?.CanConfigureRelay == true;
        var schedules = hasRelay && device?.CanManageRelaySchedules == true;
        TimersTab.IsEnabled = timers;
        SchedulesTab.IsEnabled = schedules;
        if ((WorkspaceTabs.SelectedItem == TimersTab && !timers) ||
            (WorkspaceTabs.SelectedItem == SchedulesTab && !schedules))
            WorkspaceTabs.SelectedItem = OverviewTab;
        TimersTab.Visibility = timers ? Visibility.Visible : Visibility.Collapsed;
        SchedulesTab.Visibility = schedules ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void TimerRelayChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingRelayChoices) return;
        ClearRelayTimerPanel();
        await LoadRelayTimersAsync();
    }

    private async void ReloadRelayTimers(object sender, RoutedEventArgs e) => await LoadRelayTimersAsync();

    private Task LoadRelayTimersAsync() => RunRelayOperationAsync(Lang.T("Čitam tajmere i podešavanja releja…"), async (device, id, token) =>
    {
        legacySchedules = device.Info?.Generation == 1;
        if (device.CanConfigureRelay)
        {
            RenderRelaySettings(device, await device.ReadRelaySettingsAsync(id, token));
            RelayTimerHint.Text = Lang.T("Podešavanja se čuvaju na uređaju preko lokalne mreže.");
            SetRelayCountdown(await device.ReadRelayCountdownAsync(id, token));
        }
        LegacyScheduleRelay.Visibility = legacySchedules ? Visibility.Visible : Visibility.Collapsed;
        if (device.CanManageRelaySchedules && (!legacySchedules || loadedRelaySettings?.LegacyScheduleEnabled.HasValue == true))
        {
            await RefreshRelaySchedulesAsync(device, id, null, token);
            RelayScheduleCard.Visibility = Visibility.Visible;
        }
        else ScheduleLoadHint.Text = Lang.T("Ovaj relej ne prijavljuje podršku za rasporede.");
        if (WorkspaceTabs.SelectedItem == SchedulesTab) await UpdateScheduleClockAsync(device, token);
        relayWorkspaceLoaded = true;
        SetStatus(Lang.F($"Podešavanja releja učitana · {device.Name}"));
    });

    private async Task UpdateScheduleClockAsync(ShellyDevice device, CancellationToken token)
    {
        try { scheduleClock = await device.ReadScheduleClockAsync(token); }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is not LoginException && CanLoseConnection(ex))
        {
            scheduleClock = null;
        }
        RenderScheduleClock();
    }

    private void RenderScheduleClock()
    {
        var clock = scheduleClock;
        if (clock is null)
        {
            DeviceScheduleClockSummary.Text = Lang.T("Sat uređaja još nije očitan.");
            return;
        }
        var unknown = Lang.T("Nije dostupno");
        var reportedTime = clock.Clock ?? (clock.Synchronized == false ? Lang.T("Sat nije sinhronizovan") : unknown);
        var sync = clock.LastSync is DateTimeOffset stamp
            ? InScheduleZone(stamp).ToString("dd.MM.yyyy. HH:mm:ss zzz", Lang.Culture) : unknown;
        DeviceScheduleClockSummary.Text = Lang.F($"Vreme pri očitavanju: {reportedTime} · Zona: {clock.ZoneId ?? unknown}\nPoslednja sinhronizacija: {sync}");
    }

    private DateTimeOffset InScheduleZone(DateTimeOffset utc) =>
        scheduleClock?.Zone is { } zone ? TimeZoneInfo.ConvertTime(utc, zone) : utc.ToUniversalTime();

    private async Task RunRelayOperationAsync(string message, Func<ShellyDevice, int, CancellationToken, Task> work)
    {
        if (Selected is not { IsCloud: false, IsBluetooth: false } device || TimerRelay.SelectedItem is not Channel channel) return;
        await RunAsync(message, async token =>
        {
            await WithLoginAsync(device, async () =>
            {
                await device.IdentifyAsync(token);
                await work(device, channel.Id, token);
            });
        });
    }

    private void RenderRelaySettings(ShellyDevice device, RelaySettings settings)
    {
        loadedRelaySettings = settings;
        var legacy = device.Info?.Generation == 1;
        var states = new List<TimerChoice>
        {
            new("off", Lang.T("Isključen")), new("on", Lang.T("Uključen")), new(legacy ? "last" : "restore_last", Lang.T("Vrati prethodno stanje"))
        };
        if (legacy && device.Info?.Model == "SHSW-L")
        {
            states.Add(new("switch1", Lang.T("Prati fizički ulaz 1")));
            states.Add(new("switch2", Lang.T("Prati fizički ulaz 2")));
        }
        else if (!legacy || device.Info?.Model?.StartsWith("SHPLG", StringComparison.Ordinal) != true)
            states.Add(new(legacy ? "switch" : "match_input", Lang.T("Prati fizički ulaz")));
        if (settings.PowerOn is { } current && states.All(state => state.Value != current))
            states.Add(new(current, Lang.F($"Trenutno · {current}")));
        RelayPowerState.ItemsSource = states;
        RelayPowerState.SelectedItem = states.FirstOrDefault(state => state.Value == settings.PowerOn);
        RestoreDelayFields.Visibility = settings.RestoreDelayEnabled.HasValue && settings.RestoreDelay.HasValue
            ? Visibility.Visible : Visibility.Collapsed;
        RestoreDelayEnabled.IsChecked = settings.RestoreDelayEnabled;
        RestoreDelaySeconds.Text = FormatSeconds(settings.RestoreDelay ?? 60);
        RelayAutoOn.IsChecked = settings.AutoOn;
        RelayAutoOff.IsChecked = settings.AutoOff;
        RelayAutoOnDelay.Text = FormatSeconds(settings.AutoOnDelay);
        RelayAutoOffDelay.Text = FormatSeconds(settings.AutoOffDelay);
        RelayTimerSettings.Visibility = Visibility.Visible;
    }

    private async void SaveRelayPower(object sender, RoutedEventArgs e)
    {
        if (RelayPowerState.SelectedItem is not TimerChoice state)
        {
            SetStatus(Lang.T("Izaberi stanje releja posle povratka struje."), true);
            return;
        }
        bool? enabled = null;
        double? delay = null;
        if (RestoreDelayFields.Visibility == Visibility.Visible)
        {
            if (!TrySeconds(RestoreDelaySeconds.Text, out var seconds) || seconds is < 1 or > 600)
            {
                SetStatus(Lang.T("Unesi odlaganje između 1 i 600 sekundi."), true);
                return;
            }
            enabled = RestoreDelayEnabled.IsChecked == true;
            delay = seconds;
        }
        await RunRelayOperationAsync(Lang.T("Čuvam stanje posle povratka struje…"), async (device, id, token) =>
        {
            await device.SaveRelayPowerAsync(id, state.Value, enabled, delay, token);
            SetStatus(Lang.T("Stanje releja posle povratka struje sačuvano je na uređaju."));
        });
    }

    private async void SaveRelayAuto(object sender, RoutedEventArgs e)
    {
        var on = RelayAutoOn.IsChecked == true;
        var off = RelayAutoOff.IsChecked == true;
        if (!TrySeconds(RelayAutoOnDelay.Text, out var onDelay) || !TrySeconds(RelayAutoOffDelay.Text, out var offDelay) ||
            (on && onDelay <= 0) || (off && offDelay <= 0))
        {
            SetStatus(Lang.T("Unesi trajanje u sekundama. Uključen automatski tajmer mora imati trajanje veće od nule."), true);
            return;
        }
        await RunRelayOperationAsync(Lang.T("Čuvam automatske tajmere…"), async (device, id, token) =>
        {
            await device.SaveRelayAutoAsync(id, on, onDelay, off, offDelay, token);
            SetStatus(Lang.T("Automatski tajmeri sačuvani su na uređaju."));
        });
    }

    private async void RefreshRelayCountdown(object sender, RoutedEventArgs e) => await ReadCurrentCountdownAsync();

    private Task ReadCurrentCountdownAsync() =>
        RunRelayOperationAsync(Lang.T("Proveravam aktivni tajmer…"), async (device, id, token) =>
        {
            SetRelayCountdown(await device.ReadRelayCountdownAsync(id, token));
            SetStatus(Lang.F($"Tajmer osvežen · {device.Name}"));
        });

    private async void StartRelayCountdown(object sender, RoutedEventArgs e)
    {
        if (!TrySeconds(RelayCountdownSeconds.Text, out var seconds) || seconds <= 0)
        {
            SetStatus(Lang.T("Unesi trajanje jednokratnog tajmera veće od nule."), true);
            return;
        }
        var on = RelayCountdownAction.SelectedIndex == 0;
        var action = on ? Lang.T("uključiti") : Lang.T("isključiti");
        if (!Confirm(Lang.T("Pokretanje tajmera"), Lang.F($"Relej će se odmah {action} i ponovo promeniti stanje posle {FormatSeconds(seconds)} s. Pokrenuti tajmer?"), Lang.T("Pokreni"))) return;
        await RunRelayOperationAsync(Lang.T("Pokrećem jednokratni tajmer…"), async (device, id, token) =>
        {
            await device.StartRelayCountdownAsync(id, on, seconds, token);
            SetRelayCountdown(await device.ReadRelayCountdownAsync(id, token));
            SetStatus(countdown?.Seconds > 0 ? Lang.T("Jednokratni tajmer je pokrenut.") : Lang.T("Komanda je poslata. Uređaj trenutno ne prijavljuje aktivan tajmer."));
        });
    }

    private async void CancelRelayCountdown(object sender, RoutedEventArgs e)
    {
        await RunRelayOperationAsync(Lang.T("Otkazujem aktivni tajmer…"), async (device, id, token) =>
        {
            var state = await device.CancelRelayCountdownAsync(id, token);
            SetRelayCountdown(state);
            SetStatus(state.Seconds > 0
                ? Lang.T("Uređaj i dalje prijavljuje aktivan tajmer. Proveri automatsko uključivanje i isključivanje.")
                : Lang.T("Uređaj više ne prijavljuje aktivan tajmer."), state.Seconds > 0);
        });
    }

    private void SetRelayCountdown(RelayCountdown state)
    {
        countdown = state;
        countdownReadAt = Stopwatch.GetTimestamp();
        RenderRelayCountdown();
        if (state.Seconds > 0) countdownDisplayTimer.Start();
        else countdownDisplayTimer.Stop();
    }

    private void RenderRelayCountdown()
    {
        if (countdown is null) return;
        double remaining = countdown.Seconds - Stopwatch.GetElapsedTime(countdownReadAt).TotalSeconds;
        CancelCountdownButton.IsEnabled = remaining > 0 && countdown.Output.HasValue;
        if (remaining <= 0)
        {
            countdownDisplayTimer.Stop();
            RelayCountdownState.Text = countdown.Seconds > 0
                ? Lang.T("Odbrojavanje je isteklo. Osveži tajmer za trenutno stanje releja.")
                : countdown.Output is bool on ? Lang.F($"Relej je {(on ? Lang.T("uključen") : Lang.T("isključen"))} · nema aktivnog tajmera")
                : Lang.T("Uređaj ne prijavljuje aktivan tajmer.");
            return;
        }
        var type = countdown.Type switch
        {
            "auto_on" => Lang.T("Automatsko uključivanje"), "auto_off" => Lang.T("Automatsko isključivanje"),
            "power_restore_delay" => Lang.T("Odlaganje posle povratka struje"), "toggle_after" => Lang.T("Jednokratni tajmer"),
            _ => Lang.T("Aktivan tajmer")
        };
        RelayCountdownState.Text = Lang.F($"{type} · preostalo {Math.Ceiling(remaining):0} s");
    }

    private async Task RefreshRelaySchedulesAsync(ShellyDevice device, int id, int? selectId, CancellationToken token, string? selectLegacyRule = null)
    {
        var jobs = await device.ReadRelaySchedulesAsync(id, token);
        RelayScheduleList.ItemsSource = jobs;
        ScheduleEmpty.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DeleteAllSchedulesButton.IsEnabled = jobs.Count != 0 && (legacySchedules || device.CanUseRpc("Schedule.DeleteAll"));
        ScheduleLoadHint.Text = legacySchedules
            ? Lang.T("Uključi ili isključi sve rasporede za izabrani relej. Termini koriste lokalno vreme uređaja.")
            : Lang.T("Rasporedi koriste vremensku zonu podešenu na uređaju.");
        RelayScheduleList.SelectedItem = jobs.FirstOrDefault(job => job.Id == selectId) ??
            (selectLegacyRule is null ? null : jobs.LastOrDefault(job => job.LegacyRule == selectLegacyRule));
        if (RelayScheduleList.SelectedItem is null) EditRelaySchedule(null);
    }

    private void ResizeScheduleTable(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width - SystemParameters.VerticalScrollBarWidth - 2;
        if (width <= 0) return;
        ScheduleTimeColumn.Width = Math.Max(100, width * .16);
        ScheduleStatusColumn.Width = Math.Max(88, width * .14);
        var remaining = Math.Max(205, width - ScheduleTimeColumn.Width.Value - ScheduleStatusColumn.Width.Value);
        ScheduleDaysColumn.Width = remaining * .39;
        ScheduleActionColumn.Width = remaining * .61;
    }

    private void RelayScheduleSelected(object sender, SelectionChangedEventArgs e) => EditRelaySchedule(RelayScheduleList.SelectedItem as RelaySchedule);

    private void NewRelaySchedule(object sender, RoutedEventArgs e)
    {
        RelayScheduleList.SelectedItem = null;
        EditRelaySchedule(null);
        RelayScheduleTime.Focus();
    }

    private void EditRelaySchedule(RelaySchedule? job)
    {
        editingRelaySchedule = job;
        ScheduleEvaluation.Text = "";
        RelayScheduleHeading.Text = job is null ? Lang.T("Novi raspored") : Lang.F($"Izmena rasporeda #{job.Id}");
        DeleteScheduleButton.IsEnabled = job is not null;
        ToggleScheduleButton.IsEnabled = legacySchedules || job is not null;
        var enabled = legacySchedules ? loadedRelaySettings?.LegacyScheduleEnabled == true : job?.Enabled == true;
        ToggleScheduleButton.Content = legacySchedules
            ? enabled ? Lang.T("Isključi rasporede releja") : Lang.T("Uključi rasporede releja")
            : enabled ? Lang.T("Isključi izabrani") : Lang.T("Uključi izabrani");
        ScheduleModes.Visibility = legacySchedules ? Visibility.Collapsed : Visibility.Visible;
        EvaluateScheduleButton.Visibility = !legacySchedules && Selected?.CanUseRpc("Schedule.Eval") == true
            ? Visibility.Visible : Visibility.Collapsed;
        ScheduleEnabled.IsChecked = job?.Enabled ?? true;
        RelayCron.Text = job?.Time ?? "0 0 8 * * MON-FRI";
        var time = new TimeOnly(8, 0);
        var days = new HashSet<string>(RelaySchedule.DayCodes, StringComparer.OrdinalIgnoreCase);
        var weekly = job is null || RelaySchedule.TryReadWeeklyTime(job.Time, out time, out days);
        AdvancedScheduleTime.IsChecked = !legacySchedules && !weekly;
        RelayScheduleTime.Text = time.ToString("HH:mm", CultureInfo.InvariantCulture);
        for (var index = 0; index < RelaySchedule.DayCodes.Length; index++)
            ((CheckBox)ScheduleDays.Children[index]).IsChecked = days.Contains(RelaySchedule.DayCodes[index]);
        ScheduleTimeModeChanged(this, new RoutedEventArgs());

        var relay = TimerRelay.SelectedItem as Channel;
        ScheduleRelay.ItemsSource = legacySchedules ? new[] { relay } : TimerRelay.ItemsSource;
        ScheduleRelay.IsEnabled = !legacySchedules;
        var call = job?.Calls.Count == 1 ? job.Calls[0] : null;
        var args = call.At("params") as JsonObject;
        var target = args.Number("id");
        ScheduleRelay.SelectedItem = ScheduleRelay.Items.OfType<Channel>().FirstOrDefault(channel => channel.Id == target) ?? relay;
        var firmwareSupported = !legacySchedules && Selected?.CanScheduleFirmwareUpdate == true;
        var firmwareAction = firmwareSupported && RelaySchedule.IsStableFirmwareUpdate(call);
        var action = firmwareAction ? "firmware" : RelaySchedule.RelayAction(call);
        preserveScheduleCalls = job is not null && !firmwareAction && (action is null || target is null || args is null ||
            !ScheduleRelay.Items.OfType<Channel>().Any(channel => channel.Id == target) ||
            args.Any(pair => pair.Key is not ("id" or "on" or "toggle_after" or "tag")) ||
            call is not JsonObject callObject || callObject.Count != 2);
        if (preserveScheduleCalls && target.HasValue) ScheduleRelay.SelectedItem = relay;
        var actions = new List<TimerChoice> { new("on", Lang.T("Uključi")), new("off", Lang.T("Isključi")) };
        if (!legacySchedules) actions.Add(new("toggle", Lang.T("Promeni stanje")));
        if (firmwareSupported) actions.Add(new("firmware", Lang.T("Ažuriraj firmver")));
        ScheduleAction.ItemsSource = actions;
        ScheduleAction.SelectedItem = actions.FirstOrDefault(choice => choice.Value == action) ?? actions[0];
        ScheduleFlipDelay.Text = args.Number("toggle_after") is double delay ? FormatSeconds(delay) : "";
        ScheduleActionFields.Visibility = preserveScheduleCalls ? Visibility.Collapsed : Visibility.Visible;
        PreservedScheduleActions.Visibility = preserveScheduleCalls ? Visibility.Visible : Visibility.Collapsed;
        UpdateScheduleActionFields();
        SaveScheduleButton.IsEnabled = !legacySchedules || weekly;
    }

    private void ScheduleTimeModeChanged(object sender, RoutedEventArgs e)
    {
        var advanced = AdvancedScheduleTime.IsChecked == true;
        WeeklyScheduleFields.Visibility = advanced ? Visibility.Collapsed : Visibility.Visible;
        RelayCron.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
        ScheduleEvaluation.Text = "";
    }

    private void ScheduleClockChanged(object sender, TextChangedEventArgs e)
    {
        if (ScheduleClockPreview is null) return;
        if (ScheduleEvaluation is not null) ScheduleEvaluation.Text = "";
        ScheduleClockPreview.Text = RelaySchedule.TryParseClock(RelayScheduleTime.Text, out var time)
            ? Lang.F($"Shelly prikaz u 12 h · {time.ToString("h:mm tt", CultureInfo.InvariantCulture)}")
            : Lang.T("00:00 je ponoć · 12:00 je podne");
    }

    private void ScheduleActionChanged(object sender, SelectionChangedEventArgs e) => UpdateScheduleActionFields();

    private void UpdateScheduleActionFields()
    {
        if (ScheduleFirmwareHint is null) return;
        var action = (ScheduleAction.SelectedItem as TimerChoice)?.Value;
        ScheduleRelay.Visibility = action == "firmware" ? Visibility.Collapsed : Visibility.Visible;
        ScheduleFlipFields.Visibility = !legacySchedules && action is "on" or "off" ? Visibility.Visible : Visibility.Collapsed;
        ScheduleFirmwareHint.Visibility = action == "firmware" && !preserveScheduleCalls ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool TryScheduleTime(out string timespec, out string legacyTime)
    {
        timespec = RelayCron.Text.Trim();
        legacyTime = "";
        if (!legacySchedules && AdvancedScheduleTime.IsChecked == true)
        {
            if (timespec.Length > 0) return true;
            SetStatus(Lang.T("Unesi cron izraz za raspored."), true);
            return false;
        }
        if (!RelaySchedule.TryParseClock(RelayScheduleTime.Text, out var time))
        {
            SetStatus(Lang.T("Unesi vreme od 00:00 do 23:59. Za osam minuta posle ponoći unesi 00:08."), true);
            return false;
        }
        var dayCodes = RelaySchedule.DayCodes;
        var days = Enumerable.Range(0, dayCodes.Length).Where(index => ((CheckBox)ScheduleDays.Children[index]).IsChecked == true).ToArray();
        if (days.Length == 0)
        {
            SetStatus(Lang.T("Izaberi bar jedan dan u nedelji."), true);
            return false;
        }
        (timespec, legacyTime) = RelaySchedule.FormatWeekly(time, days);
        return true;
    }

    private async void SaveRelaySchedule(object sender, RoutedEventArgs e)
    {
        if (!TryScheduleTime(out var time, out var legacyTime)) return;
        var previous = editingRelaySchedule;
        var enabled = ScheduleEnabled.IsChecked == true;
        var action = (ScheduleAction.SelectedItem as TimerChoice)?.Value;
        JsonArray? calls = null;
        if (!legacySchedules && !preserveScheduleCalls && action == "firmware")
        {
            if (Selected?.CanScheduleFirmwareUpdate != true) return;
            // Editing an existing firmware schedule keeps its original RPC metadata.
            if (previous?.Calls.Count != 1 || !RelaySchedule.IsStableFirmwareUpdate(previous.Calls[0]))
                calls = [RelaySchedule.StableFirmwareUpdateCall()];
        }
        else if (!legacySchedules && !preserveScheduleCalls)
        {
            if (ScheduleRelay.SelectedItem is not Channel target || action is null) return;
            var args = new JsonObject { ["id"] = target.Id };
            if (previous?.Calls[0].At("params").At("tag") is { } tag) args["tag"] = tag.DeepClone();
            if (action != "toggle")
            {
                args["on"] = action == "on";
                if (!string.IsNullOrWhiteSpace(ScheduleFlipDelay.Text))
                {
                    if (!TrySeconds(ScheduleFlipDelay.Text, out var delay) || delay <= 0)
                    {
                        SetStatus(Lang.T("Unesi trajanje radnje veće od nule ili ostavi polje prazno."), true);
                        return;
                    }
                    args["toggle_after"] = delay;
                }
            }
            calls = [new JsonObject { ["method"] = action == "toggle" ? "Switch.Toggle" : "Switch.Set", ["params"] = args }];
        }
        await RunRelayOperationAsync(Lang.T("Čuvam raspored na uređaju…"), async (device, id, token) =>
        {
            if (enabled)
            {
                var proposedCalls = legacySchedules
                    ? new JsonArray(new JsonObject { ["method"] = "Switch.Set", ["params"] = new JsonObject { ["id"] = id, ["on"] = action == "on" } })
                    : calls ?? previous?.Calls ?? [];
                if (!await ConfirmScheduleConflictsAsync(device, id, new(previous?.Id ?? -1, true, time, proposedCalls, null), token))
                    return;
            }
            int? savedId = previous?.Id;
            string? legacyRule = null;
            if (legacySchedules)
            {
                legacyRule = $"{legacyTime}-{action}";
                await device.WriteLegacyScheduleAsync(id, previous, legacyRule, token);
            }
            else
            {
                var result = await device.SaveRelayScheduleAsync(previous, enabled, time, calls, token);
                if (result.Number("id") is double createdId) savedId = (int)createdId;
            }
            await RefreshRelaySchedulesAsync(device, id, savedId, token, legacyRule);
            if (RelayScheduleList.SelectedItem is RelaySchedule saved)
            {
                var days = saved.DaysLabel;
                var when = days == "—" ? saved.TimeLabel : $"{saved.TimeLabel} · {days}";
                ScheduleEvaluation.Text = Lang.F($"Sačuvano na uređaju · {when}");
                SetStatus(Lang.F($"Raspored je sačuvan · {when}"));
            }
            else SetStatus(Lang.T("Raspored je sačuvan. Učitaj listu za potvrdu termina."));
        });
    }

    private async void ToggleRelaySchedule(object sender, RoutedEventArgs e)
    {
        var job = editingRelaySchedule;
        if (!legacySchedules && job is null) return;
        var enabled = legacySchedules ? loadedRelaySettings?.LegacyScheduleEnabled != true : job?.Enabled != true;
        await RunRelayOperationAsync(Lang.T("Menjam aktivnost rasporeda…"), async (device, id, token) =>
        {
            if (enabled && !legacySchedules && job is not null && !await ConfirmScheduleConflictsAsync(device, id, job, token))
                return;
            await device.SetScheduleEnabledAsync(id, job, enabled, token);
            if (legacySchedules) loadedRelaySettings = await device.ReadRelaySettingsAsync(id, token);
            await RefreshRelaySchedulesAsync(device, id, job?.Id, token);
            SetStatus(enabled ? Lang.T("Raspored je uključen na uređaju.") : Lang.T("Raspored je isključen na uređaju."));
        });
    }

    private async void DeleteRelaySchedule(object sender, RoutedEventArgs e)
    {
        if (editingRelaySchedule is not { } job ||
            !Confirm(Lang.T("Brisanje rasporeda"), Lang.F($"Obrisati raspored #{job.Id} sa uređaja?"), Lang.T("Obriši"))) return;
        await RemoveRelayScheduleAsync(job);
    }

    private async void DeleteAllRelaySchedules(object sender, RoutedEventArgs e)
    {
        var scope = legacySchedules ? Lang.T("za izabrani relej") : Lang.T("sa ovog uređaja, uključujući rasporede za druge izlaze i radnje");
        if (!Confirm(Lang.T("Brisanje svih rasporeda"), Lang.F($"Obrisati sve rasporede {scope}?"), Lang.T("Obriši sve"))) return;
        await RemoveRelayScheduleAsync(null);
    }

    private Task RemoveRelayScheduleAsync(RelaySchedule? job) =>
        RunRelayOperationAsync(Lang.T("Brišem raspored…"), async (device, id, token) =>
        {
            await device.DeleteRelayScheduleAsync(id, job, token);
            await RefreshRelaySchedulesAsync(device, id, null, token);
            SetStatus(job is null ? Lang.T("Svi rasporedi u izabranom opsegu su obrisani.") : Lang.T("Raspored je obrisan."));
        });

    private async void EvaluateRelaySchedule(object sender, RoutedEventArgs e)
    {
        if (!TryScheduleTime(out var time, out _)) return;
        await RunRelayOperationAsync(Lang.T("Proveravam termin na uređaju…"), async (device, _, token) =>
        {
            ScheduleEvaluation.Text = "";
            var result = await device.EvaluateRelayScheduleAsync(time, token);
            ScheduleEvaluation.Text = result.Number("next") is double next && next is > 0 and <= 253402300799
                ? Lang.F($"Sledeći termin · {InScheduleZone(DateTimeOffset.FromUnixTimeSeconds((long)next)):dd.MM.yyyy. HH:mm:ss zzz} · {scheduleClock?.Zone?.Id ?? "UTC"}")
                : Lang.T("Uređaj nije vratio sledeći termin.");
            SetStatus(Lang.T("Provera termina je završena."));
        });
    }

    private static bool TrySeconds(string text, out double seconds) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out seconds)
        && double.IsFinite(seconds) && seconds >= 0;

    private static string FormatSeconds(double seconds) => seconds.ToString("0.#########", CultureInfo.InvariantCulture);
}
