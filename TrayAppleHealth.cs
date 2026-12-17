namespace WalkingPad;

internal sealed partial class TrayController
{
    private readonly TrayMenu healthMenu = new();
    private DateTimeOffset nextHealthExport;
    private CancellationTokenSource? healthExport;

    private void AddAppleHealthMenu()
    {
        var heading = new ToolStripMenuItem("Apple Santé · export iCloud") { DropDown = healthMenu };
        menu.Items.Add(heading);
        healthMenu.Items.Add("Choisir le dossier iCloud Drive…", null, (_, _) => ConfigureAppleHealth());
        var openFolder = healthMenu.Items.Add("Ouvrir les séances à importer", null, (_, _) => OpenHealthInbox());
        var turnOff = healthMenu.Items.Add("Désactiver l’export", null, (_, _) => DisableHealthExport());
        heading.DropDownOpening += (_, _) =>
        {
            openFolder.Enabled = turnOff.Enabled = preferences.HealthExport is not null;
        };
    }

    private void ConfigureAppleHealth()
    {
        if (demo) return;
        string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "iCloudDrive");
        string initialFolder = preferences.HealthExport?.DriveFolder ?? fallback;
        using var picker = new FolderBrowserDialog
        {
            Description = "Choisis ton dossier iCloud Drive pour exporter les futures séances vers ton iPhone.",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
            SelectedPath = Directory.Exists(initialFolder) ? initialFolder : ""
        };
        if (picker.ShowDialog(dashboard) != DialogResult.OK) return;

        string path = Path.TrimEndingDirectorySeparator(picker.SelectedPath);
        if (preferences.HealthExport is { } current && string.Equals(current.DriveFolder, path, StringComparison.OrdinalIgnoreCase))
            return;

        healthExport?.Cancel();
        SaveHealthPreference(new(path, DateTimeOffset.UtcNow), "Les prochaines séances seront exportées vers iCloud Drive.");
    }

    private void DisableHealthExport()
    {
        healthExport?.Cancel();
        SaveHealthPreference(null, "Export iCloud désactivé.");
    }

    private void SaveHealthPreference(HealthExportOptions? option, string success)
    {
        var updated = preferences with { HealthExport = option };
        try
        {
            if (option is not null) AppleHealthExport.Prepare(option);
            updated.Save(root);
            preferences = updated;
            nextHealthExport = DateTimeOffset.UtcNow;
            Notice(success);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice("Le réglage d’export n’a pas pu être enregistré.");
        }
    }

    private void OpenHealthInbox()
    {
        if (preferences.HealthExport is not { } config || !Directory.Exists(config.DriveFolder)) return;
        try
        {
            Directory.CreateDirectory(config.Inbox);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(config.Inbox) { UseShellExecute = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Notice("Le dossier d’export ne peut pas être ouvert.");
        }
    }

    private void TickHealthExport(DateTimeOffset now)
    {
        if (!demo && !exiting && healthExport is null && preferences.HealthExport is { } config && now >= nextHealthExport)
            _ = FlushHealthExportAsync(config);
    }

    private async Task FlushHealthExportAsync(HealthExportOptions options)
    {
        using var cancel = new CancellationTokenSource();
        healthExport = cancel;
        nextHealthExport = DateTimeOffset.UtcNow.AddMinutes(1);
        try
        {
            int sent = await Task.Run(() => AppleHealthExport.SendAsync(
                SessionDirectory, Path.Combine(root, "exported-apple-health"), options, cancel.Token));
            if (sent > 0) Notice(sent == 1 ? "Séance déposée dans iCloud Drive." : $"{sent} séances déposées dans iCloud Drive.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!exiting) Notice("Export iCloud en attente. Les séances sont gardées sur ce PC.");
        }
        finally { healthExport = null; }
    }
}
