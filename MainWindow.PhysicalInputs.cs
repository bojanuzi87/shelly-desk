using System.Windows;
using System.Windows.Controls;

namespace ShellyDesk;

public partial class MainWindow
{
    private bool renderingInputs;
    private PhysicalInputSettings? inputSettings;
    private IReadOnlyList<int> inputRelayIds = [];

    private void UpdateInputChoices(ShellyDevice? device, IReadOnlyList<Channel> channels)
    {
        var choices = device?.CanReadInputSettings == true
            ? channels.Where(channel => channel.Kind == "input").OrderBy(channel => channel.Id).ToArray() : [];
        inputRelayIds = channels.Where(channel => channel.Kind == "switch").Select(channel => channel.Id).ToArray();
        var oldId = (PhysicalInputChannel.SelectedItem as Channel)?.Id;
        if (PhysicalInputChannel.ItemsSource is not IEnumerable<Channel> current ||
            !current.Select(channel => channel.Id).SequenceEqual(choices.Select(channel => channel.Id)))
        {
            renderingInputs = true;
            PhysicalInputChannel.ItemsSource = choices;
            PhysicalInputChannel.SelectedItem = choices.FirstOrDefault(channel => channel.Id == oldId) ?? choices.FirstOrDefault();
            renderingInputs = false;
            RenderPhysicalInput(null);
        }
        PhysicalInputsTab.Visibility = choices.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (choices.Length == 0 && WorkspaceTabs.SelectedItem == PhysicalInputsTab) WorkspaceTabs.SelectedItem = OverviewTab;
    }

