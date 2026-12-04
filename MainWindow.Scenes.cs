using System.Windows;
using System.Windows.Controls;

namespace ShellyDesk;

public partial class MainWindow
{
    private sealed record SceneChannel(ShellyDevice Device, Channel Channel)
    {
        public string Label => $"{Device.Name} · {Device.Subtitle} · {Channel.Name}";
        public override string ToString() => Label;
    }

    private sealed record SceneAction(string Code, string Label)
    {
        public override string ToString() => Label;
    }
    private readonly SceneAction[] RelayActions = [new("on", Lang.T("Uključi")), new("off", Lang.T("Isključi"))];
    private readonly SceneAction[] CoverActions = [new("open", Lang.T("Otvori")), new("close", Lang.T("Zatvori")), new("stop", Lang.T("Zaustavi"))];
    private readonly List<SavedScene> scenes = [];
    private readonly Dictionary<ShellyDevice, IReadOnlyList<Channel>> observedChannels = [];
    private SavedScene? activeScene;

    private void OpenScenes(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedItem = ScenesTab;

    private void RenderScenes()
    {
        SceneList.Children.Clear();
        if (scenes.Count == 0)
            SceneList.Children.Add(new TextBlock { Text = Lang.T("Nema zapamćenih scena."), Foreground = Brush("Muted") });
        foreach (var scene in scenes)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(SceneButton(Lang.T("Uredi"), () => EditScene(scene)));
            row.Children.Add(SceneButton(Lang.T("Pokreni"), async () => await RunSceneAsync(scene, execute: true), scene.Steps.Length > 0));
            row.Children.Add(SceneButton(Lang.T("Proveri"), async () => await RunSceneAsync(scene, execute: false), scene.Steps.Length > 0));
            row.Children.Add(SceneButton(Lang.T("Obriši"), () => DeleteScene(scene)));
            var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new TextBlock { Text = scene.Name, FontWeight = FontWeights.SemiBold });
            title.Children.Add(new TextBlock { Text = Lang.F($"Broj komandi: {scene.Steps.Length}"), Foreground = Brush("Muted"), FontSize = 12 });
            row.Children.Add(title);
            SceneList.Children.Add(row);
        }
        RenderSceneSteps();
        RefreshSceneChannels();
    }

    private static Button SceneButton(string label, Action click, bool enabled = true)
    {
        var button = new Button { Content = label, Margin = new Thickness(6, 0, 0, 0), IsEnabled = enabled };
        DockPanel.SetDock(button, Dock.Right);
        button.Click += (_, _) => click();
        return button;
    }

    private void CreateScene(object sender, RoutedEventArgs e)
    {
        var name = NewSceneName.Text.Trim();
        if (!ValidSceneName(name, null)) return;
        var scene = new SavedScene(name, []);
        scenes.Add(scene);
        NewSceneName.Clear();
        EditScene(scene);
        SetStatus(Lang.F($"Scena „{name}“ je sačuvana."));
        SaveWorkspace();
    }

    private bool ValidSceneName(string name, SavedScene? except)
    {
        if (name.Length > 0 && !scenes.Any(s => !ReferenceEquals(s, except) &&
            string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))) return true;
        SetStatus(name.Length == 0 ? Lang.T("Unesite naziv scene.") : Lang.T("Scena sa ovim nazivom već postoji."), true);
        return false;
    }

    private void EditScene(SavedScene scene)
    {
        activeScene = scene;
        SceneNameInput.Text = scene.Name;
        RenderScenes();
    }

    private void RenameScene(object sender, RoutedEventArgs e)
    {
        if (activeScene is not { } scene) return;
        var name = SceneNameInput.Text.Trim();
        if (ValidSceneName(name, scene)) SaveSceneChange(scene with { Name = name });
    }

    private void DeleteScene(SavedScene scene)
    {
        if (!Confirm(Lang.T("Brisanje scene"), Lang.F($"Obrisati scenu „{scene.Name}“?"), Lang.T("Obriši"))) return;
        scenes.Remove(scene);
        if (ReferenceEquals(activeScene, scene)) activeScene = null;
        RenderScenes();
        SetStatus(Lang.F($"Scena „{scene.Name}“ je obrisana."));
        SaveWorkspace();
    }

    private void AddSceneStep(object sender, RoutedEventArgs e)
    {
        if (activeScene is not { } scene || SceneChannelInput.SelectedItem is not SceneChannel entry ||
            SceneActionInput.SelectedItem is not SceneAction action)
        {
            SetStatus(Lang.T("Izaberite kanal i komandu koje želite da dodate."), true);
            return;
        }
        int? value = null;
        if (action.Code == "level")
        {
            if (!int.TryParse(SceneValueInput.Text, out var percent) || !ValidPosition(entry.Channel, percent))
            {
                SetStatus(entry.Channel.Kind == "cover" || entry.Channel.Endpoint is not null
                    ? Lang.T("Unesite procenat između 0 i 100.") : Lang.T("Unesite procenat između 1 i 100."), true);
                return;
            }
            value = percent;
        }
        var step = new SceneStep(entry.Device.TransportKey, entry.Device.SceneKey, entry.Device.Name,
            entry.Channel.Kind, entry.Channel.Id, action.Code, value);
        SaveSceneChange(scene with { Steps = [.. scene.Steps, step] });
    }

    private void SaveSceneChange(SavedScene updated)
    {
        if (activeScene is null) return;
        scenes[scenes.IndexOf(activeScene)] = updated;
        activeScene = updated;
        RenderScenes();
        SetStatus(Lang.F($"Scena „{updated.Name}“ je sačuvana."));
        SaveWorkspace();
    }

    private void RenderSceneSteps()
    {
        SceneEditor.Visibility = activeScene is null ? Visibility.Collapsed : Visibility.Visible;
        SceneSteps.Children.Clear();
        if (activeScene is not { } scene) return;
        SelectedSceneName.Text = scene.Name;
        for (var index = 0; index < scene.Steps.Length; index++)
        {
            var position = index;
            var step = scene.Steps[index];
            var device = FindSceneDevice(step);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            row.Children.Add(SceneButton(Lang.T("Ukloni"), () => SaveSceneChange(scene with
                { Steps = scene.Steps.Where((_, i) => i != position).ToArray() })));
            row.Children.Add(SceneButton("↓", () => MoveSceneStep(position, 1), index + 1 < scene.Steps.Length));
            row.Children.Add(SceneButton("↑", () => MoveSceneStep(position, -1), index > 0));
            var channelType = step.Kind switch { "cover" => Lang.T("Roletna"), "switch" => Lang.T("Relej"), _ => Lang.T("Rasveta") };
            var action = step.Action == "level" ? Lang.F($"Postavi {step.Value}%")
                : RelayActions.Concat(CoverActions).FirstOrDefault(candidate => candidate.Code == step.Action)?.Label ?? step.Action;
            row.Children.Add(new TextBlock
            {
                Text = $"{index + 1}. {device?.Name ?? step.DeviceName} · {channelType} {step.ChannelId + 1} · {action}" +
                       (device is null ? Lang.T(" · uređaj je uklonjen") : ""),
                VerticalAlignment = VerticalAlignment.Center
            });
            SceneSteps.Children.Add(row);
        }
    }

    private void MoveSceneStep(int from, int offset)
    {
        if (activeScene is not { } scene || from + offset < 0 || from + offset >= scene.Steps.Length) return;
        var steps = (SceneStep[])scene.Steps.Clone();
        (steps[from], steps[from + offset]) = (steps[from + offset], steps[from]);
        SaveSceneChange(scene with { Steps = steps });
    }

    private void RefreshSceneChannels()
    {
        var selected = SceneChannelInput.SelectedItem as SceneChannel;
        var options = devices.Where(observedChannels.ContainsKey)
            .SelectMany(device => observedChannels[device].Where(channel => channel.Kind is "switch" or "cover" or "light" or "rgb" or "rgbw")
                .Select(channel => new SceneChannel(device, channel))).OrderBy(entry => entry.Label).ToArray();
        SceneChannelInput.ItemsSource = options;
        if (selected is not null)
            SceneChannelInput.SelectedItem = options.FirstOrDefault(o => o.Device == selected.Device &&
                o.Channel.Id == selected.Channel.Id && o.Channel.Kind == selected.Channel.Kind);
    }

    private void SceneChannelChanged(object sender, SelectionChangedEventArgs e)
    {
        SceneActionInput.ItemsSource = SceneChannelInput.SelectedItem is not SceneChannel entry ? null : ActionsFor(entry.Channel);
        SceneActionInput.SelectedIndex = -1;
        SceneValueInput.Text = "";
    }

    private void SceneActionChanged(object sender, SelectionChangedEventArgs e) =>
        SceneValueRow.Visibility = SceneActionInput.SelectedItem is SceneAction { Code: "level" } ? Visibility.Visible : Visibility.Collapsed;

    private SceneAction[] ActionsFor(Channel channel)
    {
        var actions = channel.Kind == "cover" ? CoverActions : RelayActions;
        return channel.Level.HasValue
            ? [.. actions, new("level", channel.Kind == "cover" ? Lang.T("Postavi položaj") : Lang.T("Postavi jačinu svetla"))]
            : actions;
    }

    private static bool ValidPosition(Channel channel, int value) =>
        value <= 100 && value >= (channel.Kind == "cover" || channel.Endpoint is not null ? 0 : 1);

    private ShellyDevice? FindSceneDevice(SceneStep step) => devices.FirstOrDefault(d =>
        d.TransportKey == step.Transport && d.SceneKey == step.DeviceKey);

    private async Task RunSceneAsync(SavedScene scene, bool execute)
    {
        if (scene.Steps.Length == 0) return;
        await RunAsync(Lang.F($"Proveravam uređaje za scenu „{scene.Name}“…"), async token =>
        {
            var targets = scene.Steps.Select(step => (Step: step, Device: FindSceneDevice(step))).ToArray();
            var current = new Dictionary<ShellyDevice, IReadOnlyList<Channel>>();
            var errors = new Dictionary<ShellyDevice, string>();
            foreach (var device in targets.Select(t => t.Device).OfType<ShellyDevice>().Distinct())
            {
                try
                {
                    await WithLoginAsync(device, async () =>
                    {
                        if (!device.IsCloud) await device.IdentifyAsync(token);
                        var state = await device.StatusAsync(token);
                        if (device.Online != true) throw new DeskOperationException(Lang.F($"Uređaj „{device.Name}“ nije dostupan."));
                        current[device] = device.Channels(state);
                    });
                }
                catch (Exception ex) when (!token.IsCancellationRequested) { errors[device] = DeskErrors.Describe(ex); }
            }
            var plan = targets.Select((target, index) =>
            {
                var (step, device) = target;
                var name = device?.Name ?? step.DeviceName;
                var channel = device is not null && current.TryGetValue(device, out var channels)
                    ? channels.FirstOrDefault(c => c.Kind == step.Kind && c.Id == step.ChannelId) : null;
                string? error = device is null ? Lang.F($"Uređaj „{step.DeviceName}“ nedostaje. Vratite ga u listu ili izmenite scenu.")
                    : errors.GetValueOrDefault(device);
                if (error is null && channel is null)
                    error = Lang.F($"Kanal na uređaju „{name}“ više nije dostupan.");
                if (channel is not null && (!ActionsFor(channel).Any(action => action.Code == step.Action) ||
                    (step.Action == "level" && (step.Value is not int value || !ValidPosition(channel, value)))))
                    error = Lang.T("Jedna od sačuvanih komandi nije podržana na izabranom kanalu.");
                var command = step.Action == "level" ? Lang.F($"Postavi {step.Value}%")
                    : RelayActions.Concat(CoverActions).FirstOrDefault(action => action.Code == step.Action)?.Label ?? step.Action;
                var row = new SceneAuditRow($"{index + 1}. {name} · {channel?.Name ?? Lang.F($"Kanal {step.ChannelId + 1}")} · {command}",
                    error ?? Lang.T("Spremno"), error is not null);
                return (device, channel, step, row);
            }).ToArray();

            ShowSceneAudit(scene, plan.Select(item => item.row));
            if (plan.Any(item => item.row.Failed))
            {
                SetStatus(Lang.T("Scena ima komande koje nisu spremne. Pogledaj rezultate provere."), true);
                return;
            }
            if (!execute)
            {
                SetStatus(Lang.T("Sve komande scene su spremne."));
                return;
            }
            if (!Confirm(Lang.T("Pokretanje scene"),
                    Lang.F($"Pokrenuti scenu „{scene.Name}“ sa {plan.Length} komandi?"), Lang.T("Pokreni"))) return;
            var execution = await SceneExecution.SendAsync(plan.Select(item =>
                (Func<CancellationToken, Task>)(ct => item.device!.ControlAsync(item.channel!, item.step.Action, item.step.Value, ct))), token);
            for (var index = 0; index < plan.Length; index++)
            {
                var row = plan[index].row;
                row.Failed = index == execution.Confirmed && execution.Failure is not null;
                row.Result = index < execution.Confirmed ? Lang.T("Potvrđeno")
                    : row.Failed ? Lang.F($"Neuspešno · {DeskErrors.Describe(execution.Failure!)}") : Lang.T("Nije poslata");
            }
            ShowSceneAudit(scene, plan.Select(item => item.row));
            if (execution.Failure is { } failure)
                SetStatus(Lang.F($"Scena „{scene.Name}“ je prekinuta. Potvrđeno komandi: {execution.Confirmed}/{plan.Length}. {DeskErrors.Describe(failure)}"), true);
            else SetStatus(Lang.F($"Scena „{scene.Name}“ je izvršena · potvrđeno {execution.Confirmed}/{plan.Length} komandi."));
        });
    }

    private sealed class SceneAuditRow(string command, string result, bool failed)
    {
        public string Command { get; } = command;
        public string Result { get; set; } = result;
        public bool Failed { get; set; } = failed;
    }

    private void ShowSceneAudit(SavedScene scene, IEnumerable<SceneAuditRow> rows)
    {
        SceneAuditCard.Visibility = Visibility.Visible;
        SceneAuditTitle.Text = Lang.F($"Rezultat scene · {scene.Name}");
        SceneAuditRows.Children.Clear();
        foreach (var row in rows)
        {
            var line = new StackPanel { Margin = new(0, 7, 0, 0) };
            line.Children.Add(new TextBlock { Text = row.Command });
            line.Children.Add(new TextBlock { Text = row.Result, Foreground = Brush(row.Failed ? "Error" : "Muted") });
            SceneAuditRows.Children.Add(line);
        }
        if (SceneAuditCard.IsVisible) SceneAuditCard.BringIntoView();
    }
}
