using FilmExpiryChecker.Launching;
// Film Expiry Checker opened with one click. `FilmExpiryChecker.Launcher.exe` opens it; `--install` makes its
// Start menu and desktop shortcuts; anything after `--` goes to the app (another port or database, for
// trying it by hand without touching real data).
namespace FilmExpiryChecker.Launcher;

internal static class Program
{
    // Windows Forms and WebView2 need the main thread single-threaded for COM: WebView2 crashes without it.
    [STAThread]
    private static int Main(string[] args)
    {
        // Before any window: the taskbar groups this process's windows under the pinned shortcut.
        NativeMethods.SetCurrentProcessExplicitAppUserModelID(NativeMethods.AppId);
        var launcherArguments = args.TakeWhile(a => a != "--").ToList();
        var appArguments = args.SkipWhile(a => a != "--").Skip(1).ToList();
        // The app's own data folder (or the one given to it with --data): logs, browser profile and window place.
        var folder = Launch.DataFolder(appArguments, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var logs = Path.Combine(folder, "logs");
        Directory.CreateDirectory(logs);
        // No console in a WinExe: every step goes to a file, or "it didn't open" can't be diagnosed.
        var launcherLog = Path.Combine(logs, $"launcher-{DateTime.Now:yyyy-MM-dd}.log");
        void Log(string line) => File.AppendAllText(launcherLog, $"{DateTime.Now:HH:mm:ss} {line.TrimEnd()}{Environment.NewLine}");

        if (launcherArguments.Contains("--install"))
        {
            foreach (var made in Shortcuts.Make(Environment.ProcessPath!)) Log($"Shortcut made: {made}");
            return 0;
        }

        // Names of its own for any data folder but the usual one (#114), so a hand test with a scratch folder never
        // reaches the owner's own app, even one waiting in the notification area.
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string Named(string name) => Background.Scoped(name, folder, localAppData);

        // Once: clicked again while open (or waiting in the notification area), its window is brought forward.
        using var once = new Mutex(true, Named(@"Local\FilmExpiryChecker.Launcher"), out var first);
        using var bringForward = new EventWaitHandle(false, EventResetMode.AutoReset, Named(@"Local\FilmExpiryChecker.Launcher.Forward"));
        if (!first)
        {
            // Without this, Windows' foreground lock leaves the other window flashing in the taskbar.
            NativeMethods.AllowSetForegroundWindow(NativeMethods.AnyProcess);
            bringForward.Set();
            return 0;
        }

        // Start at sign-in (#114): only the owner's own Release launcher, with nothing passed to the app, is registered.
#if DEBUG
        string? signInCommand = null;
#else
        var signInCommand = Background.SignInCommand(Environment.ProcessPath!, appArguments);
#endif
        var signIn = new SignIn(signInCommand, Path.Combine(folder, "settings.json"), Log);
        signIn.Sync();

        ApplicationConfiguration.Initialize();
        // An error the launcher didn't foresee goes to its log, not a dialog: in the notification area a dialog would
        // sit unseen while the app runs with no way to quit it (#114).
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log($"Unexpected error, carried on: {e.Exception}");
        using var icon = new Icon(typeof(Program).Assembly.GetManifestResourceStream("app.ico")!);
        using var context = new Opening(Repository.Root(AppContext.BaseDirectory), appArguments, folder, logs, icon, bringForward,
            Named(@"Local\FilmExpiryChecker.Refresh"), launcherArguments.Contains(Background.Argument), signIn, Log);
        Application.Run(context);
        return 0;
    }
}

/// <summary>
/// Keeps the launcher's value under the user's Run key in step with the "Start when I sign in" setting (#114). Only
/// ever its own value, and nothing at all for a launcher that isn't the owner's own (no command).
/// </summary>
internal sealed class SignIn(string? command, string settingsFile, Action<string> log)
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public BackgroundChoice Choice() => Background.Read(File.Exists(settingsFile) ? TryRead() : null);

