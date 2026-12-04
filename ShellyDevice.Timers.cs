using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;

namespace ShellyDesk;

internal sealed record RelaySettings(string? PowerOn, bool AutoOn, double AutoOnDelay,
    bool AutoOff, double AutoOffDelay, bool? RestoreDelayEnabled, double? RestoreDelay, bool? LegacyScheduleEnabled);

internal sealed record RelayCountdown(bool? Output, double Seconds, string? Type);

internal sealed record RelaySchedule(int Id, bool Enabled, string Time, JsonArray Calls, string? LegacyRule)
{
    public static readonly string[] DayCodes = ["MON", "TUE", "WED", "THU", "FRI", "SAT", "SUN"];
    public static string[] DayLabels => [Lang.T("Pon"), Lang.T("Uto"), Lang.T("Sre"), Lang.T("Čet"), Lang.T("Pet"), Lang.T("Sub"), Lang.T("Ned")];

    public static bool TryParseClock(string text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    public static (string Timespec, string LegacyTime) FormatWeekly(TimeOnly time, IReadOnlyList<int> days)
    {
        var daysField = days.Count == DayCodes.Length ? "*" : string.Join(',', days.Select(index => DayCodes[index]));
        var cron = FormattableString.Invariant($"0 {time.Minute} {time.Hour} * * {daysField}");
        return (cron, $"{time.ToString("HHmm", CultureInfo.InvariantCulture)}-{string.Concat(days)}");
    }

    public static string? RelayAction(JsonNode? call)
    {
        var method = call.Str("method");
        if (string.Equals(method, "Switch.Toggle", StringComparison.OrdinalIgnoreCase)) return "toggle";
        if (!string.Equals(method, "Switch.Set", StringComparison.OrdinalIgnoreCase)) return null;
        return call.At("params").Bool("on") switch { true => "on", false => "off", _ => null };
    }

    public static bool IsStableFirmwareUpdate(JsonNode? call) =>
        call is JsonObject firmware && firmware.All(field => field.Key is "method" or "params" or "origin") &&
        string.Equals(firmware.Str("method"), "Shelly.Update", StringComparison.OrdinalIgnoreCase) &&
        firmware.At("params") is JsonObject { Count: 1 } parameters && parameters.Str("stage") == "stable";

    public static JsonObject StableFirmwareUpdateCall() => new()
    {
        ["method"] = "Shelly.Update",
        ["params"] = new JsonObject { ["stage"] = "stable" }
    };

    public string StateLabel => Enabled ? Lang.T("Aktivan") : Lang.T("Neaktivan");
    public string TimeLabel => TryReadWeeklyTime(Time, out var time, out _)
        ? time.ToString("HH:mm", CultureInfo.InvariantCulture) : Time;
    public string DaysLabel => TryReadWeeklyTime(Time, out _, out var days)
        ? days.Count == DayCodes.Length ? Lang.T("svaki dan") : string.Join(", ", DayLabels.Where((_, index) => days.Contains(DayCodes[index])))
        : "—";

    public string ActionLabel
    {
        get
        {
            return string.Join(" + ", Calls.Select(call =>
            {
                var args = call.At("params");
                var action = RelayAction(call) switch
                {
                    "on" => Lang.T("Uključi"),
                    "off" => Lang.T("Isključi"),
                    "toggle" => Lang.T("Promeni stanje"),
                    _ when string.Equals(call.Str("method"), "Shelly.Update", StringComparison.OrdinalIgnoreCase) => Lang.T("Ažuriraj firmver"),
                    _ => call.Str("method") ?? Lang.T("Akcija uređaja")
                };
                if (args.Number("id") is double id) action += Lang.F($" · relej {id + 1}");
                if (args.Number("toggle_after") is double delay) action += $" · {delay:g} s";
                return action;
            }));
        }
    }

    public override string ToString() => $"#{Id} · {StateLabel} · {TimeLabel} · {DaysLabel} · {ActionLabel}";

    public static bool TryReadWeeklyTime(string timespec, out TimeOnly time, out HashSet<string> days)
    {
        time = new(8, 0);
        days = new(DayCodes, StringComparer.OrdinalIgnoreCase);
        var fields = timespec.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 6 || !int.TryParse(fields[0], out var second) || second != 0 || fields[3] != "*" || fields[4] != "*" ||
            !int.TryParse(fields[1], out var minute) || minute is < 0 or > 59 ||
            !int.TryParse(fields[2], out var hour) || hour is < 0 or > 23) return false;
        if (fields[5] != "*")
        {
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in fields[5].ToUpperInvariant().Split(','))
            {
                var range = group.Split('-');
                var first = DayIndex(range[0]);
                var last = DayIndex(range[^1]);
                if (range.Length > 2 || first < 0 || last < first) return false;
                for (var index = first; index <= last; index++) selected.Add(DayCodes[(index + 6) % 7]);
            }
            days = selected;
        }
        time = new(hour, minute);
        return true;

