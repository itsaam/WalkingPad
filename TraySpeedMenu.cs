namespace WalkingPad;

internal sealed partial class TrayController
{
    private readonly TrayMenu speedMenu = new();
    private TrayMenu? speedEntryMenu;

    private void OpenSpeedMenu(Control anchor)
    {
        if (!CanSetSpeed || pad?.Limits is not { } supported) return;
        var limits = EffectiveLimits(supported);
        speedEntryMenu?.Dispose();
        while (speedMenu.Items.Count > 0) speedMenu.Items[0].Dispose();

        var shortcuts = Enumerable.Range(1, 12).Select(i => i * 50).Append(limits.Min).Append(target).Distinct()
            .Where(limits.Accepts).OrderBy(value => value);
        foreach (int value in shortcuts)
        {
            var item = new ToolStripMenuItem(FormatMenuSpeed(value) + " km/h")
            {
                Tag = value,
                Checked = value == target
            };
            item.Click += async (_, _) =>
            {
                speedMenu.Close();
                await SetSpeedAsync(value);
            };
            speedMenu.Items.Add(item);
        }
        speedMenu.Items.Add(new ToolStripSeparator());

        var entry = new TrayMenu();
        speedEntryMenu = entry;
        var more = new ToolStripMenuItem("Autre vitesse…") { Name = "customSpeed", DropDown = entry };
        speedMenu.Items.Add(more);

        var field = new ToolStripTextBox
        {
            Name = "speedInput", AccessibleName = "Vitesse souhaitée en km/h", AutoSize = false,
            Width = 100, MaxLength = 6, BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(43, 43, 43),
            ForeColor = Color.White, Text = FormatMenuSpeed(target)
        };
        entry.Items.Add(new ToolStripLabel("Vitesse en km/h"));
        entry.Items.Add(field);
        var hint = new ToolStripLabel("Entrée pour choisir");
        entry.Items.Add(hint);
        more.DropDownOpened += (_, _) =>
        {
            field.TextBox.BeginInvoke(() =>
            {
                if (!entry.Visible) return;
                field.Focus();
                field.SelectAll();
            });
        };
        field.TextBox.PreviewKeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Enter or Keys.Escape) e.IsInputKey = true;
        };
        field.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                speedMenu.Close();
                return;
            }
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            if (!TrySetting(field.Text, limits.Max / 100m, out decimal reading) ||
                reading * 100 != decimal.Truncate(reading * 100) || !limits.Accepts((int)(reading * 100)))
            {
                hint.Text = $"{FormatMenuSpeed(limits.Min)} à {FormatMenuSpeed(limits.Max)} km/h, pas de {FormatMenuSpeed(limits.Step)}";
                return;
            }
            speedMenu.Close();
            await SetSpeedAsync((int)(reading * 100));
        };
        speedMenu.Show(anchor, new Point(0, anchor.Height));
    }

    private static string FormatMenuSpeed(int speed) => (speed / 100m).ToString(
        speed % 10 == 0 ? "0.0" : "0.00", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
}
