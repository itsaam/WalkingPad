using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace WalkingPad;

internal static class SelfTest
{
    public static int Run(string reportPath)
    {
        var results = new List<string>();
        try
        {
            CheckClassic();
            results.Add("PASS Classic GATT: captured frame, checksum, truncation, and corrupt trailer.");
            CheckFtms();
            results.Add("PASS FTMS: ranges, fields, split notifications, absent steps, malformed packets.");
            CheckSelections();
            results.Add("PASS Selections: speed conversion and supported increments, four goal metrics and missing data.");
            CheckSessionAsync().GetAwaiter().GetResult();
            results.Add("PASS Session: pause, external speed update, reset, old packet, reconnect, idempotent export.");
            CheckDemoAsync().GetAwaiter().GetResult();
            results.Add("PASS Simulation: start, speed update, and measured zero after stop.");
            CheckUpdateAsync().GetAwaiter().GetResult();
            results.Add("PASS Updates: stable newer version, exact MSI asset, CDN allowlist, hash and size verification.");
            var position = Dashboard.PanelLocation(new(-1080, 0, 1080, 1880), new(-1080, 0, 1080, 1920),
                new Size(172, 64), 12, left: true);
            Is(position == new Point(-1068, 1804), "portrait display to the left of the primary");
            var work = new Rectangle(-1080, 0, 1080, 1880);
            var bounds = new Rectangle(-1080, 0, 1080, 1920);
            var offset = new PanelOffset(200, 1440);
            Point Compact() => Dashboard.PanelLocation(work, bounds, new Size(310, 45), 15, true, offset, 120);
            var compact = Compact();
            var expanded = Dashboard.PanelLocation(work, bounds, new Size(355, 346), 15, true, offset, 120);
            Is(compact == new Point(-830, 1800) && expanded == new Point(-830, 1534) && Compact() == compact,
                "preserve a custom anchor when clamping the expanded view on a scaled portrait display");
            results.Add("PASS Display placement: saved anchor survives expand/retract, scaled screen and negative coordinates.");
            File.WriteAllLines(reportPath, results);
            return 0;
        }
        catch (Exception e)
        {
            results.Add("FAIL " + e);
            File.WriteAllLines(reportPath, results);
            return 1;
        }
    }

    private static void CheckClassic()
    {
        // A hardware capture published with ph4r05/ph4-walkingpad.
        byte[] real = Convert.FromHexString("F8A2013C0100022A00004F0003D1B4000000E3FD");
        Is(PadProtocol.ParseClassic(real) == new PadSample(600, 977, 790, null, 554), "real Classic frame");
        Is(PadProtocol.ParseClassic(real[..17])?.Steps == 977, "short Classic revision");
        Is(PadProtocol.ParseClassic(real[..16]) is null, "truncated Classic frame");
        real[19] = 0;
        Is(PadProtocol.ParseClassic(real) is null, "invalid trailer");
        Is(PadProtocol.ClassicCommand(1, 10).SequenceEqual(Convert.FromHexString("F7A2010AADFD")), "Classic checksum");
        Is(SpeedRange.Classic.Fit(2000) == 600, "Classic manufacturer maximum");
    }

    private static void CheckFtms()
    {
        byte[] packet = Convert.FromHexString("8404C8003403004200010032C605");
        Is(PadProtocol.ParseFtms(packet) == new PadSample(200, null, 820, 66, 1478), "FTMS fields");
        Is(PadProtocol.ParseFtms(packet[..^1]) is null, "truncated FTMS frame");
        Is(PadProtocol.ParseFtms(Convert.FromHexString("0500340300")) == new PadSample(null, null, 820, null, null),
            "partial frame cannot confirm a stop");
        Is(PadProtocol.ParseFtms(Convert.FromHexString("8404 C800 FFFFFF FFFF FFFF FF FFFF".Replace(" ", ""))) is
            { Metres: null, Kcal: null }, "unavailable FTMS metrics");
        var range = SpeedRange.FromFtms(Convert.FromHexString("320090010A00"));
        Is(range == new SpeedRange(50, 400, 10) && range.Value.Fit(1200) == 400, "reported range");
        Is(SpeedRange.FromFtms(Convert.FromHexString("320090010000")) is null, "zero increment rejected");
        Is(PadProtocol.FtmsTargetSpeed(400).SequenceEqual(Convert.FromHexString("029001")), "FTMS speed encoding");
    }

