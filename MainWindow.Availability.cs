using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShellyDesk;

public partial class MainWindow
{
    private CancellationTokenSource? activeAvailability;

    private void SetDeviceAvailability(ShellyDevice device, bool? available, string? reason = null)
    {
        device.Online = available;
        if (available.HasValue) device.LastCheckReason = reason;
        if (!ReferenceEquals(Selected, device)) return;
        RenderLinkDiagnostics(device);
        if (device.IsOffline) DeviceList.SelectedIndex = -1;
        else RenderStatusTransport(device);
    }

    private static bool IsConnectionFailure(Exception error) => error is OperationCanceledException or BluetoothTransportException or
        InvalidDataException or HttpRequestException { StatusCode: null };

    private async Task RefreshAvailabilityAsync()
    {
        if (busy || activeAvailability is not null || activeFirmwareCheck is not null || lifetime.IsCancellationRequested) return;
        using var check = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        activeAvailability = check;
        var saved = devices.ToArray();
        try
        {
            await Task.WhenAll(CheckLanAsync(), CheckBluetoothAsync(), CheckCloudAsync());
        }
        finally { activeAvailability = null; }

        async Task ProbeAsync(ShellyDevice device)
        {
            if (check.IsCancellationRequested) return;
            var (available, reason) = await device.ProbeAvailabilityAsync(check.Token);
            if (!check.IsCancellationRequested && devices.Contains(device) && available is not null)
                SetDeviceAvailability(device, available, reason);
        }

        async Task CheckLanAsync()
        {
            foreach (var group in saved.Where(d => !d.IsCloud && !d.IsBluetooth).Chunk(8))
                await Task.WhenAll(group.Select(async device =>
                {
                    await ProbeAsync(device);
                    if (check.IsCancellationRequested || !devices.Contains(device) || device.Online != true ||
                        device.Info is null || (device.Info.Locked && device.Credential is null)) return;
                    try
                    {
                        if (await device.ReadActivityStatusAsync(check.Token) is JsonObject status &&
                            !check.IsCancellationRequested && devices.Contains(device))
                            ObserveRelayActivity(device, status);
                    }
                    catch (Exception ex) when (CanLoseConnection(ex)) { }
                }));
        }

        async Task CheckBluetoothAsync()
        {
            foreach (var device in saved.Where(d => d.IsBluetooth && d.CanControl && d.Info is not null))
                await ProbeAsync(device);
        }

        async Task CheckCloudAsync()
        {
            if (cloud.OAuth is null || cloudNeedsSignIn || !saved.Any(d => d.IsCloud)) return;
            try
            {
                var records = await cloud.ListAsync(force: false, check.Token);
                if (check.IsCancellationRequested) return;
                var states = records.ToDictionary(row => row.Str("id")!, row => row.Bool("online"), StringComparer.OrdinalIgnoreCase);
                foreach (var device in saved.Where(d => d.IsCloud && devices.Contains(d)))
                    if (states.TryGetValue(device.Address, out var available)) SetDeviceAvailability(device, available);
                SetCloudInventoryStatus(records);
            }
            catch (CloudSessionException) when (!check.IsCancellationRequested)
            {
                cloudNeedsSignIn = true;
                SetCloudInventoryStatus(null);
                UpdateCloudState();
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or OperationCanceledException)
            {
                if (!check.IsCancellationRequested) SetCloudInventoryStatus(null);
            }
        }
    }
}
