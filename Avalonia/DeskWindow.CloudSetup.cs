using System.Net;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private const string ShellyPortal = "https://control.shelly.cloud/";

    private async Task GuideCloudSetup(ShellyDevice device, CancellationToken token)
    {
        if (!demo)
        {
            var verified = false;
            await WithDeviceLogin(device, async () =>
            {
                await device.IdentifyAsync(token);
                await device.ReadCloudConnectionAsync(token);
                verified = true;
            });
            if (!verified) return;
        }

        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        var signIn = false;
        var simulatedConnection = false;
        var simulatedAddition = false;
        var checking = false;
        var found = false;
        var status = Text("", 14, "muted");
        var account = Text("", 14, "muted");
        var ip = device.LanIp ?? device.ListConnection;
        var canVerify = demo || cloud.OAuth is not null;
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        var dialog = new Window
        {
            Title = Lang.T("Dodaj na Shelly Cloud"), Icon = AvaloniaApp.DeskIcon(), Width = 530,
            SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        bool Connected() => device.CloudConnected == true || simulatedConnection;
        bool Enabled() => device.CloudEnabled == true || simulatedConnection;

        var enable = new Button { Content = Lang.T("Uključi Cloud vezu"), Classes = { "primary" } };
        var portal = new Button { Content = Lang.T("Otvori Shelly Smart Control"), Classes = { "primary" } };
        var verify = new Button { Content = Lang.T("Proveri na nalogu") };
        var signInButton = Button(Lang.T("Prijavi se u Shelly Desk"), () => { signIn = true; dialog.Close(); });
        enable.Click += (_, _) => _ = Enable();
        verify.Click += (_, _) => _ = Verify();
        portal.Click += (_, _) =>
        {
            try
            {
                if (demo) simulatedAddition = true;
                else OpenBrowser(ShellyPortal);
                if (canVerify && !found)
                {
                    refresh.Start();
                    _ = Verify();
                }
            }
            catch (Exception ex) { account.Text = DeskErrors.Describe(ex); }
        };
        var localActions = Row();
        localActions.Children.Add(enable);
        if (IPAddress.TryParse(ip, out _))
            localActions.Children.Add(Button(Lang.T("Kopiraj IP adresu"), () => _ = CopyAddress()));
        var accountActions = Row();
        accountActions.Children.Add(portal);
        accountActions.Children.Add(verify);
        accountActions.Children.Add(signInButton);
        var body = new StackPanel
        {
            Spacing = 11,
            Children =
            {
                Text(device.Name, 23, "heading"),
                Text($"{device.ModelLabel} · {ip}", 14, "muted"),
                Text(Lang.T("Cloud veza uređaja"), 17, "heading"),
                status, localActions,
                Text(Lang.T("Shelly Cloud nalog"), 17, "heading"),
                Text(Lang.T("U Shelly Smart Control dodaj uređaj na isti nalog koji koristiš u Shelly Desk-u. Ako je uređaj već na Wi‑Fi mreži, upotrebi opciju Add by IP.")),
                accountActions, account,
                Button(Lang.T("Zatvori"), () => dialog.Close(), "quiet")
            }
        };
        dialog.Content = new Border { Classes = { "card" }, Child = body };
        verify.IsVisible = canVerify;
        signInButton.IsVisible = !canVerify;
        account.Text = Lang.T(canVerify ? "Spremno za proveru naloga." : "Prijavi se e‑poštom u Shelly Desk za proveru naloga.");
        UpdateConnection();
        refresh.Tick += (_, _) => _ = Verify();
        dialog.Opened += (_, _) =>
        {
            if (canVerify) _ = Verify();
        };
        dialog.Closed += (_, _) =>
        {
            refresh.Stop();
            session.Cancel();
        };
        await dialog.ShowDialog(this);
        if (signIn)
        {
            page = "cloud";
            RenderNavigation();
            RenderPage();
        }
        else
        {
            RefreshWorkspace();
            if (found) Status(Lang.F($"Uređaj {device.Name} je na Shelly Cloud nalogu."));
        }

        void UpdateConnection()
        {
            status.Text = Lang.T(Connected() ? "Uređaj je povezan sa Shelly serverom." :
                device.RestartRequired == true && Enabled() ? "Cloud je uključen. Uređaj prijavljuje da je potreban restart." :
                Enabled() ? "Cloud je uključen. Veza sa Shelly serverom još nije potvrđena." : "Cloud veza uređaja je isključena.");
            enable.IsVisible = !Enabled() && !Connected();
            portal.IsEnabled = Enabled() || Connected();
        }

        async Task Enable()
        {
            enable.IsEnabled = false;
            try
            {
                if (demo) simulatedConnection = true;
                else await device.EnableCloudConnectionAsync(session.Token);
                UpdateConnection();
            }
            catch (Exception ex) when (!session.IsCancellationRequested)
            {
                status.Text = DeskErrors.Describe(ex);
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            finally { enable.IsEnabled = true; }
        }

        async Task Verify()
        {
            if (!canVerify || checking || found || session.IsCancellationRequested) return;
            checking = true;
            verify.IsEnabled = false;
            account.Text = Lang.T("Proveravam Shelly Cloud nalog…");
            try
            {
                var entries = demo ? (simulatedAddition ?
                    new[] { new JsonObject { ["id"] = device.SceneKey, ["name"] = device.Name, ["code"] = device.Info?.Model, ["gen"] = "G3", ["online"] = true } } : []) :
                    await cloud.ListAsync(true, session.Token);
                session.Token.ThrowIfCancellationRequested();
                var match = device.Info is { } info ? entries.FirstOrDefault(entry => MatchesCloudDevice(info, entry)) : null;
                if (match?.Str("id") is not { } id)
                {
                    account.Text = Lang.T("Uređaj se još ne pojavljuje na ovom Shelly Cloud nalogu.");
                    return;
                }
                if (saved.HiddenCloudDevices is { } hidden)
                    saved = saved with { HiddenCloudDevices = hidden.Where(item => !string.Equals(item, id, StringComparison.OrdinalIgnoreCase)).ToArray() };
                ApplyCloudInventory(entries);
                account.Text = Lang.F($"Uređaj {device.Name} je na Shelly Cloud nalogu.");
                found = true;
                refresh.Stop();
                portal.IsEnabled = false;
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            catch (CloudSessionException ex)
            {
                refresh.Stop();
                account.Text = DeskErrors.Describe(ex);
                signInButton.IsVisible = true;
            }
            catch (Exception ex) when (!session.IsCancellationRequested)
            {
                account.Text = DeskErrors.Describe(ex);
            }
            finally
            {
                checking = false;
                verify.IsEnabled = !found;
            }
        }

        async Task CopyAddress()
        {
            try
            {
                if (dialog.Clipboard is not { } clipboard) return;
                await clipboard.SetTextAsync(ip);
                Status(Lang.T("IP adresa je kopirana."));
            }
            catch (Exception ex) { Status(DeskErrors.Describe(ex), true); }
        }
    }

    private static bool MatchesCloudDevice(DeviceInfo local, JsonObject entry)
    {
        var mac = NormalizeId(local.Mac);
        if (mac is not { Length: 12 }) return false;
        var status = entry.At("status");
        if (NormalizeId(status.At("sys").Str("mac") ?? status.Str("mac")) is { Length: 12 } cloudMac)
            return mac.Equals(cloudMac, StringComparison.OrdinalIgnoreCase);
        var id = NormalizeId(entry.Str("id"));
        return string.Equals(mac, id, StringComparison.OrdinalIgnoreCase) ||
            local.Generation == 1 && id is { Length: 6 } && mac.EndsWith(id, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(local.Model, entry.Str("code"), StringComparison.OrdinalIgnoreCase);

        static string? NormalizeId(string? value) => value?.Replace(":", "").Replace("-", "");
    }
}