    private static void CheckSelections()
    {
        var mph = SpeedUnit.MilesPerHour;
        var kmh = SpeedUnit.KilometresPerHour;
        var range = SpeedRange.Classic;
        Is(SpeedUnits.Format(350, mph) == "2,17" && SpeedUnits.PaceSeconds(350, mph) == 1655,
            "350 centi-km/h displays as 2.17 mph and 27:35 per mile");
        Is(SpeedUnits.TryTarget(2.17m, range, mph, out int speed) && speed == 350 &&
            SpeedUnits.TryTarget(3.73m, range, mph, out int max) && max == 600 &&
            !SpeedUnits.TryTarget(3.74m, range, mph, out _) &&
            !SpeedUnits.TryTarget(2.35m, range, kmh, out _), "speed input respects supported range and increments");
        Is(new SessionGoal(GoalKind.Steps, 10000).Reached(10000, TimeSpan.Zero) &&
            !new SessionGoal(GoalKind.Steps, 10000).Reached(null, TimeSpan.Zero), "steps threshold and missing value");
        var active = new SessionGoal(GoalKind.ActiveMinutes, 110);
        Is(active.Label == "1 h 50" && active.Reached(null, TimeSpan.FromMinutes(110)) &&
            !active.Reached(null, TimeSpan.FromMinutes(109)) &&
            !new SessionGoal(GoalKind.ActiveMinutes, 115).IsValid, "active time and ten-minute steps");
        var countdown = new SessionGoal(GoalKind.ActiveMinutes, 10);
        Is(countdown.ActiveSecondsRemaining(TimeSpan.FromSeconds(103)) == 497 &&
            countdown.ActiveSecondsRemaining(TimeSpan.FromSeconds(599.8)) == 1 &&
            countdown.ActiveSecondsRemaining(TimeSpan.FromSeconds(600)) == 0 &&
            countdown.ActiveSecondsRemaining(TimeSpan.FromSeconds(601)) == 0 &&
            new SessionGoal(GoalKind.Steps, 10000).ActiveSecondsRemaining(TimeSpan.Zero) is null,
            "remaining active time rounds up and reaches zero at the goal");
        Is(new SessionGoal(GoalKind.DistanceMetres, 3000).Reached(null, TimeSpan.Zero, metres: 3000) &&
            !new SessionGoal(GoalKind.DistanceMetres, 3000).Reached(null, TimeSpan.Zero), "distance threshold");
        Is(new SessionGoal(GoalKind.Kilocalories, 200).Reached(null, TimeSpan.Zero, calories: 200) &&
            !new SessionGoal(GoalKind.Kilocalories, 200).Reached(null, TimeSpan.Zero, calories: 199), "energy threshold");
    }

