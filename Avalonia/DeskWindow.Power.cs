using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Layout;

namespace ShellyDesk;

internal sealed record PowerReading(string Key, DateTimeOffset At, double Watts, double WattHours, double Seconds);

public sealed partial class DeskWindow
{
    private readonly List<PowerReading> powerHistory = [];
    private readonly Dictionary<string, PowerReading> lastPowerSamples = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> liveWatts = new(StringComparer.OrdinalIgnoreCase);
    private string PowerFile => Path.Combine(profile, "power-history.json");
    private bool weekPower;

    private void LoadPowerHistory()
    {
        try
        {
            if (File.Exists(PowerFile))
                powerHistory.AddRange((JsonSerializer.Deserialize<PowerReading[]>(File.ReadAllText(PowerFile)) ?? [])
                    .Where(item => item.At >= DateTimeOffset.UtcNow.AddDays(-8)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Status(DeskErrors.Describe(ex), true);
        }
    }

    private bool HasPowerMeter(ShellyDevice device) =>
        device.ModelLabel.Contains("PM", StringComparison.OrdinalIgnoreCase) ||
        liveWatts.ContainsKey(MonitorKey(device)) || powerHistory.Any(item => item.Key == MonitorKey(device));

    private static double? PowerWatts(JsonObject report)
    {
        IEnumerable<double?> readings = report["meters"] is JsonArray meters
            ? meters.Select(item => item.Number("power"))
            : report.Where(item => item.Key.StartsWith("switch:", StringComparison.Ordinal) ||
                                   item.Key.StartsWith("pm1:", StringComparison.Ordinal) ||
                                   item.Key.StartsWith("em1:", StringComparison.Ordinal) ||
                                   item.Key.StartsWith("em:", StringComparison.Ordinal) ||
                                   item.Key.StartsWith("cover:", StringComparison.Ordinal) ||
                                   item.Key.StartsWith("light:", StringComparison.Ordinal))
                .Select(item => item.Value.Number("apower") ?? item.Value.Number("act_power") ?? item.Value.Number("total_act_power"));
        var actual = readings.OfType<double>().Where(double.IsFinite).ToArray();
        return actual.Length > 0 ? actual.Sum() : null;
    }

    internal static PowerReading BuildPowerSample(string key, DateTimeOffset at, double watts, PowerReading? previous)
    {
        var seconds = previous is null ? 0 : (at - previous.At).TotalSeconds;
        if (previous is null || seconds is <= 0 or > 900) return new(key, at, watts, 0, 0);
        var estimate = (Math.Max(0, watts) + Math.Max(0, previous.Watts)) / 2 * seconds / 3600;
        return new(key, at, watts, estimate, seconds);
    }

    private void RecordPower(ShellyDevice device, JsonObject report)
    {
        if (PowerWatts(report) is not double watts) return;
        var key = MonitorKey(device);
        liveWatts[key] = watts;
        var now = DateTimeOffset.UtcNow;
        var previous = lastPowerSamples.GetValueOrDefault(key);
        if (previous is not null && now - previous.At < TimeSpan.FromMinutes(1)) return;
        var item = BuildPowerSample(key, now, watts, previous);
        powerHistory.RemoveAll(sample => sample.At < now.AddDays(-8));
        powerHistory.Add(item);
        lastPowerSamples[key] = item;
        if (!demo)
            try { WorkspaceStore.Write(PowerFile, powerHistory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status(DeskErrors.Describe(ex), true); }
    }

    private void LoadPowerDemo()
    {
        var meter = devices.Single(device => device.Name == "Kuhinja");
        var key = MonitorKey(meter);
        liveWatts[key] = 17.4;
        var at = DateTimeOffset.UtcNow.AddDays(-7);
        PowerReading? previous = null;
        for (int i = 0; i <= 7 * 24 * 6; i++)
        {
            var watts = i % 36 < 18 ? 5 + i % 23 * 4 : 0;
            previous = BuildPowerSample(key, at.AddMinutes(10 * i), watts, previous);
            powerHistory.Add(previous);
        }
    }

    private void RenderPowerHistory()
    {
        if (selected is not { } meter) return;
        var key = MonitorKey(meter);
        var now = DateTimeOffset.Now;
        var start = weekPower ? now.Date.AddDays(-6) : now.DateTime.AddHours(-24);
        var boundaries = Enumerable.Range(0, weekPower ? 8 : 9)
            .Select(index => new DateTimeOffset(start.AddHours((weekPower ? 24 : 3) * index))).ToArray();
        var readings = powerHistory.Where(entry => entry.Key == key && entry.At >= boundaries[0]).ToArray();
        var values = boundaries.SkipLast(1).Select((from, index) =>
        {
            var to = boundaries[index + 1];
            var samples = readings.Where(item => item.At > from && item.At.AddSeconds(-item.Seconds) < to && item.Seconds > 0).ToArray();
            if (samples.Length == 0) return (double?)null;
            return samples.Sum(item =>
            {
                var since = item.At.AddSeconds(-item.Seconds);
                var duration = ((item.At < to ? item.At : to) - (since > from ? since : from)).TotalSeconds;
                return item.WattHours * duration / item.Seconds / 1000;
            });
        }).ToArray();

        var card = Card("Potrošnja", "Procena iz očitane snage dok je Shelly Desk otvoren.");
        var actions = Row();
        actions.Children.Add(Button(Lang.T("Poslednja 24 sata"), () => { weekPower = false; RenderPage(); }, weekPower ? "quiet" : "primary"));
        actions.Children.Add(Button(Lang.T("Poslednjih 7 dana"), () => { weekPower = true; RenderPage(); }, weekPower ? "primary" : "quiet"));
        actions.Children.Add(Button(Lang.T("Osveži"), () => _ = RefreshCurrent(), "quiet"));
        card.Children.Add(actions);
        var metrics = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 8 };
        var latest = liveWatts.GetValueOrDefault(key, double.NaN);
        metrics.Children.Add(Metric("Trenutna snaga", meter.Online == true && double.IsFinite(latest) ? $"{latest:0.##} W" : "—"));
        var total = Metric("Izmereni period", values.Any(value => value.HasValue) ? $"{values.OfType<double>().Sum():0.###} kWh" : "—");
        Grid.SetColumn(total, 1);
        metrics.Children.Add(total);
        card.Children.Add(metrics);

        var chart = new Grid { ColumnDefinitions = new(string.Join(",", values.Select(_ => "*"))), ColumnSpacing = 6 };
        var scale = values.Select(value => value ?? 0).DefaultIfEmpty().Max();
        var borderColor = Color("#DCE5F2");
        for (int index = 0; index < values.Length; index++)
        {
            var value = values[index];
            var caption = boundaries[index].ToString(weekPower ? "ddd" : "HH:mm", Lang.Culture);
            var amount = value.HasValue ? $"{value:0.###} kWh" : "—";
            var fill = value.HasValue && scale > 0 ? 140 * value.Value / scale : 0;
            var well = new Border
            {
                Height = 145, Padding = new(6, 2), Background = Color("#EFF4FC"), CornerRadius = new(7),
                Child = new Border
                {
                    Height = Math.Max(3, fill), VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new(4),
                    Background = value.HasValue ? Color("#3978F5") : borderColor
                }
            };
            ToolTip.SetTip(well, $"{caption} · {amount}");
            var tile = new StackPanel { Spacing = 5, Children = { Text(amount, 11, "muted"), well, Text(caption, 11, "muted") } };
            Grid.SetColumn(tile, index);
            chart.Children.Add(tile);
        }
        card.Children.Add(chart);
        if (values.All(value => value is null))
            card.Children.Add(Text(Lang.T("Istorija će se prikazati nakon uzastopnih očitavanja."), 13, "muted"));
    }
}
