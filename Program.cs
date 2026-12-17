namespace WalkingPad;

internal static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["--self-test", var reportPath]) return SelfTest.Run(reportPath);
        if (args is ["--ui-test", var uiReport]) return SelfTest.RunUi(uiReport);
        if (args is ["--render-previews", var directory])
        {
            SelfTest.Render(directory);
            return 0;
        }
        bool demo = args.Contains("--demo", StringComparer.Ordinal);
        using var instance = new Mutex(true, "Local\\WalkingPadController." + (demo ? "Demo" : "Live"), out bool firstInstance);
        if (!firstInstance)
        {
            MessageBox.Show("WalkingPad est déjà ouvert dans la zone de notification.", "WalkingPad");
            return 0;
        }
        using var controller = new TrayController(demo);
        Application.Run(controller);
        if (controller.InstallerToLaunch is { } installer)
        {
            try { MsiPackage.Launch(installer); }
            catch (Exception e)
            {
                MessageBox.Show($"L’assistant MSI n’a pas pu démarrer.\n\n{installer}\n\n{e.Message}", "Mise à jour WalkingPad");
                return 1;
            }
        }
        return 0;
    }
}
