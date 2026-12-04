using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace ShellyDesk;

public partial class MainWindow
{
    private enum CloudAction { None, Account, Refresh, AddHelp, Settings, Controls }

    private JsonObject[]? cloudInventory;
    private CloudAction nextCloudAction;

    private async Task TryReadDeviceCloudSettingAsync(ShellyDevice device, CancellationToken token)
    {
        try { await device.ReadCloudSettingAsync(token); }
        catch (Exception ex) when (!token.IsCancellationRequested && CanLoseConnection(ex)) { }
        if (ReferenceEquals(Selected, device)) RenderDeviceCloudAccess(device);
    }

    private void SetCloudInventoryStatus(JsonObject[]? entries)
    {
        cloudInventory = entries;
        if (Selected is { } device) RenderDeviceCloudAccess(device);
    }

    private static string? CloudIdentity(string? value) =>
        value?.Replace(":", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);

    private static bool SameCloudIdentity(string? first, string? second) => !string.IsNullOrEmpty(first) &&
        string.Equals(CloudIdentity(first), CloudIdentity(second), StringComparison.OrdinalIgnoreCase);

    private JsonObject? FindCloudRecord(ShellyDevice device)
    {
        if (device.IsCloud)
            return cloudInventory?.FirstOrDefault(entry => string.Equals(entry.Str("id"), device.Address, StringComparison.OrdinalIgnoreCase));
        if (device.Info?.Mac is not { } mac) return null;
        return cloudInventory?.FirstOrDefault(entry =>
            SameCloudIdentity(mac, entry.Str("id")) ||
            SameCloudIdentity(mac, entry.At("status").At("sys").Str("mac") ?? entry.At("status").Str("mac")));
    }

    private ShellyDevice? FindCloudDevice(ShellyDevice device, JsonObject? record)
    {
        if (device.IsCloud) return device;
        var id = record.Str("id");
        var mac = device.Info?.Mac;
        return devices.FirstOrDefault(remote => remote.IsCloud &&
            ((id is not null && string.Equals(id, remote.Address, StringComparison.OrdinalIgnoreCase)) ||
             SameCloudIdentity(mac, remote.Info?.Mac) || SameCloudIdentity(mac, remote.Address)));
    }

    private ShellyDevice? FindLocalCloudPeer(ShellyDevice device) =>
        !device.IsCloud && !device.IsBluetooth ? device : devices.FirstOrDefault(local =>
            !local.IsCloud && !local.IsBluetooth && !local.IsOffline && SameCloudIdentity(device.Info?.Mac, local.Info?.Mac));