        static int DayIndex(string value)
        {
            if (value.Length == 1 && value[0] is >= '0' and <= '6') return value[0] - '0';
            var index = Array.IndexOf(DayCodes, value);
            return index < 0 ? -1 : (index + 1) % 7;
        }
    }
}

internal sealed partial class ShellyDevice
{
    private bool LegacyRelay => Info?.Generation == 1;

    private Task<JsonNode?> RelayConfigAsync(int id, CancellationToken token) =>
        LegacyRelay ? HttpAsync($"settings/relay/{id}", null, token) : RpcAsync("Switch.GetConfig", new { id }, token);

    public async Task<RelaySettings> ReadRelaySettingsAsync(int id, CancellationToken token)
    {
        var config = await RelayConfigAsync(id, token);
        if (config is not JsonObject) throw new InvalidDataException(Lang.T("Uređaj nije vratio podešavanja releja."));
        var on = config.Number("auto_on") ?? 0;
        var off = config.Number("auto_off") ?? 0;
        return LegacyRelay
            ? new(config.Str("default_state"), on > 0, on, off > 0, off, null, null, config.Bool("schedule"))
            : new(config.Str("initial_state"), config.Bool("auto_on") == true, config.Number("auto_on_delay") ?? 0,
                config.Bool("auto_off") == true, config.Number("auto_off_delay") ?? 0,
                config.Bool("power_restore_delay_enable"), config.Number("power_restore_delay"), null);
    }

    public Task<JsonNode?> SaveRelayPowerAsync(int id, string state, bool? delayEnabled, double? delay, CancellationToken token)
    {
        if (LegacyRelay) return HttpAsync($"settings/relay/{id}?default_state={Uri.EscapeDataString(state)}", null, token);
        var config = new JsonObject { ["initial_state"] = state };
        if (delayEnabled.HasValue && delay.HasValue)
        {
            config["power_restore_delay_enable"] = delayEnabled.Value;
            config["power_restore_delay"] = delay.Value;
        }
        return RpcAsync("Switch.SetConfig", new { id, config }, token);
    }

    public Task<JsonNode?> SaveRelayAutoAsync(int id, bool autoOn, double onDelay, bool autoOff, double offDelay, CancellationToken token) =>
        LegacyRelay
            ? HttpAsync($"settings/relay/{id}?auto_on={WireSeconds(autoOn ? onDelay : 0)}&auto_off={WireSeconds(autoOff ? offDelay : 0)}", null, token)
            : RpcAsync("Switch.SetConfig", new { id, config = new { auto_on = autoOn, auto_on_delay = onDelay, auto_off = autoOff, auto_off_delay = offDelay } }, token);

    public Task<JsonNode?> StartRelayCountdownAsync(int id, bool output, double seconds, CancellationToken token) =>
        LegacyRelay
            ? HttpAsync($"relay/{id}?turn={(output ? "on" : "off")}&timer={WireSeconds(seconds)}", null, token)
            : RpcAsync("Switch.Set", new { id, on = output, toggle_after = seconds }, token);

