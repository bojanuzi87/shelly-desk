using System.Windows;
using System.Windows.Controls;

namespace ShellyDesk;

public partial class MainWindow
{
    private void OpenScheduleOverview(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedItem = ScheduleOverviewTab;

    private void ScheduleOverviewSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, WorkspaceTabs) && WorkspaceTabs.SelectedItem == ScheduleOverviewTab &&
            WeekScheduleTable.ItemsSource is null && LocalScheduleTargets().Length > 0) RefreshScheduleOverview(sender, e);
    }

    private async void RefreshScheduleOverview(object sender, RoutedEventArgs e)
    {
        await RunAsync(Lang.T("Čitam rasporede sa lokalnih uređaja…"), async token =>
        {
            var from = DateTimeOffset.UtcNow;
            var until = from.AddDays(7);
            var occurrences = new List<ScheduleOccurrence>();
            var notes = new List<string>();
            foreach (var device in LocalScheduleTargets())
            {
                if (device.IsOffline)
                {
                    notes.Add(Lang.F($"{device.Name} · uređaj je nedostupan."));
                    continue;
                }
                await WithScheduleDeviceAsync(device, notes, async () =>
                {
                    TimeZoneInfo? zone = null;
                    var zoneChecked = false;
                    foreach (var job in (await device.ReadDeviceSchedulesAsync(token)).SelectMany(set => set.Jobs).Where(job => job.Enabled))
                    {
                        var times = new List<DateTimeOffset>();
                        try
                        {
                            if (device.Info?.Generation == 1)
                            {
                                if (!zoneChecked)
                                {
                                    zoneChecked = true;
                                    zone = await device.ReadScheduleZoneAsync(token);
                                }
                                if (zone is null || !RelaySchedule.TryReadWeeklyTime(job.Time, out _, out _))
                                {
                                    notes.Add(Lang.F($"{device.Name} · termin rasporeda #{job.Id} nije mogao da se izračuna."));
                                    continue;
                                }
                                times.AddRange(ScheduleOccurrence.WeeklyTimes(job, zone, from, until));
                            }
                            else
                            {
                                var cursor = from.ToUnixTimeSeconds();
                                while (times.Count < 20)
                                {
                                    var result = await device.EvaluateRelayScheduleAsync(job.Time, token, cursor);
                                    if (result.Number("next") is not double next || next >= until.ToUnixTimeSeconds()) break;
                                    if (next <= cursor) throw new InvalidOperationException();
                                    cursor = (long)next;
                                    times.Add(DateTimeOffset.FromUnixTimeSeconds(cursor));
                                }
                                if (times.Count == 20) notes.Add(Lang.F($"{device.Name} · prikazano je prvih 20 termina rasporeda #{job.Id}."));
                            }
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested && CanLoseConnection(ex))
                        {
                            if (device.Info?.Generation != 1 && RelaySchedule.TryReadWeeklyTime(job.Time, out _, out _))
                            {
                                if (!zoneChecked)
                                {
                                    zoneChecked = true;
                                    try { zone = await device.ReadScheduleZoneAsync(token); }
                                    catch (Exception error) when (!token.IsCancellationRequested && CanLoseConnection(error)) { }
                                }
                                if (zone is not null)
                                {
                                    times.Clear();
                                    times.AddRange(ScheduleOccurrence.WeeklyTimes(job, zone, from, until));
                                }
                            }
                            if (times.Count == 0) notes.Add(Lang.F($"{device.Name} · termin rasporeda #{job.Id} nije mogao da se izračuna."));
                        }

                        foreach (var time in times)
                        {
                            var actions = job.Calls.Select(call => (Action: RelaySchedule.RelayAction(call), Id: call.At("params").Number("id"),
                                Delay: call.At("params").Number("toggle_after"))).ToArray();
                            if (actions.Length == 0) occurrences.Add(new(device.SceneKey, device.Name, job.Id, null, null, job.Time, time));
                            foreach (var action in actions)
                            {
                                var label = action.Action switch
                                {
                                    "on" => Lang.T("Uključi"), "off" => Lang.T("Isključi"), "toggle" => Lang.T("Promeni stanje"),
                                    _ => job.ActionLabel
                                };
                                if (action.Action is not null && action.Delay is double delay)
                                    label += Lang.F($" · povratak za {delay:g} s");
                                occurrences.Add(new(device.SceneKey, device.Name, job.Id, action.Action is null ? null : (int?)action.Id,
                                    action.Action, label, time));
                            }
                        }
                    }
                }, token);
            }
            ScheduleOccurrence.MarkConflicts(occurrences);
            WeekScheduleTable.ItemsSource = occurrences.OrderBy(row => row.Time).ThenBy(row => row.DeviceName).ToArray();
            WeekScheduleSummary.Text = Lang.F($"Pronađeno termina: {occurrences.Count}.") +
                (notes.Count > 0 ? "\n" + string.Join("\n", notes.Distinct()) : "");
            SetStatus(Lang.T("Pregled rasporeda je osvežen."));
        });
    }

    private ShellyDevice[] LocalScheduleTargets() =>
        devices.Where(device => device.CanConfigure && !device.IsBluetooth && device.Info is not null).ToArray();

    private async Task WithScheduleDeviceAsync(ShellyDevice device, List<string> errors, Func<Task> read, CancellationToken token)
    {
        try
        {
            await WithLoginAsync(device, async () =>
            {
                await device.IdentifyAsync(token);
                await read();
            });
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            errors.Add($"{device.Name} · {DeskErrors.Describe(error)}");
        }
    }
}
