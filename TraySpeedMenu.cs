namespace WalkingPad;

internal sealed partial class TrayController
{
    private readonly TrayMenu speedMenu = new();
    private bool invalidSpeedEntry;

    private void OpenSpeedMenu(Control anchor)
    {
        if (!CanSetSpeed || pad?.Limits is not { } supported) return;
        var limits = EffectiveLimits(supported);
        invalidSpeedEntry = false;
        while (speedMenu.Items.Count > 0) speedMenu.Items[0].Dispose();
        speedMenu.Closing -= KeepInvalidSpeedMenuOpen;
        speedMenu.Closing += KeepInvalidSpeedMenuOpen;

        var field = new ToolStripTextBox
        {
            Name = "speedInput", AccessibleName = "Vitesse souhaitée en km/h", AutoSize = false,
            Width = 100, MaxLength = 6, BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(43, 43, 43),
            ForeColor = Color.White, Text = FormatMenuSpeed(speed is { } current and > 0 ? current : target)
        };
        speedMenu.Items.Add(new ToolStripLabel("Vitesse en km/h"));
        speedMenu.Items.Add(field);
        var apply = speedMenu.Items.Add("Appliquer");
        apply.Name = "applySpeed";
        var hint = new ToolStripLabel($"{FormatMenuSpeed(limits.Min)} à {FormatMenuSpeed(limits.Max)} km/h");
        speedMenu.Items.Add(hint);
        apply.Click += async (_, _) => await ApplyEntryAsync();
        field.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await ApplyEntryAsync();
        };
        speedMenu.Items.Add(new ToolStripSeparator());

        var shortcuts = Enumerable.Range(1, 12).Select(i => i * 50).Append(limits.Min).Distinct()
            .Where(limits.Accepts).OrderBy(value => value);
        foreach (int value in shortcuts)
        {
            var item = new ToolStripMenuItem(FormatMenuSpeed(value) + " km/h")
            {
                Tag = value,
                Checked = value == (speed is { } currentSpeed and > 0 ? currentSpeed : target)
            };
            item.Click += async (_, _) =>
            {
                invalidSpeedEntry = false;
                await SetSpeedAsync(value);
            };
            speedMenu.Items.Add(item);
        }
        speedMenu.Show(anchor, new Point(0, anchor.Height));

        async Task ApplyEntryAsync()
        {
            if (!TrySetting(field.Text, limits.Max / 100m, out decimal reading) ||
                reading * 100 != decimal.Truncate(reading * 100) || !limits.Accepts((int)(reading * 100)))
            {
                invalidSpeedEntry = true;
                hint.Text = $"{FormatMenuSpeed(limits.Min)} à {FormatMenuSpeed(limits.Max)} km/h, pas de {FormatMenuSpeed(limits.Step)}";
                return;
            }
            invalidSpeedEntry = false;
            speedMenu.Close();
            await SetSpeedAsync((int)(reading * 100));
        }
    }

    private void KeepInvalidSpeedMenuOpen(object? sender, ToolStripDropDownClosingEventArgs e)
    {
        if (invalidSpeedEntry && e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) e.Cancel = true;
    }

    private static string FormatMenuSpeed(int speed) => (speed / 100m).ToString(
        speed % 10 == 0 ? "0.0" : "0.00", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
}
