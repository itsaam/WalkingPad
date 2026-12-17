namespace WalkingPad;

internal sealed partial class TrayController
{
    private void OpenSpeedPicker()
    {
        if (!CanSetSpeed || pad?.Limits is not { } supported) return;
        dashboard.BeginSpeedSelection(EffectiveLimits(supported), preferences.Unit, target);
    }

    private void OpenGoalPicker()
    {
        if (connectBusy) return;
        ClosePicker();
        HideUpdates();
        dashboard.ClosePadSettings();
        Open();
        dashboard.BeginGoalSelection(preferences.Goal);
    }
}
