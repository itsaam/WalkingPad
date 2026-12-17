namespace WalkingPad;

internal sealed partial class TrayController
{
    private const string DefaultUpdateRepo = "itsaam/WalkingPad";
    private static readonly Version currentVersion = typeof(TrayController).Assembly.GetName().Version!;
    private readonly CancellationTokenSource updatesLifetime = new();
    private DateTimeOffset nextUpdateCheck = DateTimeOffset.UtcNow.AddSeconds(5);
    private WalkingPadRelease? update;
    private Version? lastNotified;
    private bool updatesVisible, checkingUpdate, downloadingUpdate;
    private string? updateMessage;
    private string Repository => preferences.Repository ?? DefaultUpdateRepo;
    internal string? InstallerToLaunch { get; private set; }

    private void TickUpdates(DateTimeOffset now)
    {
        if (!demo && !checkingUpdate && !downloadingUpdate && Repository.Length != 0 && now >= nextUpdateCheck)
            _ = CheckUpdatesAsync();
    }

    private void ShowUpdates()
    {
        if (connectBusy) return;
        ClosePicker();
        updatesVisible = true;
        Open();
        RefreshUpdates();
        if (update is null && updateMessage is null && Repository.Length != 0 && !demo)
            _ = CheckUpdatesAsync();
    }

    private void HideUpdates()
    {
        if (!updatesVisible) return;
        updatesVisible = false;
        RefreshUpdates();
    }

    private void RefreshUpdates()
    {
        UpdatePanel? model = null;
        if (updatesVisible)
        {
            string action = checkingUpdate ? "Vérification…" : downloadingUpdate ? "Téléchargement…" :
                update is not null ? "Installer" : "Vérifier";
            string hint = updateMessage ?? (Repository.Length == 0 ? "Renseigne ton dépôt GitHub dans Réglages."
                : "WalkingPad cherche les nouvelles releases GitHub pendant qu’il est ouvert.");
            model = new(Repository.Length == 0 ? "À configurer" : Repository, currentVersion.ToString(3),
                hint, action, Repository.Length > 0 && !checkingUpdate && !downloadingUpdate && !demo);
        }
        dashboard.UpdateRelease(model, update is not null);
    }

    private async Task CheckUpdatesAsync()
    {
        if (checkingUpdate || downloadingUpdate || demo || Repository.Length == 0) return;
        checkingUpdate = true;
        nextUpdateCheck = DateTimeOffset.UtcNow.AddHours(4);
        updateMessage = "Recherche d’une nouvelle release GitHub…";
        RefreshUpdates();
        string repository = Repository;
        try
        {
            string? token = UpdateCredentials.Read(repository);
            update = await GitHubUpdates.CheckAsync(repository, currentVersion, token, updatesLifetime.Token);
            if (exiting) return;
            updateMessage = update is { } release
                ? $"WalkingPad {release.Version} est disponible. Installer ouvre l’assistant de mise à jour."
                : "WalkingPad est à jour.";
            if (update is { } available && available.Version != lastNotified)
            {
                lastNotified = available.Version;
                tray.ShowBalloonTip(4500, "Mise à jour WalkingPad",
                    $"La version {available.Version} est disponible. Clique pour l’afficher.", ToolTipIcon.Info);
            }
        }
        catch (OperationCanceledException) when (exiting) { }
        catch (Exception e)
        {
            update = null;
            updateMessage = e.Message;
        }
        finally
        {
            checkingUpdate = false;
            if (!exiting) RefreshUpdates();
        }
    }

    private bool CanInstallNow => session.StartedAt is null && !IsStarting && !stopBusy &&
        !speedBusy && !connectBusy && (pad is null || HasFreshSpeed && speed == 0);

    private async Task UpdateActionAsync()
    {
        if (demo || downloadingUpdate || checkingUpdate) return;
        if (update is not { } release)
        {
            await CheckUpdatesAsync();
            return;
        }
        if (!CanInstallNow)
        {
            updateMessage = "Arrête le tapis et termine la séance avant d’installer la mise à jour.";
            RefreshUpdates();
            return;
        }

        downloadingUpdate = true;
        updateMessage = $"Téléchargement de WalkingPad {release.Version}…";
        RefreshUpdates();
        string? package = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updatesLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(8));
            package = await GitHubUpdates.DownloadAsync(release, UpdateCredentials.Read(release.Repository),
                Path.Combine(root, "updates"), timeout.Token);
            if (exiting) return;
            if (!CanInstallNow)
            {
                updateMessage = "Une séance a commencé pendant le téléchargement. Termine-la avant d’installer.";
                return;
            }
            InstallerToLaunch = package;
            await QuitAsync();
            if (!exiting) InstallerToLaunch = null;
        }
        catch (OperationCanceledException) when (exiting) { }
        catch (Exception e) { updateMessage = e.Message; }
        finally
        {
            if (package is not null && InstallerToLaunch != package)
            {
                try { File.Delete(package); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            downloadingUpdate = false;
            if (!exiting) RefreshUpdates();
        }
    }

    private void EditUpdateSettings()
    {
        if (checkingUpdate || downloadingUpdate) return;
        using var settings = new UpdateSettingsDialog(Repository);
        if (settings.ShowDialog(dashboard) != DialogResult.OK) return;
        string repository = settings.Repository ?? "";
        try
        {
            if (settings.RemoveToken) UpdateCredentials.Remove(repository);
            else if (settings.Token.Length > 0) UpdateCredentials.Save(repository, settings.Token);
            preferences = preferences with { Repository = repository };
            SavePreferences();
            update = null;
            updateMessage = null;
            RefreshUpdates();
            if (repository.Length > 0 && !demo) _ = CheckUpdatesAsync();
        }
        catch (Exception e)
        {
            updateMessage = e.Message;
            RefreshUpdates();
        }
    }
}
