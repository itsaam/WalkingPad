using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WalkingPad;

internal static class MsiPackage
{
    internal const string UpgradeCode = "{1A7C861A-3B6C-4BFC-9C3F-AD080D311176}";

    internal static void Validate(string path, Version version)
    {
        if (MsiOpenDatabase(path, 0, out uint db) != 0)
            throw new InvalidDataException("Le fichier téléchargé n’est pas un MSI lisible.");
        try
        {
            if (ReadProperty(db, "ProductName") != "WalkingPad" ||
                !string.Equals(ReadProperty(db, "UpgradeCode"), UpgradeCode, StringComparison.OrdinalIgnoreCase) ||
                ReadProperty(db, "ProductVersion") != version.ToString(3))
                throw new InvalidDataException("L’identité ou la version du MSI ne correspond pas à WalkingPad.");
        }
        finally { MsiCloseHandle(db); }
    }

    private static string? ReadProperty(uint db, string name)
    {
        if (MsiDatabaseOpenView(db, $"SELECT `Value` FROM `Property` WHERE `Property` = '{name}'", out uint view) != 0)
            return null;
        try
        {
            if (MsiViewExecute(view, 0) != 0 || MsiViewFetch(view, out uint record) != 0) return null;
            try
            {
                uint size = 256;
                var value = new StringBuilder((int)size);
                return MsiRecordGetString(record, 1, value, ref size) == 0 ? value.ToString() : null;
            }
            finally { MsiCloseHandle(record); }
        }
        finally { MsiCloseHandle(view); }
    }

    internal static void Launch(string path)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"));
        start.ArgumentList.Add("/i");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add("/norestart");
        using var process = Process.Start(start);
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiOpenDatabase(string path, nint persist, out uint db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenView(uint db, string query, out uint view);
    [DllImport("msi.dll")]
    private static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")]
    private static extern uint MsiViewFetch(uint view, out uint record);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordGetString(uint record, uint field, StringBuilder value, ref uint length);
    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);
}
