namespace WalkingPad;

internal class TrayForm : Form
{
    protected override CreateParams CreateParams
    {
        get
        {
            const int toolWindow = 0x00000080;
            const int appWindow = 0x00040000;
            var parameters = base.CreateParams;
            parameters.ExStyle = (parameters.ExStyle | toolWindow) & ~appWindow;
            return parameters;
        }
    }

    internal TrayForm() => ShowInTaskbar = false;
}
