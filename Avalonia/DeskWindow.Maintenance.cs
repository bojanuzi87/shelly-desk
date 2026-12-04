using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private readonly Dictionary<ShellyDevice, DateTimeOffset> firmwareChecks = [];
    private readonly Dictionary<ShellyDevice, FirmwareOffer> firmwareOffers = [];
    private readonly Dictionary<ShellyDevice, NativeBackupStatus> backupStatus = [];
    private int availabilityIndex;

    private async Task MonitorDevices(CancellationToken token)
    {
        if (ticks % 20 == 0)
        {
            var local = devices.Where(item => !item.IsCloud && (!item.IsBluetooth || HasDeviceAlerts(item)) && item.CanControl).ToArray();
            if (local.Length > 0)
            {
                var target = local[availabilityIndex++ % local.Length];
                var before = target.Online;
                try
                {
                    if (target.NeedsIpv4Recovery && !await TryRecoverLanIpv4(target, token, automatic: true))
                    {
                        target.Online = false;
                    }
                    else
                    {
                        var identity = await target.IdentifyAsync(token, probe: true);
                        target.Online = true;
                        activity.ObserveFirmware(target.SceneKey, target.Name, identity.Firmware, DateTimeOffset.UtcNow);
                        if ((saved.AutoRefresh || before == false || HasDeviceAlerts(target) || HasPowerMeter(target) ||
                             (page == "home" && target.Favorite)) && (target.Info?.Locked != true || target.Credential is not null))
                            await ReadDevice(target, token, false, false);
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    target.Online = ex is LoginException;
                    RecordDeviceIssue(target, ex);
                }
                ObserveMonitoring(target);
                if (before != target.Online)
                {
                    Save();
                    RefreshList();
                    if (selected == target)
                    {
                        RenderHero();
                    }
                }
                RefreshLiveDevice(target);
            }
        }
        if (ticks % 60 == 0 && cloud.OAuth is not null && devices.Any(item =>
            item.IsCloud && (saved.AutoRefresh || HasDeviceAlerts(item) || (page == "home" && item.Favorite) || HasPowerMeter(item))))
        {
            try { ApplyCloudInventory(await cloud.ListAsync(true, token), refreshWorkspace: false); }
            catch (Exception) when (!token.IsCancellationRequested) { }
        }
        if (!saved.AutoFirmware || ticks % 8 != 0) return;
        var now = DateTimeOffset.UtcNow;
        var device = devices.FirstOrDefault(item => item.CanControl && item.Online == true && item.Info is not null &&
            (!item.Info.Locked || item.Credential is not null) && firmwareChecks.GetValueOrDefault(item) <= now);
        if (device is null) return;
        firmwareChecks[device] = now.AddMinutes(30);
        try
        {
            var before = firmwareOffers.GetValueOrDefault(device);
            var offer = await CheckFirmware(device, token);
            if (offer != before)
            {
                RenderNavigation();
                if (page == "firmware") RenderPage();
                if (offer is not null) Status(Lang.F($"Novi firmver za {device.Name} · {offer.Label}"));
            }
        }
        catch (Exception) when (!token.IsCancellationRequested) { }
    }

    private async Task<FirmwareOffer?> CheckFirmware(ShellyDevice device, CancellationToken token)
    {
        var offer = demo ? new FirmwareOffer("2.3.0", "2.3.0") : device.IsCloud ?
            await device.CheckCloudFirmwareAsync(token) : await device.CheckFirmwareAsync(token);
        if (offer is null) firmwareOffers.Remove(device);
        else firmwareOffers[device] = offer;
        device.ShowFirmware(offer?.Label);
        RefreshList();
        return offer;
    }

    private void RenderNativeBackup(ShellyDevice device)
    {
        if (!device.CanCheckNativeBackup || demo) return;
        var panel = Card("Šifrovana kopija uređaja");
        var request = saved.NativeBackups?.GetValueOrDefault(device.SceneKey);
        var state = backupStatus.GetValueOrDefault(device);
        var ready = request is not null && state?.IsReady(request) == true;
        panel.Children.Add(Text(Lang.T(ready ? "Šifrovana kopija je spremna za preuzimanje." :
            state?.RestartPending == true ? "Kopija je zakazana. Uređaj treba ponovo pokrenuti." :
            state?.Failed == true ? "Uređaj je prijavio grešku pri pravljenju kopije." :
            device.SupportsNativeBackup == false ? "Ovaj firmver ne podržava šifrovanu kopiju uređaja." :
            "Proveri da li je kopija spremna za preuzimanje."), 13, "muted"));
        var actions = Row();
        panel.Children.Add(actions);
        actions.Children.Add(Button(Lang.T("Proveri"), () => _ = Run(token => WithDeviceLogin(device, async () =>
        {
            await ReadBackupStatus(device, token);
            RenderPage();
        }))));
        if (device.SupportsNativeBackup != false)
            actions.Children.Add(Button(Lang.T("Pripremi kopiju"), () => _ = Run(async token =>
            {
                if (!await Confirm(device.Name, Text(Lang.T("Pripremiti novu šifrovanu kopiju podešavanja? Uređaj će je napraviti pri sledećem restartu. Sačuvaj ključ prethodne kopije pre nastavka.")),
                    Lang.T("Pripremi kopiju"))) return;
                await WithDeviceLogin(device, async () =>
                {
                    var before = await device.ReadNativeBackupAsync(token);
                    var key = await device.CreateEncryptedBackupAsync(token);
                    StoreBackup(device, new(WorkspaceStore.ProtectKey(key), before.Created));
                    backupStatus[device] = new(before.Created, false, true);
                    RenderPage();
                    await ShowBackupKey(key);
                });
            })));
        if (request is null) return;
        actions.Children.Add(Button(Lang.T("Ključ šifrovane kopije"), () => _ = Run(_ =>
            ShowBackupKey(WorkspaceStore.UnprotectKey(request.ProtectedKey)))));
        if (!ready && state?.RestartPending == true)
            actions.Children.Add(Button(Lang.T("Ponovo pokreni uređaj"), () => _ = Run(async token =>
            {
                if (!await Confirm(device.Name, Text(Lang.F($"Ponovo pokrenuti „{device.Name}“ da pripremi kopiju?")),
                    Lang.T("Ponovo pokreni"))) return;
                await WithDeviceLogin(device, async () =>
                {
                    var current = await ReadBackupStatus(device, token);
                    if (!current.RestartPending || current.IsReady(request)) { RenderPage(); return; }
                    try { await device.RebootAsync(token); }
                    catch (HttpRequestException ex) when (ex.StatusCode is null && !token.IsCancellationRequested) { }
                    for (int attempt = 0; attempt < 20; attempt++)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(4), token);
                        try
                        {
                            var observed = await ReadBackupStatus(device, token);
                            if (observed.IsReady(request) || observed is { Failed: true, RestartPending: false }) break;
                        }
                        catch (HttpRequestException ex) when (ex.StatusCode is null && !token.IsCancellationRequested) { }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                    }
                    RenderPage();
                });
            }, message: "Čekam da uređaj pripremi kopiju…")));
        if (!ready) return;
        actions.Children.Add(Button(Lang.T("Preuzmi"), () => _ = Run(async token =>
        {
            var destination = await StorageProvider.SaveFilePickerAsync(new() { SuggestedFileName = "Shelly-backup.zip", DefaultExtension = "zip" });
            if (destination?.TryGetLocalPath() is not { } path) return;
            await WithDeviceLogin(device, async () =>
            {
                if (!(await ReadBackupStatus(device, token)).IsReady(request))
                    throw new DeskOperationException(Lang.T("Kopija na uređaju je zamenjena. Pripremi novu kopiju."));
                var bytes = await device.DownloadEncryptedBackupAsync(percent => Status($"{percent}%"), token);
                await File.WriteAllBytesAsync(path, bytes, token);
                StoreBackup(device, request with { DownloadedPath = path });
                Status(path);
            });
        }), "primary"));
    }

    private async Task<NativeBackupStatus> ReadBackupStatus(ShellyDevice device, CancellationToken token)
    {
        var status = await device.ReadNativeBackupAsync(token);
        backupStatus[device] = status;
        if (saved.NativeBackups?.GetValueOrDefault(device.SceneKey) is { ReadyCreated: null } request && status.IsReady(request))
            StoreBackup(device, request with { ReadyCreated = status.Created });
        return status;
    }

    private void StoreBackup(ShellyDevice device, SavedNativeBackup backup)
    {
        var copies = saved.NativeBackups ?? new Dictionary<string, SavedNativeBackup>(StringComparer.OrdinalIgnoreCase);
        copies[device.SceneKey] = backup;
        saved = saved with { NativeBackups = copies };
        Save();
    }

    private Task<bool> ShowBackupKey(string key) => Confirm(Lang.T("Ključ šifrovane kopije"), new StackPanel
    {
        Spacing = 8,
        Children =
        {
            Text(Lang.T("Sačuvaj ovaj ključ odvojeno od ZIP datoteke. Potreban je za vraćanje kopije.")),
            new TextBox { Text = key, IsReadOnly = true }
        }
    }, Lang.T("Zatvori"), false);
}
