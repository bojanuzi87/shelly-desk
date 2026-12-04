using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ShellyDesk;

public partial class MainWindow
{
    private async void ExportBackup(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var picker = new SaveFileDialog
        {
            Title = Lang.T("Izvoz rezervne kopije"), Filter = "Shelly Desk (*.json)|*.json",
            FileName = $"ShellyDesk-{DateTime.Now:yyyy-MM-dd}.json", DefaultExt = ".json"
        };
        if (picker.ShowDialog(this) != true) return;
        await RunAsync(Lang.T("Pripremam rezervnu kopiju…"), async token =>
        {
            var schedules = new List<DeviceScheduleSet>();
            var notes = new List<string>();
            var countSkipped = 0;
            foreach (var device in LocalScheduleTargets())
            {
                if (device.IsOffline)
                {
                    notes.Add(Lang.F($"{device.Name} · uređaj je nedostupan."));
                    continue;
                }
                await WithScheduleDeviceAsync(device, notes, async () =>
                {
                    foreach (var set in await device.ReadDeviceSchedulesAsync(token))
                    {
                        var jobs = set.Jobs.Where(job => WorkspaceBackup.IsPortable(set.Generation, job)).ToArray();
                        countSkipped += set.Jobs.Length - jobs.Length;
                        if (jobs.Length > 0) schedules.Add(set with { Jobs = jobs });
                    }
                }, token);
            }
            token.ThrowIfCancellationRequested();
            new WorkspaceBackup(1, devices.Select(device => device.Snapshot()).ToArray(), scenes.ToArray(), schedules.ToArray())
                .Save(picker.FileName);
            var summary = Lang.F($"Kopija sačuvana · uređaji {devices.Count} · scene {scenes.Count} · rasporedi {schedules.Sum(set => set.Jobs.Length)}.");
            SetStatus(summary);
            if (countSkipped > 0) notes.Add(Lang.F($"Preskočeno rasporeda van podržanih komandi releja: {countSkipped}."));
            if (notes.Count > 0) ShowBackupSummary(summary + "\n\n" + string.Join("\n", notes));
        });
    }

