using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private static readonly TimeSpan AppUpdateInterval = TimeSpan.FromHours(6);
    private DateTimeOffset nextAppUpdate = DateTimeOffset.MaxValue;
    private PreparedAppUpdate? preparedAppUpdate;
    private bool checkingAppUpdate, restartWhenIdle, installOnExit, applyingAppUpdate;

    private void StartAppUpdateChecks()
    {
        if (Program.UpdateFailed)
            Status(Lang.T("Ažuriranje nije pokrenuto. Prethodna verzija je dostupna."), true);
        else if (Program.ActivationArguments is not null)
            Status(Lang.F($"Shelly Desk je ažuriran na {AppUpdates.InstalledVersion.ToString(3)}."));

        if (!demo && (AppUpdates.IsInstalled || AppUpdates.CanCheckLinux))
            nextAppUpdate = DateTimeOffset.UtcNow.Add(Program.UpdateFailed ? AppUpdateInterval : TimeSpan.FromSeconds(4));
    }

    private void PollAppUpdates()
    {
        if (applyingAppUpdate || lifetime.IsCancellationRequested || busy || OwnedWindows.Any(window => window.IsVisible)) return;
        if (preparedAppUpdate is { } update)
        {
            if (restartWhenIdle) RestartForAppUpdate(update);
        }
        else if (!demo && DateTimeOffset.UtcNow >= nextAppUpdate)
            _ = UpdateApplication(false);
    }

    private async void CheckAppUpdate(object? sender, RoutedEventArgs e)
    {
        if (applyingAppUpdate) return;
        if (!AppUpdates.IsInstalled && !AppUpdates.CanCheckLinux)
        {
            Status(Lang.T("Ažuriranje je dostupno iz objavljenog Shelly Desk paketa."), true);
            return;
        }
        if (checkingAppUpdate)
        {
            Status(Lang.T("Provera ili preuzimanje ažuriranja je u toku."));
            return;
        }
        if (preparedAppUpdate is null) await UpdateApplication(true);
        if (preparedAppUpdate is { } update && !lifetime.IsCancellationRequested)
            await ShowAppUpdateOptions(update);
    }

    private async Task UpdateApplication(bool requested)
    {
        if (checkingAppUpdate || preparedAppUpdate is not null || lifetime.IsCancellationRequested) return;
        checkingAppUpdate = true;
        nextAppUpdate = DateTimeOffset.UtcNow.Add(AppUpdateInterval);
        AppUpdateCommand.Classes.Add("current");
        if (requested) Status(Lang.T("Proveravam novu verziju na GitHub-u…"));
        try
        {
            var release = await AppUpdates.FindLatestAsync(lifetime.Token);
            if (release is null)
            {
                AppUpdateGlyph.Classes.Remove("update-available");
                ToolTip.SetTip(AppUpdateCommand, Lang.T("Ažuriranje programa"));
                if (requested) Status(Lang.F($"Već koristiš poslednju verziju Shelly Desk-a ({AppUpdates.InstalledVersion.ToString(3)})."));
                return;
            }
            AppUpdateGlyph.Classes.Add("update-available");
            ToolTip.SetTip(AppUpdateCommand, Lang.F($"Dostupna je nova verzija {release.Version}."));
            if (AppUpdates.CanCheckLinux)
            {
                if (requested)
                {
                    var message = new StackPanel { Spacing = 8, Children =
                    {
                        Text(Lang.T("Preuzmi novi Linux paket i raspakuj ga u novi folder.")),
                        new ScrollViewer { MaxHeight = 250, Content = Text(release.Notes ?? Lang.T("Ovo izdanje nema opis izmena.")) }
                    } };
                    if (await Confirm($"Shelly Desk {release.Version}", message, Lang.T("Preuzmi Linux paket")))
                        OpenBrowser(release.Archive.AbsoluteUri);
                }
                return;
            }

            IProgress<int> progress = new Progress<int>(value =>
            {
                if (!lifetime.IsCancellationRequested && checkingAppUpdate && !busy)
                    Status(Lang.F($"Preuzimam Shelly Desk {release.Version} · {value}%"));
            });
            preparedAppUpdate = await AppUpdates.PrepareAsync(release, progress.Report, lifetime.Token);
            Status(Lang.F($"Shelly Desk {release.Version} je spreman. Otvori Ažuriranje programa."));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            nextAppUpdate = DateTimeOffset.UtcNow.AddMinutes(30);
            if (requested) ReportUpdateError(ex);
        }
        finally
        {
            checkingAppUpdate = false;
            if (preparedAppUpdate is null) AppUpdateCommand.Classes.Remove("current");
        }
    }

    private async Task ShowAppUpdateOptions(PreparedAppUpdate update)
    {
        var dialog = new Window
        {
            Title = Lang.T("Ažuriranje programa"), Icon = AvaloniaApp.DeskIcon(),
            Width = 540, CanResize = false, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Text($"Shelly Desk {update.Version}", 23, "heading"));
        body.Children.Add(Text(Lang.T("Šta je novo"), 17, "heading"));
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 260,
            Content = Text(string.IsNullOrWhiteSpace(update.Notes) ? Lang.T("Ovo izdanje nema opis izmena.") : update.Notes)
        });
        if (installOnExit) body.Children.Add(Text(Lang.T("Nova verzija će biti spremna pri sledećem pokretanju."), 13, "muted"));
        var actions = Row();
        actions.Children.Add(Button(Lang.T("Ponovo pokreni sada"), () => dialog.Close(1), "primary"));
        actions.Children.Add(Button(Lang.T("Instaliraj pri zatvaranju"), () => dialog.Close(2)));
        actions.Children.Add(Button(Lang.T("Zatvori"), () => dialog.Close(0), "quiet"));
        body.Children.Add(actions);
        dialog.Content = new Border { Classes = { "card" }, Child = body };
        var choice = await dialog.ShowDialog<int>(this);
        if (choice == 1)
        {
            restartWhenIdle = true;
            installOnExit = false;
            PollAppUpdates();
        }
        else if (choice == 2)
        {
            restartWhenIdle = false;
            installOnExit = true;
            Status(Lang.T("Nova verzija će biti spremna pri sledećem pokretanju."));
        }
    }

    private void InstallAppUpdateOnClose(object? sender, WindowClosingEventArgs e)
    {
        if (!e.Cancel && installOnExit && !applyingAppUpdate && preparedAppUpdate is { } update)
        {
            applyingAppUpdate = true;
            try
            {
                Save();
                AppUpdates.StartPreparedUpdate(update, demo, reopen: false);
            }
            catch (Exception ex)
            {
                e.Cancel = true;
                applyingAppUpdate = false;
                installOnExit = false;
                ReportUpdateError(ex);
            }
        }
    }

    private void RestartForAppUpdate(PreparedAppUpdate update)
    {
        if (applyingAppUpdate) return;
        applyingAppUpdate = true;
        restartWhenIdle = false;
        try
        {
            Save();
            AppUpdates.StartPreparedUpdate(update, demo, reopen: true);
            Close();
        }
        catch (Exception ex)
        {
            applyingAppUpdate = false;
            ReportUpdateError(ex);
        }
    }

    private void ReportUpdateError(Exception ex) =>
        Status(Lang.F($"Ažuriranje Shelly Desk-a nije uspelo. {DeskErrors.Describe(ex)}"), true);
}
