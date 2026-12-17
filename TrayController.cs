using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Timer = System.Windows.Forms.Timer;

namespace WalkingPad;

internal sealed partial class TrayController : ApplicationContext
{
    private readonly string root;
    private readonly Dashboard dashboard = new();
    private readonly Timer timer = new() { Interval = 125 };
    private readonly NotifyIcon tray;
    private readonly TrayMenu menu = new();
    private readonly TrayMenu pinMenu = new();
    private readonly TrayMenu monitors = new();
    private readonly bool demo;
    private Preferences preferences;
    private WalkSession session = new();
    private IPad? pad;
    private PadCandidate? candidate;
    private PadPicker? picker;
    private CancellationTokenSource? scanCancellation;
    private int target = 100;
    private int? speed;
    private DateTimeOffset? speedAt, lastPoll, countdownTo, commandStartAt, stopSentAt, stopRequestedAt;
    private CancellationTokenSource? movement;
    private bool connectBusy, pollBusy, startBusy, stopBusy, finishing, finishAfterStop, speedBusy, exiting;
    private string? notice;
    private DateTimeOffset? noticeUntil;

    public TrayController(bool demo, string? testRoot = null, Func<CancellationToken, Task<WalkingPadRelease?>>? updateQuery = null)
    {
        this.demo = demo;
        this.updateQuery = updateQuery ?? (demo ? null : token => GitHubUpdates.CheckAsync(Repository, currentVersion, token));
        root = testRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            demo ? "WalkingPadController-Demo" : "WalkingPadController");
        preferences = Preferences.Load(root);
        dashboard.TargetMonitor = preferences.Monitor;
        dashboard.TargetOffset = preferences.Offset;
        dashboard.PlacementChanged += () => SetPlacement(dashboard.TargetMonitor, dashboard.TargetOffset);
        tray = new NotifyIcon { Icon = Art.TrayIcon, Text = "WalkingPad", Visible = true, ContextMenuStrip = menu };
        menu.Items.Add("Ouvrir les commandes", null, (_, _) => Open());
        menu.Items.Add("Choisir un tapis…", null, async (_, _) => await SelectPadAsync());
        var pin = new ToolStripMenuItem("Affichage épinglé") { DropDown = new TrayMenu() };
        AddPinOptions(pin.DropDownItems);
        pin.DropDownOpening += (_, _) => CheckPinOptions(pin.DropDownItems);
        menu.Items.Add(pin);
        AddPinOptions(pinMenu.Items);
        pinMenu.Opening += (_, _) => CheckPinOptions(pinMenu.Items);
        var screenItem = new ToolStripMenuItem("Envoyer vers un écran") { DropDown = monitors };
        menu.Items.Add(screenItem);
        menu.Opening += (_, _) => RefreshMonitors();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += ScreensChanged;
        menu.Items.Add("Réglages du tapis…", null, (_, _) => OpenPadPreferences());
        menu.Items.Add(CreateSpeedUnitsItem());
        menu.Items.Add("Objectif de séance…", null, (_, _) => OpenGoalPicker());
        menu.Items.Add("Ouvrir le dossier des séances", null, (_, _) => OpenSessions());
        menu.Items.Add("Enregistrer une séance interrompue…", null, async (_, _) => await SaveInterruptedAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Rechercher les mises à jour…", null, (_, _) => ShowUpdates(checkNow: true));
        var disconnect = menu.Items.Add("Déconnecter le tapis", null, async (_, _) => await DisconnectPadAsync());
        menu.Opening += (_, _) => disconnect.Enabled = pad is not null && !connectBusy;
        menu.Items.Add("Quitter", null, async (_, _) => await QuitAsync());
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) TogglePanel(); };
        tray.BalloonTipClicked += (_, _) => ShowUpdates();
        dashboard.Primary += async () => await PrimaryAsync();
        dashboard.Finish += async () => await FinishAsync();
        dashboard.SpeedMenu += _ => OpenSpeedPicker();
        dashboard.GoalMenu += _ => OpenGoalPicker();
        dashboard.SpeedSelected += async value => await SetSpeedAsync(value);
        dashboard.GoalSelected += SetSessionGoal;
        dashboard.ClosePanel += HidePanel;
        dashboard.Expand += Open;
        dashboard.ScanAgain += async () => await ScanPadsAsync();
        dashboard.ChoosePad += async choice => await ConnectAsync(choice);
        dashboard.CancelPicker += ClosePicker;
        dashboard.OpenUpdates += () => ShowUpdates();
        dashboard.UpdateAction += async () => await UpdateActionAsync();
        dashboard.SaveSettings += SavePadPreferences;
        dashboard.CloseUpdates += HideUpdates;
        dashboard.Escape += async () =>
        {
            if (dashboard.SelectionOpen) dashboard.CloseSelection();
            else if (dashboard.SettingsOpen) dashboard.ClosePadSettings();
            else if (updatesVisible) HideUpdates();
            else if (picker is not null) ClosePicker();
            else if (IsStarting || speed > 0)
                await PrimaryAsync();
            else HidePanel();
        };
        dashboard.PinMenu += control => pinMenu.Show(control, new Point(0, control.Height));
        dashboard.FormClosing += (_, e) =>
        {
            if (exiting || e.CloseReason == CloseReason.WindowsShutDown) return;
            e.Cancel = true;
            HidePanel();
        };
        timer.Tick += (_, _) => Pump();
        if (demo)
        {
            pad = new DemoPad();
            _ = pad.PollAsync();
        }
        Open();
        timer.Start();
    }

    private bool HasFreshSpeed => speedAt is { } sample && DateTimeOffset.UtcNow - sample < TimeSpan.FromSeconds(4);
    private bool TargetPermitted => pad?.Limits is { } limits && (preferences.Ceiling is null || preferences.Ceiling >= limits.Min);
    private bool CanStart => pad?.CanMove == true && HasFreshSpeed && speed == 0 && !stopBusy &&
        stopRequestedAt is null && stopSentAt is null && commandStartAt is null && !startBusy && !finishing && !speedBusy &&
        TargetPermitted && !GoalDataUnavailable;
    private bool IsStarting => countdownTo is not null || commandStartAt is not null || startBusy;

    private void Pump()
    {
        if (exiting) return;
        var now = DateTimeOffset.UtcNow;
        if (pad is { } current)
        {
            while (current.TryRead(out var reading)) Accept(reading, now);
            ConfirmStop();
            if (!pollBusy && (lastPoll is null || now - lastPoll >= TimeSpan.FromMilliseconds(850)))
                _ = PollAsync(current, now);
        }
        if (countdownTo is { } time && now >= time)
        {
            countdownTo = null;
            if (CanStart && movement is { } move)
                _ = IssueStartAsync(move.Token);
            else Notice("Démarrage annulé : état du tapis inconnu.");
        }
        if (commandStartAt is { } command && now - command > TimeSpan.FromSeconds(9))
        {
            commandStartAt = null;
            movement?.Cancel();
            Notice("Démarrage non confirmé.");
        }
        if (stopRequestedAt is { } stop && now - stop > TimeSpan.FromSeconds(9))
        {
            stopRequestedAt = null;
            stopSentAt = null;
            finishAfterStop = false;
            Notice("Arrêt non confirmé : utilise la télécommande.");
        }
        CheckSessionGoal();
        if (now >= noticeUntil) notice = null;
        TickUpdates(now);
        Draw(now);
    }

    private void Accept(PadReading reading, DateTimeOffset now)
    {
        if (now - reading.ReceivedAt > TimeSpan.FromSeconds(4)) return;
        var data = reading.Sample;
        if (speedAt is { } past)
        {
            if (reading.ReceivedAt < past) return;
            if (reading.ReceivedAt - past > TimeSpan.FromSeconds(4))
            {
                session.BreakLink();
                speedAt = null;
                if (countdownTo is not null)
                {
                    countdownTo = null;
                    movement?.Cancel();
                    Notice("Démarrage annulé : télémétrie interrompue.");
                }
            }
        }
        stepsReported |= data.Steps.HasValue;
        metresReported |= data.Metres.HasValue;
        energyReported |= data.Kcal.HasValue;
        session.Observe(data, reading.ReceivedAt);
        if (session.StartedAt is not null && sessionDevice is null && pad is { } source)
            sessionDevice = (source.Name, source.Family);
        if (data.Speed is not int reported) return;

        if (speed > 0 && reported == 0 && pad?.Limits is { } limits)
            target = FitSpeed(limits, speed.Value);
        speed = reported;
        speedAt = reading.ReceivedAt;

        if (reported > 0)
        {
            commandStartAt = null;
            if (countdownTo is not null)
            {
                countdownTo = null;
                movement?.Cancel();
            }
        }
    }

    private void ConfirmStop()
    {
        if (HasFreshSpeed && speed == 0 && stopSentAt is { } commanded && speedAt >= commanded)
        {
            stopRequestedAt = null;
            stopSentAt = null;
            notice = null;
            if (finishAfterStop) _ = SaveAsync();
        }
    }

    private async Task PollAsync(IPad current, DateTimeOffset now)
    {
        pollBusy = true;
        lastPoll = now;
        try { await current.PollAsync(); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (pad == current && !HasFreshSpeed && !IsStarting && !stopBusy) Notice("Pas de télémétrie Bluetooth.", 2);
        }
        finally { pollBusy = false; }
    }

    private async Task PrimaryAsync()
    {
        if (connectBusy || finishing) return;
        if (countdownTo is not null)
        {
            countdownTo = null;
            movement?.Cancel();
            Draw(DateTimeOffset.UtcNow);
            return;
        }
        if (pad is null || !HasFreshSpeed && speed is not > 0 && !IsStarting)
        {
            if (candidate is { } preferred) await ConnectAsync(preferred);
            else await SelectPadAsync();
            return;
        }
        if (speed > 0 || IsStarting || stopRequestedAt is not null)
        {
            await StopAsync(finish: false);
            return;
        }
        if (CanStart)
        {
            movement?.Dispose();
            movement = new CancellationTokenSource();
            Notice(null);
            if (pad?.Family == PadFamily.Classic)
                await IssueStartAsync(movement.Token);
            else
            {
                countdownTo = DateTimeOffset.UtcNow.AddSeconds(3);
                Draw(DateTimeOffset.UtcNow);
            }
        }
    }

    private async Task IssueStartAsync(CancellationToken token)
    {
        if (pad is not { } current || !CanStart) return;
        commandStartAt = DateTimeOffset.UtcNow;
        startBusy = true;
        try { await current.StartAsync(target, token); }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (pad == current)
            {
                commandStartAt = null;
                Notice(e.Message);
            }
        }
        finally { startBusy = false; }
    }

    private async Task StopAsync(bool finish)
    {
        if (stopBusy || stopRequestedAt is not null)
        {
            finishAfterStop |= finish;
            return;
        }
        if (pad is not { CanStop: true } current)
        {
            if (pad?.CanStop == false) Notice("Arrête le tapis avec sa télécommande.");
            return;
        }
        countdownTo = null;
        commandStartAt = null;
        movement?.Cancel();
        stopBusy = true;
        stopRequestedAt = DateTimeOffset.UtcNow;
        stopSentAt = null;
        finishAfterStop = finish;
        try
        {
            await current.StopAsync(!finish);
            if (pad == current)
            {
                stopSentAt = DateTimeOffset.UtcNow;
                stopRequestedAt = stopSentAt;
            }
        }
        catch (Exception e)
        {
            stopRequestedAt = null;
            finishAfterStop = false;
            Notice("Arrêt non confirmé. Utilise la télécommande.");
            ShowMessage(e.Message, "Ordre d’arrêt non acquitté", MessageBoxIcon.Warning);
        }
        finally { stopBusy = false; }
    }

    private bool CanSetSpeed => pad is { CanMove: true, Limits: not null } &&
        HasFreshSpeed && !speedBusy && !IsStarting && !stopBusy && stopRequestedAt is null &&
        !finishing && !connectBusy && TargetPermitted;

    private async Task SetSpeedAsync(int next)
    {
        if (pad is not { Limits: { } limits } current || !CanSetSpeed || !EffectiveLimits(limits).Accepts(next)) return;
        if (speed is 0 || speed == next)
        {
            target = next;
            Draw(DateTimeOffset.UtcNow);
            return;
        }
        speedBusy = true;
        movement?.Dispose();
        movement = new CancellationTokenSource();
        try
        {
            await current.SetSpeedAsync(next, movement.Token);
            if (pad == current && !movement.IsCancellationRequested) target = next;
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Notice(e.Message); }
        finally { speedBusy = false; }
    }

    private async Task FinishAsync()
    {
        if (session.StartedAt is null || finishing) return;
        if (pad is null && stoppedAtDisconnect ||
            HasFreshSpeed && speed == 0 && !IsStarting && !speedBusy && !stopBusy &&
            stopRequestedAt is null && stopSentAt is null) await SaveAsync();
        else await StopAsync(finish: true);
    }

    private async Task SaveAsync()
    {
        if (sessionDevice is not { } source || session.StartedAt is null || finishing) return;
        finishing = true;
        finishAfterStop = false;
        try
        {
            await session.SaveAsync(SessionDirectory, source.Name, source.Family, preferences.Weight);
            session = new WalkSession();
            sessionDevice = null;
            Notice("Séance enregistrée sur ce PC.");
        }
        catch (Exception e) { ShowMessage(e.Message, "Séance à enregistrer", MessageBoxIcon.Warning); }
        finally { finishing = false; }
    }

    private async Task SaveInterruptedAsync()
    {
        if (session.StartedAt is null || HasFreshSpeed || finishing || IsStarting || stopBusy) return;
        if (MessageBox.Show("Vérifie que la bande est arrêtée avec la télécommande avant d’enregistrer la séance.",
            "Séance interrompue", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        if (HasFreshSpeed && speed > 0 || IsStarting || stopBusy || speedBusy)
        {
            Notice("Le tapis est en marche : arrête-le avant d’enregistrer.");
            return;
        }
        session.BreakLink();
        await SaveAsync();
        speed = null;
        speedAt = null;
    }

    private async Task SelectPadAsync()
    {
        if (connectBusy || IsStarting || stopBusy || finishing) return;
        if (HasFreshSpeed && speed > 0)
        {
            Notice("Arrête le tapis avant de changer d’appareil.");
            return;
        }
        Open();
        if (picker is null) await ScanPadsAsync();
    }

    private void SetPicker(PadPicker? next)
    {
        if (next is not null) dashboard.CloseSelection();
        if (next is not null) dashboard.ClosePadSettings();
        if (next is not null && updatesVisible) HideUpdates();
        picker = next;
        dashboard.UpdatePicker(next);
    }

    private void ClosePicker()
    {
        if (picker is null || connectBusy) return;
        scanCancellation?.Cancel();
        SetPicker(null);
        Draw(DateTimeOffset.UtcNow);
    }

    private async Task ScanPadsAsync()
    {
        if (connectBusy || picker?.Scanning == true) return;
        using var cancellation = new CancellationTokenSource();
        scanCancellation = cancellation;
        SetPicker(new([], "Allume ton tapis et rapproche-le du PC.", Scanning: true));
        try
        {
            IReadOnlyList<PadCandidate> found = demo
                ? [new(1, Windows.Devices.Bluetooth.BluetoothAddressType.Public, "WalkingPad P1", "WalkingPad classique", -45)]
                : await PadConnection.ScanAsync(cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            SetPicker(new(found, found.Count == 0 ? "Ferme Belt Control et KS Fit, puis relance la recherche."
                : "Choisis ton tapis dans la liste."));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (!cancellation.IsCancellationRequested) SetPicker(new([], e.Message));
        }
        finally
        {
            if (ReferenceEquals(scanCancellation, cancellation)) scanCancellation = null;
        }
    }

    private async Task ConnectAsync(PadCandidate choice)
    {
        if (connectBusy || IsStarting || stopBusy || speedBusy) return;
        if (HasFreshSpeed && speed > 0)
        {
            if (picker is { } view) SetPicker(view with { Hint = "Arrête le tapis avant de changer d’appareil." });
            else Notice("Arrête le tapis avant de changer d’appareil.");
            return;
        }
        if (session.StartedAt is not null && candidate?.Address != choice.Address)
        {
            if (picker is { } view) SetPicker(view with { Hint = "Termine la séance avant de changer de tapis." });
            else Notice("Termine la séance avant de changer de tapis.");
            return;
        }
        var choices = picker?.Results ?? [choice];
        connectBusy = true;
        SetPicker(new(choices, $"Connexion à {choice.Name}…", Connecting: true));
        Notice(null);
        candidate = choice;
        movement?.Cancel();
        IPad? pending = null;
        try
        {
            if (pad is { } old)
            {
                pad = null;
                session.BreakLink();
                await old.DisposeAsync();
            }
            speed = null;
            speedAt = null;
            stepsReported = false;
            metresReported = false;
            energyReported = false;
            stoppedAtDisconnect = false;
            stopRequestedAt = stopSentAt = lastPoll = null;
            finishAfterStop = false;
            Draw(DateTimeOffset.UtcNow);
            pending = demo ? new DemoPad() : await PadConnection.ConnectAsync(choice);
            PadReading? first = pending.Family == PadFamily.Classic ? await ReadStartupStatusAsync(pending) : null;
            if (exiting) return;
            pad = pending;
            pending = null;
            if (pad.Limits is { } limits) target = FitSpeed(limits, target);
            if (first is { } data) Accept(data, DateTimeOffset.UtcNow);
            SetPicker(null);
        }
        catch (Exception e)
        {
            SetPicker(new(choices, e.Message));
        }
        finally
        {
            if (pending is not null) await pending.DisposeAsync();
            connectBusy = false;
            Draw(DateTimeOffset.UtcNow);
        }
    }

    private static async Task<PadReading> ReadStartupStatusAsync(IPad connected)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            await connected.PollAsync();
            for (int tick = 0; tick < 5; tick++)
            {
                if (connected.TryRead(out var reading) && reading.Sample.Speed is not null) return reading;
                await Task.Delay(120);
            }
        }
        throw new TimeoutException("Le tapis ne transmet pas ses mesures. Ferme Belt Control et KS Fit, puis réessaie.");
    }

    private void Draw(DateTimeOffset now)
    {
        string status = notice ?? (connectBusy ? "Connexion…" : countdownTo is { } until
            ? $"Démarrage dans {Math.Max(1, Math.Ceiling((until - now).TotalSeconds)):0} s"
            : pad is null ? "Aucun tapis connecté"
            : stopRequestedAt is not null ? "Vérification de l’arrêt…"
            : commandStartAt is not null ? "Démarrage demandé…"
            : !HasFreshSpeed ? speed > 0 ? "État inconnu : télécommande" : "En attente de télémétrie"
            : !pad.CanMove && !pad.CanStop ? "Mesures seules"
            : pad.Limits is not null && !TargetPermitted ? "Plafond inférieur au minimum"
            : GoalDataUnavailable ? "Mesure indisponible pour l’objectif"
            : GoalReached && speed > 0 && (!pad.CanStop || goalHandledFor == session.Id) ? "Objectif atteint · arrêt manuel"
            : speed > 0 ? "En marche"
            : session.StartedAt is not null ? "En pause"
            : "Prêt à démarrer");
        bool stopAvailable = pad?.CanStop == true;
        string action = countdownTo is not null ? "Annuler" : startBusy || commandStartAt is not null || stopRequestedAt is not null || speed > 0
            ? (HasFreshSpeed && speed > 0 ? "Pause" : "Arrêter")
            : pad is null ? candidate is null ? "Connecter" : "Reconnecter"
            : !HasFreshSpeed ? "Reconnecter"
            : session.StartedAt is not null ? "Reprendre" : "Démarrer";
        bool enabled = !connectBusy && !finishing && (countdownTo is not null ||
            canConnect() || CanStart || !stopBusy && stopAvailable && (speed > 0 || IsStarting));
        dashboard.UpdateState(new(
            pad?.Name ?? candidate?.Name ?? "WalkingPad", status, HasFreshSpeed ? speed : null,
            target, session.Steps, session.ActiveTime, session.Metres,
            session.EstimatedKcal(preferences.Weight), session.Kcal is not null,
            CanSetSpeed,
            enabled, action, session.StartedAt is not null && !finishing && !IsStarting && !stopBusy,
            preferences.Pinned is not null, preferences.Unit, preferences.Goal?.Label ?? "Objectif",
            session.StartedAt is not null ? preferences.Goal?.ActiveSecondsRemaining(session.ActiveTime) : null));

        bool canConnect() => !demo && (pad is null || !HasFreshSpeed && speed is not > 0 && !IsStarting);
    }

    private int FitSpeed(SpeedRange limits, int speed) => EffectiveLimits(limits).Fit(speed);

    private SpeedRange EffectiveLimits(SpeedRange limits)
    {
        int max = Math.Clamp(preferences.Ceiling ?? limits.Max, limits.Min, limits.Max);
        max = limits.Min + (max - limits.Min) / limits.Step * limits.Step;
        return limits with { Max = max };
    }

    private void Notice(string? message, int seconds = 9)
    {
        notice = message;
        noticeUntil = DateTimeOffset.UtcNow.AddSeconds(seconds);
    }

    private void TogglePanel()
    {
        if (dashboard.Visible && dashboard.Mode == PanelMode.Full) HidePanel();
        else Open();
    }

    private void Open()
    {
        dashboard.SetMode(PanelMode.Full, reposition: true);
        dashboard.Show();
        dashboard.Activate();
        Draw(DateTimeOffset.UtcNow);
    }

    private void HidePanel()
    {
        dashboard.CloseSelection();
        dashboard.ClosePadSettings();
        HideUpdates();
        ClosePicker();
        if (preferences.Pinned is PanelMode pinned)
        {
            dashboard.SetMode(pinned, reposition: true);
            dashboard.Show();
        }
        else dashboard.Hide();
    }

    private void AddPinOptions(ToolStripItemCollection items)
    {
        items.Add("Épingler le bandeau", null, (_, _) => SetPin(PanelMode.Strip)).Tag = PanelMode.Strip;
        items.Add("Épingler le mini-widget", null, (_, _) => SetPin(PanelMode.Widget)).Tag = PanelMode.Widget;
        items.Add("Désépingler", null, (_, _) => SetPin(null));
    }

    private void CheckPinOptions(ToolStripItemCollection items)
    {
        foreach (ToolStripMenuItem item in items.OfType<ToolStripMenuItem>())
            item.Checked = Equals(item.Tag, preferences.Pinned);
    }

    private void SetPin(PanelMode? mode)
    {
        preferences = preferences with { Pinned = mode };
        SavePreferences();
        if (mode is not null || dashboard.Mode != PanelMode.Full) HidePanel();
        else Draw(DateTimeOffset.UtcNow);
    }

    private void RefreshMonitors()
    {
        while (monitors.Items.Count > 0) monitors.Items[0].Dispose();
        var screens = Screen.AllScreens.OrderByDescending(s => s.Primary)
            .ThenBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToArray();
        for (int i = 0; i < screens.Length; i++)
        {
            var screen = screens[i];
            string orientation = screen.Bounds.Height > screen.Bounds.Width ? " · vertical" : "";
            string label = screen.Primary ? "Écran principal" : $"Écran {i + 1}{orientation}";
            var item = new ToolStripMenuItem($"{label} · {screen.Bounds.Width} × {screen.Bounds.Height}")
            {
                Checked = screen.DeviceName == preferences.Monitor
            };
            item.Click += (_, _) =>
            {
                SetPlacement(screen.DeviceName, preferences.Monitor == screen.DeviceName ? preferences.Offset : null);
                if (!dashboard.Visible) Open();
                else dashboard.SetMode(dashboard.Mode, reposition: true);
            };
            monitors.Items.Add(item);
        }
    }

    private void SetPlacement(string? monitor, PanelOffset? offset)
    {
        if (preferences.Monitor == monitor && preferences.Offset == offset) return;
        preferences = preferences with { Monitor = monitor, Offset = offset };
        dashboard.TargetMonitor = monitor;
        dashboard.TargetOffset = offset;
        SavePreferences();
    }

    private void ScreensChanged(object? sender, EventArgs e)
    {
        if (dashboard.IsHandleCreated && !dashboard.IsDisposed)
            dashboard.BeginInvoke(() =>
            {
                if (dashboard.Visible) dashboard.SetMode(dashboard.Mode, reposition: true);
            });
    }

    private void OpenPadPreferences()
    {
        if (connectBusy) return;
        ClosePicker();
        HideUpdates();
        dashboard.CloseSelection();
        Open();
        var unit = preferences.Unit;
        string range = pad?.Limits is { } reported
            ? $"Plage du profil : {SpeedUnits.Format(reported.Min, unit)} à {SpeedUnits.Format(reported.Max, unit)} {SpeedUnits.Label(unit)}."
            : "Plage du tapis : inconnue.";
        dashboard.BeginPadSettings(preferences.Weight?.ToString("0.##", CultureInfo.CurrentCulture) ?? "",
            preferences.Ceiling is { } ceiling ? SpeedUnits.Format(ceiling, unit) : "", range, unit);
    }

    private void SavePadPreferences()
    {
        if (!dashboard.SettingsOpen) return;
        var unit = dashboard.SettingsUnit;
        if (!TrySetting(dashboard.WeightInput, 350, out decimal weight) ||
            !TrySetting(dashboard.SpeedInput, SpeedUnits.DisplayValue(3000, unit), out decimal limit) ||
            limit * 100 != decimal.Truncate(limit * 100))
        {
            dashboard.ShowSettingsError($"Poids de 0 à 350 kg, plafond de 0 à {SpeedUnits.Format(3000, unit)} {SpeedUnits.Label(unit)}.");
            return;
        }
        // A rounded mph label must not move an existing cap when the user saves another field.
        int ceiling = preferences.Ceiling is { } previous && limit == SpeedUnits.DisplayValue(previous, unit)
            ? previous : Math.Min(3000, (int)decimal.Floor(SpeedUnits.ToCentiKmh(limit, unit)));
        if (pad?.Limits is { } currentLimits && ceiling > 0 && ceiling < currentLimits.Min)
        {
            dashboard.ShowSettingsError($"Le plafond doit être d’au moins {SpeedUnits.Format(currentLimits.Min, unit)} {SpeedUnits.Label(unit)} pour ce tapis.");
            return;
        }
        var changed = preferences with { Weight = weight > 0 ? weight : null,
            Ceiling = ceiling > 0 ? ceiling : null };
        try { changed.Save(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            dashboard.ShowSettingsError("Impossible d’enregistrer les réglages sur ce PC.");
            return;
        }
        preferences = changed;
        if (pad?.Limits is { } limits) target = FitSpeed(limits, target);
        dashboard.ClosePadSettings();
        Draw(DateTimeOffset.UtcNow);
    }

    private static bool TrySetting(string text, decimal max, out decimal value)
    {
        text = text.Trim();
        value = 0;
        return text.Length == 0 || decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value) && value >= 0 && value <= max;
    }

    private void SavePreferences()
    {
        try { preferences.Save(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Notice("Impossible d’enregistrer les réglages."); }
    }

    private string SessionDirectory => Path.Combine(root, demo ? "simulation" : "seances");

    private void OpenSessions()
    {
        try
        {
            Directory.CreateDirectory(SessionDirectory);
            Process.Start(new ProcessStartInfo(SessionDirectory) { UseShellExecute = true });
        }
        catch (Exception e) { ShowMessage(e.Message, "Dossier des séances", MessageBoxIcon.Warning); }
    }

    private static void ShowMessage(string text, string title, MessageBoxIcon icon) =>
        MessageBox.Show(text, title, MessageBoxButtons.OK, icon);

    private async Task QuitAsync()
    {
        if (exiting || connectBusy || stopBusy || finishing || speedBusy) return;
        if (speed > 0 || IsStarting || stopRequestedAt is not null)
        {
            Notice("Arrête le tapis avant de quitter.");
            Open();
            return;
        }
        if (session.StartedAt is not null)
        {
            Notice("Termine d’abord la séance en cours.");
            Open();
            return;
        }
        exiting = true;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= ScreensChanged;
        updatesLifetime.Cancel();
        scanCancellation?.Cancel();
        timer.Stop();
        movement?.Cancel();
        if (pad is { } current) await current.DisposeAsync();
        movement?.Dispose();
        tray.Visible = false;
        tray.Dispose();
        timer.Dispose();
        pinMenu.Dispose();
        menu.Dispose();
        dashboard.Dispose();
        ExitThread();
    }

    internal async Task SimulateUiAsync(Func<int> updateChecks)
    {
        SelfTest.CheckTrayStyle(dashboard.Handle);
        nint dashboardWindow = dashboard.Handle;
        OpenPadPreferences();
        if (!dashboard.SettingsOpen || dashboard.Handle != dashboardWindow ||
            dashboard.Controls["weightPreference"] is not TextBox { Visible: true } weightField ||
            dashboard.Controls["speedPreference"] is not TextBox { Visible: true } speedField)
            throw new InvalidOperationException("Les réglages doivent rester dans le panneau.");
        speedField.Text = "31";
        Click("saveSettings");
        if (!dashboard.SettingsOpen) throw new InvalidOperationException("Un plafond invalide a été enregistré.");
        weightField.Text = "100";
        speedField.Text = "3,5";
        Click("saveSettings");
        if (dashboard.SettingsOpen || Preferences.Load(root) is not { Weight: 100, Ceiling: 350 })
            throw new InvalidOperationException("Les réglages intégrés n’ont pas été enregistrés.");
        OpenPadPreferences();
        speedField.Text = "0";
        Click("saveSettings");
        if (dashboard.SettingsOpen || Preferences.Load(root).Ceiling is not null)
            throw new InvalidOperationException("Le plafond personnel doit pouvoir être désactivé.");
        menu.Show(dashboard, new Point(5, 6));
        if (menu.Items.Count == 0 || !menu.Visible || !SystemInformation.HighContrast &&
            (menu.Region is null || menu.Region.IsVisible(0, 0) || !menu.Region.IsVisible(14, 14)))
            throw new InvalidOperationException("Menu contextuel WalkingPad invalide.");
        menu.Items[0].Select();
        using (var preview = new Bitmap(menu.Width, menu.Height))
        {
            menu.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size));
            Directory.CreateDirectory(root);
            preview.Save(Path.Combine(root, "menu.png"));
        }
        menu.Close();
        int checksBefore = updateChecks();
        var updates = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "Rechercher les mises à jour…");
        updates.PerformClick();
        updates.PerformClick();
        if (updateChecks() != checksBefore + 2)
            throw new InvalidOperationException("Rechercher les mises à jour doit vérifier même si un résultat est déjà affiché.");
        HideUpdates();
        var secondary = Screen.AllScreens.FirstOrDefault(s => !s.Primary);
        if (secondary is not null)
        {
            RefreshMonitors();
            var choice = monitors.Items.OfType<ToolStripMenuItem>().Skip(1).First();
            choice.PerformClick();
            if (preferences.Monitor != secondary.DeviceName ||
                dashboard.Left < secondary.WorkingArea.Left || dashboard.Right > secondary.WorkingArea.Right)
                throw new InvalidOperationException("Le panneau n’a pas rejoint l’écran secondaire.");
        }
        await SelectPadAsync();
        if (picker?.Results.Count != 1 || dashboard.Controls["devices"] is not ListBox { Visible: true })
            throw new InvalidOperationException("La sélection Bluetooth doit apparaître dans le panneau.");
        Click("selectPad");
        await WaitFor(() => picker is null, "selection returns to the dashboard");
        await WaitFor(() => HasFreshSpeed && speed == 0, "initial telemetry");
        pad = new DemoPad(PadFamily.Ftms);
        Click("primary");
        await WaitFor(() => countdownTo is not null, "countdown visible");
        Click("primary");
        await Task.Delay(3200);
        if (speed != 0 || session.StartedAt is not null)
            throw new InvalidOperationException("Annuler a démarré la séance.");

        var classic = new DemoPad(PadFamily.Classic);
        pad = classic;
        Click("speed");
        Click("wheelPreset1");
        if (speed != 0 || target != 200 || classic.SpeedWriteCount != 0)
            throw new InvalidOperationException("Choisir une vitesse à l’arrêt doit seulement changer la consigne.");
        Click("primary");
        if (countdownTo is not null)
            throw new InvalidOperationException("Le WalkingPad classique doit faire son propre décompte.");
        await WaitFor(() => speed == 200, "walking started at selected speed");
        Guid id = session.Id;
        if (pad is not DemoPad simulated) throw new InvalidOperationException("Simulation absente.");
        await simulated.SetSpeedAsync(150, CancellationToken.None);
        await WaitFor(() => speed == 150 && session.Steps > 0, "separate live speed");
        Click("speed");
        if (!dashboard.SelectionOpen || dashboard.Controls["selectionWheel"] is not ValueWheel { Visible: true } wheel)
            throw new InvalidOperationException("Le menu de vitesse doit être accessible depuis Vitesse réelle.");
        Snapshot("speed-wheel.png");
        int writes = simulated.SpeedWriteCount;
        Click("wheelPreset2");
        await WaitFor(() => speed == 250 && target == 250 && !speedBusy, "preset changes speed directly");
        if (dashboard.SelectionOpen || simulated.SpeedWriteCount != writes + 1)
            throw new InvalidOperationException("Un seul clic doit fermer le menu et écrire la consigne une seule fois.");

        Click("speed");
        SelfTest.PostTestWheel(wheel, -240);
        SelfTest.PostTestKey(wheel.Handle, Keys.Down);
        SelfTest.PostTestWheel(wheel, 120);
        await WaitFor(() => speed == 270 && target == 270 && !speedBusy, "speed wheel settles at new value");
        SelfTest.PostTestWheel(wheel, -120);
        SelfTest.PostTestKey(wheel.Handle, Keys.Escape);
        await WaitFor(() => !dashboard.SelectionOpen, "escape closes the speed picker");
        await Task.Delay(250);
        if (speed != 270 || simulated.SpeedWriteCount != writes + 2)
            throw new InvalidOperationException("Un défilement annulé ne doit ni modifier la vitesse ni arrêter la bande.");

        var input = OpenCustomSpeed();
        await WaitFor(() => input.Focused, "custom input receives keyboard focus");
        input.Text = "2,6";
        SelfTest.PostTestKey(input.Handle, Keys.Escape);
        await WaitFor(() => !dashboard.SelectionOpen, "escape cancels exact speed entry");
        if (speed != 270 || target != 270 || simulated.SpeedWriteCount != writes + 2)
            throw new InvalidOperationException("Échap dans la saisie ne doit rien appliquer ni arrêter la bande.");

        input = OpenCustomSpeed();
        await WaitFor(() => input.Focused, "custom input receives focus again");
        input.Text = "2,35";
        SelfTest.PostTestKey(input.Handle, Keys.Enter);
        await WaitFor(() => input.AccessibleDescription?.Contains("pas de") == true, "unsupported increment displays validation");
        if (!input.Visible || target != 270 || simulated.SpeedWriteCount != writes + 2)
            throw new InvalidOperationException("Une vitesse incompatible doit laisser la saisie ouverte.");

        input.Text = "2,3";
        SelfTest.PostTestKey(input.Handle, Keys.Enter);
        await WaitFor(() => speed == 230 && target == 230 && !speedBusy, "custom value changes speed directly");
        if (dashboard.SelectionOpen || simulated.SpeedWriteCount != writes + 3)
            throw new InvalidOperationException("Entrée doit fermer le menu et écrire la vitesse précise une seule fois.");
        var units = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "Unité de vitesse");
        units.DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Text == "mph").PerformClick();
        if (Preferences.Load(root).Unit != SpeedUnit.MilesPerHour || speed != 230 ||
            simulated.SpeedWriteCount != writes + 3 || !dashboard.AccessibleDescription!.Contains("1,43 mph"))
            throw new InvalidOperationException("Changer l’unité doit convertir l’affichage sans écrire de vitesse.");

        Click("goal");
        Click("wheelTabActiveMinutes");
        Click("wheelConfirm");
        var activeGoal = new SessionGoal(GoalKind.ActiveMinutes, 30);
        var goalButton = dashboard.Controls["goal"]!;
        string? remaining = goalButton.AccessibleName;
        if (preferences.Goal != activeGoal || remaining?.Contains("Temps actif restant") != true)
            throw new InvalidOperationException("Le bouton d’objectif doit afficher le temps restant pendant la séance.");
        await WaitFor(() => goalButton.AccessibleName != remaining, "active walking advances the goal countdown");

        var disconnect = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "Déconnecter le tapis");
        disconnect.PerformClick();
        if (pad != simulated || simulated.StopWriteCount != 0)
            throw new InvalidOperationException("La déconnexion ne doit pas arrêter ni libérer un tapis en marche.");
        Click("primary");
        await WaitFor(() => speed == 0 && stopRequestedAt is null, "confirmed pause");
        var savedSteps = session.Steps;
        var savedTime = session.ActiveTime;
        remaining = goalButton.AccessibleName;
        await Task.Delay(1100);
        if (session.Steps != savedSteps || session.ActiveTime != savedTime || goalButton.AccessibleName != remaining)
            throw new InvalidOperationException("Le cumul ou le temps restant a changé pendant la pause.");

        SetPin(PanelMode.Strip);
        if (dashboard.Mode != PanelMode.Strip || !dashboard.TopMost) throw new InvalidOperationException("Bandeau absent.");
        if (dashboard.AccessibleDescription?.Contains("Temps actif restant") != true)
            throw new InvalidOperationException("Le temps restant doit rester accessible dans le bandeau.");
        SelfTest.CheckTrayStyle(dashboard.Handle);
        var compactScreen = Screen.FromRectangle(dashboard.Bounds);
        var compactArea = compactScreen.WorkingArea;
        // Put the strip near the bottom edge so the expanded dashboard must move upward.
        dashboard.Location = new(compactArea.Left + 62, compactArea.Bottom - dashboard.Height - 26);
        dashboard.RememberCompactPosition();
        Point compactLocation = dashboard.Location;
        PanelOffset? savedOffset = preferences.Offset;
        Click("expand");
        if (dashboard.Mode != PanelMode.Full) throw new InvalidOperationException("Panneau non ouvert.");
        if (dashboard.Left != compactLocation.X || dashboard.Top >= compactLocation.Y ||
            dashboard.Bottom > compactArea.Bottom)
            throw new InvalidOperationException("Le panneau n’a pas gardé l’ancre du bandeau en s’agrandissant.");
        Click("close");
        if (dashboard.Mode != PanelMode.Strip || dashboard.Location != compactLocation ||
            savedOffset is null || Preferences.Load(root).Offset != savedOffset)
            throw new InvalidOperationException("La position du bandeau a été perdue au repli ou à l’enregistrement.");
        SetPin(PanelMode.Widget);
        if (dashboard.Mode != PanelMode.Widget || !dashboard.TopMost) throw new InvalidOperationException("Mini-widget absent.");
        SelfTest.CheckTrayStyle(dashboard.Handle);
        Click("expand");
        Click("primary");
        await WaitFor(() => speed > 0 && session.Steps > savedSteps, "resume preserves counters");
        await WaitFor(() => goalButton.AccessibleName != remaining, "goal countdown resumes with active walking");
        if (session.Id != id) throw new InvalidOperationException("La reprise a créé une autre séance.");
        Click("goal");
        Click("wheelTabActiveMinutes");
        if (!wheel.Focused || wheel.Value != 30)
            throw new InvalidOperationException("Changer d’onglet doit donner le focus à la molette.");
        SelfTest.PostTestWheel(wheel, -120);
        await WaitFor(() => wheel.Value == 40, "mouse wheel advances ten minutes");
        SelfTest.PostTestWheel(wheel, 120);
        await WaitFor(() => wheel.Value == 30, "mouse wheel goes back ten minutes");
        Snapshot("goal-wheel.png");
        if (preferences.Goal != activeGoal)
            throw new InvalidOperationException("Faire défiler un objectif ne doit pas le modifier.");
        Click("wheelTabKilocalories");
        Click("wheelTabDistanceMetres");
        Click("wheelTabSteps");
        Click("wheelCustom");
        if (dashboard.Controls["wheelSelectionInput"] is not TextBox { Visible: true } goalInput)
            throw new InvalidOperationException("La saisie de l’objectif doit rester dans le panneau.");
        goalInput.Text = ((session.Steps ?? 0) + 1).ToString(CultureInfo.InvariantCulture);
        Click("wheelEntryAccept");
        if (preferences.Goal != activeGoal)
            throw new InvalidOperationException("La saisie d’un objectif doit être confirmée.");
        simulated.HoldStopConfirmation = true;
        int stops = simulated.StopWriteCount;
        Click("wheelConfirm");
        await WaitFor(() => simulated.StopWriteCount == stops + 1, "goal sends one stop");
        await Task.Delay(1300);
        if (speed == 0 || session.Id != id || simulated.StopWriteCount != stops + 1 ||
            Directory.Exists(SessionDirectory) && Directory.GetFiles(SessionDirectory, "*.json").Length != 0)
            throw new InvalidOperationException("L’objectif doit attendre la mesure d’arrêt sans répéter la commande.");
        simulated.ReportStopped();
        await WaitFor(() => speed == 0 && session.Id != id, "goal confirms stop and saves");
        if (Directory.GetFiles(SessionDirectory, "*.json").Length != 1)
            throw new InvalidOperationException("Une seule séance doit être enregistrée.");
        disconnect.PerformClick();
        await WaitFor(() => pad is null && simulated.Disconnected, "tray disconnect releases Bluetooth");
        if (simulated.StopWriteCount != stops + 1)
            throw new InvalidOperationException("Déconnecter ne doit pas envoyer d’ordre d’arrêt.");
        await QuitAsync();
        return;

        void Click(string name)
        {
            if (dashboard.Controls[name] is not Button { Enabled: true } button)
                throw new InvalidOperationException($"Commande grisée ou absente : {name}");
            button.PerformClick();
        }

        void Snapshot(string fileName)
        {
            using var preview = new Bitmap(dashboard.Width, dashboard.Height);
            dashboard.DrawToBitmap(preview, new Rectangle(Point.Empty, preview.Size));
            preview.Save(Path.Combine(root, fileName));
        }

        TextBox OpenCustomSpeed()
        {
            Click("speed");
            Click("wheelCustom");
            if (dashboard.Controls["wheelSelectionInput"] is not TextBox { Visible: true } input)
                throw new InvalidOperationException("Autre vitesse doit ouvrir le champ de saisie.");
            return input;
        }

        static async Task WaitFor(Func<bool> condition, string operation)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!condition())
            {
                if (timeout.IsCancellationRequested) throw new TimeoutException(operation);
                await Task.Delay(100);
            }
        }
    }

    private sealed record Preferences(PanelMode? Pinned, decimal? Weight, int? Ceiling,
        string? Monitor = null, PanelOffset? Offset = null,
        SpeedUnit Unit = SpeedUnit.KilometresPerHour, SessionGoal? Goal = null)
    {
        public static Preferences Load(string root)
        {
            try
            {
                var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Path.Combine(root, "settings.json")));
                if (p is not null)
                    return new(p.Pinned is PanelMode.Strip or PanelMode.Widget ? p.Pinned : null,
                        p.Weight is > 0 and <= 350 ? p.Weight : null, p.Ceiling is > 0 and <= 3000 ? p.Ceiling : null,
                        p.Monitor,
                        p.Monitor is not null && p.Offset is { X: >= 0 and <= 100000, Y: >= 0 and <= 100000 } ? p.Offset : null,
                        Enum.IsDefined(p.Unit) ? p.Unit : SpeedUnit.KilometresPerHour,
                        p.Goal is { IsValid: true } ? p.Goal : null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            return new(null, null, null);
        }

        public void Save(string root)
        {
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "settings.json");
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, path, overwrite: true);
        }
    }
}