    private async void PhysicalInputsTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.Source, WorkspaceTabs) && WorkspaceTabs.SelectedItem == PhysicalInputsTab && inputSettings is null)
            await LoadPhysicalInputAsync();
    }

    private async void PhysicalInputChannelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!renderingInputs && PhysicalInputFields is not null)
            await LoadPhysicalInputAsync();
    }

    private async void ReloadPhysicalInput(object sender, RoutedEventArgs e) => await LoadPhysicalInputAsync();

    private Task LoadPhysicalInputAsync()
    {
        if (Selected is not { CanReadInputSettings: true } device || PhysicalInputChannel.SelectedItem is not Channel input)
            return Task.CompletedTask;
        RenderPhysicalInput(null);
        return RunAsync(Lang.T("Čitam podešavanja ulaza…"), token => WithLoginAsync(device, async () =>
        {
            var settings = await device.ReadPhysicalInputAsync(input.Id, inputRelayIds, token);
            if (ReferenceEquals(device, Selected)) RenderPhysicalInput(settings);
            SetStatus(Lang.T("Podešavanja ulaza su učitana."));
        }));
    }

    private void RenderPhysicalInput(PhysicalInputSettings? settings)
    {
        inputSettings = settings;
        var digital = PhysicalInputSettings.IsDigital(settings?.Type);
        PhysicalInputFields.Visibility = digital ? Visibility.Visible : Visibility.Collapsed;
        PhysicalInputHint.Text = settings is not null && !digital
            ? Lang.T("Ovaj ulaz nema podešavanje digitalnog prekidača ili tastera.") : "";
        if (settings is null || !digital) return;
        PhysicalInputPowerOn.SelectedIndex = -1;
        var editable = Selected?.CanEditInputType == true;
        PhysicalInputType.IsEnabled = editable;
        renderingInputs = true;
        PhysicalInputType.ItemsSource = new TimerChoice[]
        {
            new("switch", Lang.T("Prekidač")),
            new("button", Lang.T("Taster"))
        };
        PhysicalInputType.SelectedValue = settings.Type;
        renderingInputs = false;
        RenderPhysicalModes(settings.RelayMode);
    }

    private void PhysicalInputTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!renderingInputs) RenderPhysicalModes(PhysicalRelayMode.SelectedValue as string);
    }

    private void RenderPhysicalModes(string? previous)
    {
        if (inputSettings is not { } settings || PhysicalInputType.SelectedValue is not string type) return;
        var linked = settings.RelayId.HasValue;
        var canSetMode = linked && Selected?.CanUseRpc("Switch.SetConfig") == true;
        PhysicalRelayFields.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        PhysicalRelayMode.IsEnabled = canSetMode;
        var modes = new List<TimerChoice>();
        if (canSetMode)
        {
            modes.Add(new("detached", Lang.T("Odvojen · ulaz ne upravlja relejem")));
            if (type == "switch")
            {
                modes.Add(new("follow", Lang.T("Prati položaj prekidača")));
                modes.Add(new("flip", Lang.T("Promeni stanje pri svakoj promeni prekidača")));
            }
            else modes.Add(new("momentary", Lang.T("Promeni stanje pritiskom tastera")));
        }
        if (settings.RelayMode is { } mode && modes.All(choice => choice.Value != mode) &&
            (type == settings.Type || PhysicalInputSettings.AllowsMode(type, mode)))
            modes.Add(new(mode, Lang.F($"Trenutno · {mode}")));
        renderingInputs = true;
        PhysicalRelayMode.ItemsSource = modes;
        PhysicalRelayMode.SelectedValue = modes.Any(choice => choice.Value == previous) ? previous : null;
        renderingInputs = false;
        UpdatePhysicalInputPowerOn();
        SavePhysicalInputButton.IsEnabled = Selected?.CanEditInputType == true || canSetMode;
        PhysicalInputHint.Text = settings.RelayId is int relay
            ? Lang.F($"Povezani relej · {relay + 1}") : "";
    }

    private void PhysicalRelayModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!renderingInputs) UpdatePhysicalInputPowerOn();
    }

    private void UpdatePhysicalInputPowerOn()
    {
        if (PhysicalInputPowerOnFields is null || inputSettings is not { } settings ||
            PhysicalInputType.SelectedValue is not string type) return;
        var available = settings.RelayId.HasValue && settings.PowerOn is not null;
        PhysicalInputPowerOnFields.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        if (!available) return;

        var mode = PhysicalRelayMode.SelectedValue as string;
        var canMatchInput = PhysicalInputSettings.CanMatchInputOnPowerOn(type, mode ?? settings.RelayMode);
        var editable = Selected?.CanUseRpc("Switch.SetConfig") == true;
        var choices = new List<TimerChoice>
        {
            new("restore_last", Lang.T("Vrati prethodno stanje")),
            new("off", Lang.T("Isključen")),
            new("on", Lang.T("Uključen"))
        };
        var current = settings.PowerOn!;
        if (canMatchInput || (!editable && current == "match_input"))
            choices.Add(new("match_input", Lang.T("Prati fizički ulaz")));
        if (current != "match_input" && choices.All(choice => choice.Value != current))
            choices.Add(new(current, Lang.F($"Trenutno · {current}")));
        var previous = PhysicalInputPowerOn.SelectedValue as string;
        var preferred = choices.Any(choice => choice.Value == previous) ? previous : current;
        PhysicalInputPowerOn.ItemsSource = choices;
        PhysicalInputPowerOn.SelectedValue = choices.Any(choice => choice.Value == preferred) ? preferred : null;
        PhysicalInputPowerOn.IsEnabled = editable;
        PhysicalInputPowerOnHint.Visibility = editable && !canMatchInput && current == "match_input"
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void SavePhysicalInput(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanReadInputSettings: true } device || PhysicalInputChannel.SelectedItem is not Channel input ||
            inputSettings is not { } original || PhysicalInputType.SelectedValue is not string type) return;
        var mode = PhysicalRelayMode.SelectedValue as string;
        var powerOn = PhysicalInputPowerOnFields.Visibility == Visibility.Visible ? PhysicalInputPowerOn.SelectedValue as string : null;
        if (PhysicalRelayMode.IsEnabled && mode is null)
        {
            SetStatus(Lang.T("Izaberi način rada releja koji odgovara novom tipu ulaza."), true);
            return;
        }
        if (PhysicalInputPowerOnFields.Visibility == Visibility.Visible && powerOn is null)
        {
            SetStatus(Lang.T("Izaberi stanje releja posle povratka struje za ovaj režim ulaza."), true);
            return;
        }
        await RunAsync(Lang.T("Čuvam podešavanja ulaza…"), token => WithLoginAsync(device, async () =>
        {
            try
            {
                var saved = await device.SavePhysicalInputAsync(input.Id, inputRelayIds, original, type, mode, token, powerOn);
                RenderPhysicalInput(saved);
                SetStatus(device.RestartRequired == true
                    ? Lang.T("Podešavanja ulaza su sačuvana. Uređaj traži ponovno pokretanje.")
                    : Lang.T("Podešavanja ulaza su sačuvana."));
            }
            catch (Exception ex) when (ex is not LoginException && !token.IsCancellationRequested)
            {
                try { RenderPhysicalInput(await device.ReadPhysicalInputAsync(input.Id, inputRelayIds, token)); }
                catch (Exception readError) when (CanLoseConnection(readError)) { RenderPhysicalInput(null); }
                throw;
            }
            finally
            {
                RenderIdentity(device);
            }
        }));
    }
}
