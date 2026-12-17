namespace WalkingPad;

internal sealed class UpdateSettingsDialog : TrayForm
{
    private readonly TextBox repository = new() { Dock = DockStyle.Fill, MaxLength = 180, AccessibleName = "Dépôt GitHub" };
    private readonly TextBox token = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true, MaxLength = 280, AccessibleName = "Jeton GitHub" };
    private readonly CheckBox remove = new() { Text = "Effacer le jeton de ce dépôt", AutoSize = true };
    private readonly Label error = new() { Dock = DockStyle.Fill, ForeColor = Color.OrangeRed };
    internal string? Repository { get; private set; }
    internal string Token => token.Text.Trim();
    internal bool RemoveToken => remove.Checked;

    public UpdateSettingsDialog(string current)
    {
        Text = "Mises à jour WalkingPad";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new(450, 254);
        repository.Text = current;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 8, Padding = new(12) };
        foreach (int height in new[] { 22, 29, 22, 29, 29, 35, 21, 39 })
            layout.RowStyles.Add(new(SizeType.Absolute, height));
        layout.Controls.Add(new Label { Text = "Dépôt GitHub (propriétaire/dépôt)", AutoSize = true });
        layout.Controls.Add(repository);
        layout.Controls.Add(new Label { Text = "Jeton finement configuré, requis pour un dépôt privé", AutoSize = true });
        layout.Controls.Add(token);
        layout.Controls.Add(remove);
        layout.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "Accès au dépôt WalkingPad uniquement, avec Contents : Read-only.\nLaisse le champ vide pour garder le jeton déjà enregistré."
        });
        layout.Controls.Add(error);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var save = new Button { Text = "Enregistrer", AutoSize = true };
        var cancel = new Button { Text = "Annuler", AutoSize = true, DialogResult = DialogResult.Cancel };
        actions.Controls.Add(save);
        actions.Controls.Add(cancel);
        layout.Controls.Add(actions);
        Controls.Add(layout);
        AcceptButton = save;
        CancelButton = cancel;
        save.Click += (_, _) =>
        {
            Repository = GitHubUpdates.NormalizeRepository(repository.Text);
            if (Repository is null && (repository.Text.Trim().Length != 0 || Token.Length != 0 || RemoveToken))
            {
                error.Text = "Indique un dépôt GitHub valide.";
                return;
            }
            if (Token.Length != 0 && (!UpdateCredentials.IsFineGrainedToken(Token) || RemoveToken))
            {
                error.Text = "Utilise un jeton github_pat_… ou choisis de l’effacer.";
                return;
            }
            DialogResult = DialogResult.OK;
        };
    }
}
