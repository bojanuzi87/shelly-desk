using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ShellyDesk;

public partial class MainWindow
{
    private bool updatingLightChoices;

    private void ResetLighting()
    {
        if (WorkspaceTabs.SelectedItem == LightingTab) WorkspaceTabs.SelectedItem = OverviewTab;
        LightingTab.Visibility = Visibility.Collapsed;
        UpdateLightingChoices([]);
    }

    private void UpdateLightingChoices(IReadOnlyList<Channel> channels)
    {
        var choices = channels.Where(channel => channel.Kind is "light" or "rgb" or "rgbw").ToArray();
        var previous = LightingChannel.SelectedItem as Channel;
        var current = choices.FirstOrDefault(channel => channel.Kind == previous?.Kind && channel.Id == previous.Id) ??
            choices.FirstOrDefault();

        updatingLightChoices = true;
        LightingChannel.ItemsSource = choices;
        LightingChannel.SelectedItem = current;
        updatingLightChoices = false;
        if (previous?.Kind != current?.Kind || previous?.Id != current?.Id) LightingSettings.Children.Clear();
        LightingTab.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
        if (current is null && WorkspaceTabs.SelectedItem == LightingTab) WorkspaceTabs.SelectedItem = OverviewTab;
        RenderLightingControl();
    }

    private void RenderLightingControl()
    {
        if (Selected is not { } device || LightingChannel.SelectedItem is not Channel channel)
        {
            LightingControl.Content = null;
            return;
        }

        LightingControl.Content = CreateChannelCard(device, channel, compact: true);
        bool configurable = device.CanConfigureLighting(channel);
        ReadLightingButton.Visibility = configurable ? Visibility.Visible : Visibility.Collapsed;
        LightingHint.Text = configurable ? "" : device.IsCloud
            ? Lang.T("Za podešavanja rasvete izaberite lokalnu vezu uređaja.")
            : Lang.T("Za ovaj izlaz dostupne su prikazane kontrole rasvete.");
    }