    private void RenderDeviceCloudAccess(ShellyDevice device)
    {
        var signedIn = cloud.Configured && !cloudNeedsSignIn;
        var record = signedIn && cloud.OAuth is not null ? FindCloudRecord(device) : null;
        var remote = signedIn ? FindCloudDevice(device, record) : null;
        var local = FindLocalCloudPeer(device);
        var enabled = device.CloudEnabled ?? local?.CloudEnabled;
        bool? member = cloud.OAuth is not null ?
            signedIn && cloudInventory is not null && device.Info is not null ? record is not null : null :
            signedIn && remote?.Online is not null ? true : null;
        var online = signedIn ? cloud.OAuth is not null ? record.Bool("online") : remote?.Online : null;
        var hidden = record.Str("id") is { } id && hiddenCloud.Contains(id);

        var connected = device.IsCloud ? local?.CloudConnected : device.CloudConnected;
        var enabledLabel = connected switch { true => "Uključeno · povezano", false => "Uključeno · bez veze", _ => "Uključeno" };
        ShowCloudIndicator(DeviceCloudSetting, enabled, enabledLabel, "Isključeno", "Još nije očitano");
        ShowCloudIndicator(DeviceCloudMembership, member, "Dodat na nalog", "Nije dodat na nalog",
            cloudNeedsSignIn ? "Potrebna je nova prijava" : signedIn ? "Nije potvrđeno" : "Nalog nije povezan");
        ShowCloudIndicator(DeviceCloudAvailability, online, "Dostupan", "Nedostupan",
            member == false ? "Čeka dodavanje na nalog" : "Nije provereno");

        var (action, label, hint) = GetCloudNextStep(device, local, remote, enabled, member, online, hidden, signedIn);
        nextCloudAction = action;
        LinkCloudButton.Visibility = action == CloudAction.None ? Visibility.Collapsed : Visibility.Visible;
        LinkCloudButton.Content = Lang.T(label);
        DeviceCloudAccess.Text = Lang.T(hint);
        DeviceCloudAccess.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private (CloudAction Action, string Label, string Hint) GetCloudNextStep(ShellyDevice device, ShellyDevice? local,
        ShellyDevice? remote, bool? enabled, bool? member, bool? online, bool hidden, bool signedIn)
    {
        if (enabled == false && online != true)
            return (LocalDeviceWebAddress(local) is null ? CloudAction.None : CloudAction.Settings,
                "Otvori veb interfejs", "Uključi Cloud u podešavanjima uređaja.");
        if (!signedIn)
            return (CloudAction.Account, cloudNeedsSignIn ? "Obnovi Cloud prijavu" : "Poveži Cloud nalog",
                "Prijavi se u Shelly Desk na nalog na koji dodaješ uređaje.");
        if (hidden)
            return (CloudAction.Account, "Otvori Cloud nalog",
                "Uređaj je sakriven u programu. U tabu Cloud izaberi „Prikaži uklonjene“.");
        if (member == false)
            return (CloudAction.AddHelp, "Uputstvo za dodavanje",
                "Dodaj uređaj na ovaj nalog u aplikaciji Shelly Smart Control, pa osveži Cloud uređaje u Shelly Desk-u.");
        if (online == true && remote is { IsOffline: false })
            return device.IsCloud ? (CloudAction.None, "", "") : (CloudAction.Controls, "Upravljaj preko Cloud-a", "");
        if (online == false)
            return (cloud.OAuth is not null ? CloudAction.Refresh : CloudAction.Account, "Proveri Cloud vezu",
                "Uređaj je na nalogu. Proveri njegovu vezu sa internetom, pa osveži Cloud uređaje.");
        if (cloud.OAuth is not null)
            return (CloudAction.Refresh, "Osveži Cloud uređaje", "Osveži Cloud listu da proveriš status ovog uređaja.");
        return (CloudAction.Account, "Otvori Cloud nalog",
            "Proveri uređaj po Device ID-u u tabu Cloud ili se prijavi e‑poštom da učitaš listu naloga.");
    }

    private void ShowCloudIndicator(TextBlock label, bool? value, string yes, string no, string unknown)
    {
        label.Text = Lang.T(value switch { true => yes, false => no, _ => unknown });
        label.Foreground = Brush(value switch { true => "Success", false => "Warning", _ => "Muted" });
    }

    private async void UseDeviceInCloud(object sender, RoutedEventArgs e)
    {
        if (busy || Selected is not { } device) return;
        switch (nextCloudAction)
        {
            case CloudAction.Account:
                WorkspaceTabs.SelectedItem = CloudTab;
                if (cloud.OAuth is null && cloud.Configured && device.Info?.Mac is { } mac)
                {
                    CloudIdInput.Text = mac;
                    CloudAdvanced.IsExpanded = true;
                }
                break;
            case CloudAction.Refresh:
                await UpdateCloudInventoryAsync();
                break;
            case CloudAction.AddHelp:
                OpenCloudPage(new Uri("https://kb.shelly.cloud/knowledge-base/add-via-scan-network"));
                break;
            case CloudAction.Settings:
                if (LocalDeviceWebAddress(FindLocalCloudPeer(device)) is { } uri) OpenCloudPage(uri);
                break;
            case CloudAction.Controls:
                if (FindCloudDevice(device, FindCloudRecord(device)) is not { IsOffline: false } target) return;
                OnlyFavorites.IsChecked = false;
                SearchDevices.Clear();
                inventory?.Refresh();
                DeviceList.SelectedItem = target;
                WorkspaceTabs.SelectedItem = ChannelsTab;
                break;
        }
    }

    private void OpenCloudPage(Uri uri)
    {
        try { using var browser = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ReportError(Lang.T("Windows nije mogao da otvori adresu u pregledaču."));
        }
    }
}
