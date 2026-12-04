namespace ShellyDesk;

internal sealed record DeviceScheduleSet(string DeviceKey, string DeviceName, int Generation, int? LegacyChannel,
    RelaySchedule[] Jobs)
{
    public override string ToString() => LegacyChannel is int channel
        ? Lang.F($"{DeviceName} · relej {channel + 1}") : DeviceName;
}

internal sealed record ScheduleOccurrence(string DeviceKey, string DeviceName, int JobId, int? ChannelId, string? Action,
    string Description, DateTimeOffset Time)
{
    public string When => Time.ToLocalTime().ToString("ddd, d MMM HH:mm:ss", Lang.Culture);
    public string Device => ChannelId is int channel ? Lang.F($"{DeviceName} · relej {channel + 1}") : DeviceName;
    public string Warning { get; set; } = "";

    public static void MarkConflicts(IEnumerable<ScheduleOccurrence> occurrences)
    {
        foreach (var group in occurrences.Where(row => row.ChannelId.HasValue && row.Action is "on" or "off")
                     .GroupBy(row => (row.DeviceKey, row.ChannelId, row.Time)))
        {
            if (!group.Any(row => row.Action == "on") || !group.Any(row => row.Action == "off")) continue;
            foreach (var row in group) row.Warning = Lang.T("Suprotne komande");
        }
    }

    public static IEnumerable<DateTimeOffset> WeeklyTimes(RelaySchedule job, TimeZoneInfo zone, DateTimeOffset from, DateTimeOffset until)
    {
        if (!RelaySchedule.TryReadWeeklyTime(job.Time, out var time, out var days)) yield break;
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(until, zone).DateTime);
        for (; date <= last; date = date.AddDays(1))
        {
            if (!days.Contains(RelaySchedule.DayCodes[((int)date.DayOfWeek + 6) % 7])) continue;
            var local = date.ToDateTime(time);
            if (zone.IsInvalidTime(local)) continue;
            var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
            var instant = new DateTimeOffset(local, offset).ToUniversalTime();
            if (instant >= from && instant < until) yield return instant;
        }
    }
}

internal static class ScheduleConflicts
{
    public static string? Reason(RelaySchedule candidate, RelaySchedule existing)
    {
        var proposed = Actions(candidate);
        var scheduled = Actions(existing);
        if ((proposed.Firmware && scheduled.RelayIds.Count > 0) || (scheduled.Firmware && proposed.RelayIds.Count > 0))
            return "Ažuriranje firmvera i promena releja u isto vreme.";
        if (proposed.Firmware && scheduled.Firmware)
            return "Dva ažuriranja firmvera u isto vreme.";
        return proposed.RelayIds.Overlaps(scheduled.RelayIds) ? "Dve radnje za isti relej u isto vreme." : null;
    }

    private static (bool Firmware, HashSet<int> RelayIds) Actions(RelaySchedule job)
    {
        var firmware = job.Calls.Any(call => string.Equals(call.Str("method"), "Shelly.Update", StringComparison.OrdinalIgnoreCase));
        var ids = job.Calls.Where(call => RelaySchedule.RelayAction(call) is not null)
            .Select(call => call.At("params").Number("id")).OfType<double>().Select(id => (int)id).ToHashSet();
        return (firmware, ids);
    }
}
