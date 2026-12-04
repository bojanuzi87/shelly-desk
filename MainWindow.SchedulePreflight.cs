namespace ShellyDesk;

public partial class MainWindow
{
    private async Task<bool> ConfirmScheduleConflictsAsync(ShellyDevice device, int relayId, RelaySchedule candidate, CancellationToken token)
    {
        var warnings = new List<string>();
        var partial = false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var check = limit.Token;
        try
        {
            var clock = await device.ReadScheduleClockAsync(check);
            if (clock?.Synchronized == false)
                warnings.Add(Lang.T("Sat uređaja nije sinhronizovan. Raspored možda neće biti izvršen u očekivano vreme."));
            else if (clock?.Synchronized is null)
                warnings.Add(Lang.T("Sinhronizacija sata uređaja nije mogla da se proveri."));

            var from = DateTimeOffset.UtcNow;
            var until = from.AddDays(7);
            var timesBySpec = new Dictionary<string, DateTimeOffset[]>(StringComparer.Ordinal);
            var jobs = await device.ReadRelaySchedulesAsync(relayId, check);
            foreach (var existing in jobs.Where(job => job.Enabled && job.Id != candidate.Id))
            {
                if (ScheduleConflicts.Reason(candidate, existing) is not { } reason) continue;
                var candidateTimes = await TimesAsync(candidate);
                var otherTimes = await TimesAsync(existing);
                var clash = candidateTimes.Intersect(otherTimes).Order().FirstOrDefault();
                if (clash == default) continue;
                var knownZone = clock?.Zone;
                var display = knownZone is null ? clash : TimeZoneInfo.ConvertTime(clash, knownZone);
                warnings.Add(Lang.F($"Raspored #{existing.Id} · {display:ddd HH:mm zzz} · {Lang.T(reason)}"));
            }

            async Task<DateTimeOffset[]> TimesAsync(RelaySchedule job)
            {
                if (timesBySpec.TryGetValue(job.Time, out var cached)) return cached;
                if (clock?.Zone is { } zone && RelaySchedule.TryReadWeeklyTime(job.Time, out _, out _))
                    return timesBySpec[job.Time] = ScheduleOccurrence.WeeklyTimes(job, zone, from, until).ToArray();
                if (device.Info?.Generation == 1 || !device.CanUseRpc("Schedule.Eval"))
                {
                    partial = true;
                    return timesBySpec[job.Time] = [];
                }
                var dates = new List<DateTimeOffset>();
                var cursor = from.ToUnixTimeSeconds();
                while (dates.Count < 32)
                {
                    var result = await device.EvaluateRelayScheduleAsync(job.Time, check, cursor);
                    if (result.Number("next") is not double next || next == 0 || next >= until.ToUnixTimeSeconds()) break;
                    if (next <= cursor)
                    {
                        partial = true;
                        break;
                    }
                    cursor = (long)next;
                    dates.Add(DateTimeOffset.FromUnixTimeSeconds(cursor));
                }
                if (dates.Count == 32) partial = true;
                return timesBySpec[job.Time] = dates.ToArray();
            }
        }
        catch (Exception ex) when (ex is not LoginException && !token.IsCancellationRequested && CanLoseConnection(ex))
        {
            partial = true;
        }
        if (partial) warnings.Add(Lang.T("Nije bilo moguće proveriti sve termine za narednih 7 dana."));
        if (warnings.Count == 0) return true;
        var details = string.Join("\n", warnings.Take(7));
        if (warnings.Count > 7) details += "\n" + Lang.F($"Još upozorenja: {warnings.Count - 7}.");
        if (Confirm(Lang.T("Provera rasporeda"), details, Lang.T("Nastavi"))) return true;
        SetStatus(Lang.T("Izmena rasporeda je otkazana."));
        return false;
    }
}
