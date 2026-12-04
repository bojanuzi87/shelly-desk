namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private readonly Dictionary<ShellyDevice, DateTimeOffset> nextLanRecovery = [];

    private async Task VerifyWifiLanDevice(ShellyDevice device, CancellationToken token)
    {
        if (device.IsBluetooth || device.IsCloud) return;
        if (!device.NeedsIpv4Recovery)
        {
            try
            {
                await device.IdentifyAsync(token, probe: true);
                return;
            }
            catch (Exception ex) when (device.Info is not null && !token.IsCancellationRequested &&
                ex is HttpRequestException { StatusCode: null } or IOException or OperationCanceledException) { }
        }
        await RequireLanIpv4(device, token);
    }

    private async Task RequireLanIpv4(ShellyDevice device, CancellationToken token)
    {
        Status(Lang.T("Tražim IPv4 adresu ovog uređaja…"));
        if (await TryRecoverLanIpv4(device, token)) return;
        device.Online = false;
        RefreshList();
        if (selected == device) RenderHero();
        RefreshLiveDevice(device);
        throw new DeskOperationException(Lang.T("Shelly nije pronađen preko IPv4. Računar i uređaj moraju biti na istoj lokalnoj mreži. Ako znaš IPv4 adresu uređaja, dodaj je ručno."));
    }

    private async Task<bool> TryRecoverLanIpv4(ShellyDevice device, CancellationToken token, bool automatic = false)
    {
        if (device.Info is null ||
            (automatic && nextLanRecovery.GetValueOrDefault(device) > DateTimeOffset.UtcNow)) return false;
        nextLanRecovery[device] = DateTimeOffset.UtcNow.AddMinutes(2);
        var recovered = false;
        if (device.RememberedLanHostname is { } hostname)
        {
            try
            {
                var candidate = new ShellyDevice(hostname.AbsoluteUri);
                await candidate.IdentifyAsync(token, probe: true);
                candidate.Online = true;
                recovered = device.TryRecoverLanAddress(candidate);
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException) { }
        }
        if (!recovered)
        {
            var candidates = await Discovery.ScanAsync(token);
            if (!candidates.Any(device.TryRecoverLanAddress))
            {
                var peer = devices.FirstOrDefault(item => item != device && !item.IsCloud && !item.IsBluetooth &&
                    !item.NeedsIpv4Recovery && item.Online == true && item.Info?.Generation > 1);
                if (peer is null || !(await Discovery.ScanThroughPeerAsync(peer, token)).Any(device.TryRecoverLanAddress))
                    return false;
            }
        }
        nextLanRecovery.Remove(device);
        Save();
        RefreshList();
        if (selected == device) RenderHero();
        RefreshLiveDevice(device);
        return true;
    }
}