    private async void LightingTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, WorkspaceTabs) && WorkspaceTabs.SelectedItem == LightingTab &&
            LightingSettings.Children.Count == 0) await LoadLightingAsync();
    }

    private async void LightingChannelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingLightChoices || LightingSettings is null || WorkspaceTabs.SelectedItem != LightingTab) return;
        LightingSettings.Children.Clear();
        RenderLightingControl();
        await LoadLightingAsync();
    }

    private async void ReloadLighting(object sender, RoutedEventArgs e) => await LoadLightingAsync();

    private async Task LoadLightingAsync()
    {
        if (Selected is not { } device || LightingChannel.SelectedItem is not Channel channel ||
            !device.CanConfigureLighting(channel)) return;
        await RunAsync(Lang.T("Čitam podešavanja rasvete…"), async token =>
        {
            await WithLoginAsync(device, async () =>
            {
                var (dimming, night) = await device.ReadLightingAsync(channel, token);
                RenderLightingSettings(device, channel, dimming, night);
            });
        });
    }

    private void RenderLightingSettings(ShellyDevice device, Channel channel, JsonObject dimming, JsonObject night)
    {
        LightingSettings.Children.Clear();
        bool legacy = device.IsLegacyDimmer;
        var dimmingForm = new StackPanel();
        var dimmingReaders = new List<Action<JsonObject>>();
        AddLightingNumber(dimmingForm, dimmingReaders, dimming, legacy ? "transition" : "transition_duration",
            legacy ? Lang.T("Trajanje prelaza (ms)") : Lang.T("Trajanje prelaza (s)"), 0, legacy ? 5000 : null, legacy);
        AddLightingNumber(dimmingForm, dimmingReaders, dimming, legacy ? "min_brightness" : "min_brightness_on_toggle",
            legacy ? Lang.T("Minimalna jačina (%)") : Lang.T("Minimalna jačina pri uključivanju (%)"), 0, legacy ? 50 : 100, true);
        AddLightingNumber(dimmingForm, dimmingReaders, dimming, legacy ? "fade_rate" : "button_fade_rate",
            Lang.T("Brzina zatamnjenja držanjem tastera (1–5)"), 1, 5, true);
        AddLightingCard(device, channel, Lang.T("Zatamnjenje"), dimmingForm, dimmingReaders, dimming, false);

        var nightForm = new StackPanel();
        var nightReaders = new List<Action<JsonObject>>();
        var enableKey = legacy ? "enabled" : "enable";
        if (night.Bool(enableKey) is bool enabled)
        {
            var checkbox = new CheckBox { Content = Lang.T("Uključi noćni režim"), IsChecked = enabled, Margin = new(0, 9, 0, 0) };
            nightForm.Children.Add(checkbox);
            nightReaders.Add(changes =>
            {
                if (checkbox.IsChecked != night.Bool(enableKey)) changes[enableKey] = checkbox.IsChecked == true;
            });
        }
        AddLightingNumber(nightForm, nightReaders, night, "brightness", Lang.T("Noćna jačina (%)"), 1, 100, true);
        if (legacy && night.Str("start_time") is { } start && night.Str("end_time") is { } end)
        {
            var startField = AddLightingField(nightForm, Lang.T("Od (HH:mm)"), start);
            var endField = AddLightingField(nightForm, Lang.T("Do (HH:mm)"), end);
            nightReaders.Add(changes =>
            {
                if (startField.Text.Trim() != night.Str("start_time")) changes["start_time"] = ReadLightTime(startField);
                if (endField.Text.Trim() != night.Str("end_time")) changes["end_time"] = ReadLightTime(endField);
            });
        }
        else if (!legacy && night.At("active_between") is JsonArray { Count: 2 } period &&
            period[0] is JsonValue from && from.TryGetValue<string>(out var fromTime) &&
            period[1] is JsonValue to && to.TryGetValue<string>(out var toTime))
        {
            var startField = AddLightingField(nightForm, Lang.T("Od (HH:mm)"), fromTime);
            var endField = AddLightingField(nightForm, Lang.T("Do (HH:mm)"), toTime);
            nightReaders.Add(changes =>
            {
                var previous = (JsonArray)night["active_between"]!;
                if (startField.Text.Trim() != previous[0]?.GetValue<string>() || endField.Text.Trim() != previous[1]?.GetValue<string>())
                    changes["active_between"] = new JsonArray(ReadLightTime(startField), ReadLightTime(endField));
            });
        }
        AddLightingCard(device, channel, Lang.T("Noćni režim"), nightForm, nightReaders, night, true);
        LightingSettings.Columns = Math.Max(1, LightingSettings.Children.Count);
        LightingHint.Text = LightingSettings.Children.Count == 0
            ? Lang.T("Uređaj nije prijavio dodatna podešavanja za ovaj izlaz.") : Lang.T("Podešavanja se čuvaju na uređaju.");
    }

    private void AddLightingCard(ShellyDevice device, Channel channel, string title, StackPanel form,
        List<Action<JsonObject>> readers, JsonObject settings, bool night)
    {
        if (readers.Count == 0) return;
        form.Children.Insert(0, new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold });
        var save = new Button { Content = Lang.T("Sačuvaj"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 12, 0, 0) };
        save.Style = (Style)FindResource("Primary");
        AutomationProperties.SetName(save, Lang.F($"Sačuvaj · {title}"));
        save.Click += async (_, _) => await RunAsync(Lang.T("Čuvam podešavanja rasvete…"), async token =>
        {
            if (!ReferenceEquals(device, Selected) || LightingChannel.SelectedItem is not Channel selected ||
                selected.Id != channel.Id || selected.Kind != channel.Kind) return;
            var changes = new JsonObject();
            foreach (var read in readers) read(changes);
            if (changes.Count == 0)
            {
                SetStatus(Lang.T("Nema izmena za čuvanje."));
                return;
            }
            await WithLoginAsync(device, () => device.WriteLightingAsync(channel, night, changes, token));
            foreach (var change in changes) settings[change.Key] = change.Value?.DeepClone();
            RenderIdentity(device);
            SetStatus(Lang.F($"Podešavanja sačuvana · {title}") +
                (device.RestartRequired == true ? Lang.T(" · potrebno je ponovno pokretanje uređaja") : ""));
        });
        form.Children.Add(save);
        if (LightingSettings.Children.Count > 0 && LightingSettings.Children[0] is Border first)
            first.Margin = new(0, 0, 12, 13);
        LightingSettings.Children.Add(new Border { Style = (Style)FindResource("Card"), Child = form });
    }

    private void AddLightingNumber(StackPanel form, List<Action<JsonObject>> readers, JsonObject source,
        string key, string label, double minimum, double? maximum, bool wholeNumber)
    {
        if (source.Number(key) is not double initial) return;
        var field = AddLightingField(form, label, initial.ToString(CultureInfo.InvariantCulture));
        readers.Add(changes =>
        {
            var input = field.Text.Trim().Replace(',', '.');
            if (!double.TryParse(input, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
                !double.IsFinite(value)) throw new DeskInputException(Lang.F($"Unesite broj za „{label}”."));
            if (value == source.Number(key)) return;
            if (value < minimum || (maximum is double limit && value > limit) || (wholeNumber && value != Math.Truncate(value)))
                throw new DeskInputException(Lang.F($"Vrednost za „{label}” mora biti {(wholeNumber ? Lang.T("ceo broj") : Lang.T("broj"))} u opsegu ") +
                    (maximum is double upper ? $"{minimum:g}–{upper:g}." : Lang.F($"od {minimum:g} naviše.")));
            changes[key] = value;
        });
    }

    private TextBox AddLightingField(StackPanel form, string label, string value)
    {
        var field = new TextBox { Text = value, MinWidth = 105, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(field, label);
        form.Children.Add(new Label { Content = label, Target = field, Foreground = Brush("Muted"), Padding = new(0, 8, 0, 3) });
        form.Children.Add(field);
        return field;
    }

    private static string ReadLightTime(TextBox input)
    {
        if (!TimeOnly.TryParseExact(input.Text.Trim(), ["H:m", "H:mm", "HH:m", "HH:mm"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            throw new DeskInputException(Lang.T("Unesite vreme u formatu HH:mm, na primer 00:08 ili 22:30."));
        return time.ToString("HH:mm", CultureInfo.InvariantCulture);
    }
}
