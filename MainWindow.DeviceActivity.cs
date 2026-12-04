using System.Text.Json.Nodes;
using System.Windows;

namespace ShellyDesk;

public partial class MainWindow
{
    private readonly DeviceActivity activity = new();

    private void RenderDeviceActivity()
    {
        FirmwareHistoryTable.ItemsSource = activity.Firmware.ToArray();
        RelayActivityTable.ItemsSource = activity.Relays.ToArray();
        FirmwareHistoryEmpty.Visibility = activity.Firmware.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RelayActivityEmpty.Visibility = activity.Relays.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ObserveDeviceFirmware(ShellyDevice device)
    {
        if (!device.IsCloud && !pendingUpdates.Contains(device) &&
            activity.ObserveFirmware(device.SceneKey, device.Name, device.Info?.Firmware, DateTimeOffset.UtcNow))
            SaveDeviceActivity();
    }

    private void RecordFirmwareResult(ShellyDevice device, string? before, string target, string outcome)
    {
        activity.RecordFirmware(device.SceneKey, device.Name, before, target, outcome, DateTimeOffset.UtcNow);
        SaveDeviceActivity();
    }

    private void ObserveRelayActivity(ShellyDevice device, JsonNode state, int? appCommandRelay = null)
    {
        if (device.IsCloud) return;
        var changed = false;
        var now = DateTimeOffset.UtcNow;
        foreach (var channel in device.Channels(state).Where(channel => channel.Kind == "switch" && channel.On.HasValue))
        {
            var source = state.At($"switch:{channel.Id}").Str("source");
            if (state.At("relays") is JsonArray legacy && channel.Id < legacy.Count)
                source = legacy[channel.Id].Str("source");
            if (channel.Id == appCommandRelay) source = "shellydesk";
            changed |= activity.ObserveRelay(device.SceneKey, device.Name, channel.Id, channel.On!.Value, source, now);
        }
        if (changed) SaveDeviceActivity();
    }

    private void SaveDeviceActivity()
    {
        RenderDeviceActivity();
        SaveWorkspace();
    }
}
