using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ShellyDesk;

public sealed partial class DeskWindow
{
    private static readonly TimeSpan AppUpdateInterval = TimeSpan.FromHours(6);
    private DateTimeOffset nextAppUpdate = DateTimeOffset.MaxValue;
    private PreparedAppUpdate? preparedAppUpdate;
    private bool checkingAppUpdate, manualAppUpdate;

    private void StartAppUpdateChecks()
    {
        if (Program.UpdateFailed)
            Status(Lang.T("Ažuriranje nije pokrenuto. Prethodna verzija je dostupna."), true);
        else if (Program.ActivationArguments is not null)
            Status(Lang.F($"Shelly Desk je ažuriran na {AppUpdates.InstalledVersion.ToString(3)}."));

        if (!demo && AppUpdates.IsInstalled)
            nextAppUpdate = DateTimeOffset.UtcNow.Add(Program.UpdateFailed ? AppUpdateInterval : TimeSpan.FromSeconds(4));
    }

    private void PollAppUpdates()
    {
        if (lifetime.IsCancellationRequested || busy || OwnedWindows.Any(window => window.IsVisible)) return;
        if (preparedAppUpdate is { } update)
        {
            if (manualAppUpdate || (page == "device" && !Search.IsFocused && !NewAddress.IsFocused))
                RestartForAppUpdate(update);
        }
        else if (!demo && DateTimeOffset.UtcNow >= nextAppUpdate)
            _ = UpdateApplication(false);
    }

    private async void CheckAppUpdate(object? sender, RoutedEventArgs e)
    {
        if (!AppUpdates.IsInstalled)
        {
            Status(Lang.T("Ažuriranje je dostupno iz objavljenog Shelly Desk paketa."), true);
            return;
        }
        manualAppUpdate = true;
        await UpdateApplication(true);
        PollAppUpdates();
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
                if (requested || manualAppUpdate)
                    Status(Lang.F($"Već koristiš poslednju verziju Shelly Desk-a ({AppUpdates.InstalledVersion.ToString(3)})."));
                return;
            }

            IProgress<int> progress = new Progress<int>(value =>
            {
                if (!lifetime.IsCancellationRequested && checkingAppUpdate && !busy)
                    Status(Lang.F($"Preuzimam Shelly Desk {release.Version} · {value}%"));
            });
            preparedAppUpdate = await AppUpdates.PrepareAsync(release, progress.Report, lifetime.Token);
            if (page != "device" && !manualAppUpdate)
                Status(Lang.T("Nova verzija je spremna. Ažuriranje će krenuti kada otvoriš Pregled."));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            nextAppUpdate = DateTimeOffset.UtcNow.AddMinutes(30);
            if (requested || manualAppUpdate)
                Status(Lang.F($"Ažuriranje Shelly Desk-a nije uspelo. {DeskErrors.Describe(ex)}"), true);
        }
        finally
        {
            checkingAppUpdate = false;
            if (preparedAppUpdate is null)
            {
                AppUpdateCommand.Classes.Remove("current");
                manualAppUpdate = false;
            }
        }
    }

    private void RestartForAppUpdate(PreparedAppUpdate update)
    {
        try
        {
            Save();
            AppUpdates.StartPreparedUpdate(update, demo);
            Close();
        }
        catch (Exception ex)
        {
            nextAppUpdate = DateTimeOffset.UtcNow.AddMinutes(30);
            preparedAppUpdate = null;
            manualAppUpdate = false;
            AppUpdateCommand.Classes.Remove("current");
            Status(Lang.F($"Ažuriranje Shelly Desk-a nije uspelo. {DeskErrors.Describe(ex)}"), true);
        }
    }
}