    public async Task<RelayCountdown> CancelRelayCountdownAsync(int id, CancellationToken token)
    {
        var countdown = await ReadRelayCountdownAsync(id, token);
        if (countdown.Seconds <= 0) return countdown;
        if (countdown.Output is not bool output)
            throw new DeskOperationException(Lang.T("Uređaj ne podržava otkazivanje ovog tajmera."));
        if (countdown.Type == "power_restore_delay")
            await RpcAsync("Switch.Set", new { id, on = output }, token);
        else
            await StartRelayCountdownAsync(id, output, 0, token);
        return await ReadRelayCountdownAsync(id, token);
    }

    public async Task<RelayCountdown> ReadRelayCountdownAsync(int id, CancellationToken token)
    {
        if (LegacyRelay)
        {
            var state = await HttpAsync($"relay/{id}", null, token);
            return new(state.Bool("ison"), state.Bool("has_timer") == true ? Math.Max(0, state.Number("timer_remaining") ?? 0) : 0, null);
        }

        var status = await RpcAsync("Switch.GetStatus", new { id }, token);
        double remaining = 0;
        if (status.Number("timer_started_at") is double started && status.Number("timer_duration") is double duration && duration > 0)
        {
            var now = (await RpcAsync("Sys.GetStatus", null, token)).Number("unixtime") ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d;
            remaining = Math.Clamp(started + duration - now, 0, duration);
        }
        return new(status.Bool("output"), remaining, status.Str("timer_type"));
    }

    public async Task<IReadOnlyList<RelaySchedule>> ReadRelaySchedulesAsync(int id, CancellationToken token)
    {
        if (LegacyRelay)
        {
            var config = await RelayConfigAsync(id, token);
            return LegacyRules(config).Select((rule, index) => ParseLegacyRule(rule, index + 1, id, config.Bool("schedule") == true)).ToArray();
        }
        var response = await RpcAsync("Schedule.List", null, token);
        if (response.At("jobs") is not JsonArray jobs) throw new InvalidDataException(Lang.T("Uređaj nije vratio listu rasporeda."));
        return jobs.OfType<JsonObject>().Select(job => new RelaySchedule((int)(job.Number("id") ?? 0),
            job.Bool("enable") == true, job.Str("timespec") ?? "", job.At("calls") as JsonArray ?? [], null)).ToArray();
    }

    public Task<JsonNode?> SaveRelayScheduleAsync(RelaySchedule? previous, bool enabled, string time, JsonArray? calls, CancellationToken token)
    {
        var args = new JsonObject { ["enable"] = enabled, ["timespec"] = time };
        if (calls is not null) args["calls"] = calls.DeepClone();
        if (previous is null) return RpcAsync("Schedule.Create", args, token);
        args["id"] = previous.Id;
        return RpcAsync("Schedule.Update", args, token);
    }

    public Task<JsonNode?> SetScheduleEnabledAsync(int id, RelaySchedule? job, bool enabled, CancellationToken token) =>
        LegacyRelay
            ? HttpAsync($"settings/relay/{id}?schedule={(enabled ? "true" : "false")}", null, token)
            : RpcAsync("Schedule.Update", new { id = job!.Id, enable = enabled }, token);

    public Task DeleteRelayScheduleAsync(int id, RelaySchedule? job, CancellationToken token) =>
        LegacyRelay
            ? WriteLegacyScheduleAsync(id, job, null, token)
            : job is null ? RpcAsync("Schedule.DeleteAll", null, token) : RpcAsync("Schedule.Delete", new { id = job.Id }, token);

    public Task<JsonNode?> EvaluateRelayScheduleAsync(string time, CancellationToken token, long? now = null) =>
        RpcAsync("Schedule.Eval", now is long timestamp ? new { timespec = time, now = timestamp } : new { timespec = time }, token);