    private string? TryRead()
    {
        try
        {
            return File.ReadAllText(settingsFile);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Sync()
    {
        if (command is null) return;
        var wanted = Choice() is { KeepRunning: true, StartAtSignIn: true };
        try
        {
            using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (run is null) return;
            var current = run.GetValue(Background.RunValueName) as string;
            if (wanted && current != command)
            {
                run.SetValue(Background.RunValueName, command);
                log($"Set to start at sign-in: {command}");
            }
            else if (!wanted && current is not null)
            {
                run.DeleteValue(Background.RunValueName, throwOnMissingValue: false);
                log("No longer starts at sign-in.");
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log($"Couldn't change starting at sign-in: {e.Message}");
        }
    }
}

/// <summary>The repository the launcher was built in: the solution's folder, found from the launcher's own upwards.</summary>
internal static class Repository
{
    public static string? Root(string from)
    {
        for (var dir = new DirectoryInfo(from); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "FilmExpiryChecker.slnx"))) return dir.FullName;
        return null;
    }
}

/// <summary>
/// From the click to the window, and from closing it to the app stopped, or waiting in the notification area (#114).
/// The starting window shows each step; what's found decides what's done; the app is rebuilt if its code changed;
/// and when its window closes it's stopped, kept running in the notification area, or (if the launcher didn't start
/// it) left as it was.
/// </summary>
internal sealed class Opening : ApplicationContext
{
    /// <summary>Where the launcher has got to. Once open, the window can close to the notification area and open again.</summary>
    private enum Phase { Opening, Open, InTray, ClosingDown }

    private readonly StartingWindow _starting;
    private readonly TheApp? _app;
    private readonly string _folder;
    private readonly string _logs;
    private readonly Icon _icon;
    private readonly Action<string> _log;
    private readonly RegisteredWaitHandle _forward;
    private readonly EventWaitHandle _refresh;
    private readonly bool _background;
    private readonly SignIn _signIn;
    private Phase _phase = Phase.Opening;
    private AppWindow? _window;
    private NotifyIcon? _tray;
    private bool _started;
    private bool _wantWindow;
    private bool _toldAboutTray;

    public Opening(string? root, IReadOnlyList<string> appArguments, string folder, string logs, Icon icon, EventWaitHandle bringForward,
        string refreshEvent, bool background, SignIn signIn, Action<string> log)
    {
        (_folder, _logs, _icon, _log, _background, _signIn) = (folder, logs, icon, log, background, signIn);
        // Set from the notification area's "Refresh now"; the app, told its name, waits on it (no web address needed).
        _refresh = new EventWaitHandle(false, EventResetMode.AutoReset, refreshEvent);
        _starting = new StartingWindow(icon);
        _starting.FormClosing += async (_, e) =>
        {
            _log($"Starting window asked to close ({e.CloseReason}); phase {_phase}, started {_started}.");
            if (_phase == Phase.ClosingDown) return;
            // Once the app's window has opened, the starting window is only hidden, never closed: it's needed again
            // to show "Stopping…" (found by hand, #17: closing it then crashed the launcher at the app window's close).
            // (A close sent by another program, as Task Manager's End task does, comes as TaskManagerClosing; that's
            // hidden too, so only Windows shutting down closes it.) In the notification area it's the one form that
            // hears Windows shutting down, so then it stops the app.
            if (_phase is Phase.Open or Phase.InTray)
            {
                if (e.CloseReason is not CloseReason.WindowsShutDown)
                {
                    e.Cancel = true;
                    _starting.Hide();
                }
                else if (_phase == Phase.InTray)
                {
                    _phase = Phase.ClosingDown;
                    if (_tray is not null) _tray.Visible = false;
                    if (_app is not null) Task.Run(_app.StopAsync).Wait(TimeSpan.FromSeconds(20));
                }
                return;
            }
            _phase = Phase.ClosingDown;
            // Closed before the app was started (checking, or rebuilding): the opening stops there; nothing is
            // started (found by hand, #17: it went on to start the app with no window to close it from).
            if (!_started || _app is null) return;
            // Closed while the app it started is still starting: the app is stopped too, not left running with
            // no window (found in a trial: an orphaned app, and every later click opened onto it and never stopped it).
            e.Cancel = true;
            _starting.Step($"Stopping {Launch.AppName}…");
            await _app.StopAsync();
            _log("Stopped.");
            ExitThread();
        };
        _starting.FormClosed += (_, e) =>
        {
            _log($"Starting window closed ({e.CloseReason}).");
            if (_window is null) ExitThread();
        };
        _app = root is null ? null : new TheApp(root, appArguments, [$"--{AppSetting.RefreshEvent}", refreshEvent], log);
        // A second click, or the pinned icon clicked while the app waits in the notification area.
        _forward = ThreadPool.RegisterWaitForSingleObject(bringForward, (_, _) => _starting.BeginInvoke(() =>
        {
            switch (_phase)
            {
                case Phase.Open when _window is not null:
                    _window.BringForward();
                    break;
                case Phase.InTray:
                    ShowWindow();
                    break;
                case Phase.Opening when _background:
                    _wantWindow = true;   // starting at sign-in, and clicked: open the window once it's ready
                    break;
                case Phase.Opening:
                    _starting.Activate();
                    break;
            }
        }), null, -1, false);
        if (background)
        {
            // At sign-in: no starting window unless something goes wrong. Its handle is made so it can run the opening.
            _ = _starting.Handle;
            _starting.BeginInvoke(async () => await OpenAsync());
        }
        else
        {
            _starting.Shown += async (_, _) => await OpenAsync();
            _starting.Show();
        }
    }

