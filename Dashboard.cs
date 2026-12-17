using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace WalkingPad;

internal enum PanelMode { Full, Strip, Widget }

internal readonly record struct PanelOffset(double X, double Y);

internal sealed record DisplayState(
    string Name, string Status, int? Speed, int Target, int? Steps, TimeSpan Time, int? Metres, int? Kcal,
    bool NativeEnergy, bool Adjust, bool PrimaryEnabled, string Action, bool EndEnabled, bool Pinned,
    SpeedUnit Unit = SpeedUnit.KilometresPerHour, string Goal = "Objectif", long? GoalSecondsRemaining = null);

internal sealed record PadPicker(IReadOnlyList<PadCandidate> Results, string Hint, bool Scanning = false, bool Connecting = false);
internal sealed record UpdatePanel(string Repository, string Version, string Hint, string Action, bool Enabled);

internal sealed partial class Dashboard : TrayForm
{
    private const int StripExpandX = 221;
    private static readonly Color Surface = Color.FromArgb(19, 19, 19);
    private static readonly Color Outline = Color.FromArgb(52, 52, 52);
    private static readonly Color Muted = Color.FromArgb(173, 173, 173);
    private static readonly Color Ink = Color.FromArgb(243, 243, 243);
    private static readonly Color Pale = Color.FromArgb(238, 238, 238);
    private static readonly Color Dark = Color.FromArgb(24, 24, 24);
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private readonly Dictionary<string, ActionButton> buttons = new();
    private readonly ToolTip toolTip = new();
    private readonly ListBox devices = new()
    {
        Name = "devices", AccessibleName = "Tapis Bluetooth détectés", BackColor = Surface, ForeColor = Ink,
        BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false, Visible = false
    };
    private DisplayState? state;
    private PadPicker? picker;
    private UpdatePanel? updatePanel;
    private bool updateAvailable;
    private PanelMode mode;
    private Point? dragStart;
    private Point originalLocation;
    private bool dragged;

