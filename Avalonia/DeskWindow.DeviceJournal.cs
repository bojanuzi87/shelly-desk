using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ShellyDesk;

internal sealed record DeviceSettingChange(string Key, string Device, string Scope, string Field, string? Before, string? After, DateTimeOffset At);

internal sealed record DeviceIssue(string Key, string Kind, int? HttpStatus, DateTimeOffset At)
{
    internal string Description => HttpStatus is int status ? Lang.F($"Uređaj je vratio HTTP {status}.") : Lang.T(Kind);
}

public sealed partial class DeskWindow
{
    private void TrackSettings(ShellyDevice device, string scope, params (string Field, string? Before, string? After)[] fields)
    {
        var changed = fields.Where(field => field.Before != field.After).ToArray();
        if (changed.Length == 0) return;
        var now = DateTimeOffset.UtcNow;
        var entries = changed.Select(field => new DeviceSettingChange(MonitorKey(device), device.Name,
            scope, field.Field, field.Before, field.After, now));
        saved = saved with { SettingHistory = entries.Concat(saved.SettingHistory ?? []).Take(300).ToArray() };
        Save();
    }

    private static string? KnownSettingLabel(string? value) => value switch
    {
        "on" => Lang.T("Uključen"),
        "off" => Lang.T("Isključen"),
        "last" or "restore_last" => Lang.T("Vrati prethodno stanje"),
        "match_input" => Lang.T("Prati fizički ulaz"),
        "switch" => Lang.T("Prekidač"),
        "button" => Lang.T("Taster"),
        "follow" => Lang.T("Prati položaj prekidača"),
        "flip" => Lang.T("Promeni stanje pri svakoj promeni prekidača"),
        "detached" => Lang.T("Odvojen · ulaz ne upravlja relejem"),
        "momentary" => Lang.T("Promeni stanje pritiskom tastera"),
        _ => value
    };

    private static string? SettingTime(bool? active, double? seconds) => active switch
    {
        false => Lang.T("Isključeno"),
        true when seconds is double duration => $"{duration:0.##} s",
        true => Lang.T("Uključeno"),
        _ => null
    };

    private void RenderSettingHistory()
    {
        var history = Card("Istorija podešavanja");
        var entries = saved.SettingHistory ?? [];
        if (entries.Length == 0)
        {
            history.Children.Add(Text(Lang.T("Još nema zabeleženih promena podešavanja."), 13, "muted"));
            return;
        }
        var filter = new ComboBox
        {
            ItemsSource = new[] { Lang.T("Svi uređaji") }.Concat(entries.Select(item => item.Device).Distinct()).ToArray(),
            SelectedIndex = 0, MinWidth = 160
        };
        var rows = new StackPanel { Spacing = 6 };
        history.Children.Add(filter);
        history.Children.Add(rows);
        filter.SelectionChanged += (_, _) => Render();
        Render();

        void Render()
        {
            rows.Children.Clear();
            foreach (var entry in entries.Where(item => filter.SelectedIndex == 0 || item.Device == filter.SelectedItem as string).Take(100))
            {
                var heading = Text($"{entry.At.ToLocalTime():dd.MM.yyyy. HH:mm} · {entry.Device} · {entry.Scope}", 13, "muted");
                var change = Text($"{Lang.T(entry.Field)}   ·   {entry.Before ?? "—"}  →  {entry.After ?? "—"}");
                rows.Children.Add(new Border
                {
                    Background = Color("#F5F8FE"), Padding = new(12, 8), CornerRadius = new(8),
                    Child = new StackPanel { Spacing = 4, Children = { heading, change } }
                });
            }
        }
    }

    private void RecordDeviceIssue(ShellyDevice device, Exception error)
    {
        if (error is DeskInputException or DialogCanceledException) return;
        var key = MonitorKey(device);
        var now = DateTimeOffset.UtcNow;
        var kind = error switch
        {
            LoginException => "Uređaj traži prijavu.",
            CloudSessionException => "Shelly Cloud traži da se ponovo prijaviš.",
            OperationCanceledException or TimeoutException => "Isteklo je vreme za odgovor uređaja.",
            HttpRequestException or SocketException => "Mrežna veza nije uspostavljena. Proverite adresu i vezu.",
            BluetoothTransportException => "Greška u Bluetooth vezi.",
            JsonException or InvalidDataException => "Primljeni podaci nisu u očekivanom formatu.",
            _ => "Radnja na uređaju nije uspela."
        };
        int? code = error is HttpRequestException { StatusCode: { } http } ? (int)http : null;
        var issues = saved.DeviceIssues ?? [];
        if (issues.FirstOrDefault(issue => issue.Key == key) is { } last &&
            last.Kind == kind && last.HttpStatus == code && now - last.At < TimeSpan.FromMinutes(10)) return;
        saved = saved with { DeviceIssues = issues.Prepend(new(key, kind, code, now)).Take(150).ToArray() };
        try { Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private string BuildDeviceReport(ShellyDevice device)
    {
        var report = new StringBuilder();
        report.AppendLine($"Shelly Desk {AppUpdates.InstalledVersion.ToString(3)} · {Lang.T("Dijagnostički izveštaj")}");
        report.AppendLine(DateTimeOffset.Now.ToString("g", Lang.Culture));
        Field("Uređaj", device.Name);
        Field("Model", device.ModelLabel);
        Field("Firmver", device.Info?.Firmware);
        Field("Veza", device.ConnectionGroup);
        Field("Status", DeviceAvailability(device));
        Field("Povezan sa Cloud-om", device.CloudConnected is bool cloudStatus ? Lang.T(cloudStatus ? "Da" : "Ne") : null);
        Field("Jačina signala", device.Wifi?.Rssi is int rssi ? $"{rssi} dBm" : null);
        Field("Poslednja provera", device.LastCheck?.ToLocalTime().ToString("g", Lang.Culture));
        report.AppendLine().AppendLine(Lang.T("Poslednje greške"));
        var issues = (saved.DeviceIssues ?? []).Where(issue => issue.Key == MonitorKey(device)).Take(10).ToArray();
        if (issues.Length == 0) report.AppendLine(Lang.T("Nema zabeleženih grešaka."));
        foreach (var issue in issues)
            report.AppendLine($"{issue.At.ToLocalTime().ToString("g", Lang.Culture)} · {issue.Description}");
        return report.ToString();

        void Field(string label, string? value) => report.AppendLine($"{Lang.T(label)}: {value ?? "—"}");
    }

    private async Task ExportDeviceReport(ShellyDevice device, CancellationToken token)
    {
        var report = BuildDeviceReport(device);
        var preview = new TextBox { Text = report, IsReadOnly = true, AcceptsReturn = true, MaxHeight = 340 };
        if (!await Confirm(Lang.T("Dijagnostički izveštaj"), preview, Lang.T("Sačuvaj"))) return;
        var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = Lang.T("Dijagnostički izveštaj"),
            SuggestedFileName = $"ShellyDesk-diagnostics-{DateTime.Now:yyyy-MM-dd}.txt",
            DefaultExtension = "txt",
            FileTypeChoices = [new FilePickerFileType("TXT") { Patterns = ["*.txt"] }]
        });
        if (file is null) return;
        await using var target = await file.OpenWriteAsync();
        if (target.CanSeek) target.SetLength(0);
        await target.WriteAsync(Encoding.UTF8.GetBytes(report), token);
        Status(Lang.T("Dijagnostički izveštaj je sačuvan."));
    }
}
