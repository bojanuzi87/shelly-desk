using Avalonia.Controls;
using Avalonia.Layout;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private void RenderHome()
    {
        var heading = Card("Omiljeni uređaji");
        var favourites = devices.Where(item => item.Favorite).ToArray();
        if (favourites.Length == 0)
            heading.Children.Add(Text(Lang.T("Označi uređaj zvezdicom da se pojavi ovde."), 14, "muted"));
        else
            heading.Children.Add(Button(Lang.T("Osveži omiljene"), () => _ = RefreshFavourites()));

        var columns = Bounds.Width >= 1180 ? 2 : 1;
        var grid = new Grid
        {
            ColumnDefinitions = new(columns == 2 ? "*,*" : "*"),
            RowDefinitions = new(string.Join(",", Enumerable.Repeat("Auto", Math.Max(1, (favourites.Length + columns - 1) / columns)))),
            ColumnSpacing = 12, RowSpacing = 12
        };
        if (favourites.Length > 0) Surface.Children.Add(grid);
        for (int index = 0; index < favourites.Length; index++)
        {
            var device = favourites[index];
            var body = new StackPanel { Spacing = 9 };
            var identity = Row();
            if (Photo(device) is { } photo) identity.Children.Add(new Image { Width = 36, Height = 30, Source = photo });
            identity.Children.Add(Button(device.Name, () => _ = OpenFavourite(device), "quiet"));
            body.Children.Add(identity);
            body.Children.Add(Text($"{device.ModelLabel} · {device.ListConnection} · {Lang.T(device.IsOffline ? "Nedostupan" : device.Online == true ? "Dostupan" : "Čeka proveru")}", 13, "muted"));
            var channels = device.Channels(samples.GetValueOrDefault(device)).Where(channel => channel.Kind is "switch" or "light" or "rgb" or "rgbw" or "cover").ToArray();
            foreach (var channel in channels) body.Children.Add(ChannelControl(device, channel));
            if (channels.Length == 0) body.Children.Add(Button(Lang.T("Otvori uređaj"), () => _ = OpenFavourite(device)));
            var tile = new Border { Classes = { "card" }, Child = body, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetRow(tile, index / columns);
            Grid.SetColumn(tile, index % columns);
            grid.Children.Add(tile);
        }

        var scenesCard = Card("Scene");
        var shortcuts = Row();
        foreach (var scene in scenes)
            shortcuts.Children.Add(Button(scene.Name, () => _ = Run(token => RunScene(scene, token)), "primary"));
        shortcuts.Children.Add(Button(Lang.T("Otvori scene"), () => SwitchPage("scenes")));
        scenesCard.Children.Add(shortcuts);
    }

    private async Task OpenFavourite(ShellyDevice device)
    {
        if (busy) return;
        selected = device;
        state = samples.GetValueOrDefault(device);
        page = "device";
        RefreshWorkspace();
        await RefreshCurrent();
    }

    private Task RefreshFavourites()
    {
        if (demo || page != "home" || !devices.Any(item => item.Favorite)) return Task.CompletedTask;
        return Run(async token =>
        {
            foreach (var device in devices.Where(item => item.Favorite && item.CanControl && !item.IsOffline &&
                         (item.IsCloud ? cloud.Configured : item.Info?.Locked != true || item.Credential is not null)).ToArray())
                try { await ReadDevice(device, token, false, false); }
                catch (Exception) when (!token.IsCancellationRequested) { }
            RenderHomePage();
        }, false);
    }

    private void RenderHomePage()
    {
        if (page == "home") RenderPage();
    }
}