    public Dashboard()
    {
        Text = "WalkingPad";
        Icon = Art.TrayIcon;
        AccessibleName = "Commandes WalkingPad";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Surface;
        DoubleBuffered = true;
        Controls.Add(devices);
        Controls.AddRange([weightPreference, speedPreference]);
        InitializeSelection();
        foreach (var field in new[] { weightPreference, speedPreference })
        {
            field.Enter += (_, _) => Invalidate();
            field.Leave += (_, _) => Invalidate();
            field.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    SaveSettings?.Invoke();
                }
            };
        }
        devices.DrawItem += DrawCandidate;
        devices.SelectedIndexChanged += (_, _) => { if (picker is not null) LayoutPickerButtons(); };
        devices.DoubleClick += (_, _) => ChooseSelected();
        devices.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ChooseSelected(); }
        };
        KeyPreview = true;
        SetMode(PanelMode.Full, reposition: false);
        DpiChanged += (_, _) => SetMode(mode, reposition: TargetMonitor is not null && dragStart is null);
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Escape?.Invoke(); }
        };
        MouseDown += (_, e) =>
        {
            if (mode == PanelMode.Full || e.Button != MouseButtons.Left) return;
            dragStart = Cursor.Position;
            originalLocation = Location;
            dragged = false;
            Capture = true;
        };
        MouseMove += (_, _) =>
        {
            if (dragStart is not { } start) return;
            Point cursor = Cursor.Position;
            int dx = cursor.X - start.X, dy = cursor.Y - start.Y;
            if (Math.Abs(dx) + Math.Abs(dy) > 5) dragged = true;
            if (dragged) Location = new(originalLocation.X + dx, originalLocation.Y + dy);
        };
        MouseUp += (_, _) =>
        {
            if (dragStart is null) return;
            dragStart = null;
            Capture = false;
            if (dragged) RememberCompactPosition();
            else Expand?.Invoke();
        };
    }

    public event Action? Primary, Finish, ClosePanel, Expand, Escape;
    public event Action? ScanAgain, CancelPicker;
    public event Action? OpenUpdates, UpdateAction, CloseUpdates;
    internal event Action? PlacementChanged;
    public event Action<PadCandidate>? ChoosePad;
    public event Action<Control>? SpeedMenu;
    public event Action<Control>? GoalMenu;
    public event Action<Control>? PinMenu;
    public PanelMode Mode => mode;
    internal string? TargetMonitor;
    internal PanelOffset? TargetOffset;

    internal void UpdateRelease(UpdatePanel? state, bool available)
    {
        if (updatePanel == state && updateAvailable == available) return;
        updatePanel = state;
        updateAvailable = available;
        if (state is not null) AccessibleDescription = state.Hint;
        LayoutButtons();
        Invalidate();
    }

    public void SetMode(PanelMode value, bool reposition)
    {
        mode = value;
        TopMost = mode != PanelMode.Full;
        (int w, int h) = mode switch { PanelMode.Strip => (248, 36), PanelMode.Widget => (172, 64), _ => (284, 277) };
        ClientSize = new(Px(w), Px(h));
        if (reposition)
        {
            Screen? preferred = Screen.AllScreens.FirstOrDefault(s => s.DeviceName == TargetMonitor);
            Screen screen = preferred ?? (TargetMonitor is not null ? Screen.PrimaryScreen : null) ?? Screen.FromPoint(Cursor.Position);
            Location = PanelLocation(screen.WorkingArea, screen.Bounds, Size, Px(12),
                left: preferred is { Primary: false }, offset: preferred is null ? null : TargetOffset, dpi: DeviceDpi);
        }
        using var rounded = Rounded(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), Px(mode == PanelMode.Full ? 12 : 9));
        var old = Region;
        Region = new Region(rounded);
        old?.Dispose();
        LayoutButtons();
        Invalidate();
    }

    internal void RememberCompactPosition()
    {
        if (mode == PanelMode.Full) return;
        var screen = Screen.FromRectangle(Bounds);
        var work = screen.WorkingArea;
        Location = FitInWorkArea(work, Size, Location);
        TargetMonitor = screen.DeviceName;
        TargetOffset = new((Left - work.Left) * 96d / DeviceDpi, (Top - work.Top) * 96d / DeviceDpi);
        PlacementChanged?.Invoke();
    }

    internal static Point PanelLocation(Rectangle work, Rectangle bounds, Size panel, int margin, bool left,
        PanelOffset? offset = null, int dpi = 96)
    {
        // Fit each window size independently so expanding near an edge cannot overwrite the saved anchor.
        Point anchor = offset is { } saved
            ? new(work.Left + (int)Math.Round(saved.X * dpi / 96d), work.Top + (int)Math.Round(saved.Y * dpi / 96d))
            : new(left ? work.Left + margin : work.Right - panel.Width - margin,
                work.Top > bounds.Top ? work.Top + margin : work.Bottom - panel.Height - margin);
        return FitInWorkArea(work, panel, anchor);
    }

    private static Point FitInWorkArea(Rectangle work, Size panel, Point anchor) =>
        new(Math.Clamp(anchor.X, work.Left, Math.Max(work.Left, work.Right - panel.Width)),
            Math.Clamp(anchor.Y, work.Top, Math.Max(work.Top, work.Bottom - panel.Height)));

    public void UpdateState(DisplayState next)
    {
        if (state == next) return;
        bool layoutChanged = !SelectionOpen || state?.Adjust != next.Adjust;
        state = next;
        if (picker is null && updatePanel is null && !SettingsOpen)
        {
            string remaining = next.GoalSecondsRemaining is long seconds ? $" Temps actif restant {FormatClock(seconds)}." : "";
            AccessibleDescription = $"{next.Status}. {FormatSteps(next.Steps)} pas. Vitesse réelle {SpeedUnits.Format(next.Speed, next.Unit)} {SpeedUnits.Label(next.Unit)}. " +
                $"Distance {FormatDistance(next.Metres)}. Temps actif {next.Time:c}.{remaining}";
        }
        if (layoutChanged) LayoutButtons();
        Invalidate();
    }

    public void UpdatePicker(PadPicker? next)
    {
        if (picker == next) return;
        bool changedList = !ReferenceEquals(picker?.Results, next?.Results);
        ulong? selected = (devices.SelectedItem as PadCandidate)?.Address;
        picker = next;
        if (changedList)
        {
            devices.BeginUpdate();
            devices.Items.Clear();
            if (next is { Results.Count: > 0 })
            {
                devices.Items.AddRange(next.Results.Cast<object>().ToArray());
                for (int i = 0; i < next.Results.Count; i++)
                    if (next.Results[i].Address == selected) { devices.SelectedIndex = i; break; }
                if (devices.SelectedIndex < 0 && next.Results.Count == 1) devices.SelectedIndex = 0;
            }
            devices.EndUpdate();
        }
        if (next is not null) AccessibleDescription = next.Hint;
        LayoutButtons();
        Invalidate();
    }

    private void ChooseSelected()
    {
        if (picker is { Connecting: false, Scanning: false } && devices.SelectedItem is PadCandidate candidate)
            ChoosePad?.Invoke(candidate);
    }

    private void LayoutButtons()
    {
        bool showSelection = mode == PanelMode.Full && SelectionOpen;
        wheel.Visible = showSelection && !customSelection;
        selectionInput.Visible = showSelection && customSelection;
        bool showSettings = mode == PanelMode.Full && SettingsOpen && !showSelection;
        weightPreference.Visible = speedPreference.Visible = showSettings;
        devices.Visible = mode == PanelMode.Full && !showSettings && !showSelection && updatePanel is null && picker is { Results.Count: > 0 };
        if (mode != PanelMode.Full)
        {
            foreach (var b in buttons.Values) b.Visible = false;
            int x = mode == PanelMode.Strip ? StripExpandX : 145;
            ActionAt("expand", "Ouvrir les commandes", "ChevronUp", x, 4, 24, 27, () => Expand?.Invoke());
            return;
        }

        if (showSelection)
        {
            LayoutSelection();
            return;
        }

        foreach (var pair in buttons.Where(pair => pair.Key.StartsWith("wheel", StringComparison.Ordinal)))
            pair.Value.Visible = false;

        if (showSettings)
        {
            LayoutSettingsButtons();
            return;
        }

        foreach (string key in new[] { "saveSettings", "backSettings" })
            if (buttons.TryGetValue(key, out var item)) item.Visible = false;

        if (updatePanel is not null)
        {
            foreach (string key in new[] { "expand", "pin", "speed", "goal", "primary", "end", "updateBadge", "selectPad", "scanAgain", "backPicker" })
                if (buttons.TryGetValue(key, out var item)) item.Visible = false;
            ActionAt("close", "Fermer le panneau", "X", 246, 10, 28, 28, () => ClosePanel?.Invoke());
            var action = ActionAt("updateAction", updatePanel.Action, null, 14, 232, 153, 33, () => UpdateAction?.Invoke());
            action.Caption = updatePanel.Action;
            action.Primary = true;
            action.Enabled = updatePanel.Enabled;
            var back = ActionAt("backUpdates", "Retour au panneau", null, 176, 232, 94, 33, () => CloseUpdates?.Invoke());
            back.Caption = "Retour";
            return;
        }

        foreach (string key in new[] { "updateAction", "backUpdates" })
            if (buttons.TryGetValue(key, out var item)) item.Visible = false;
        if (picker is not null)
        {
            LayoutPickerButtons();
            return;
        }

        foreach (string key in new[] { "selectPad", "scanAgain", "backPicker" })
            if (buttons.TryGetValue(key, out var item)) item.Visible = false;
        if (buttons.TryGetValue("expand", out var expand)) expand.Visible = false;
        var pin = ActionAt("pin", state?.Pinned == true ? "Affichage épinglé" : "Options d’épinglage",
            "Pin", 215, 10, 28, 28, () => PinMenu?.Invoke(buttons["pin"]));
        pin.Selected = state?.Pinned == true;
        if (updateAvailable)
        {
            var badge = ActionAt("updateBadge", "Afficher la mise à jour disponible", null, 132, 10, 78, 28, () => OpenUpdates?.Invoke());
            badge.Caption = "Mise à jour";
            badge.Bordered = true;
        }
        else if (buttons.TryGetValue("updateBadge", out var hiddenBadge)) hiddenBadge.Visible = false;
        ActionAt("close", "Fermer le panneau", "X", 246, 10, 28, 28, () => ClosePanel?.Invoke());
        var speedReadout = ActionAt("speed", "Vitesse annoncée par le tapis. Cliquer pour régler la consigne",
            null, 138, 52, 132, 57, () => SpeedMenu?.Invoke(buttons["speed"]));
        speedReadout.PaintContent = PaintSpeedReadout;
        speedReadout.Enabled = state?.Adjust == true;
        string goal = state?.Goal ?? "Objectif";
        var goalButton = ActionAt("goal", $"Objectif de séance : {goal}", null, 178, 200, 92, 29,
            () => GoalMenu?.Invoke(buttons["goal"]));
        goalButton.Caption = goal;
        if (state?.GoalSecondsRemaining is long seconds)
        {
            string remaining = FormatClock(seconds);
            goalButton.Caption = $"Reste {remaining}";
            goalButton.AccessibleName = $"Objectif de séance : {goal}. Temps actif restant : {remaining}.";
        }
        goalButton.Bordered = true;
        string title = state?.Action ?? "Connecter";
        string? icon = title == "Pause" ? "PauseHeroiconsFine" : title is "Reprendre" or "Démarrer" ? "Play" : null;
        var primary = ActionAt("primary", title, icon, 14, 232, 153, 33, () => Primary?.Invoke());
        primary.Caption = title;
        primary.Primary = true;
        primary.Enabled = state?.PrimaryEnabled ?? true;
        var end = ActionAt("end", "Terminer", null, 176, 232, 94, 33, () => Finish?.Invoke());
        end.Caption = "Terminer";
        end.Enabled = state?.EndEnabled == true;
    }

    private void LayoutPickerButtons()
    {
        if (picker is null || mode != PanelMode.Full) return;
        foreach (string key in new[] { "expand", "pin", "speed", "goal", "primary", "end", "updateBadge" })
            if (buttons.TryGetValue(key, out var item)) item.Visible = false;
        ActionAt("close", "Fermer le panneau", "X", 246, 10, 28, 28, () => ClosePanel?.Invoke());
        var refresh = ActionAt("scanAgain", "Relancer la recherche Bluetooth", null, 169, 40, 100, 25, () => ScanAgain?.Invoke());
        refresh.Caption = "Rechercher";
        refresh.Bordered = true;
        refresh.Enabled = !picker.Scanning && !picker.Connecting;
        var select = ActionAt("selectPad", "Connecter le tapis sélectionné", null, 14, 232, 153, 33, ChooseSelected);
        select.Caption = picker.Connecting ? "Connexion…" : "Connecter";
        select.Primary = true;
        select.Enabled = !picker.Connecting && !picker.Scanning && devices.SelectedItem is PadCandidate;
        var back = ActionAt("backPicker", "Retour au panneau", null, 176, 232, 94, 33, () => CancelPicker?.Invoke());
        back.Caption = "Retour";
        back.Enabled = !picker.Connecting;
        devices.Bounds = new Rectangle(Px(14), Px(71), Px(256), Px(111));
        devices.ItemHeight = Px(37);
        devices.Enabled = !picker.Connecting;
        devices.Invalidate();
    }

    private void DrawCandidate(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || devices.Items[e.Index] is not PadCandidate candidate) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var state = g.Save();
        g.TranslateTransform(e.Bounds.Left, e.Bounds.Top);
        g.ScaleTransform(DeviceDpi / 96f, DeviceDpi / 96f);
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var fill = new SolidBrush(Surface);
        g.FillRectangle(fill, 0, 0, 256, 37);
        if (selected)
        {
            using var background = new SolidBrush(Color.FromArgb(37, 37, 37));
            using var outline = new Pen(Color.FromArgb(73, 73, 73));
            using var row = Rounded(new RectangleF(.5f, .5f, e.Bounds.Width * 96f / DeviceDpi - 2, 34), 6);
            g.FillPath(background, row);
            g.DrawPath(outline, row);
        }
        float max = e.Bounds.Width * 96f / DeviceDpi - 22;
        Draw(g, Shorten(g, candidate.Name, max, 12, 2), 9, 3, 12, Ink, 2);
        Draw(g, candidate.Protocol, 9, 19, 10, Muted);
        g.Restore(state);
    }

    private ActionButton ActionAt(string key, string name, string? icon, int x, int y, int w, int h, Action onClick)
    {
        if (!buttons.TryGetValue(key, out var button))
        {
            button = new ActionButton();
            button.Click += (_, _) => onClick();
            buttons.Add(key, button);
            Controls.Add(button);
        }
        button.Name = key;
        button.Bounds = new Rectangle(Px(x), Px(y), Px(w), Px(h));
        button.AccessibleName = name;
        button.Glyph = icon;
        button.ScaleFactor = DeviceDpi / 96f;
        button.Visible = true;
        if (toolTip.GetToolTip(button) != name) toolTip.SetToolTip(button, name);
        button.Invalidate();
        return button;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.ScaleTransform(DeviceDpi / 96f, DeviceDpi / 96f);
        SizeF size = new(ClientSize.Width * 96f / DeviceDpi, ClientSize.Height * 96f / DeviceDpi);
        using var rounded = Rounded(new RectangleF(.5f, .5f, size.Width - 1, size.Height - 1), mode == PanelMode.Full ? 12 : 9);
        using var stroke = new Pen(Outline);
        g.DrawPath(stroke, rounded);
        if (mode == PanelMode.Full && SelectionOpen)
        {
            PaintSelection(g);
            return;
        }
        if (mode == PanelMode.Full && SettingsOpen)
        {
            PaintSettings(g);
            return;
        }
        if (mode == PanelMode.Full && updatePanel is { } updates)
        {
            Draw(g, "Mises à jour", 14, 12, 14, Ink, 2);
            Draw(g, "WalkingPad " + updates.Version, 14, 31, 10, Muted);
            Draw(g, "Dépôt GitHub", 14, 48, 10, Muted);
            Draw(g, Shorten(g, updates.Repository, 160, 12, 2), 14, 63, 12, Ink, 2);
            Line(g, 14, 92, 270, 92);
            using var brush = new SolidBrush(Ink);
            g.DrawString(updates.Hint, Art.Font(12, 0), brush, new RectangleF(14, 111, 256, 91));
            return;
        }
        if (mode == PanelMode.Full && picker is { } selection)
        {
            PaintPicker(g, selection);
            return;
        }
        if (state is not { } model) return;
        if (mode == PanelMode.Full) PaintFull(g, model, updateAvailable);
        else PaintCompact(g, model, mode == PanelMode.Widget);
    }

    private static void PaintPicker(Graphics g, PadPicker selection)
    {
        Draw(g, "Choisir un tapis", 14, 12, 14, Ink, 2);
        Draw(g, "Bluetooth", 14, 31, 10, Muted);
        Draw(g, selection.Scanning ? "Recherche en cours…" : "Appareils détectés", 14, 49, 11, Muted);
        if (selection.Results.Count == 0)
        {
            using var outline = new Pen(Outline);
            using var area = Rounded(new RectangleF(14.5f, 71.5f, 255, 109), 8);
            g.DrawPath(outline, area);
            Draw(g, selection.Scanning ? "Recherche des tapis à proximité…" : "Aucun tapis affiché",
                24, 114, 11, Muted);
        }
        using var fontColor = new SolidBrush(Muted);
        g.DrawString(selection.Hint, Art.Font(10, 0), fontColor, new RectangleF(14, 190, 256, 39));
    }

    private static void PaintFull(Graphics g, DisplayState model, bool updateAvailable)
    {
        Draw(g, Shorten(g, model.Name, updateAvailable ? 112 : 190, 14, 2), 14, 12, 14, Ink, 2);
        Draw(g, Shorten(g, model.Status, 190, 10, 0), 14, 31, 10, Muted);
        Draw(g, "Pas", 14, 58, 11, Muted);
        Draw(g, FormatSteps(model.Steps), 13, 72, 30, Ink, 2);
        Line(g, 14, 113, 270, 113);
        Stat(g, "Temps actif", FormatClock((long)model.Time.TotalSeconds), 14, 125);
        Stat(g, "Distance", FormatDistance(model.Metres), 144, 125);
        var pace = SpeedUnits.PaceSeconds(model.Speed ?? 0, model.Unit);
        Stat(g, "Allure actuelle", pace > 0 ? $"{pace / 60}:{pace % 60:00} {SpeedUnits.PaceUnit(model.Unit)}" : "–", 14, 163);
        Stat(g, model.NativeEnergy ? "Calories (tapis)" : "Calories estimées",
            model.Kcal is int kcal ? $"{kcal:N0} kcal" : "–", 144, 163);
        string targetLabel = model.Action == "Reprendre" ? "Reprise à " : "Vitesse réglée · ";
        string target = targetLabel + SpeedUnits.Format(model.Target, model.Unit) + " " + SpeedUnits.Label(model.Unit);
        Draw(g, Shorten(g, target, 160, 11, 1), 14, 210, 11, Muted, 1);
    }

    private void PaintSpeedReadout(Graphics g)
    {
        Draw(g, "Vitesse réelle", 6, 6, 11, Muted);
        SpeedUnit unit = state?.Unit ?? SpeedUnit.KilometresPerHour;
        float speedEnd = Draw(g, SpeedUnits.Format(state?.Speed, unit), 5, 20, 30, Ink, 2);
        Draw(g, SpeedUnits.Label(unit), speedEnd + 5, 37, 11, Muted);
        if (state?.Adjust != true) return;
        var saved = g.Save();
        g.TranslateTransform(125, 18);
        g.RotateTransform(180);
        g.DrawImage(Art.Image("ChevronUp"), new RectangleF(0, 0, 12, 12));
        g.Restore(saved);
    }

    private static void PaintCompact(Graphics g, DisplayState model, bool widget)
    {
        string speed = SpeedUnits.Format(model.Speed, model.Unit);
        string unit = SpeedUnits.Label(model.Unit);
        string steps = FormatSteps(model.Steps);
        string distance = FormatDistance(model.Metres);
        if (widget)
        {
            float right = Draw(g, steps, 11, 7, 24, Ink, 2);
            Draw(g, "pas", right + 5, 19, 11, Muted);
            Draw(g, speed + " " + unit, 12, 44, 11, Ink, 1);
            Line(g, 70, 44, 70, 55);
            Draw(g, distance, 81, 44, 11, Muted, 1);
            return;
        }
        const int start = 11, metricGap = 13, unitGap = 1;
        const string stepUnit = " pas";
        string speedUnit = " " + unit;
        var transform = g.Save();
        if (model.GoalSecondsRemaining is long seconds)
        {
            string time = FormatClock(seconds);
            float timeWidth = MeasureText(g, time, 12, 2);
            float timerRight = StripExpandX - 8;
            float timerLeft = timerRight - Math.Max(timeWidth, seconds >= 3600 ? 50 : 36);
            float separator = timerLeft - 7;
            Draw(g, time, timerRight - timeWidth, 10, 12, Ink, 2);
            Line(g, separator, 12, separator, 24);

            float metricsEnd = start + 2 * (metricGap + unitGap) + MeasureText(g, steps, 12, 2) +
                MeasureText(g, stepUnit, 10) + MeasureText(g, speed, 12, 2) + MeasureText(g, speedUnit, 10) +
                MeasureText(g, distance, 12, 2);
            g.ScaleTransform(Math.Min(1, (separator - 8) / metricsEnd), 1);
        }
        float end = Draw(g, steps, start, 10, 12, Ink, 2);
        end = Draw(g, stepUnit, end + unitGap, 12, 10, Muted);
        Line(g, end + 6, 12, end + 6, 24);
        end = Draw(g, speed, end + metricGap, 10, 12, Ink, 2);
        end = Draw(g, speedUnit, end + unitGap, 12, 10, Muted);
        Line(g, end + 6, 12, end + 6, 24);
        Draw(g, distance, end + metricGap, 10, 12, Ink, 2);
        g.Restore(transform);
    }

    private static void Stat(Graphics g, string title, string value, float x, float y)
    {
        Draw(g, title, x, y, 10, Muted);
        Draw(g, value, x, y + 14, 13, Ink, 1);
    }

    private static void Line(Graphics g, float x1, float y1, float x2, float y2)
    {
        using var pen = new Pen(Color.FromArgb(43, 43, 43));
        g.DrawLine(pen, x1, y1, x2, y2);
    }

    private static string FormatSteps(int? count) => count?.ToString("N0", French) ?? "–";
    private static string FormatClock(long seconds) => seconds < 3600 ? $"{seconds / 60:00}:{seconds % 60:00}" :
        $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}";
    private static string FormatDistance(int? metres) => metres is int m ? (m / 1000m).ToString("0.00", French) + " km" : "–";
    private int Px(int units) => (int)Math.Round(units * DeviceDpi / 96f);

    private static float Draw(Graphics g, string value, float x, float y, int pixels, Color ink, int weight = 0)
    {
        Font font = Art.Font(pixels, weight);
        using var brush = new SolidBrush(ink);
        g.DrawString(value, font, brush, x, y, StringFormat.GenericTypographic);
        return x + g.MeasureString(value, font, int.MaxValue, StringFormat.GenericTypographic).Width;
    }

    private static float MeasureText(Graphics g, string value, int pixels, int weight = 0) =>
        g.MeasureString(value, Art.Font(pixels, weight), int.MaxValue, StringFormat.GenericTypographic).Width;

    private static string Shorten(Graphics g, string value, float max, int pixels, int weight)
    {
        var font = Art.Font(pixels, weight);
        string original = value;
        while (value.Length > 0 && g.MeasureString(value, font, int.MaxValue, StringFormat.GenericTypographic).Width > max)
            value = value[..(value == original ? ^1 : ^2)] + "…";
        return value;
    }

    internal static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) toolTip.Dispose();
        base.Dispose(disposing);
    }

    private sealed class ActionButton : Button
    {
        private bool hover;
        internal string Caption = "";
        internal string? Glyph;
        internal bool Primary;
        internal bool Bordered;
        internal bool Selected;
        internal float ScaleFactor = 1;
        internal Action<Graphics>? PaintContent;

        public ActionButton()
        {
            BackColor = Surface;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Surface);
            g.ScaleTransform(ScaleFactor, ScaleFactor);
            float w = Width / ScaleFactor, h = Height / ScaleFactor;
            Color fill = Primary ? Enabled ? hover ? Color.White : Pale : Color.FromArgb(52, 52, 52) :
                hover || Selected ? Color.FromArgb(40, 40, 40) : Surface;
            using var round = Rounded(new RectangleF(.5f, .5f, w - 1, h - 1), 6);
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, round);
            if (Bordered || Focused)
            {
                using var pen = new Pen(Focused ? Muted : Outline);
                g.DrawPath(pen, round);
            }
            if (PaintContent is { } paint)
            {
                paint(g);
                return;
            }
            float glyphSize = Glyph == "PauseHeroiconsFine" ? 16 : Glyph is null ? 0 : 14;
            Font font = Art.Font(12, 2);
            SizeF textSize = g.MeasureString(Caption, font, int.MaxValue, StringFormat.GenericTypographic);
            float gap = glyphSize > 0 && Caption.Length > 0 ? 6 : 0;
            float start = (w - glyphSize - gap - textSize.Width) / 2;
            if (Glyph is { } icon)
                g.DrawImage(Art.Image(icon), new RectangleF(start, (h - glyphSize) / 2, glyphSize, glyphSize));
            if (Caption.Length > 0)
                Draw(g, Caption, start + glyphSize + gap, (h - font.GetHeight(g)) / 2,
                    12, Enabled ? Primary ? Dark : Ink : Muted, 2);
        }
    }
}