    /// <summary>Why it can't go on, shown even when it started in the background.</summary>
    private void Stopped(string why)
    {
        _starting.Stopped(why);
        if (!_starting.Visible) _starting.Show();
    }

    private async Task OpenAsync()
    {
        if (_app is null)
        {
            Stopped($"{Launch.AppName}'s folder can't be found from where this launcher is. Build it there again.");
            return;
        }
        _starting.Step("Checking…");
        var down = await TheApp.PrerequisiteDownAsync();
        var launch = Launch.Decide(await _app.AnsweringAsync(), down);
        // After every wait: if the starting window was closed meanwhile, the opening stops here.
        if (_phase == Phase.ClosingDown) return;
        _log($"Opening: {launch}{(_background ? " (in the background)" : "")}");
        switch (launch)
        {
            case NextStep.PrerequisiteDown:
                Stopped(down!);
                return;
            case NextStep.PortTaken:
                Stopped($"Something other than {Launch.AppName} is using its address ({_app.Address.Authority}). Close it, then try again.");
                return;
            case NextStep.OpenOntoIt when _background && !_wantWindow:
                // Already running some other way: nothing for a start at sign-in to do.
                _log("Already running: nothing to start.");
                _phase = Phase.ClosingDown;
                ExitThread();
                return;
            case NextStep.StartTheApp:
                if (_app.NeedsRebuilding())
                {
                    _starting.Step($"Updating {Launch.AppName} to the latest code: rebuilding…");
                    var failed = await _app.RebuildAsync();
                    if (_phase == Phase.ClosingDown) return;
                    if (failed is not null)
                    {
                        _log($"Rebuild failed: {failed}");
                        _starting.Step($"The latest code didn't build ({failed.Split(Environment.NewLine)[0]}), so the last build that worked is opening.");
                        await Task.Delay(TimeSpan.FromSeconds(4));
                        if (_phase == Phase.ClosingDown) return;
                    }
                }
                _starting.Step($"Starting {Launch.AppName}…");
                if (!_app.Start(Path.Combine(_logs, $"app-output-{DateTime.Now:yyyy-MM-dd-HHmm}.log")))
                {
                    Stopped($"{Launch.AppName} isn't built yet: run dotnet build -c Release once, then try again.");
                    return;
                }
                _started = true;
                var ready = await _app.ReadyAsync();
                if (_phase == Phase.ClosingDown) return;
                if (!ready)
                {
                    Stopped($"{Launch.AppName} didn't start. Its log in {_logs} says why.");
                    return;
                }
                break;
        }
        if (_background && !_wantWindow) EnterTray();
        else ShowWindow();
    }

