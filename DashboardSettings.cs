using System.Drawing.Drawing2D;

namespace WalkingPad;

internal sealed partial class Dashboard
{
    private static readonly Color FieldBackground = Color.FromArgb(32, 32, 32);
    private readonly TextBox weightPreference = SettingsField("weightPreference", "Poids pour les calories, en kilogrammes");
    private readonly TextBox speedPreference = SettingsField("speedPreference", "Plafond personnel");
    private string? settingsRange;
    private string? settingsError;

    internal bool SettingsOpen => settingsRange is not null;
    internal SpeedUnit SettingsUnit;
    internal string WeightInput => weightPreference.Text;
    internal string SpeedInput => speedPreference.Text;
    internal event Action? SaveSettings;

    internal void BeginPadSettings(string weight, string limit, string range, SpeedUnit unit = SpeedUnit.KilometresPerHour)
    {
        weightPreference.Text = weight;
        speedPreference.Text = limit;
        SettingsUnit = unit;
        speedPreference.AccessibleName = $"Plafond personnel en {SpeedUnits.Label(unit)}";
        settingsRange = range;
        ShowSettingsError(null);
        LayoutButtons();
        weightPreference.Select();
    }

    internal void ClosePadSettings()
    {
        if (!SettingsOpen) return;
        settingsRange = null;
        settingsError = null;
        LayoutButtons();
        Invalidate();
    }

    internal void ShowSettingsError(string? error)
    {
        settingsError = error;
        AccessibleDescription = error ?? settingsRange;
        Invalidate();
    }

    private void LayoutSettingsButtons()
    {
        foreach (var button in buttons.Values) button.Visible = false;
        ActionAt("close", "Fermer le panneau", "X", 246, 10, 28, 28, () => ClosePanel?.Invoke());
        var save = ActionAt("saveSettings", "Enregistrer les réglages", null, 14, 232, 153, 33, () => SaveSettings?.Invoke());
        save.Caption = "Enregistrer";
        save.Primary = true;
        var back = ActionAt("backSettings", "Retour au panneau", null, 176, 232, 94, 33, ClosePadSettings);
        back.Caption = "Retour";
        weightPreference.Bounds = new Rectangle(Px(24), Px(71), Px(234), Px(20));
        speedPreference.Bounds = new Rectangle(Px(24), Px(130), Px(234), Px(20));
    }

    private void PaintSettings(Graphics g)
    {
        Draw(g, "Réglages du tapis", 14, 12, 14, Ink, 2);
        Draw(g, "Poids pour les calories estimées (kg)", 14, 47, 11, Muted);
        Draw(g, $"Plafond personnel ({SpeedUnits.Label(SettingsUnit)})", 14, 106, 11, Muted);
        PaintField(g, 65, weightPreference.Focused);
        PaintField(g, 124, speedPreference.Focused);
        using var brush = new SolidBrush(settingsError is null ? Muted : Color.FromArgb(255, 171, 162));
        g.DrawString(settingsError ?? "0 ou vide désactive le réglage.\n" + settingsRange,
            Art.Font(11, 0), brush, new RectangleF(14, 176, 256, 45));
    }

    private static void PaintField(Graphics g, int y, bool focused)
    {
        using GraphicsPath shell = Rounded(new RectangleF(14.5f, y + .5f, 255, 31), 6);
        using var surface = new SolidBrush(FieldBackground);
        using var edge = new Pen(focused ? Muted : Outline);
        g.FillPath(surface, shell);
        g.DrawPath(edge, shell);
    }

    private static TextBox SettingsField(string name, string label) => new()
    {
        Name = name,
        AccessibleName = label,
        BorderStyle = BorderStyle.None,
        BackColor = FieldBackground,
        ForeColor = Ink,
        Font = new Font("Segoe UI", 9.5f),
        MaxLength = 12,
        Visible = false
    };
}