internal static class Art
{
    private static readonly Dictionary<string, Bitmap> images = new();
    private static readonly Dictionary<(int, int), Font> fonts = new();
    private static readonly List<(PrivateFontCollection Collection, IntPtr Data)> fontMemory = [];
    private static readonly FontFamily[] families = new[] { "Regular", "Medium", "SemiBold" }
        .Select(weight =>
        {
            using var stream = Resource($"Inter-{weight}.ttf");
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            byte[] data = memory.ToArray();
            IntPtr buffer = Marshal.AllocHGlobal(data.Length);
            Marshal.Copy(data, 0, buffer, data.Length);
            var collection = new PrivateFontCollection();
            collection.AddMemoryFont(buffer, data.Length);
            fontMemory.Add((collection, buffer));
            return collection.Families[0];
        }).ToArray();

    public static Icon TrayIcon { get; } = new(Resource("walkingpad.ico"));

    public static Bitmap Image(string key)
    {
        if (images.TryGetValue(key, out var existing)) return existing;
        using var stream = Resource(key + ".png");
        using var original = new Bitmap(stream);
        return images[key] = new Bitmap(original);
    }

    public static Font Font(int pixels, int weight)
    {
        if (fonts.TryGetValue((pixels, weight), out var font)) return font;
        return fonts[(pixels, weight)] = new Font(families[weight], pixels, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    private static Stream Resource(string file) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream("WalkingPad.Assets." + file)
        ?? throw new InvalidOperationException("Ressource inaccessible : " + file);
}
