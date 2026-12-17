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
        Application.Run(new TrayController(demo));
        return 0;
    }
}