    public async Task<TimeZoneInfo?> ReadScheduleZoneAsync(CancellationToken token)
    {
        var zone = await ReadScheduleZoneIdAsync(token);
        return zone is not null && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var result) ? result : null;
    }

    private async Task<string?> ReadScheduleZoneIdAsync(CancellationToken token) =>
        LegacyRelay ? (await HttpAsync("settings", null, token)).Str("timezone") :
            (await RpcAsync("Sys.GetConfig", null, token)).At("location").Str("tz");

    public async Task<IReadOnlyList<DeviceScheduleSet>> ReadDeviceSchedulesAsync(CancellationToken token)
    {
        if (Info is not { } info || IsCloud || IsBluetooth) return [];
        if (!LegacyRelay)
            return [new(SceneKey, Name, info.Generation, null, (await ReadRelaySchedulesAsync(0, token)).ToArray())];
        var channels = Channels(await StatusAsync(token)).Where(channel => channel.Kind == "switch");
        var sets = new List<DeviceScheduleSet>();
        foreach (var channel in channels)
            sets.Add(new(SceneKey, Name, 1, channel.Id, (await ReadRelaySchedulesAsync(channel.Id, token)).ToArray()));
        return sets;
    }

    public async Task WriteLegacyScheduleAsync(int id, RelaySchedule? previous, string? rule, CancellationToken token)
    {
        var config = await RelayConfigAsync(id, token);
        var rules = LegacyRules(config);
        if (previous is not null)
        {
            var index = previous.Id - 1;
            if (index >= rules.Count || rules[index] != previous.LegacyRule)
                throw new DeskOperationException(Lang.T("Raspored na uređaju je promenjen. Osveži listu i pokušaj ponovo."));
            if (rule is null) rules.RemoveAt(index);
            else rules[index] = rule;
        }
        else if (rule is not null) rules.Add(rule);
        else rules.Clear();
        await HttpAsync($"settings/relay/{id}?schedule_rules={Uri.EscapeDataString(string.Join(',', rules))}", null, token);
        if (!LegacyRules(await RelayConfigAsync(id, token)).SequenceEqual(rules))
            throw new DeskOperationException(Lang.T("Uređaj nije potvrdio novu listu rasporeda."));
    }

    public async Task<int> MergeLegacySchedulesAsync(int id, DeviceScheduleSet set, CancellationToken token)
    {
        var config = await RelayConfigAsync(id, token);
        var current = LegacyRules(config);
        var additions = set.Jobs.Select(job => job.LegacyRule!).Except(current).ToArray();
        if (additions.Length == 0) return 0;
        var all = current.Concat(additions).ToArray();
        var query = $"settings/relay/{id}?schedule_rules={Uri.EscapeDataString(string.Join(',', all))}";
        bool? enable = current.Count == 0 ? set.Jobs[0].Enabled : null;
        if (enable.HasValue) query += enable.Value ? "&schedule=true" : "&schedule=false";
        await HttpAsync(query, null, token);
        var observed = await RelayConfigAsync(id, token);
        if (!LegacyRules(observed).SequenceEqual(all) || (enable.HasValue && observed.Bool("schedule") != enable))
            throw new DeskOperationException(Lang.T("Uređaj nije potvrdio novu listu rasporeda."));
        return additions.Length;
    }

    private static List<string> LegacyRules(JsonNode? config)
    {
        if (config.At("schedule_rules") is not JsonArray rules)
            throw new InvalidDataException(Lang.T("Ovaj relej ne prijavljuje podršku za rasporede."));
        return rules.Select(rule => rule?.GetValue<string>() ?? throw new InvalidDataException(Lang.T("Nevažeći raspored uređaja."))).ToList();
    }

    private static RelaySchedule ParseLegacyRule(string rule, int index, int id, bool enabled)
    {
        var parts = rule.Split('-');
        if (parts.Length != 3 || !TimeOnly.TryParseExact(parts[0], "HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
            parts[1].Length == 0 || parts[1].Any(day => day is < '0' or > '6') || parts[2] is not ("on" or "off"))
            return new(index, enabled, rule, [], rule);
        return new(index, enabled, $"0 {time.Minute} {time.Hour} * * {string.Join(',', parts[1].Select(day => RelaySchedule.DayCodes[day - '0']))}",
            [new JsonObject { ["method"] = "Switch.Set", ["params"] = new JsonObject { ["id"] = (double)id, ["on"] = parts[2] == "on" } }], rule);
    }

    private static string WireSeconds(double seconds) => seconds.ToString("0.#########", CultureInfo.InvariantCulture);
}
