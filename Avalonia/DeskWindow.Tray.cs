using Avalonia;
using Avalonia.Controls;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private TrayIcon? trayIcon;

    private void StartTray()
    {
        if (trayIcon is not null || Application.Current is not { } app) return;
        trayIcon = new TrayIcon { Icon = AvaloniaApp.DeskIcon(), ToolTipText = "Shelly Desk" };
        trayIcon.Clicked += (_, _) => BringMainWindow();
        RefreshTrayMenu();
        if (TrayIcon.GetIcons(app) is { } icons) icons.Add(trayIcon);
        else TrayIcon.SetIcons(app, [trayIcon]);
    }

    private void StopTray()
    {
        if (trayIcon is not { } icon) return;
        if (Application.Current is { } app) TrayIcon.GetIcons(app)?.Remove(icon);
        icon.Dispose();
        trayIcon = null;
    }

    private void RefreshTrayMenu()
    {
        if (trayIcon is null) return;
        var menu = new NativeMenu();
        menu.Items.Add(TrayItem(Lang.T("Otvori Shelly Desk"), BringMainWindow));
        menu.Items.Add(new NativeMenuItemSeparator());
        var favourites = new NativeMenu();
        foreach (var device in devices.Where(device => device.Favorite))
        {
            var commands = new NativeMenu();
            if (device.IsOffline)
                commands.Items.Add(new NativeMenuItem(Lang.T("Nedostupan")) { IsEnabled = false });
            else
                foreach (var channel in device.Channels(samples.GetValueOrDefault(device))
                    .Where(channel => channel.Kind is "switch" or "light" or "rgb" or "rgbw"))
                {
                    var output = new NativeMenu();
                    output.Items.Add(TrayItem(Lang.T("Uključi"), () => _ = SendTrayCommand(device, channel, true)));
                    output.Items.Add(TrayItem(Lang.T("Isključi"), () => _ = SendTrayCommand(device, channel, false)));
                    commands.Items.Add(new NativeMenuItem(channel.Name) { Menu = output });
                }
            commands.Items.Add(TrayItem(Lang.T("Otvori uređaj"), () =>
            {
                BringMainWindow();
                _ = OpenFavourite(device);
            }));
            favourites.Items.Add(new NativeMenuItem($"{device.Name} · {device.ConnectionGroup}") { Menu = commands });
        }
        menu.Items.Add(new NativeMenuItem(Lang.T("Omiljeni uređaji")) { Menu = favourites, IsEnabled = favourites.Items.Count > 0 });

        var shortcuts = new NativeMenu();
        foreach (var scene in scenes)
            shortcuts.Items.Add(TrayItem(scene.Name, () =>
            {
                if (scenes.Contains(scene)) _ = Run(token => RunScene(scene, token));
            }));
        menu.Items.Add(new NativeMenuItem(Lang.T("Scene")) { Menu = shortcuts, IsEnabled = shortcuts.Items.Count > 0 });
        trayIcon.Menu = menu;
    }

    private Task SendTrayCommand(ShellyDevice device, Channel channel, bool on) => Run(async token =>
    {
        if (!devices.Contains(device))
            throw new DeskOperationException(Lang.T("Uređaj ili izlaz nije dostupan."));
        if (demo)
        {
            if (samples[device].At($"{channel.Kind}:{channel.Id}") is System.Text.Json.Nodes.JsonObject sample)
                sample["output"] = on;
            RefreshLiveDevice(device);
            return;
        }
        await VerifyLanDevice(device, token);
        await WithDeviceLogin(device, async () =>
        {
            var current = device.Channels(await device.StatusAsync(token))
                .FirstOrDefault(item => item.Kind == channel.Kind && item.Id == channel.Id);
            if (current is null || device.IsOffline)
                throw new DeskOperationException(Lang.T("Uređaj ili izlaz nije dostupan."));
            await device.ControlAsync(current, on ? "on" : "off", null, token);
            await ReadDevice(device, token, false);
        });
    }, issueDevice: device);

    private void BringMainWindow()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    private static NativeMenuItem TrayItem(string text, Action run)
    {
        var item = new NativeMenuItem(text.Replace("_", "__"));
        item.Click += (_, _) => run();
        return item;
    }
}