    private static async Task CheckSessionAsync()
    {
        var session = new WalkSession();
        var start = DateTimeOffset.UtcNow;
        void Observe(int second, int? speed, int? steps, int? distance)
            => session.Observe(new(speed, steps, distance, null, null), start.AddSeconds(second));

        Observe(0, 0, 170, 1000);
        Observe(1, 100, 172, 1010);
        Observe(2, 150, 176, 1020);
        Observe(3, 0, 178, 1030);
        Observe(20, 0, 178, 1030);
        Observe(21, 100, 2, 10);
        Observe(22, 100, 5, 20);
        Observe(21, 150, 2, 10);
        Observe(23, 0, 8, 30);
        Is(session.Steps == 16 && session.Metres == 60 &&
            session.ActiveTime == TimeSpan.FromSeconds(4), "totals continue while paused time is excluded");

        session.BreakLink();
        Observe(50, 100, 120, 450);
        Observe(51, 0, 123, 460);
        Is(session.Steps == 19 && session.Metres == 70 && session.Interrupted, "reconnect baseline");
        Is(session.EstimatedKcal(null) is null && session.EstimatedKcal(70) == 2, "calorie estimate is optional");
        string directory = Path.Combine(Path.GetTempPath(), "WalkingPad-" + Guid.NewGuid().ToString("N"));
        try
        {
            await session.SaveAsync(directory, "Test", PadFamily.Classic, 70);
            await session.SaveAsync(directory, "Test", PadFamily.Classic, 70);
            Is(Directory.GetFiles(directory).Length == 1, "same session ID saves once");
            string json = File.ReadAllText(Directory.GetFiles(directory).Single());
            Is(json.Contains("\"steps\":19", StringComparison.Ordinal), "export includes device steps");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                foreach (string file in Directory.GetFiles(directory)) File.Delete(file);
                Directory.Delete(directory);
            }
        }
    }

    private static async Task CheckDemoAsync()
    {
        await using IPad pad = new DemoPad();
        await pad.StartAsync(100, CancellationToken.None);
        Is(pad.TryRead(out var a) && a.Sample.Speed == 100, "demo start");
        await pad.SetSpeedAsync(150, CancellationToken.None);
        Is(pad.TryRead(out var b) && b.Sample.Speed == 150, "demo speed");
        await pad.StopAsync(true);
        Is(pad.TryRead(out var c) && c.Sample.Speed == 0, "demo stop");
    }

    private static async Task CheckUpdateAsync()
    {
        var file = new byte[] { 13, 27, 35, 40 };
        string digest = Convert.ToHexString(SHA256.HashData(file));
        using var release = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            draft = false, prerelease = false, tag_name = "v0.1.2",
            assets = new[] { new { name = GitHubUpdates.AssetName, state = "uploaded", id = 12L, size = 4, digest = "sha256:" + digest } }
        }));
        var available = GitHubUpdates.ReadRelease(release.RootElement, "itsaam/WalkingPad", new Version(0, 1, 1));
        Is(available is { AssetId: 12, Size: 4 } && available.Version == new Version(0, 1, 2), "recognize update");
        Is(GitHubUpdates.ReadRelease(release.RootElement, "itsaam/WalkingPad", new Version(0, 1, 2, 0)) is null,
            "do not offer installed release");
        Is(GitHubUpdates.NormalizeRepository("https://github.com/itsaam/WalkingPad") == "itsaam/WalkingPad" &&
            GitHubUpdates.NormalizeRepository("https://github.com.example.com/itsaam/WalkingPad") is null &&
            GitHubUpdates.IsAssetRedirect(new Uri("https://release-assets.githubusercontent.com/private/package")) &&
            !GitHubUpdates.IsAssetRedirect(new Uri("https://attacker.example/file")), "reject unexpected origins");
        using var destination = new MemoryStream();
        await GitHubUpdates.CopyVerifiedAsync(new MemoryStream(file), destination, file.Length, digest, CancellationToken.None);
        Is(destination.ToArray().SequenceEqual(file), "verified bytes");
        try
        {
            await GitHubUpdates.CopyVerifiedAsync(new MemoryStream(file), Stream.Null, file.Length,
                new string('0', 64), CancellationToken.None);
            throw new InvalidOperationException("Bad digest was accepted.");
        }
        catch (InvalidDataException) { }
    }

    public static int RunUi(string reportPath)
    {
        string directory = Path.Combine(Path.GetDirectoryName(reportPath)!, "simulation");
        int checks = 0;
        using var controller = new TrayController(demo: true, directory, _ =>
        {
            checks++;
            return Task.FromResult<WalkingPadRelease?>(null);
        });
        int exitCode = 1;
        EventHandler? onIdle = null;
        onIdle = async (_, _) =>
        {
            Application.Idle -= onIdle;
            try
            {
                await controller.SimulateUiAsync(() => checks);
                File.WriteAllText(reportPath, "PASS WinForms with simulated treadmill: updates, Classic start, direct speed selection, mph, goal countdown across pause/resume, saved position, goal stop confirmation, and tray disconnect.");
                exitCode = 0;
            }
            catch (Exception e)
            {
                File.WriteAllText(reportPath, "FAIL " + e);
                Application.ExitThread();
            }
        };
        Application.Idle += onIdle;
        Application.Run(controller);
        return exitCode;
    }

    public static void Render(string directory)
    {
        Directory.CreateDirectory(directory);
        using var form = new Dashboard();
        _ = form.Handle;
        var now = new DisplayState("WalkingPad P1", "En marche", 200, 200, 1842,
            TimeSpan.FromSeconds(1478), 820, 62, false, true, true, "Pause", true, false);
        Save(PanelMode.Full, "panneau", now);
        Save(PanelMode.Full, "pause", now with { Status = "En pause", Speed = 0, Action = "Reprendre" });
        Save(PanelMode.Full, "temps-restant", now with
        {
            Time = TimeSpan.FromSeconds(103), Steps = 141, Metres = 57, Kcal = 3,
            Goal = "10 min", GoalSecondsRemaining = 497
        });
        Save(PanelMode.Strip, "bandeau", now);
        Save(PanelMode.Strip, "bandeau-objectif", now with
        {
            Time = TimeSpan.FromSeconds(411), Steps = 598, Speed = 280, Target = 280, Metres = 320, Kcal = 16,
            Goal = "10 min", GoalSecondsRemaining = 189
        });
        Save(PanelMode.Strip, "bandeau-objectif-long", now with
        {
            Steps = 12345, Speed = 450, Metres = 12500, Goal = "4 h", GoalSecondsRemaining = 4920
        });
        Save(PanelMode.Widget, "mini-widget", now);
        PadCandidate[] devices =
        [
            new(1, Windows.Devices.Bluetooth.BluetoothAddressType.Public, "WalkingPad", "WalkingPad classique", -45),
            new(2, Windows.Devices.Bluetooth.BluetoothAddressType.Public, "Tapis de démonstration", "FTMS", -64)
        ];
        form.UpdatePicker(new(devices[..1], "Choisis ton tapis dans la liste."));
        Save(PanelMode.Full, "connexion", now);
        form.UpdatePicker(new(devices, "Le service Bluetooth est déjà utilisé. Ferme Belt Control et KS Fit, puis réessaie."));
        Save(PanelMode.Full, "connexion-erreur", now);
        form.UpdatePicker(null);
        form.BeginPadSettings("75", "3,5", "Plage du profil : 0,5 à 6 km/h.");
        Save(PanelMode.Full, "reglages", now);
        return;

        void Save(PanelMode mode, string name, DisplayState state)
        {
            form.SetMode(mode, reposition: false);
            form.UpdateState(state);
            foreach (Control control in form.Controls) _ = control.Handle;
            using var bitmap = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            bitmap.Save(Path.Combine(directory, name + ".png"), ImageFormat.Png);
        }
    }

    private static void Is(bool value, string assertion)
    {
        if (!value) throw new InvalidOperationException(assertion);
    }

    internal static void CheckTrayStyle(nint window)
    {
        const int toolWindow = 0x00000080;
        const int appOrNoActivate = 0x00040000 | 0x08000000;
        int style = GetWindowLong(window, -20); // GWL_EXSTYLE
        Is((style & toolWindow) != 0 && (style & appOrNoActivate) == 0,
            "tray window is hidden from Alt+Tab while retaining click focus");
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    internal static void PostTestKey(nint window, Keys key)
    {
        Is(PostMessage(window, 0x0100, (nuint)key, 1), "post a WM_KEYDOWN to the simulated application's window");
        Is(PostMessage(window, 0x0101, (nuint)key, unchecked((nint)0xC0000001)), "post the matching WM_KEYUP");
    }

    internal static void PostTestWheel(Control control, int delta)
    {
        Point screen = control.PointToScreen(new Point(control.Width / 2, control.Height / 2));
        uint position = (ushort)screen.X | (uint)(ushort)screen.Y << 16;
        Is(PostMessage(control.Handle, 0x020A, (uint)(ushort)delta << 16, (nint)position),
            "post a WM_MOUSEWHEEL to the simulated application's window");
    }

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
}
