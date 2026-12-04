using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ShellyDesk;

public partial class MainWindow
{
    private readonly Dictionary<string, SavedNativeBackup> nativeBackups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ShellyDevice, NativeBackupStatus> nativeBackupStatus = [];

    private void OpenNativeBackup(object sender, RoutedEventArgs e)
    {
        if (Selected is { CanCheckNativeBackup: true }) WorkspaceTabs.SelectedItem = DiagnosticsTab;
        else SetStatus(Lang.T("Izaberi lokalni uređaj za šifrovanu kopiju."), true);
    }

    private void RenderNativeBackup(ShellyDevice? device)
    {
        NativeBackupCard.Visibility = device?.CanCheckNativeBackup == true ? Visibility.Visible : Visibility.Collapsed;
        if (device?.CanCheckNativeBackup != true) return;
        var saved = nativeBackups.GetValueOrDefault(device.SceneKey);
        var state = nativeBackupStatus.GetValueOrDefault(device);
        var ready = saved is not null && state?.IsReady(saved) == true;
        var failed = state is { Failed: true, RestartPending: false };
        var overwritten = saved?.ReadyCreated is double expected && state?.Created is double actual && expected != actual;
        NativeBackupStatusLine.Text = ready && saved?.DownloadedPath is { } path ? Lang.F($"Kopija je sačuvana · {path}")
            : ready ? Lang.T("Šifrovana kopija je spremna za preuzimanje.")
            : overwritten ? Lang.T("Kopija na uređaju je zamenjena. Pripremi novu kopiju.")
            : saved is not null && failed ? Lang.T("Uređaj je prijavio grešku pri pravljenju kopije.")
            : saved is not null && state?.RestartPending == true ? Lang.T("Kopija je zakazana. Uređaj treba ponovo pokrenuti.")
            : saved is not null ? Lang.T("Proveri da li je kopija spremna za preuzimanje.")
            : device.SupportsNativeBackup == false ? Lang.T("Ovaj firmver ne podržava šifrovanu kopiju uređaja.")
            : Lang.T("Uređaj pravi šifrovani ZIP pri sledećem restartu.");
        PrepareNativeBackupButton.IsEnabled = device.SupportsNativeBackup != false &&
            (saved is null || saved.DownloadedPath is not null || failed || overwritten);
        NativeBackupRestartButton.Visibility = saved is not null && state?.RestartPending == true && !ready && !overwritten
            ? Visibility.Visible : Visibility.Collapsed;
        NativeBackupKeyButton.Visibility = saved is not null ? Visibility.Visible : Visibility.Collapsed;
        NativeBackupDownloadButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ObserveNativeBackup(ShellyDevice device, NativeBackupStatus status)
    {
        nativeBackupStatus[device] = status;
        if (nativeBackups.TryGetValue(device.SceneKey, out var saved) && status.IsReady(saved) && saved.ReadyCreated is null)
        {
            nativeBackups[device.SceneKey] = saved with { ReadyCreated = status.Created };
            SaveWorkspace();
        }
        if (ReferenceEquals(device, Selected)) RenderNativeBackup(device);
    }

    private async void CheckNativeBackup(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanCheckNativeBackup: true } device) return;
        await RunAsync(Lang.T("Proveravam kopiju uređaja…"), async token =>
        {
            await WithLoginAsync(device, async () =>
            {
                await device.IdentifyAsync(token);
                ObserveNativeBackup(device, await device.ReadNativeBackupAsync(token));
            });
            SetStatus(NativeBackupStatusLine.Text);
        });
    }

    private async void PrepareNativeBackup(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanCheckNativeBackup: true } device ||
            !Confirm(Lang.T("Šifrovana kopija uređaja"),
                Lang.T("Pripremiti novu šifrovanu kopiju podešavanja? Uređaj će je napraviti pri sledećem restartu. Sačuvaj ključ prethodne kopije pre nastavka."),
                Lang.T("Pripremi kopiju"))) return;
        await RunAsync(Lang.T("Zakazujem šifrovanu kopiju…"), async token =>
        {
            string? key = null;
            await WithLoginAsync(device, async () =>
            {
                await device.IdentifyAsync(token);
                var previous = await device.ReadNativeBackupAsync(token);
                if (device.SupportsNativeBackup != true)
                    throw new DeskOperationException(Lang.T("Ovaj firmver ne podržava šifrovanu kopiju uređaja."));
                key = await device.CreateEncryptedBackupAsync(token);
                nativeBackups[device.SceneKey] = new(WorkspaceStore.ProtectKey(key), previous.Created);
                nativeBackupStatus[device] = new(previous.Created, false, true);
                SaveWorkspace();
                RenderIdentity(device);
            });
            SetStatus(NativeBackupStatusLine.Text);
            if (key is not null) ShowNativeBackupKey(key);
        });
    }

    private void OpenNativeBackupKey(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } device || !nativeBackups.TryGetValue(device.SceneKey, out var saved)) return;
        try { ShowNativeBackupKey(WorkspaceStore.UnprotectKey(saved.ProtectedKey)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            ReportError(Lang.T("Windows nije mogao da otključa sačuvani ključ kopije."));
        }
    }

    private void ShowNativeBackupKey(string key)
    {
        var dialog = CreateDeskDialog(Lang.T("Ključ šifrovane kopije"));
        var panel = DialogContent(Lang.T("Ključ šifrovane kopije"),
            Lang.T("Sačuvaj ovaj ključ odvojeno od ZIP datoteke. Potreban je za vraćanje kopije."),
            "\uE72E", "Accent");
        var code = new TextBox { Text = key, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 0) };
        panel.Children.Add(code);
        var close = CloseDialogButton(dialog, Lang.T("Zatvori"));
        panel.Children.Add(close);
        dialog.Loaded += (_, _) => { code.Focus(); code.SelectAll(); };
        dialog.Content = panel;
        dialog.ShowDialog();
    }

    private async void RestartForNativeBackup(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanCheckNativeBackup: true } device ||
            !nativeBackups.TryGetValue(device.SceneKey, out var saved) ||
            !Confirm(Lang.T("Ponovno pokretanje"), Lang.F($"Ponovo pokrenuti „{device.Name}“ da pripremi kopiju?"), Lang.T("Ponovo pokreni"))) return;
        await RunAsync(Lang.T("Čekam da uređaj pripremi kopiju…"), async token =>
        {
            await WithLoginAsync(device, async () =>
            {
                await device.IdentifyAsync(token);
                var state = await device.ReadNativeBackupAsync(token);
                if (state.IsReady(saved))
                {
                    ObserveNativeBackup(device, state);
                    return;
                }
                if (!state.IsReady(saved) && state.RestartPending)
                {
                    try { await device.RebootAsync(token); }
                    catch (Exception ex) when (!token.IsCancellationRequested && IsConnectionFailure(ex)) { }
                }
                ObserveNativeBackup(device, state);
            });
            if (nativeBackupStatus.GetValueOrDefault(device)?.IsReady(saved) == true)
            {
                SetStatus(NativeBackupStatusLine.Text);
                return;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(80));
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), timeout.Token);
                    try
                    {
                        await device.IdentifyAsync(timeout.Token, probe: true);
                        var status = await device.ReadNativeBackupAsync(timeout.Token);
                        ObserveNativeBackup(device, status);
                        if (!status.IsReady(saved) && (status.RestartPending || !status.Failed)) continue;
                        RenderIdentity(device);
                        SetStatus(NativeBackupStatusLine.Text, status.Failed);
                        return;
                    }
                    catch (Exception ex) when (!timeout.IsCancellationRequested && CanLoseConnection(ex)) { }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                SetStatus(Lang.T("Kopija još nije potvrđena. Pokušaj ponovo dugmetom „Proveri kopiju“."), true);
            }
        });
    }

    private async void DownloadNativeBackup(object sender, RoutedEventArgs e)
    {
        if (Selected is not { CanCheckNativeBackup: true } device ||
            !nativeBackups.TryGetValue(device.SceneKey, out var saved) || saved.ReadyCreated is not double expected) return;
        var picker = new SaveFileDialog { Title = Lang.T("Preuzmi šifrovanu kopiju"), DefaultExt = ".zip", Filter = "ZIP (*.zip)|*.zip",
            FileName = $"Shelly-{device.SceneKey}-{DateTime.Now:yyyy-MM-dd}.zip" };
        if (picker.ShowDialog(this) != true) return;
        await RunAsync(Lang.T("Preuzimam šifrovanu kopiju…"), async token =>
        {
            await WithLoginAsync(device, async () =>
            {
                await device.IdentifyAsync(token);
                var before = await device.ReadNativeBackupAsync(token);
                if (!before.IsReady(saved)) throw ArchiveChanged();
                var bytes = await device.DownloadEncryptedBackupAsync(percent =>
                    SetStatus(Lang.F($"Preuzimam šifrovanu kopiju · {percent}%")), token);
                if ((await device.ReadNativeBackupAsync(token)).Created != expected) throw ArchiveChanged();
                var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(picker.FileName))!, $"{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllBytesAsync(temporary, bytes, token);
                    File.Move(temporary, picker.FileName, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            });
            nativeBackups[device.SceneKey] = saved with { DownloadedPath = picker.FileName };
            SaveWorkspace();
            RenderNativeBackup(device);
            SetStatus(NativeBackupStatusLine.Text);
        });

        static DeskOperationException ArchiveChanged() => new(Lang.T("Kopija na uređaju je zamenjena. Pripremi novu kopiju."));
    }
}
