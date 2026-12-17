namespace WalkingPad;

internal sealed partial class TrayController
{
    private ToolStripMenuItem CreateSpeedUnitsItem()
    {
        var units = new TrayMenu();
        var heading = new ToolStripMenuItem("Unité de vitesse") { DropDown = units };
        heading.Disposed += (_, _) => units.Dispose();
        foreach (var unit in Enum.GetValues<SpeedUnit>())
        {
            var item = new ToolStripMenuItem(SpeedUnits.Label(unit)) { Tag = unit };
            item.Click += (_, _) =>
            {
                if (preferences.Unit == unit) return;
                dashboard.CloseSelection();
                preferences = preferences with { Unit = unit };
                SavePreferences();
                Draw(DateTimeOffset.UtcNow);
            };
            units.Items.Add(item);
        }
        heading.DropDownOpening += (_, _) =>
        {
            foreach (var item in units.Items.OfType<ToolStripMenuItem>())
                item.Checked = Equals(item.Tag, preferences.Unit);
        };
        return heading;
    }
}
