namespace WalkingPad;

internal sealed class DeviceDialog : Form
{
    private readonly ListBox devices = new() { Dock = DockStyle.Fill };
    private readonly Button select = new() { Text = "Connecter", AutoSize = true, Enabled = false };
    private readonly Button rescan = new() { Text = "Rechercher", AutoSize = true };
    private readonly Label status = new() { Dock = DockStyle.Fill };
    private readonly CancellationTokenSource stop = new();
    public PadCandidate? Selected => devices.SelectedItem as PadCandidate;

    public DeviceDialog()
    {
        Text = "Choisir un tapis Bluetooth";
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new(450, 318);
        MinimumSize = new(365, 295);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12)
        };
        layout.RowStyles.Add(new(SizeType.Absolute, 59));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 27));
        layout.RowStyles.Add(new(SizeType.Absolute, 37));
        layout.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "Contrôle : WalkingPad classique (P1) et tapis FTMS compatibles.\nKingSmith récent et FitShow : détection uniquement.\nUn tapis peut apparaître sans modèle dans son nom Bluetooth."
        });
        layout.Controls.Add(devices);
        layout.Controls.Add(status);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.Add(select);
        actions.Controls.Add(rescan);
        layout.Controls.Add(actions);
        Controls.Add(layout);
        AcceptButton = select;
        select.DialogResult = DialogResult.OK;
        devices.SelectedIndexChanged += (_, _) => select.Enabled = Selected is not null;
        devices.DoubleClick += (_, _) => { if (Selected is not null) DialogResult = DialogResult.OK; };
        rescan.Click += (_, _) => Scan();
        Shown += (_, _) => Scan();
        FormClosed += (_, _) => stop.Cancel();
    }

    private async void Scan()
    {
        if (!rescan.Enabled) return;
        rescan.Enabled = false;
        status.Text = "Recherche Bluetooth…";
        devices.Items.Clear();
        try
        {
            var found = await PadConnection.ScanAsync(stop.Token);
            if (stop.IsCancellationRequested) return;
            devices.Items.AddRange(found.Cast<object>().ToArray());
            status.Text = found.Count > 0 ? "Sélectionne le nom du tapis." : "Aucun appareil détecté.";
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!IsDisposed) status.Text = e.Message; }
        finally { if (!IsDisposed) rescan.Enabled = true; }
    }
}