    private async void ImportBackup(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var picker = new OpenFileDialog { Title = Lang.T("Uvoz rezervne kopije"), Filter = "Shelly Desk (*.json)|*.json" };
        if (picker.ShowDialog(this) != true) return;
        WorkspaceBackup backup;
        try { backup = WorkspaceBackup.Load(picker.FileName); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or JsonException or DeskOperationException)
        {
            ReportError(ex is JsonException ? Lang.T("Datoteka nije važeća rezervna kopija Shelly Desk-a.") : DeskErrors.Describe(ex));
            return;
        }

        var dialog = CreateDeskDialog(Lang.T("Uvoz rezervne kopije"), 510);
        var panel = DialogContent(Lang.T("Šta želiš da vratiš?"),
            Lang.T("Uvoz dodaje nove stavke. Postojeće stavke se zadržavaju."), "\uE896", "Accent");
        var includeDevices = new CheckBox { Content = Lang.F($"Uređaji ({backup.Devices.Length})"), IsChecked = backup.Devices.Length > 0, Margin = new(0, 14, 0, 4) };
        var includeScenes = new CheckBox { Content = Lang.F($"Scene ({backup.Scenes.Length})"), IsChecked = backup.Scenes.Length > 0 };
        panel.Children.Add(includeDevices);
        panel.Children.Add(includeScenes);
        var sourceDevices = backup.Devices.Where(row => row is { Transport: "lan", Info: not null })
            .Select(row => ShellyDevice.Restore(row, cloud))
            .Where(item => !backup.Schedules.Any(set => set.DeviceKey == item.SceneKey))
            .Select(item => new DeviceScheduleSet(item.SceneKey, item.Name, item.Info!.Generation, null, []));
        var from = new ComboBox { ItemsSource = backup.Schedules.Concat(sourceDevices).ToArray(), Margin = new(0, 5, 0, 8) };
        var destination = new ComboBox { DisplayMemberPath = "Name", Margin = new(0, 5, 0, 0) };
        var restoreSchedules = new CheckBox { Content = Lang.T("Vrati rasporede"), IsEnabled = false, Margin = new(0, 8, 0, 4) };
        var remapScenes = new CheckBox { Content = Lang.T("Preusmeri lokalne komande uvezenih scena na ciljni uređaj"), IsEnabled = false };
        from.SelectionChanged += (_, _) =>
        {
            var set = from.SelectedItem as DeviceScheduleSet;
            var compatible = LocalScheduleTargets().Where(device => !device.IsOffline && set is not null &&
                (set.Jobs.Length == 0 || (device.Info?.Generation == 1) == (set.Generation == 1))).ToArray();
            destination.ItemsSource = compatible;
            destination.SelectedItem = compatible.FirstOrDefault(device => device.SceneKey == set?.DeviceKey);
            restoreSchedules.IsEnabled = set?.Jobs.Length > 0;
            restoreSchedules.IsChecked = restoreSchedules.IsEnabled;
            remapScenes.IsEnabled = set is not null && backup.Scenes.Length > 0;
            if (!remapScenes.IsEnabled) remapScenes.IsChecked = false;
        };
        panel.Children.Add(new Label { Content = Lang.T("Izvorni uređaj iz kopije (opciono)"), Target = from, Margin = new(0, 12, 0, 0) });
        panel.Children.Add(from);
        panel.Children.Add(new Label { Content = Lang.T("Ciljni lokalni uređaj"), Target = destination });
        panel.Children.Add(destination);
        panel.Children.Add(restoreSchedules);
        panel.Children.Add(remapScenes);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0) };
        var accept = new Button { Content = Lang.T("Uvezi"), Style = (Style)FindResource("Primary") };
        actions.Children.Add(new Button { Content = Lang.T("Otkaži"), IsCancel = true, IsDefault = true, Margin = new(0, 0, 8, 0) });
        actions.Children.Add(accept);
        accept.Click += (_, _) =>
        {
            if ((restoreSchedules.IsChecked == true || (includeScenes.IsChecked == true && remapScenes.IsChecked == true)) &&
                destination.SelectedItem is null)
            {
                destination.Focus();
                return;
            }
            dialog.DialogResult = true;
        };
        panel.Children.Add(actions);
        dialog.Content = panel;
        if (dialog.ShowDialog() != true) return;
        var scheduleSet = from.SelectedItem as DeviceScheduleSet;
        var target = destination.SelectedItem as ShellyDevice;
        var writeSchedules = restoreSchedules.IsChecked == true && scheduleSet is not null && target is not null;
        if (writeSchedules &&
            !Confirm(Lang.T("Vraćanje rasporeda"), Lang.F($"Dodati rasporede iz kopije na „{target!.Name}“? Aktivni rasporedi će se izvršavati na uređaju."),
                Lang.T("Uvezi"))) return;

        await RunAsync(Lang.T("Uvozim rezervnu kopiju…"), async token =>
        {
            var stagedDevices = new List<ShellyDevice>(devices);
            if (includeDevices.IsChecked == true)
            {
                foreach (var row in backup.Devices)
                {
                    var item = ShellyDevice.Restore(row, cloud);
                    if (!stagedDevices.Any(existing => existing.TransportKey == item.TransportKey &&
                        (string.Equals(existing.Address, item.Address, StringComparison.OrdinalIgnoreCase) || existing.SceneKey == item.SceneKey)))
                        stagedDevices.Add(item);
                }
            }
            var stagedScenes = new List<SavedScene>(scenes);
            if (includeScenes.IsChecked == true)
                foreach (var scene in backup.Scenes)
                {
                    if (stagedScenes.Any(existing => string.Equals(existing.Name, scene.Name, StringComparison.OrdinalIgnoreCase))) continue;
                    stagedScenes.Add(remapScenes.IsChecked == true && scheduleSet is not null && target is not null ?
                        scene with { Steps = scene.Steps.Select(step => step.Transport == "lan" && step.DeviceKey == scheduleSet.DeviceKey
                            ? step with { DeviceKey = target.SceneKey, DeviceName = target.Name } : step).ToArray() } : scene);
                }
            var newDevices = stagedDevices.Count - devices.Count;
            var newScenes = stagedScenes.Count - scenes.Count;
            store.Save(new(stagedDevices.Select(item => item.Snapshot()).ToArray(), cloudServer, cloudSecret, automaticRefresh,
                stagedScenes.ToArray(), automaticFirmware, cloudGrantSecret, hiddenCloud.ToArray(), nativeBackups));
            foreach (var item in stagedDevices.Skip(devices.Count)) AddDevice(item);
            scenes.AddRange(stagedScenes.Skip(scenes.Count));
            RenderScenes();
            UpdateCloudState();
            var restored = 0;
            var notes = new List<string>();
            if (writeSchedules && scheduleSet is not null && target is not null)
                await WithScheduleDeviceAsync(target, notes, async () =>
                {
                    var channels = target.Channels(await target.StatusAsync(token)).Where(channel => channel.Kind == "switch")
                        .Select(channel => channel.Id).ToHashSet();
                    var current = await target.ReadDeviceSchedulesAsync(token);
                    var set = current.FirstOrDefault(candidate => candidate.LegacyChannel == scheduleSet.LegacyChannel);
                    if (set is null) throw new DeskOperationException(Lang.T("Ciljni uređaj nema odgovarajući relej ili raspored."));
                    if (set.LegacyChannel is int channel)
                    {
                        restored += await target.MergeLegacySchedulesAsync(channel, scheduleSet, token);
                        return;
                    }
                    foreach (var job in scheduleSet.Jobs)
                    {
                        if (job.Calls.Any(call => !channels.Contains((int)call.At("params").Number("id")!.Value)))
                        {
                            notes.Add(Lang.F($"Raspored #{job.Id} je preskočen jer ciljni uređaj nema odgovarajući relej."));
                            continue;
                        }
                        if (set.Jobs.Any(existing => existing.Time == job.Time && JsonNode.DeepEquals(existing.Calls, job.Calls))) continue;
                        await target.SaveRelayScheduleAsync(null, job.Enabled, job.Time, job.Calls, token);
                        set = set with { Jobs = [.. set.Jobs, job] };
                        restored++;
                    }
                }, token);
            var summary = Lang.F($"Uvezeno · uređaji {newDevices} · scene {newScenes} · rasporedi {restored}.");
            SetStatus(summary);
            if (notes.Count > 0) ShowBackupSummary(summary + "\n\n" + string.Join("\n", notes));
        });
    }

    private void ShowBackupSummary(string message)
    {
        var dialog = CreateDeskDialog(Lang.T("Rezervna kopija"));
        var panel = DialogContent(Lang.T("Rezervna kopija"), message, "\uE946", "Accent");
        panel.Children.Add(CloseDialogButton(dialog, Lang.T("Zatvori")));
        dialog.Content = panel;
        dialog.ShowDialog();
    }
}
