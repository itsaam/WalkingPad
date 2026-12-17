using System.Globalization;

namespace WalkingPad;

internal sealed partial class Dashboard
{
    private static readonly (GoalKind Kind, string Caption)[] GoalTabs =
        [(GoalKind.DistanceMetres, "Distance"), (GoalKind.ActiveMinutes, "Temps"),
         (GoalKind.Kilocalories, "Calories"), (GoalKind.Steps, "Pas")];
    private readonly ValueWheel wheel = new() { Name = "selectionWheel", Visible = false };
    private readonly TextBox selectionInput = SettingsField("wheelSelectionInput", "Valeur souhaitée");
    private readonly Dictionary<GoalKind, int> goalDrafts = new();
    private SpeedRange? speedRange;
    private SpeedUnit selectionUnit;
    private int[] presets = [];
    private GoalKind? goalTab;
    private bool canClearGoal, customSelection;
    private string? selectionError;

    internal bool SelectionOpen => speedRange is not null || goalTab is not null;
    internal event Action<int>? SpeedSelected;
    internal event Action<SessionGoal?>? GoalSelected;

    private void InitializeSelection()
    {
        Controls.AddRange([wheel, selectionInput]);
        wheel.Settled += value =>
        {
            if (speedRange is not null && !customSelection) SpeedSelected?.Invoke(value);
        };
        selectionInput.Enter += (_, _) => Invalidate();
        selectionInput.Leave += (_, _) => Invalidate();
        selectionInput.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            AcceptSelectionEntry();
        };
    }

    internal void BeginSpeedSelection(SpeedRange range, SpeedUnit unit, int target)
    {
        CloseSelection();
        speedRange = range;
        selectionUnit = unit;
        int[] suggested = unit == SpeedUnit.MilesPerHour ? [190, 400, 600] : [100, 200, 250];
        presets = suggested.Select(range.Fit).Distinct().ToArray();
        wheel.AccessibleName = $"Vitesse souhaitée en {SpeedUnits.Label(unit)}";
        wheel.Configure(Enumerable.Range(0, (range.Max - range.Min) / range.Step + 1)
            .Select(i => range.Min + i * range.Step).ToArray(), range.Fit(target), FormatSelectionSpeed);
        LayoutButtons();
        wheel.Select();
        Invalidate();
    }

    internal void BeginGoalSelection(SessionGoal? current)
    {
        CloseSelection();
        goalDrafts.Clear();
        canClearGoal = current is not null;
        if (current is not null) goalDrafts[current.Kind] = current.Target;
        ShowGoalTab(current?.Kind ?? GoalKind.DistanceMetres);
    }

    internal void CloseSelection()
    {
        if (!SelectionOpen) return;
        string focus = speedRange is not null ? "speed" : "goal";
        speedRange = null;
        goalTab = null;
        customSelection = false;
        selectionError = null;
        LayoutButtons();
        if (buttons.TryGetValue(focus, out var button) && button.CanSelect) button.Select();
        Invalidate();
    }

    private void ShowGoalTab(GoalKind kind)
    {
        if (goalTab is { } previous && !customSelection) goalDrafts[previous] = wheel.Choice;
        goalTab = kind;
        customSelection = false;
        selectionError = null;
        int[] values = kind switch
        {
            GoalKind.DistanceMetres => Enumerable.Range(1, 40).Select(i => i * 500).ToArray(),
            GoalKind.ActiveMinutes => Enumerable.Range(1, 24).Select(i => i * 10).ToArray(),
            GoalKind.Kilocalories => Enumerable.Range(1, 20).Select(i => i * 50).ToArray(),
            _ => Enumerable.Range(1, 50).Select(i => i * 1000).ToArray()
        };
        int defaultValue = kind switch
        {
            GoalKind.DistanceMetres => 3000,
            GoalKind.ActiveMinutes => 30,
            GoalKind.Kilocalories => 200,
            _ => 10000
        };
        int selected = goalDrafts.GetValueOrDefault(kind, defaultValue);
        wheel.AccessibleName = GoalTabs.Single(tab => tab.Kind == kind).Caption;
        wheel.Configure(values.Append(selected).Distinct().Order().ToArray(), selected,
            value => new SessionGoal(kind, value).Label);
        LayoutButtons();
        wheel.Select();
        Invalidate();
    }

    private string FormatSelectionSpeed(int speed) =>
        $"{SpeedUnits.Format(speed, selectionUnit)} {SpeedUnits.Label(selectionUnit)}";

    private void ChooseSpeed(int value)
    {
        CloseSelection();
        SpeedSelected?.Invoke(value);
    }

    private void ChooseGoal(SessionGoal? goal)
    {
        CloseSelection();
        GoalSelected?.Invoke(goal);
    }

    private string EntryUnit => goalTab switch
    {
        GoalKind.DistanceMetres => "km",
        GoalKind.ActiveMinutes => "min",
        GoalKind.Kilocalories => "kcal",
        GoalKind.Steps => "pas",
        _ => SpeedUnits.Label(selectionUnit)
    };

    private void OpenSelectionEntry()
    {
        customSelection = true;
        selectionError = null;
        int value = wheel.Choice;
        if (goalTab is { } kind) goalDrafts[kind] = value;
        selectionInput.Text = (speedRange is not null ? SpeedUnits.DisplayValue(value, selectionUnit) :
            goalTab == GoalKind.DistanceMetres ? value / 1000m : value).ToString("0.###", French);
        selectionInput.AccessibleName = $"Valeur souhaitée en {EntryUnit}";
        selectionInput.AccessibleDescription = null;
        LayoutButtons();
        selectionInput.Select();
        selectionInput.SelectAll();
        Invalidate();
    }

    private void AcceptSelectionEntry()
    {
        bool parsed = decimal.TryParse(selectionInput.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out decimal reading);
        if (speedRange is { } range)
        {
            if (parsed && SpeedUnits.TryTarget(reading, range, selectionUnit, out int speed))
            {
                ChooseSpeed(speed);
                return;
            }
            selectionError = SpeedRangeHint(range);
        }
        else if (goalTab is { } kind)
        {
            decimal factor = kind == GoalKind.DistanceMetres ? 1000 : 1;
            if (parsed && reading > 0 && reading <= int.MaxValue / factor &&
                reading * factor == decimal.Truncate(reading * factor) &&
                new SessionGoal(kind, (int)(reading * factor)) is { IsValid: true } goal)
            {
                goalDrafts[kind] = goal.Target;
                ShowGoalTab(kind);
                return;
            }
            selectionError = kind == GoalKind.ActiveMinutes ? "Choisis un multiple de 10 minutes." : "Saisis une valeur positive valide.";
        }
        selectionInput.AccessibleDescription = selectionError;
        Invalidate();
    }

    private string SpeedRangeHint(SpeedRange range) =>
        $"{SpeedUnits.Format(range.Min, selectionUnit)} à {FormatSelectionSpeed(range.Max)}" +
        (selectionUnit == SpeedUnit.KilometresPerHour ? $" · pas de {SpeedUnits.Format(range.Step, selectionUnit)}" : "");

    private void LayoutSelection()
    {
        foreach (var button in buttons.Values) button.Visible = false;
        ActionAt("wheelClose", "Retour au panneau", "X", 246, 10, 28, 28, CloseSelection);
        wheel.Bounds = new Rectangle(Px(14), Px(82), Px(256), Px(140));
        wheel.Enabled = speedRange is null || state?.Adjust == true;
        selectionInput.Bounds = new Rectangle(Px(24), Px(119), Px(234), Px(20));
        if (customSelection)
        {
            var accept = PickerButton("wheelEntryAccept", speedRange is null ? "Choisir" : "Régler la vitesse",
                14, 232, 153, 33, AcceptSelectionEntry);
            accept.Primary = true;
            accept.Enabled = speedRange is null || state?.Adjust == true;
            PickerButton("wheelEntryBack", "Retour", 176, 232, 94, 33, () =>
            {
                if (goalTab is { } kind) ShowGoalTab(kind);
                else
                {
                    customSelection = false;
                    selectionError = null;
                    LayoutButtons();
                    wheel.Select();
                    Invalidate();
                }
            });
            return;
        }
        if (speedRange is not null)
        {
            for (int i = 0; i < presets.Length; i++)
            {
                int index = i;
                var button = PickerButton($"wheelPreset{i}", FormatSelectionSpeed(presets[i]), 14 + i * 87, 47, 82, 29,
                    () => ChooseSpeed(presets[index]));
                button.Bordered = true;
                button.Enabled = state?.Adjust == true;
            }
            PickerButton("wheelCustom", "Autre vitesse…", 14, 232, 153, 33, OpenSelectionEntry).Enabled = state?.Adjust == true;
            PickerButton("wheelBack", "Retour", 176, 232, 94, 33, CloseSelection);
            return;
        }
        for (int i = 0; i < GoalTabs.Length; i++)
        {
            var (kind, caption) = GoalTabs[i];
            var tab = PickerButton($"wheelTab{kind}", caption, 14 + i * 65, 47, 61, 29, () => ShowGoalTab(kind));
            tab.Selected = goalTab == kind;
        }
        if (canClearGoal) PickerButton("wheelClear", "Effacer", 177, 8, 63, 28, () => ChooseGoal(null));
        PickerButton("wheelConfirm", "Confirmer", 14, 232, 129, 33,
            () => { if (goalTab is { } kind) ChooseGoal(new SessionGoal(kind, wheel.Choice)); }).Primary = true;
        PickerButton("wheelCustom", "Personnaliser", 149, 232, 121, 33, OpenSelectionEntry).Enabled = true;
    }

    private ActionButton PickerButton(string key, string caption, int x, int y, int w, int h, Action onClick)
    {
        var button = ActionAt(key, caption, null, x, y, w, h, onClick);
        button.Caption = caption;
        return button;
    }

    private void PaintSelection(Graphics g)
    {
        Draw(g, speedRange is not null ? "Choisir la vitesse" : "Objectif de séance", 14, 12, 14, Ink, 2);
        string subtitle = speedRange is not null
            ? $"Vitesse réelle · {SpeedUnits.Format(state?.Speed, selectionUnit)} {SpeedUnits.Label(selectionUnit)}"
            : goalTab switch
            {
                GoalKind.ActiveMinutes => "Temps actif, hors pause · pas de 10 min",
                GoalKind.Kilocalories => "Calories du tapis ou estimées",
                _ => "Arrêt en fin d’objectif"
            };
        Draw(g, subtitle, 14, 31, 10, Muted);
        if (!customSelection) return;
        Draw(g, $"Valeur souhaitée ({EntryUnit})", 14, 91, 11, Muted);
        PaintField(g, 113, selectionInput.Focused);
        Draw(g, selectionError ?? (speedRange is { } range ? SpeedRangeHint(range) : "Entrée pour choisir la valeur"),
            14, 153, 10, selectionError is null ? Muted : Color.FromArgb(255, 171, 162));
    }
}
