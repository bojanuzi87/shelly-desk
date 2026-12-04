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
        PhysicalRelayMode.ItemsSource = modes;
        PhysicalRelayMode.SelectedValue = modes.Any(choice => choice.Value == previous) ? previous : null;
        SavePhysicalInputButton.IsEnabled = Selected?.CanEditInputType == true || canSetMode;
        PhysicalInputHint.Text = settings.RelayId is int relay
            ? Lang.F($"Povezani relej · {relay + 1}") : "";
    }

    private async void SavePhysicalInput(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanReadInputSettings: true } device || PhysicalInputChannel.SelectedItem is not Channel input ||
            inputSettings is not { } original || PhysicalInputType.SelectedValue is not string type) return;
        var mode = PhysicalRelayMode.SelectedValue as string;
        if (PhysicalRelayMode.IsEnabled && mode is null)
        {
            SetStatus(Lang.T("Izaberi način rada releja koji odgovara novom tipu ulaza."), true);
            return;
        }
        await RunAsync(Lang.T("Čuvam podešavanja ulaza…"), token => WithLoginAsync(device, async () =>
        {
            try
            {
                var saved = await device.SavePhysicalInputAsync(input.Id, inputRelayIds, original, type, mode, token);
                RenderPhysicalInput(saved);
                SetStatus(device.RestartRequired == true
                    ? Lang.T("Podešavanja ulaza su sačuvana. Uređaj traži ponovno pokretanje.")
                    : Lang.T("Podešavanja ulaza su sačuvana."));
            }
            catch { RenderPhysicalInput(null); throw; }
            finally
            {
                RenderIdentity(device);
            }
        }));
    }
}
