namespace WalkingPad;

internal sealed partial class TrayController
{
    private Guid? goalHandledFor;
    private bool stepsReported, metresReported, energyReported, stoppedAtDisconnect;
    private (string Name, PadFamily Family)? sessionDevice;

    private bool GoalDataUnavailable => pad is not null && (preferences.Goal?.Kind switch
    {
        GoalKind.Steps => !stepsReported,
        GoalKind.DistanceMetres => !metresReported,
        GoalKind.Kilocalories => !energyReported && (!metresReported || preferences.Weight is null),
        _ => false
    });
    private bool GoalReached => session.StartedAt is not null &&
        preferences.Goal?.Reached(session.Steps, session.ActiveTime, session.Metres,
            session.EstimatedKcal(preferences.Weight)) == true;

    private void SetSessionGoal(SessionGoal? goal)
    {
        if (goal is { IsValid: false } || preferences.Goal == goal) return;
        preferences = preferences with { Goal = goal };
        SavePreferences();
        goalHandledFor = null;
        if (GoalDataUnavailable)
            Notice("Mesure indisponible pour cet objectif. Choisis le temps actif.");
        Draw(DateTimeOffset.UtcNow);
    }

    private void CheckSessionGoal()
    {
        if (!GoalReached || GoalDataUnavailable || goalHandledFor == session.Id || pad is null || !HasFreshSpeed ||
            IsStarting || connectBusy || finishing || speedBusy || stopBusy || stopRequestedAt is not null ||
            stopSentAt is not null || speed > 0 && !pad.CanStop) return;

        goalHandledFor = session.Id;
        _ = FinishAsync();
    }

    private async Task DisconnectPadAsync()
    {
        if (pad is not { } current || connectBusy || finishing || IsStarting || speedBusy || stopBusy ||
            stopRequestedAt is not null) return;
        if (HasFreshSpeed && speed > 0)
        {
            Notice("Arrête la bande, puis déconnecte le tapis.");
            Open();
            return;
        }
        if (!HasFreshSpeed &&
            MessageBox.Show(dashboard, "Vérifie à la télécommande que la bande est arrêtée avant de libérer le Bluetooth.",
                "Déconnecter le tapis", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        if (pad != current || connectBusy || finishing || IsStarting || speedBusy || stopBusy ||
            stopRequestedAt is not null || HasFreshSpeed && speed > 0) return;

        connectBusy = true;
        movement?.Cancel();
        pad = null;
        session.BreakLink();
        speed = null;
        speedAt = lastPoll = null;
        stepsReported = false;
        metresReported = false;
        energyReported = false;
        stoppedAtDisconnect = true;
        finishAfterStop = false;
        Notice("Déconnexion Bluetooth…");
        try
        {
            await current.DisposeAsync();
            Notice("Tapis déconnecté. Tu peux te connecter avec ton téléphone.");
        }
        catch (Exception e)
        {
            Notice($"Windows n’a pas confirmé la déconnexion : {e.Message}");
        }
        finally
        {
            connectBusy = false;
            Draw(DateTimeOffset.UtcNow);
        }
    }
}