    private void ShowWindow()
    {
        if (_tray is not null) _tray.Visible = false;
        _phase = Phase.Open;
        _window = new AppWindow(_app!.Address, _icon, _folder);
        _window.FormClosed += async (_, e) => await ClosedAsync(e.CloseReason);
        _window.Show();
        _window.BringForward();
        if (!_starting.IsDisposed) _starting.Hide();
    }

    // The window closed: to the notification area if the setting says so (read now, as it may have just changed),
    // else the app is stopped if the launcher started it; one started some other way is left running.
    private async Task ClosedAsync(CloseReason reason)
    {
        _window = null;
        if (_phase == Phase.ClosingDown) return;
        _signIn.Sync();
        var onClose = Background.WhenWindowCloses(_signIn.Choice().KeepRunning, _started && _app is not null,
            windowsEnding: reason == CloseReason.WindowsShutDown);
        _log($"Window closed: {onClose}.");
        switch (onClose)
        {
            case OnClose.ToTray:
                EnterTray();
                return;
            case OnClose.StopTheApp:
                _phase = Phase.ClosingDown;
                // The starting window shows "Stopping…" while it waits, if it's still there (Windows may have closed it).
                if (!_starting.IsDisposed)
                {
                    _starting.Step($"Stopping {Launch.AppName}… If it has work under way, that finishes first.");
                    _starting.Show();
                }
                await _app!.StopAsync();
                _log("Stopped.");
                break;
            default:
                _phase = Phase.ClosingDown;
                break;
        }
        ExitThread();
    }

    private void EnterTray()
    {
        _phase = Phase.InTray;
        if (!_starting.IsDisposed) _starting.Hide();
        _tray ??= MakeTray();
        _tray.Visible = true;
        if (!_toldAboutTray && !_background)
            _tray.ShowBalloonTip(5000, Launch.AppName, "Still running here, keeping your results up to date. Right-click to quit.", ToolTipIcon.Info);
        _toldAboutTray = true;
    }

    private NotifyIcon MakeTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => ShowWindow());
        menu.Items.Add("Refresh now", null, (_, _) =>
        {
            _log("Refresh asked for from the notification area.");
            _refresh.Set();
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, async (_, _) => await QuitAsync());
        var tray = new NotifyIcon { Icon = _icon, Text = Launch.AppName, ContextMenuStrip = menu };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left && _phase == Phase.InTray) ShowWindow(); };
        return tray;
    }

    private async Task QuitAsync()
    {
        if (_phase != Phase.InTray) return;
        _phase = Phase.ClosingDown;
        if (_tray is not null) _tray.Visible = false;
        _log("Quit from the notification area.");
        if (!_starting.IsDisposed)
        {
            _starting.Step($"Stopping {Launch.AppName}… If it has work under way, that finishes first.");
            _starting.Show();
        }
        await _app!.StopAsync();
        _log("Stopped.");
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _forward.Unregister(null);
            // Hidden before it goes, or a ghost icon stays in the notification area till the mouse passes over it.
            if (_tray is not null)
            {
                _tray.Visible = false;
                _tray.ContextMenuStrip?.Dispose();
                _tray.Dispose();
            }
            _refresh.Dispose();
            _starting.Dispose();
            _window?.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>The app's own setting names the launcher passes it.</summary>
internal static class AppSetting
{
    /// <summary>The Windows event "Refresh now" sets (the app's <c>RefreshOnSignal.Setting</c>).</summary>
    public const string RefreshEvent = "RefreshEvent";
}