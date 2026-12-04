using System.Text.Json.Nodes;
using Avalonia.Controls;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    internal sealed record SceneCheckRow(SceneStep Step, ShellyDevice? Device, Channel? Channel, string? Error)
    {
        public string DeviceName => Device?.Name ?? Step.DeviceName;
    }

    private async Task<SceneCheckRow[]> CheckScene(SavedScene scene, CancellationToken token)
    {
        var reports = new Dictionary<ShellyDevice, (JsonNode? Report, string? Error)>();
        var plan = new List<SceneCheckRow>(scene.Steps.Length);
        foreach (var step in scene.Steps)
        {
            var device = devices.FirstOrDefault(item => item.TransportKey == step.Transport &&
                string.Equals(item.SceneKey, step.DeviceKey, StringComparison.OrdinalIgnoreCase));
            if (device is null)
            {
                plan.Add(new(step, null, null, Lang.T("Uređaj nedostaje na listi.")));
                continue;
            }
            if (!reports.TryGetValue(device, out var observed))
            {
                observed = await ReadSceneTarget(device, token);
                reports.Add(device, observed);
            }
            var channel = device.Channels(observed.Report).FirstOrDefault(item => item.Kind == step.Kind && item.Id == step.ChannelId);
            var error = observed.Error ?? (channel is null || !SupportsSceneStep(channel, step)
                ? Lang.T("Izlaz ne podržava ovu radnju.") : null);
            plan.Add(new(step, device, channel, error));
        }
        return plan.ToArray();
    }

    private async Task<(JsonNode? Report, string? Error)> ReadSceneTarget(ShellyDevice device, CancellationToken token)
    {
        try
        {
            if (!demo) await VerifyLanDevice(device, token);
            var status = demo ? samples.GetValueOrDefault(device) : await device.StatusAsync(token);
            return device.IsOffline || status is null
                ? (null, Lang.T("Uređaj trenutno nije dostupan.")) : (status, null);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            RecordDeviceIssue(device, ex);
            return (null, DeskErrors.Describe(ex));
        }
    }

    internal static bool SupportsSceneStep(Channel channel, SceneStep step) => step.Action switch
    {
        "on" or "off" => channel.Kind is "switch" or "light" or "rgb" or "rgbw",
        "open" or "close" or "stop" => channel.Kind == "cover",
        "level" => step.Value is >= 0 and <= 100 && channel.Level.HasValue &&
            channel.Kind is "cover" or "light" or "rgb" or "rgbw",
        _ => false
    };

    private async Task PreviewScene(SavedScene scene, CancellationToken token)
    {
        var plan = await CheckScene(scene, token);
        var items = new StackPanel { Spacing = 8 };
        if (plan.Length == 0) items.Children.Add(Text(Lang.T("Scena nema radnji."), 14, "muted"));
        for (var index = 0; index < plan.Length; index++)
        {
            var row = plan[index];
            var channel = row.Channel?.Name ?? $"#{row.Step.ChannelId + 1}";
            var value = row.Step.Value is int number ? $" {number}%" : "";
            items.Children.Add(Text($"{index + 1}. {row.DeviceName} · {channel} · {SceneVerb(row.Step.Action)}{value}"));
            var result = Text(row.Error ?? Lang.T("Spremno"), 13, "muted");
            if (row.Error is not null) result.Foreground = Color("#AC3042");
            items.Children.Add(result);
        }
        var preview = new ScrollViewer { MaxHeight = 440, Content = items };
        await Confirm(scene.Name, preview, Lang.T("U redu"), false);
    }
}
