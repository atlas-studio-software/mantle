using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Mantle.Core;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Features;
using Mantle.Core.Features.Tray;
using Mantle.Core.Lifecycle;
using Mantle.Core.Look;
using Mantle.Core.Platform;
using Mantle.Core.Safety;
using Mantle.Core.State;
using Mantle.App.Shell.Hosting;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Mantle.App;

/// <summary>
/// Command line (Mantle.Core.LaunchArgs has the full list):
///   MantleNative.exe [--theme=light|dark|system] [--bench-out=&lt;dir&gt;] [--no-backdrop]
///                    [--test --profile-name=&lt;x&gt;] [--user-data=&lt;dir&gt;] [--quit] [--log=&lt;file&gt;]
///
/// The shell host: the UI thread creates the windows; everything else (ShellState, the command bus, the
/// events, the platform, the shell guard, crash recovery, the feature host, the tray) lives on the host
/// thread (HostLoop), in main.js's order. Every quit road goes through ONE shutdown (CORE-025..028).
/// </summary>
public partial class MantleApp : Application
{
    BarWindow? _window;
    DispatcherQueue? _queue;

    /// The theme the bar shows at start: --theme, else theme.json's mode (system = follow Windows).
    internal static ThemeMode StartMode()
        => Host.Args.Theme switch {
            "dark" => ThemeMode.Dark,
            "light" => ThemeMode.Light,
            "system" => ThemeMode.System,
            _ => Host.Data.Theme.Value.Mode,
        };

    /// The key Match Windows reads and watches: Windows' own, or a --test run's scratch key (MANTLE_TEST_THEME_KEY).
    internal static string ThemeKey => ThemeCore.KeyFor(Host.Args.Test, Host.Env);

    /// The theme rebroadcast's UI end (main.js broadcast('theme')): raised on the UI thread after every change of the
    /// theme or of its --lg-* overrides (theme.set, Match Windows, another app's look). Surfaces built from descriptors
    /// get the same payload as the host's "theme" event; the bar (BarWindow) takes it here until it is one.
    internal static event Action<ThemePayload>? ThemeShown;
    /// The last payload ThemeShown carried (null before the host is up).
    internal static ThemePayload? ThemeNow { get; private set; }

    public MantleApp()
    {
        var mode = StartMode();
        if (mode == ThemeMode.Dark) RequestedTheme = ApplicationTheme.Dark;
        else if (mode == ThemeMode.Light) RequestedTheme = ApplicationTheme.Light;
        else {
            // Match Windows: resolved from the key this run watches (a test's scratch key, never the user's, in a test run)
            var w = ThemeCore.ReadWindowsMode(ThemeKey);
            RequestedTheme = w.Mode == "dark" ? ApplicationTheme.Dark : ApplicationTheme.Light;
        }
        PlatformWords.Unsaid = Host.Log.Line;   // the kind and codes behind a plain on-screen reason
        InitializeComponent();
        UnhandledException += (_, e) => {
            if (Mantle.App.Surfaces.FirstStart.FirstStartRun.Asking is { } asking) { e.Handled = true; asking.Failed(e.Exception); return; }   // lane n-install: only the question runs here
            // lane quit-capture (EM t_21d774): an error after the exit began also gets its last-chance line (straight to the file)
            if (UiExitGate.App.Closed) Mantle.Core.Lifecycle.LastChance.Write("WinUI unhandled exception after the exit began", e.Exception);
            Host.Log.Line("UNHANDLED: " + PlatformWords.Trace(e.Exception, 14));
            if (_supervisor?.On == true) {
                // lane r12-crash-restart: ONE rule, ONE counter. The supervisor (sidecar/CrashLoop.cs) writes this crash into
                // crash.json and decides (3 restarts in 10 minutes), as it does for a crash that never reaches this handler;
                // writing it here as well would count it twice. Main leaves only the error's words for the record.
                _supervisor.CrashNote(Crash.What(PlatformWords.Kind(e.Exception)));
                Host.Log.Line("mantle: Mantle stopped with an error; the supervisor counts it and decides whether it starts again");
            } else {
                // SAFE-018: the crash record goes through the ONE write gate; then Windows is put back and we exit 1
                var plan = Crash.Record(Host.Paths.DataRoot, Host.Files, PlatformWords.Kind(e.Exception), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                Host.Log.Line("mantle: Mantle " + plan.Why + " (no supervisor is watching, so nothing starts it again)");
            }
            e.Handled = true;
            Quit("Mantle stopped with an error", 1, crash: true);
        };
        Host.Marks.Add("app");
        Mantle.App.Shell.CrashProbe.RunIfAsked();   // lane quit-stowed: --test + MANTLE_TEST_CRASH_PROBE=stowed only
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (Mantle.App.Surfaces.FirstStart.FirstStartRun.Asking is { } asking) { DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown; asking.Open(); return; }   // lane n-install: no bar, no host, no sidecar
        _queue = DispatcherQueue.GetForCurrentThread();
        UiExitGate.App.Log = Host.Log.Line;   // lane quit-exit (c): the gate's close and its drops are said in the log
        // lane quit-exit: the app loop ends ONLY when the ONE shutdown asks (ExitOnUi), never because WinUI counted the
        // last XAML window closed. Every quit road already goes through Quit (the bar's Closed handler below included),
        // and with the default (OnLastWindowClose) closing the bar could start the loop's own teardown while Exit was
        // still to run (CI run 46540066986, uitest-surfaces: "shut down" and no "the app loop ended").
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        // the surface host (Shell/Host): every [Surface] of the catalog; made once the host's pieces exist (HostStart)
        _surfaces = new SurfaceHost(_queue, Host.Args.Test, SurfaceSet.TestSurfacesWanted(Host.Args.Test, Host.Env), Host.Log);
        Host.Log.Line($"launched; theme {ThemeSettings.Word(StartMode())}{(Host.Args.Theme != null ? " (pinned by --theme)" : " (from " + Host.Data.Theme.Name + ")")}; app theme {RequestedTheme}");
        _window = new BarWindow();
        _window.FollowHostTheme();   // the bar takes the host's theme (ThemeShown) and keeps its own theme.json path
        // The bar closed = quit through the ONE shutdown. Surfaces made at start (the launcher, the OSD) are hidden windows,
        // so the bar is no longer the app's last window and WinUI's "last window closed" exit would never come.
        // (Both the launcher and the OSD lanes needed this; one guarded copy.)
        _barOpen = true;
        _window.Closed += (_, _) => { _barOpen = false; if (!_shutdown.Started) Quit("the bar window was closed", 0); };
        Host.Marks.Add("window");
        _window.ShowBar();

        // lane quit-exit (c): a data file that changes while the app leaves its loop never reaches the bar (UiExitGate: CI run
        // 46596771043 died 0xC000027B when look.json's change was queued onto the closed bar); LeaveLoop also stops the watcher
        Host.Data.Changed += c => {
            string what = "a data change (" + c.File + ")";
            if (!UiExitGate.App.Pass(what)) return;
            _queue.PostUi("app work", () => { if (UiExitGate.App.Pass(what)) Mantle.Core.Logging.UiSlice.Run("a data file changed", c.File.ToString(), () => UiTimed("data changed: the bar's handler", () => _window?.OnDataChanged(c))); });
            // the host's theme follows theme.json too (Electron's Settings writes it), so every surface hears "theme"
            if (c.File == DataFile.Theme) _hostLoop?.Post(() => _look?.ThemeFileChanged());
        };
        Host.Data.StartWatching();
        StartHost();
        _session = SessionWindow.Create(Host.Log.Line, (q, wp, lp) => OnSession(q, wp, lp), why => _hostLoop?.Post(() => OnWake(why)));
        Host.Instance.Listen(
            argv => _hostLoop?.Post(() => OnSecondLaunch(argv)),
            err => Host.Log.Line("single instance: " + err));
        // the start-up stall meter (test only, MANTLE_TEST_STALL=1): the UI thread timed for 10 s from the bar's first frame,
        // the moment a user can first use the bar (Shell/Diagnostics/StallMeter.cs)
        if (Mantle.App.Shell.Diagnostics.StallMeter.Asked) {
            var q = _queue!;
            EventHandler<object>? first = null;
            first = (_, _) => {
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= first!;
                Mantle.App.Shell.Diagnostics.StallMeter.Start(q, Host.Log.Line, Host.Marks.MainTicks);
            };
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += first;
        }
    }

    // ------------------------------------------------------------------ the host thread

    HostLoop? _hostLoop;
    ProcessPlatform? _platform;
    ShellStateHub? _hub;
    CommandBus? _bus;
    EventHub? _events;
    ShellGuard? _guard;
    Supervisor? _supervisor;
    FeatureHost? _features;
    TrayController? _tray;
    volatile string? _updateRow;   // "Update Mantle to v1.2.3…" while one is out (lane n-updates)
    Mantle.App.Features.Updates.UpdateSystem? _updates;   // null: this copy does not install updates itself
    Mantle.Core.Features.Media.MediaService? _media;   // null until the media controls are up
    volatile bool _sessionEnding;   // Windows asked about the end of the session, and has not called it off
    readonly TrayReport.RecentLines _recent = new();   // the report's "warnings and errors this run"
    Mantle.Core.Features.Switcher.SwitcherTray? _switcherTray;   // switcher wiring (lane n-switch-audit): SWI-128
    Mantle.Core.Keys.IGlobalHotkeys? _hotkeys;
    StateBroadcast? _broadcast;
    Stores? _stores;
    LookShell? _look;
    SurfaceHost? _surfaces;
    SurfaceControl? _surfaceControl;
    StateFeed? _feed;
    SessionEnd? _sessionEnd;
    RestCoordinator? _rest;
    HookHealth? _hookHealth;
    MemoryLine? _memory;   // CORE-020
    AppBarLease? _appBar;
    volatile bool _barOpen;
    readonly Shutdown _shutdown = new(l => Host.Log.Line(l), Host.RecoveryCommand);
    readonly List<IDisposable> _offs = new();
    Mantle.Core.Features.QuickSettings.BarReadouts? _readouts;   // lane n-bar-qs, host thread
    Mantle.App.Features.Wallpapers.WallpaperHost? _walls;   // lane n-wall-player, host thread
    KeepReady? _keepReady;   // lane n-settings-app, host thread
    StartParts? _parts;   // the start job, one part at a time (Core/Features/StartParts.cs), host thread
    string? _dirtyNote;
    int _readies;
    Mantle.Core.Args.FirstPing? _firstPing;   // CORE-018
    object? _session;

    /// Test only: the host thread's start is held this many ms (StartHost).
    const string HostLateEnv = "MANTLE_TEST_HOST_LATE";

    void StartHost()
    {
        try {
            var choice = SidecarLocator.Resolve(Host.Args, Host.Env, AppContext.BaseDirectory);
            Host.Log.Line(choice.Line);
            _hostLoop = new HostLoop();
            _hostLoop.OnError += e => Host.Log.Line("a host-thread job failed: " + PlatformWords.Trace(e));
            var opts = new SidecarOptions {
                ExePath = choice.Path, ExeOverride = choice.Override, Passive = Host.Args.Kind != RunKind.Live,
                StateFile = Host.StateFile,
                Log = (level, message) => {
                    Host.Log.Line($"[sidecar {level}] {message}");
                    if (level is "warn" or "error") _recent.Add("Windows helper: " + message);
                },
            };
            // MANTLE_TEST_HOST_LATE=<ms> (--test only, up to 5000): the host thread starts that late, so a UI test can use the
            // bar before the host has handed it its roads (the start-up ordering a quick first click meets)
            int late = Host.Args.Test && int.TryParse(Host.Env(HostLateEnv), out int l) ? Math.Clamp(l, 0, 5000) : 0;
            if (late > 0) Host.Log.Line($"mantle: test: the host thread starts {late} ms late ({HostLateEnv})");
            _hostLoop.Post(() => {
                if (late > 0) System.Threading.Thread.Sleep(late);
                try { HostStart(opts, choice.Path); }
                catch (Exception e) { _features?.SurfacesMade("the start job failed: " + PlatformWords.Kind(e)); throw; }   // a press that waits opens nothing
            });
        } catch (Exception e) {
            Host.Log.Line("the platform could not be set up: " + PlatformWords.Kind(e));
        }
    }

    void HostStart(SidecarOptions opts, string sidecarExe)
    {
        var loop = _hostLoop!;
        bool live = Host.Args.Kind == RunKind.Live, test = Host.Args.Test;
        var log = new Action<string>(Host.Log.Line);
        _hub = new ShellStateHub(ShellState.Initial(live ? ShellMode.Live : ShellMode.Test, Host.Args.Has("bar-edge") && Host.Args.ValueOf("bar-edge") == "top" ? BarEdge.Top : BarEdge.Bottom), log);
        _offs.Add(_hub.OnChange(s => _recent.Problems(ShellStateHub.Problems(s).Select(p => new TrayProblem(p.Piece, p.Reason)))));
        // an optional part that fails is said as a problem, and the start goes on; the rest of this method (the hub, the guard, the
        // features, the tray, the kill switch, crash recovery) is not optional: without it Mantle must not take the shell
        var parts = _parts = new StartParts(_hub, log);
        _bus = new CommandBus(new CallLog(log));
        _events = new EventHub(log);
        _broadcast = new StateBroadcast(_hub, _events, log, () => _tray?.Request());
        // r19 item 5 (lane state-pieces-app): "taskbar watch" (the bar's watch) and "window glass" (the bar's and the
        // launcher's levitated look) are seen on the UI thread; each report is posted here, the hub's own thread
        Action<string, bool, string> statePiece = (piece, ok, why) => loop.Post(() => Mantle.Core.State.StatePieces.Report(_hub!, piece, ok, why));
        _queue?.PostUi("state pieces", () => {
            if (_window != null) _window.StateReport = statePiece;
            Mantle.App.Shell.Glass.GlassHealth.Wire(statePiece);
        });
        // the surfaces' road from the host thread (surface.show/hide/toggle/list, Alt+Space, --open): posted to the UI thread
        _surfaceControl = new SurfaceControl(() => _surfaces?.Set, work => _surfaces?.PostUi(work) ?? false);
        _offs.Add(Catalogs.Register(_bus, new SurfaceCommands(_surfaceControl)));
        _platform = new ProcessPlatform(opts, new ProcessSidecarLauncher(loop), loop);
        // --- lane native-bar-tasks: the bar's task strip (pins + running apps) reads through the platform's sidecar.
        // The bar was made in OnLaunched before StartHost, so its strip host already exists; this is the host thread.
        parts.Run("bartasks", "The bar's apps", () => {
            _window?.Tasks?.AttachOnHost(_platform, loop, _bus, _events);   // r7-strip: the bus for ontop.set, the events for ontop.state
        });
        // --- end native-bar-tasks
        // the bar's dock (--dock only; hover is the live default) reserves its app bar through the platform. A test or
        // scratch run's sidecar is passive, so it refuses and nothing is reserved in Windows (the dock line says so).
        var platform = _platform;
        // the host holds the lease on the app bar, so "put Windows back" gives it back first, while the sidecar can still be asked
        var appBar = _appBar = new AppBarLease(new Mantle.App.Surfaces.Bar.Frame.PlatformBarShell(platform, loop), platform);
        _queue?.PostUi("app work", () => {
            if (_window == null) return;
            _window.UseShell(appBar);
            Host.Log.Line($"bar: the platform is wired to the bar's dock ({(Host.Args.Has("dock") ? "--dock: it asks for its app bar now" : "not docked: hover or up, nothing to reserve")}{(live ? "" : "; this run's sidecar is passive and reserves nothing")})");
        });
        _platform.OnStatus(s => {
            Host.Log.Line($"sidecar {s.State.ToString().ToLowerInvariant()}: {s.Reason}");
            _hub.Set(st => st with { Sidecar = new SidecarPiece(s.State, s.Reason) });
        });
        _sessionEnd = new SessionEnd(log, why => Quit(why, 0), () => loop.NowMs);

        // SAFE-019/023: the next start says it, once
        var rec = Crash.Read(System.IO.Path.Combine(Host.Paths.DataRoot, Crash.FileName));
        static string Clock(long t) => DateTimeOffset.FromUnixTimeMilliseconds(t).ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        bool crashTold = false;   // the notice below was taken: the tray line says "crash", as the pop-up does
        string? Recovery() => Crash.RecoveryLine(rec.At, rec.Restarted, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Clock, crashTold);
        if (Recovery() is { } recovery) {
            log("mantle: crash recovery: " + recovery);
            loop.Delay(TimeSpan.FromMilliseconds(Crash.LineMs + 1000), () => _tray?.Request());   // the hour is over by then: the tray line goes
        }

        _guard = new ShellGuard(new ShellGuardOptions {
            Platform = _platform, State = _hub, Host = loop, Test = test,
            TestTbhide = test && Host.Args.Has("test-tbhide") && !string.IsNullOrEmpty(Host.Env("MANTLE_TBHIDE_TEST_CLASS")),
            TbHide = !Host.Args.Has("no-tbhide"), EdgeClip = !Host.Args.Has("no-edgeclip"), Dock = Host.Args.Has("dock"),
            Pill = !Host.Args.Has("flush") && !Host.Args.Has("dock"),
            RecoveryCommand = Host.RecoveryCommand, Log = log, Blocked = () => _platform.BlockedReason(),
            RunScript = () => DirtyStart.RunScript(Host.RestoreScript, Host.StateFile),
            StopFeatures = async w => { if (_features != null) foreach (var l in await _features.StopAllAsync(w).ConfigureAwait(true)) log("mantle: " + l.Line); },
            Released = w => _features?.Released(w),
            Note = () => _dirtyNote ?? "",
            // main.js restoreWindows: the app bar first (while the sidecar can still be asked), then the rest: the desktop
            // layer is detached from Explorer's desktop window (desktop {detach:true}; none when it was never put there)
            MoreReleases = () => System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Concat(appBar.Releases("Windows was put back"), Mantle.App.Surfaces.Desktop.DesktopSurface.Releases())),
        });

        if (_window != null) _window.ExplorerBack = () => _ = _guard.ExplorerBackAsync();

        // ---- toasts wiring (lane native-osd-toasts): where a --live run keeps the banner record (notif-banners.json, through
        // the ONE write gate) and finds tools/restore-banners.ps1. ToastsFeature makes its owner only in a --live run.
        parts.Run("toasts", "Banners", () => {
            Mantle.Core.Features.Toasts.ToastsFeature.Configure(new(Host.Paths.DataRoot, Host.Files,
                System.IO.Path.Combine(AppContext.BaseDirectory, "tools", "restore-banners.ps1")));
            // lane n-toasts: what a click opens (the app's window as the bar lists it, else the bell's list), and who puts Windows'
            // banners back when Mantle leaves with its helper down
            Mantle.Core.Features.Toasts.ToastsFeature.Lend(new(
                Supervised: () => _supervisor?.On == true,
                Quitting: () => _shutdown.Started || _guard?.Quitting == true,
                WindowOf: aumid => Mantle.Core.Features.WindowList.RunningWindows.WindowOf(Mantle.App.Surfaces.Bar.Tasks.BarTasksHost.Newest, aumid),
                Focus: hwnd => {
                    var done = new System.Threading.Tasks.TaskCompletionSource<string?>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                    if (_window?.Tasks is not { } tasks) return System.Threading.Tasks.Task.FromResult<string?>("the bar is not up");
                    tasks.Window(hwnd, "focus", r => done.TrySetResult(r.Ok ? null : r.Reason ?? "no reason"));
                    return done.Task;
                },
                OpenList: () => {
                    if (_events == null || _window == null) return "the bar is not up";
                    _events.Publish(Mantle.Core.Features.BarShell.WinKeyPanels.Event, Mantle.Core.Features.BarShell.WinKeyPanels.Ask("n", onlyOpen: true));
                    return null;
                }));
        });
        // ---- calendar wiring, part 1 (lane native-r7-calendar): [Feature("gcal")] keeps its files in <userData>\gcal (token.bin,
        // client.bin, cache.json) through the ONE write gate; a --test run never sends anything to Google (GcalFeature).
        parts.Run("gcal", "Google Calendar", () => {
            Mantle.Core.Features.Calendar.GcalFeature.Configure(new(Host.Paths.DataRoot, Host.Files));
        });
        // ---- top bar wiring (lane native-r7-topbar): the ping test history (ping-tests.json) in the data root, through the ONE write gate
        parts.Run("topbar", "Top bar", () => {
            Mantle.Core.Features.TopBar.TopBarFeature.Configure(new(Host.Paths.DataRoot, Host.Files));
            // the top-row hints keep a hint in dark only (the look made below; until then, light: nothing kept)
            Mantle.Core.Features.TopBar.TopBarFeature.ConfigureHints(new(() => _look?.Now == "dark"));
        });
        // ---- game mode wiring (lane native-r7-media3): [Feature("gamemode")] keeps gamemode-restore.json in <userData> through
        // the ONE write gate; a --test run is a dry run (nothing sent, nothing written).
        parts.Run("gamemode", "Game mode", () => {
            Mantle.Core.Features.GameMode.GameModeFeature.Configure(new(Host.Paths.DataRoot, Files: Host.Files));
        });
        // ---- windows pieces wiring (lane n-win-pieces): the undo record beside Electron's settings, through the ONE write gate
        parts.Run("ramreclaim", "Memory clean-up", () => {
            Mantle.Core.Features.RamReclaim.RamReclaimFeature.Configure(new(Host.Paths.DataRoot, Host.Files));
        });

        // the feature host on the ONE write gate's stores
        _stores = Stores.For(Host.Paths, Host.Gate, Host.Log);
        var clock = new HostClock(null, loop);
        // ---- usage wiring (Screen time and Power use): its files go through the ONE write gate. Asked of the app: which of Mantle's own
        // windows is in front (off this thread, by its style bits) and a program's picture, over the launcher's road. The picture's
        // own reason can name a file, so it goes no further.
        var usagePlatform = _platform;
        parts.Run("usage", "Power use and screen time", () => {
            var icons = new Mantle.Core.Features.Icons.IconResolver(Mantle.Core.Features.Run.LauncherService.SidecarOf(usagePlatform), () => loop.NowMs,
                () => usagePlatform.Status.Ready ? null : "it is not running");
            Mantle.Core.Features.Usage.UsageFeature.Configure(new(Host.Paths.DataRoot, Host.Files, clock, UsageOwnWindow, async path => {
                var (icon, _) = await icons.ForAsync([path]);
                return new(icon != null || usagePlatform.Status.Ready, icon);
            }));
        });
        // ---- notes wiring (lane r11-notes-gate): [Feature("notes")] saves through the ONE write gate. Its profile is the gate's
        // own (Host.Gate.NotesProfile, the known-folder API via NotesPaths.UserProfile), so the pad's folder is exactly the
        // gate's allowed <profile>\Documents\Mantle Notes; only a --live run that is the only shell writes there. Rescue copies
        // go to the data root. Round 3b: the pad is drawn (Surfaces/QuickNotes/NotesSurface), so Surface is true and the
        // feature's 10 min idle drop closes the pad's window through NotesSurface.Drop. The pad is read and changed only on
        // the host thread (NotesSurface.HostPost = this loop's Post).
        // Its timers (the 400 ms autosave, the 3 s cap) run on the host's own clock, like every other feature's (stage 11).
        parts.Run("notes", "Notes", () => {
            Mantle.App.Surfaces.QuickNotes.NotesSurface.HostPost = loop.Post;
            Mantle.Core.Features.Notes.NotesFeature.Configure(new(Safe: Host.Files, Clock: clock, RescueDir: Host.Paths.DataRoot,
                UserProfile: Host.Gate.NotesProfile, DataRoot: Host.Paths.DataRoot, Surface: true,
                DropPad: Mantle.App.Surfaces.QuickNotes.NotesSurface.Drop));
            if (Mantle.Core.Features.Notes.NotesPaths.DocumentsNote(Host.Gate.NotesProfile, Mantle.Core.Features.Notes.NotesPaths.KnownDocuments()) is { } docsNote)
                log(docsNote);   // once per run: Windows' Documents was moved (OneDrive); the notes stay in the literal one
        });
        // ---- stage 10 feature wiring (lane r11-app-wiring), before the host loads its features (FeatureSeam.Start below).
        // Each Host only says where things are; every feature still decides its own health, and with no surface (the
        // clipboard panel, the emoji picker, the switcher overlay, Task View) each stays unhealthy or asks nothing, so its
        // chord stays Windows' own.
        // clipboard: the pins file only where the ONE write gate lets native write it (and its .tmp / .unreadable);
        // anywhere else pins are kept for this run and Electron's file is never touched (ClipHost.PinsFor). A failed check
        // is said in words and keeps pins for the run (ClipHost.PinsOrRunOnly, tested in AppWiringTests).
        parts.Run("clipboard", "Clipboard history", () => {
            Mantle.Core.Features.Clipboard.ClipboardFeature.Configure(new(
                () => Mantle.Core.Features.Clipboard.ClipHost.PinsOrRunOnly(Host.Paths.DataRoot, Host.Gate), clock));
        });
        parts.Run("emoji", "Emoji picker", () => {
            Mantle.Core.Features.Emoji.EmojiFeature.Configure(new(clock));
        });
        parts.Run("project", "Project screen", () => {
            Mantle.Core.Features.Project.ProjectFeature.Configure(new(clock));
        });
        // ---- timer pop-up wiring (lane n-timer-notes): the done pop-up is one of Mantle's own banners, drawn by ToastsSurface;
        // the chime and the plain beep are Windows' own calls (Surfaces/Toasts/TimerSound.cs), never asked for in a --test run.
        parts.Run("timer", "Timer", () => {
            Mantle.Core.Features.Timers.TimerFeature.Configure(new(Clock: clock,
                Beep: why => Mantle.App.Surfaces.Toasts.TimerSound.Beep(why, log), Banners: Mantle.Core.Features.Toasts.ToastsFeature.Shared,
                Chime: Mantle.App.Surfaces.Toasts.TimerSound.Chime));
        });
        // ---- updates wiring (lane n-updates): the offer is one of Mantle's own banners and a tray row. A link opens in the
        // browser, off the host thread; a --test run opens nothing and asks only the pretend GitHub its own test runs.
        parts.Run("updates", "Updates", () => {
            var updateLog = new Mantle.Core.Features.Updates.UpdateLog(Host.Files, Host.Paths.DataRoot);
            // Only the copy the setup made, live, installs updates itself (Features/Updates/UpdateSystem.cs); a test run with the hook pretends to.
            string? hook = Environment.GetEnvironmentVariable(Mantle.Core.Features.Updates.UpdateHook.Variable);
            _updates = Mantle.App.Features.Updates.UpdateSystem.Make(live, test, hook, new(Host.Paths.DataRoot, Host.Files, _stores, _platform, _events,
                Ending: () => _shutdown.Started || _guard?.Quitting == true, SessionEnding: () => _sessionEnding,
                Resting: () => _rest?.RestingWhy ?? Games.PlayingWhy, Media: () => _media?.Last, Log: log));
            Mantle.Core.Features.Updates.UpdatesFeature.Configure(new(Clock: clock, Banners: Mantle.Core.Features.Toasts.ToastsFeature.Shared,
                Open: link => System.Threading.Tasks.Task.Run(() => OpenWindowsPage(link, test, log)),
                Tray: row => { _updateRow = row; _tray?.Request(); }, Step: line => _ = updateLog.Step(line),
                TestFile: hook, Install: _updates?.Parts));
            // Is this Mantle really up? The bar, the link (OnReadyAsync) and Windows' taskbar, each as it comes.
            if (_updates?.Life is { } life)
            {
                Host.BarReady += life.BarDrawn;
                if (Host.BarDrawn) life.BarDrawn();
                _offs.Add(_hub.OnChange(s => life.Taskbar(s.Taskbar.Autohide)));
                life.Taskbar(_hub.Current.Taskbar.Autohide);
            }
        });
        // ---- end updates wiring
        // ---- switcher wiring (lane n-switcher)
        // The stop/rest hand-back goes through the UNSCOPED platform (the feature's own refuses calls once its stop began), so a
        // game rest gives Alt+Tab back to Windows. Proof: Alt+Tab is asked for only after the window has really drawn once, and
        // given back when it stops drawing. The window's app pictures come over
        // the same sidecar road as the launcher's. Only a VISIBLE test run may show it, for the events its test writes.
        var swPlatform = _platform;
        parts.Run("switcher", "Alt+Tab", () => {
            var swOverlay = Mantle.App.Surfaces.Switcher.SwitcherOverlay.Instance;
            bool swLab = test && !Host.Quiet;
            swOverlay.IconSource = new Mantle.Core.Features.Icons.IconResolver(Mantle.Core.Features.Run.LauncherService.SidecarOf(swPlatform), () => loop.NowMs,
                () => swPlatform.Status.Ready ? null : (swPlatform.Status.Reason.Length > 0 ? swPlatform.Status.Reason : "it is not running"));
            _offs.Add(swPlatform.On("windows", ev => swOverlay.Windows(ev.Body)));
            Mantle.Core.Features.Switcher.SwitcherFeature.Configure(new(Overlay: swOverlay, Clock: clock,
                HandBack: Mantle.Core.Features.Switcher.SwitcherFeature.HandBackVia(swPlatform), Proof: true, ShowInTest: swLab,
                AltDown: swLab ? null : Mantle.App.Surfaces.Switcher.SwitcherOverlay.AltDown,
                AllowForeground: Mantle.App.Surfaces.Switcher.SwitcherOverlay.AllowForeground,
                // ---- switcher wiring (lane n-switch-audit): a pinned app's own name in the "could not switch" notice
                PinnedName: hwnd => Mantle.Core.Features.Switcher.SwitcherWords.PinnedName(Mantle.App.Surfaces.Bar.Tasks.BarTasksHost.Newest, hwnd),
                OnState: s => { _switcherTray = s; _tray?.Request(); },   // the tray menu's two switches (SWI-128)
                // ---- Win+N / Win+A wiring (lane n-bar): the bar opens its own notification centre and quick settings for them
                OnWinKey: key => _events?.Publish(Mantle.Core.Features.BarShell.WinKeyPanels.Event, Mantle.Core.Features.BarShell.WinKeyPanels.Ask(key))));
                // ---- end Win+N / Win+A wiring
            if (swLab) Mantle.App.Surfaces.Switcher.SwitcherScript.Watch(Host.Env("MANTLE_TEST_SWITCHER"), clock, _bus!, log);
        });
        // ---- end switcher wiring
        // ---- snap wiring (lane n-snap)
        // The snap panel's window (Win+Z, Snap Assist, the notice). Only a VISIBLE test run takes its keys from a test's file.
        parts.Run("snap", "Snap", () => {
            bool snapLab = test && !Host.Quiet;
            Mantle.Core.Features.Snap.SnapFeature.Configure(new(Mantle.App.Surfaces.Snap.SnapOverlay.Instance, snapLab));
            if (snapLab) Mantle.App.Surfaces.Snap.SnapScript.Watch(Host.Env("MANTLE_TEST_SNAP"), clock, _bus!, log);
        });
        // ---- end snap wiring
        // ---- Task View wiring (lane n-taskview)
        // Win+Tab is taken while the feature is on and healthy. When its window cannot be made or opened in Electron's time,
        // Windows' own Task View opens for that press (the shell folder below is its own shortcut) and the key is Windows' for
        // a minute. A game rest, the switch and Mantle's end give the key back. Only a VISIBLE test run takes a made-up list.
        parts.Run("taskview", "Task View", () => {
            var tvOverlay = Mantle.App.Surfaces.TaskView.TaskViewOverlay.Instance;
            tvOverlay.Clock = clock;
            _offs.Add(swPlatform.On("windows", ev => tvOverlay.Windows(ev.Body)));
            bool tvLab = test && !Host.Quiet;
            Mantle.Core.Features.TaskView.TaskViewFeature.Configure(new(Surface: tvOverlay, Clock: clock, InFront: Mantle.App.Surfaces.TaskView.TaskViewOverlay.InFront,
                KeepReady: () => _keepReady?.Get("taskview") ?? false,
                OpenWindowsOwn: () => OpenWindowsPage("shell:::{3080F90E-D7AD-11D9-BD95-0000947B0257}", test, log), Lab: tvLab));
            if (tvLab) Mantle.App.Surfaces.TaskView.TaskViewScript.Watch(Host.Env("MANTLE_TEST_TASKVIEW"), clock, _bus!, log);
        });
        // ---- end Task View wiring
        // ---- unfold wiring (lane n-unfold)
        // The overlay windows, the picture's decoder, and what Windows says of the lock and the last input. A test run asks
        // Windows neither: its lock is the one a test sends. Only a VISIBLE test run takes its signals from a test's file.
        parts.Run("unfold", "Unfold", () => {
            Mantle.Core.Features.Unfold.UnfoldFeature.Configure(new(
                Windows: Mantle.App.Features.Unfold.UnfoldWindows.Instance.Use(_queue!, l => log("unfold: " + l)), Reader: new Mantle.App.Features.Unfold.UnfoldPictures(), Clock: clock,
                Locked: test ? null : Mantle.App.Features.Unfold.UnfoldSystem.Locked, SinceInputMs: test ? null : Mantle.App.Features.Unfold.UnfoldSystem.SinceInputMs,
                Reduced: Mantle.App.Shell.Levitate.LevitateMotion.Reduced));
            if (test && !Host.Quiet) Mantle.App.Features.Unfold.UnfoldScript.Watch(Host.Env("MANTLE_TEST_UNFOLD"), clock, _bus!, log);
        });
        // ---- end unfold wiring
        // ---- look-away wiring (lane n-lookaway)
        // A test run never opens the camera and asks Windows nothing: its pictures come from the folder a test names.
        parts.Run("lookaway", "Look away", () => {
            var stills = Host.Env(Mantle.Core.Features.LookAway.LookStills.Variable);
            Mantle.Core.Features.LookAway.LookAwayFeature.Configure(new(
                Camera: !test ? () => new Mantle.App.Features.LookAway.WindowsCamera(test) : stills != null ? () => new Mantle.App.Features.LookAway.StillsCamera(stills) : null,
                NoCamera: "in a test the camera only opens with made-up pictures (" + Mantle.Core.Features.LookAway.LookStills.Variable + " is not set)", Clock: clock,
                Locked: test ? null : Mantle.App.Features.Unfold.UnfoldSystem.Locked, SinceInputMs: test ? null : Mantle.App.Features.Unfold.UnfoldSystem.SinceInputMs,
                OthersUse: test ? null : Mantle.Core.Features.LookAway.CameraUse.Read));
        });
        // ---- end look-away wiring
        // ---- Mantle Settings wiring (round 3a): [Feature("settings")] opens and closes the island (Surfaces/Settings) on its UI
        // thread; until that surface is made (StartSurfaces, below) an open is refused in words. The switcher's settings go
        // through the bus (caller "settings"). Win+I is taken only while the feature is on and healthy.
        parts.Run("settings", "Mantle Settings", () => {
            var settingsBus = _bus!;
            Mantle.Core.Features.Settings.SettingsFeature.Configure(new(
                Show: Mantle.App.Surfaces.SettingsIsland.SettingsSurface.Ask,
                Call: (name, args) => settingsBus.CallAsync(name, args, "settings"),
                Clock: clock,
                Hide: Mantle.App.Surfaces.SettingsIsland.SettingsSurface.Close,
                // ---- settings options wiring (lane n-join): Windows' own folder dialog for a folder setting; never in a --test run
                PickFolder: Mantle.App.Surfaces.SettingsIsland.SettingsSurface.Pick,
                // ---- settings window wiring (lane n-settings-window)
                Behind: Mantle.App.Surfaces.SettingsIsland.SettingsSurface.Behind,
                Glass: Mantle.App.Surfaces.SettingsIsland.SettingsSurface.Glass,
                // the switches name only the windows that can really be kept
                KeepReady: _keepReady = new KeepReady(_stores.Open(KeepReady.FileName), log, "settings", "taskmgr", "files", "taskview"),
                LogFile: Host.Paths.LogFile,
                OpenWindows: uri => OpenWindowsPage(uri, test, log),
                Ended: Mantle.App.Surfaces.SettingsIsland.SettingsDesk.Drop));
            var settingsEvents = _events!; var settingsLoop = _hostLoop!;
            // the window's own tests add a section with every kind of row, over made-up answers; never outside --test
            bool settingsTestPages = test && Host.Env("MANTLE_SETTINGS_TEST_PAGES") == "1";
            Mantle.App.Surfaces.SettingsIsland.SettingsDesk.Configure(() =>
            {
                if (Mantle.Core.Features.Settings.SettingsFeature.Current is not { } f) return null;
                Mantle.Core.Features.Settings.Kit.ISettingsRoad road = f.Road(settingsBus, settingsEvents, Mantle.App.Surfaces.SettingsIsland.SettingsSurface.Owner);
                System.Collections.Generic.IReadOnlyList<Mantle.Core.Features.Settings.Kit.SectionSource> all = Mantle.Core.Features.Settings.Kit.SettingsMap.Real;
                if (settingsTestPages)
                {
                    road = new Mantle.Core.Features.Settings.SettingsTestPages.Road(road, () => clock.NowMs);
                    all = [.. all, Mantle.Core.Features.Settings.SettingsTestPages.Source];
                }
                return new Mantle.Core.Features.Settings.Kit.SettingsWindowModel(() => new Mantle.Core.Features.Settings.Kit.SettingsMap(all, log), road, clock,
                    Mantle.Core.Features.LauncherIndex.SettingsTable.Pages, log);
            }, a => settingsLoop.Post(a));
        });
        // ---- end settings window wiring
        // ---- round 3c: Mantle's task manager. The window is Surfaces/TaskManagerWindow/TaskMgrSurface (so Window is true and
        // Ctrl+Shift+Esc is taken while the feature is on, healthy and no game runs). Its icons come through the shared
        // IconResolver class on the sidecar's "icon" verb (the launcher's and the bar's road), a few per sample, on the host thread.
        parts.Run("taskmgr", "Task Manager", () => {
            var tmPlatform = _platform;
            var tmIcons = new Mantle.Core.Features.Icons.IconResolver(Mantle.Core.Features.Run.LauncherService.SidecarOf(tmPlatform), () => loop.NowMs,
                () => tmPlatform.Status.Ready ? null : (tmPlatform.Status.Reason.Length > 0 ? tmPlatform.Status.Reason : "it is not running"));
            Mantle.Core.Features.TaskManager.TaskMgrFeature.Configure(new(Window: true, Clock: clock,
                Icon: async path => (await tmIcons.ForAsync(new[] { path }).ConfigureAwait(true)).Icon, MantlePid: Environment.ProcessId));
        });
        // ---- screen recording wiring (lane rec-1221)
        // One recorder process per recording, and NOT in the kill-on-close job: when Mantle dies its stdin closes and it finishes
        // the file itself. In a --test run it records only the stand-in window the test names.
        parts.Run("screenrec", "Screen recording", () => {
            Mantle.Core.Features.ScreenRec.ScreenRecFeature.Configure(new(
                Launcher: new ProcessSidecarLauncher(loop, null, "a recorder outlives Mantle just long enough to finish its file"),
                Exe: sidecarExe, Clock: clock,
                Pick: () => Mantle.Core.Features.ScreenRec.RegionRecorder.PickAsync(_bus!), Shell: Mantle.App.Surfaces.ScreenRec.RecWindow.Open,
                StandIn: test ? Host.Env("MANTLE_REC_TEST_STANDIN") : null));
        });
        // ---- end screen recording wiring
        // ---- clips wiring (lane rec-1221)
        // A --test run lists only the folder its test names (else an empty one under %TEMP%), never sends a key, and puts deleted
        // clips in the folder its test names, never in the Recycle Bin.
        parts.Run("clips", "Clips", () => {
            Mantle.Core.Features.Clips.ClipsFeature.Configure(new(Surface: Mantle.App.Surfaces.Clips.ClipsBridge.It.On(loop.Post),
                DataRoot: Host.Paths.DataRoot, Clock: clock, Folder: test ? Host.Env("MANTLE_CLIPS_TEST_FOLDER") : null,
                FakeRecorder: test && Host.Env("MANTLE_CLIPS_TEST_FAKEREC") == "1", TestBin: test ? Host.Env("MANTLE_CLIPS_TEST_BIN") : null));
        });
        // ---- end clips wiring
        // ---- screenshot wiring (lane n-shot-overlay): what [Feature("screenshot")] cannot do itself: plain text on the clipboard
        // (Copy text, Copy path) on the UI thread, Windows' own snip when Mantle's overlay fails, the saved picture and its folder.
        // A --test run is a dry run in the feature: nothing is written or opened.
        // Record in the overlay is the screen recorder above, over its own commands (a UI test may ask for one that records nothing).
        parts.Run("screenshot", "Screenshots", () => {
            Mantle.Core.Features.Screenshot.ScreenshotFeature.Configure(new(Clock: clock,
                Clipboard: new Mantle.App.Surfaces.Screenshot.ShotClipboard(work => _queue?.PostUi("app work", () => { if (UiExitGate.App.Pass("screenshot text")) work(); }) ?? false),
                OpenUri: Mantle.App.Surfaces.Screenshot.ShotOpen.Uri, OpenFile: Mantle.App.Surfaces.Screenshot.ShotOpen.File,
                ShowInFolder: Mantle.App.Surfaces.Screenshot.ShotOpen.InFolder,
                Recorder: Mantle.App.Surfaces.Screenshot.ShotTestRecorder.For(test)
                    ?? new Mantle.Core.Features.ScreenRec.RegionRecorder(_bus, _events, m => log("[screenrec] " + m))));
        });
        // ---- end screenshot wiring ----
        // ---- files wiring (lane n-files)
        // Mantle's Files window is Surfaces/Files (so Window is true and Win+E is taken while the feature is on and healthy).
        parts.Run("files", "Mantle Files", () => {
            Mantle.Core.Features.Files.FilesFeature.Configure(new(Window: true, Clock: clock, DataRoot: Host.Paths.DataRoot,
                // "More" in the right-click menu: this program once more, with a hidden switch, only while that menu is in use
                Menus: Mantle.Core.Features.Files.Menu.FilesMenuChild.Of(Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, "MantleNative.exe")),
                // a --test run reads Windows' clipboard only when the test put the files there itself; it never writes it
                ClipHolds: !test || Environment.GetEnvironmentVariable("MANTLE_FILES_CLIPBOARD") == "1" ? Mantle.Core.Features.Files.FilesFeature.ClipHoldsFiles : null,
                // a --test run may write only inside the test's own sandbox folder; without one Core refuses every write
                Sandbox: test ? Mantle.Core.Features.Files.FilesPaths.SandboxRoot(Environment.GetEnvironmentVariable("MANTLE_FILES_SANDBOX"), System.IO.Path.GetTempPath(), System.IO.Directory.Exists) : null));
        });
        // ---- end files wiring
        // ---- player wiring (lane n-player2). The window is Surfaces/Player
        parts.Run("player", "Mantle Player", () => {
            Mantle.Core.Features.Player.PlayerFeature.Configure(new(Shell: Mantle.App.Surfaces.Player.PlayerShell.Instance, Owner: Mantle.App.Surfaces.Player.PlayerShell.Owner, Clock: clock, DataRoot: Host.Paths.DataRoot, Files: Host.Files,
                Roots: Mantle.Core.Features.Player.PlayerFeature.RootsFor(test, Host.Env("MANTLE_PLAYER_TEST_ROOTS"),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
                ShowInFiles: p => new(Mantle.Core.Features.Files.FilesFeature.Current is { } files ? files.Open(p, null, "Mantle Player") is { Ok: false } no ? no.Error : null : "Mantle Files is not running"),
                Explorer: Mantle.App.Surfaces.Screenshot.ShotOpen.InFolder,
                // lane n-todo: the real registry only in a live run; Settings > Apps > Default apps reads it, and only its two buttons change it
                Defaults: new(Environment.ProcessPath ?? ""), OpenPage: uri => OpenWindowsPage(uri, test, log),
                Registry: Host.Args.Kind == RunKind.Live && !test && !string.IsNullOrEmpty(Environment.ProcessPath) ? new Mantle.App.Surfaces.Player.PlayerRegistry() : null));
        });
        // ---- end player wiring
        // ---- layouts wiring (lane n-layouts): the launcher's "Layout: <name>" rows, filled by the feature; made here because
        // the features load before the launcher does. An unreadable or partly bad layouts.json is copied aside, not lost.
        var layoutRows = new Mantle.Core.Features.Run.LauncherLayouts();
        parts.Run("layouts", "Layouts", () => {
            Mantle.Core.Features.Layouts.LayoutsFeature.Configure(new(Clock: clock, Launcher: layoutRows));
        });
        // ---- end layouts wiring
        // ---- end stage 10 feature wiring
        _features = new FeatureHost(new FeatureHostOptions {
            Flags = new FeatureFlags(test, live), Platform = _platform, Commands = _bus, Events = _events, Stores = _stores,
            State = _hub, Log = log, Clock = clock,
        });
        _features.HoldPresses();        // until StartSurfaces' surfaces are made (lane n-uifix1)
        PressesDuringRest(_features);   // lane n-bar-panels
        // features.list always; features.fire only in a --test run (its [Command] When = TestRun), both generated
        _offs.Add(Catalogs.Register(_bus, new FeatureCommands(_features)));
        _offs.Add(Catalogs.Register(_bus, new HostCommands(_hub, RestoreAsync, why => Quit(why, 0), () => { _platform.Retry(); return "asked the sidecar to start again"; }, RestartAsync)));
        _offs.Add(Catalogs.RegisterStatic(_bus));
        FeatureSeam.Start(_hub, () => _features.Load(Catalogs.Features), log);

        // the tray and the shell shortcuts (feature-host-2)
        _hotkeys = Mantle.App.Shell.Tray.ShellTray.MakeHotkeys(test, loop.Post, log);
        Mantle.App.Shell.Tray.ShellTray.RegisterShortcuts(_hub, test, _hotkeys, why => _supervisor?.StandDown(why), RestoreAsync, why => Quit(why, 0),
            () => { _features?.NewerPress(ShellShortcutsKey); _ = SurfaceControl.ToggleFromKey(_surfaceControl!, "launcher", ShellShortcutsKey, log); }, log);   // main.js toggleLauncher('Alt+Space')
        _tray = new TrayController(new TrayOptions {
            Icon = Mantle.App.Shell.Tray.ShellTray.MakeIcon(test, loop.Post, log), Clock = clock, Commands = _bus, Test = test, State = _hub,
            Features = _features, Log = log, Switcher = () => _switcherTray,   // switcher wiring (lane n-switch-audit): SWI-128
            Problems = () => ShellStateHub.Problems(_hub.Current).Select(p => new TrayProblem(p.Piece, p.Reason)).ToArray(),
            SidecarStatus = () => _platform.Status.Reason, SidecarGaveUp = () => _platform.GaveUp, Recovery = Recovery,
            StandDown = why => _supervisor?.StandDown(why), Restore = RestoreAsync, Quit = why => Quit(why, 0),
            OpenWallpapers = WallpapersFromTray,   // lane n-wall-window
            Update = () => _updateRow,   // lane n-updates
            ShowLauncher = LauncherFromTray,   // launcher wiring (lane native-launcher): LAU-006
            Report = via => new ValueTask<string>(Report(via, Recovery())),
            WriteTestReport = text => Host.Files.WriteAtomic(System.IO.Path.Combine(Host.Paths.DataRoot, "diagnostic-report.txt"),
                System.Text.Encoding.UTF8.GetBytes(text), System.IO.Path.Combine(Host.Paths.DataRoot, "diagnostic-report.txt.tmp")),
        });
        if (_tray.Start() is { } trayWhy) log("mantle: tray: " + trayWhy);

        // the look (main.js getTheme + getLook): theme.json and look-sync.json through the ONE gate's stores, look.json
        // through its writer (only a --live sole shell writes the user's own; test and scratch runs their own folder)
        string themeKey = ThemeKey;
        parts.Run("look", "Colours and theme", () => {
            if (themeKey != ThemeCore.PersonalizeKey) log($"theme: this test run follows Windows' mode from HKCU\\{themeKey} (MANTLE_TEST_THEME_KEY), never the user's own");
            _look = new LookShell(new LookShellOptions {
                Stores = _stores, Files = Host.Files, LookDir = Host.Paths.LookSyncDir, WindowsMode = () => ThemeCore.ReadWindowsMode(themeKey),
                Post = loop.Post, Events = _events, Log = Host.Log, PinnedTheme = Host.Args.Theme, Test = Host.Args.Test,
                Busy = () => ToastQueue.Busy(Mantle.App.Surfaces.Bar.Frame.BarFront.Read(), Games), Later = (after, run) => loop.Delay(after, run),
            });
            _offs.Add(Catalogs.Register(_bus, _look));
            _look.Shown += p => {
                ThemeNow = p;
                if (!UiExitGate.App.Pass("a theme change")) return;   // lane quit-exit (c): not onto windows that are closing
                _queue?.PostUi("app work", () => { if (UiExitGate.App.Pass("a theme change")) Mantle.Core.Logging.UiSlice.Run("the host's theme", null, () => UiTimed("theme: the bar taking the host's theme", () => ThemeShown?.Invoke(p))); });
            };
            ThemeNow = _look.Payload();
            _look.Start();
        });
        if (_look is { } look) {
            parts.Run("glass", "The see-through look", () => {
                if (_queue != null) Mantle.App.Shell.Glass.DesktopGlass.Feed(look.Look, _queue);   // the see-through look's still and tint (look.md)
                if (_queue != null) Mantle.App.Shell.Windowing.WindowTidy.Start(_queue);   // closed windows give back what they held (lane n-mem)
                // lane r10-look: Mantle publishes look.json `desktop` (Windows' wallpaper and its still; no top band on v2, lane
                // r13-desktop-record), even with sync off; a game rest keeps the last record
                Mantle.App.Shell.Glass.DesktopPublish.Start(look.Look, Host.Files, () => _rest?.RestingWhy);
            });
            parts.Run("theme", "Following the theme", () => {
                look.FollowWindows(themeKey);   // Match Windows follows a change at once (RegNotifyChangeKeyValue), not by polling
                log($"theme: Mantle is {look.Now}; the host's theme reaches {ThemeShown?.GetInvocationList().Length ?? 0} surface(s) directly" +
                    (ThemeShown == null ? " (the bar still follows theme.json itself)" : ""));
                // main.js replayAnswer('theme'): a surface that subscribes gets the theme now, so its first frame is right
                _offs.Add(_events.Replay("theme", () => look.Payload()));
            });
        }
        // ---- launcher wiring (lane native-launcher): apps.index / apps.search / apps.launch, the index warmed at start (LAU-017).
        // A --test run indexes only the scratch fixture MANTLE_TEST_LAUNCHER_DIR names, never the machine's Start Menu.
        parts.Run("launcher", "The launcher", () => {
            string launcherWhy = "";
            var launcherInputs = test ? Mantle.Core.Features.LauncherIndex.IndexInputs.ForTestRun(Host.Env(Mantle.Core.Features.LauncherIndex.IndexInputs.TestDirEnv), out launcherWhy)
                : Mantle.Core.Features.LauncherIndex.IndexInputs.ForWindows();
            if (test) log("launcher: " + launcherWhy);
            var launcher = new Mantle.Core.Features.Run.LauncherService(launcherInputs, test, Host.Log) { Layouts = layoutRows };   // lane n-layouts
            _offs.Add(Mantle.Core.Features.Run.LauncherCommands.Register(_bus, new Mantle.Core.Features.Run.LauncherCommands(launcher)));
            // the rows' icons: the sidecar's "icon" / "app" through the shared IconResolver (main.js makeIconResolver); its own cache
            var launcherPlatform = _platform;
            var launcherIcons = new Mantle.Core.Features.Icons.IconResolver(Mantle.Core.Features.Run.LauncherService.SidecarOf(launcherPlatform), () => loop.NowMs,
                () => launcherPlatform.Status.Ready ? null : (launcherPlatform.Status.Reason.Length > 0 ? launcherPlatform.Status.Reason : "it is not running"));
            launcher.IconSource = path => launcherIcons.ForAsync(new[] { path });
            // round 3a: the "Mantle Settings" row opens Mantle's island (host thread, where apps.launch runs); else Windows' own
            launcher.OpenSettings = via => Mantle.Core.Features.Settings.SettingsFeature.Current is { } st
                ? (st.Open(default, via) is { Ok: false } no ? no.Error ?? "it did not open" : null)
                : "Mantle Settings is not running";
            launcher.OpenForPress = _features.OpenPressed;   // a row pressed during a game wakes that one window, as the bar's icon does
            // Lock, Sleep and the window actions go to the sidecar through the platform (LauncherPower), on the host thread
            launcher.Platform = launcherPlatform;
            // LAU-080: the launcher says when the helper (its icons) is not answering, and stops saying it when it is back
            Mantle.App.Surfaces.Launcher.LauncherSurface.Helper = () => launcherPlatform.Status;
            _offs.Add(launcherPlatform.OnStatus(_ => _queue?.PostUi("app work", Mantle.App.Surfaces.Launcher.LauncherSurface.HelperChanged)));
            // LAU-004 / LAU-260: the bar's Start button toggles the launcher by itself (Surfaces/Bar/Frame/BarWindow.Start.cs)
            // the launcher searches the host's snapshot on its own thread (no bus hop per keystroke: LAU-016 latency)
            Mantle.App.Surfaces.Launcher.LauncherSurface.Service = launcher;
            _ = launcher.IndexAsync();
        });
        // ---- end launcher wiring
        // ---- desktop wiring (lane native-r7-desktop): the desktop layer's live attach / recheck use the sidecar's desktop
        // verb on the host thread (never sent in --test) and set the "desktop" state piece there; a hot corner opens the
        // launcher through the surface host (a --test run only looks for it). Before StartSurfaces: the layer is AtStart.
        parts.Run("desktop", "The desktop layer", () => {
            Mantle.App.Surfaces.Desktop.DesktopSurface.Wire(_platform, loop.Post, change => _hub!.Set(change), () => _tray?.Paused == true);
        });
        // a hot corner set to Quick settings toggles the bar's panel on its right cluster (CORN-053/054): run on the bar's
        // thread, answered within 1500 ms or said in words; a --test run only looks for the panel
        parts.Run("corners", "Hot corners", () => {
            Mantle.Core.Features.Corners.CornersFeature.ToggleQs = dry => {
                if (_window is not { } bar) return System.Threading.Tasks.Task.FromResult(new Mantle.Core.Features.Corners.CornerFx(false, "there is no bar to open it on", dry));
                var done = new System.Threading.Tasks.TaskCompletionSource<Mantle.Core.Features.Corners.CornerFx>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                // on the corners' own thread: the queue taken at the start, never the window's (only the UI thread may read that)
                if (!_queue.PostUi("app work", () => {
                    try { var r = bar.ToggleQuickSettingsFromCorner(dry); done.TrySetResult(new(r.Ok, r.Why, DryRun: dry && r.Ok, Closed: r.Closed)); }
                    catch (Exception e) { done.TrySetResult(new(false, "the bar could not open it: " + PlatformWords.Why(e), dry)); }
                })) return System.Threading.Tasks.Task.FromResult(new Mantle.Core.Features.Corners.CornerFx(false, "there is no bar to open it on", dry));
                return Mantle.Core.Features.Corners.CornerQs.Within(done.Task, Mantle.Core.Features.Corners.CornerQs.AckMs, dry);
            };
            Mantle.Core.Features.Corners.CornersFeature.OpenLauncher = dry => {
                if (_surfaceControl is not { } sc) return new Mantle.Core.Features.Corners.CornerFx(false, "this Mantle has no launcher to open", dry);
                if (dry) return new Mantle.Core.Features.Corners.CornerFx(true, DryRun: true);
                _features?.NewerPress("a hot corner");
                _ = sc.RunAsync("show", "launcher", "a hot corner");
                return new Mantle.Core.Features.Corners.CornerFx(true);
            };
        });
        // ---- end desktop wiring
        StartSurfaces(log);
        // ---- quick settings wiring (lane native-bar-qs): qs.get / qs.set / qs.watch / qs.audio.sessions / qs.audio.session
        // from the generated catalog, on the sidecar's own verbs; a --test run's sets are dry runs (QsService), and
        // MANTLE_TEST_QS (test only) replaces the sidecar's readings with made-up ones. The bar's panel reaches them through
        // its own SurfaceLink (caller "bar"), handed to the UI thread. The power mode row is [Feature("powermode")].
        Mantle.Core.Features.QuickSettings.QsService? made = null;
        parts.Run("qs", "Quick settings", () => {
            var qs = new Mantle.Core.Features.QuickSettings.QsService(new Mantle.Core.Features.QuickSettings.QsOptions {
                Platform = _platform, Events = _events, Host = loop, Test = test, Log = log, Fixture = test ? Host.Env("MANTLE_TEST_QS") : null,
                Commands = _bus,   // n-bar-qs: Focus starts and cancels its timer through the bus
            });
            made = qs;
            _offs.Add(Mantle.Core.Features.QuickSettings.QsCommands.Register(_bus, new Mantle.Core.Features.QuickSettings.QsCommands(qs)));
            // ---- quick settings tiles wiring (lane n-bar-qs): the tray switch "qstiles" and Focus's record
            Mantle.Core.Features.QuickSettings.QsTilesFeature.Attach(qs);
            // ---- end quick settings tiles wiring
            {
                Func<Action, bool> postUi = PostBarLink;
                var qsLink = new SurfaceLink("bar", new SurfaceWires { PostUi = postUi, PostHost = loop.Post, Bus = _bus, Events = _events, Feed = _feed ?? new StateFeed(_hub!.Current, postUi, log), Log = Host.Log });
                if (!postUi(() => _window?.AttachQuickSettings(qsLink))) log("qs: the UI thread is gone, so the bar's panel was not attached");
            }
        });
        // ---- end quick settings wiring
        // ---- bar readouts wiring (lane n-bar-qs): the speaker, network and battery readings of the bar ("volume", "net" and
        // "battery", with volume.get / volume.set / net.get / battery.get), on the sidecar's watches; the bar hears them on the
        // quick settings link above
        if (made is { } readQs) parts.Run("readouts", "Volume, network and battery on the bar", () => {
            _readouts = new Mantle.Core.Features.QuickSettings.BarReadouts(new Mantle.Core.Features.QuickSettings.ReadoutOptions {
                Platform = _platform, Events = _events, Host = loop, Qs = readQs, Log = log, Quitting = () => _shutdown.Started,
            });
            _offs.Add(_readouts);
            _offs.Add(Mantle.Core.Features.QuickSettings.ReadoutCommands.Register(_bus, new Mantle.Core.Features.QuickSettings.ReadoutCommands(_readouts)));
        });
        // ---- end bar readouts wiring
        // ---- calendar wiring, part 2 (lane native-r7-calendar): the clock's flyout hears gcal.status / gcal.events and calls
        // gcal.* through its own SurfaceLink (caller "bar"); "Notifications" presses win+n through the sidecar until Mantle's
        // own centre is native (a --test run logs a dry run and presses nothing).
        parts.Run("calendar", "The bar's calendar", () => {
            Func<Action, bool> postUi = PostBarLink;
            var calLink = new SurfaceLink("bar", new SurfaceWires { PostUi = postUi, PostHost = loop.Post, Bus = _bus, Events = _events, Feed = _feed ?? new StateFeed(_hub!.Current, postUi, log), Log = Host.Log });
            var calPlatform = _platform!;
            // asked from the UI thread, run on the host thread (the platform's own), answered back
            Func<string, System.Threading.Tasks.Task<string?>> keys = combo => {
                var tcs = new System.Threading.Tasks.TaskCompletionSource<string?>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
                async System.Threading.Tasks.Task Press()
                {
                    try {
                        var r = await calPlatform.CallAsync("keys", new System.Text.Json.Nodes.JsonObject { ["combo"] = combo }, TimeSpan.FromMilliseconds(3000)).ConfigureAwait(true);
                        tcs.TrySetResult(r.Ok ? null : r.Error ?? "the sidecar did not answer");
                    } catch (Exception e) { tcs.TrySetResult(PlatformWords.Why(e)); }
                }
                loop.Post(() => { _ = Press(); });
                return tcs.Task;
            };
            if (!postUi(() => _window?.AttachCalendar(calLink, keys))) log("cal: the UI thread is gone, so the bar's calendar was not attached");
        });
        // ---- notifications wiring (lane native-r7-notif): notifs.get / seen / remove / clear / open, tray.list, tray.click and
        // sys.keys (Features/Notifications), and the "notifications" and "tray" events (replayed). A --test run never reads or
        // changes Windows' notifications or tray: MANTLE_TEST_NOTIFS and MANTLE_TEST_TRAY are the lists, and every dismiss,
        // open, click and key press is a dry run (logged, nothing sent).
        parts.Run("notifs", "The notification centre", () => {
            // "@<file>": the list is read from that file (a parity run's lists, with pictures, outgrow an environment variable)
            string? FixtureOf(string key)
            {
                string? v = Host.Env(key);
                if (v is not { Length: > 1 } || v[0] != '@') return v;
                try { return System.IO.File.ReadAllText(v[1..]); }
                catch (Exception e) { log($"{key} names the file {v[1..]}, which could not be read ({PlatformWords.Kind(e)}), so the test list is empty"); return null; }
            }
            var notifs = new Mantle.Core.Features.Notifications.NotificationCentre(new() {
                Platform = _platform, Events = _events, Clock = clock, Test = test, Log = log, State = _hub,
                Files = Host.Files, SeenFile = System.IO.Path.Combine(Host.Paths.DataRoot, "notifications-seen.json"),
                Fixture = test ? FixtureOf("MANTLE_TEST_NOTIFS") : null,
                AccessProblem = () => Mantle.App.Surfaces.Bar.Frame.Chips.NotificationAccess()?.Reason,
            });
            var area = new Mantle.Core.Features.Notifications.NotificationArea(new() {
                Platform = _platform, Events = _events, Clock = clock, Test = test, Log = log, State = _hub,   // r19 item 5: the "tray" piece
                Fixture = test ? FixtureOf("MANTLE_TEST_TRAY") : null, OwnExe = Environment.ProcessPath,
                Session = Mantle.Core.Features.Unfold.SessionSignals.Shared,
            });
            _offs.Add(Mantle.Core.Features.Notifications.NotificationCommands.Register(_bus, new(notifs, area)));
            _offs.Add(notifs); _offs.Add(area);
            notifs.Start(); area.Start();
            loop.Post(() => Mantle.Core.Features.Toasts.ToastsFeature.UseList(notifs));   // lane n-toasts: the banners listen to this one reader
            // the bar's bell, centre, tray strip, chips and More menu reach them through their own link (caller "bar")
            Func<Action, bool> postUi = PostBarLink;
            // its own state feed (the surfaces' one is made later, in StartSurfaces): the chips follow every state change
            var r7Feed = new StateFeed(_hub!.Current, postUi, log);
            _offs.Add(_hub.OnChange(r7Feed.Push));
            var r7Link = new SurfaceLink("bar", new SurfaceWires { PostUi = postUi, PostHost = loop.Post, Bus = _bus, Events = _events, Feed = r7Feed, Log = Host.Log });
            if (!postUi(() => _window?.AttachNotifications(r7Link))) log("notifs: the UI thread is gone, so the bar's centre was not attached");
        });
        // ---- end notifications wiring
        // ---- media wiring (lane native-r7-media): media.get / media.select / media.control / media.card and the replayed "media"
        // payload (main.js mediaRead/mediaPush). A --test run's controls are dry runs; MANTLE_TEST_MEDIA (test only) replaces
        // the sidecar's sessions with made-up ones. The bar's chip and card reach it through their own SurfaceLink.
        parts.Run("media", "Media controls", () => {
            var media = new Mantle.Core.Features.Media.MediaService(new Mantle.Core.Features.Media.MediaOptions {
                Platform = _platform, Events = _events, Host = loop, Test = test, Log = log, DataDir = Host.Paths.DataRoot,
                FlagGuard = Host.Args.Has("media-guard"), FlagControls = Host.Args.Has("media-controls"),
                Fixture = test ? Host.Env("MANTLE_TEST_MEDIA") : null,
            });
            _media = media;
            _offs.Add(Mantle.Core.Features.Media.MediaCommands.Register(_bus, new Mantle.Core.Features.Media.MediaCommands(media)));
            // lane r10-autopause: [Feature("autopause")] reads NOW PLAYING through this MediaService (its newest payload and its
            // watch; looked up again at every coexistence check, so it may arrive after the feature installed).
            Mantle.Core.Features.AutoPause.AutoPauseFeature.ConfigureMedia(new(() => media.Last, fn => media.OnMedia(fn)));
            // end lane r10-autopause
            // ---- Spotify wiring (lane n-bar-media): its feature asks what plays, and never closes a Spotify for a game
            Mantle.Core.Features.Spotify.SpotifyFeature.ConfigureMedia(() => media.Last);
            // ---- end Spotify wiring
            // the top bar steps aside for a full-screen video whose own media session plays (lane n-topbar)
            Mantle.Core.Features.TopBar.TopBarFeature.ConfigureMedia(() => media.Last, fn => media.OnMedia(fn));
        });
        parts.Run("barlinks", "The bar's music, downloads and chat count", () => {
            Func<Action, bool> postUi = PostBarLink;
            var mediaLink = new SurfaceLink("bar", new SurfaceWires { PostUi = postUi, PostHost = loop.Post, Bus = _bus, Events = _events, Feed = _feed ?? new StateFeed(_hub!.Current, postUi, log), Log = Host.Log });
            if (!postUi(() => _window?.AttachMedia(mediaLink))) log("media: the UI thread is gone, so the bar's chip was not attached");
            // lane native-r7-media4: the Downloads shelf ([Feature("downloads")]) on the same link
            if (!postUi(() => _window?.AttachDownloads(mediaLink))) log("downloads: the UI thread is gone, so the bar's shelf was not attached");
            if (!postUi(() => _window?.AttachHelmBadge(mediaLink))) log("helmbadge: the UI thread is gone, so the bar's count discs were not attached");
        });
        // ---- end media wiring
        // main.js restMantle: host.rest(on, why) destroys the surfaces (the surface host hears "mantle.rest"),
        // hands the Win key to Windows' Start and trims; the wake makes the AtStart surfaces again. The bar and its app bar
        // are kept, as Electron keeps them. No game calls it any more (game mode takes nothing away); --test-rest does.
        parts.Run("rest", "Resting", () => {
            var surfaces = _surfaces;
            _rest = new RestCoordinator(new RestOptions {
                Platform = _platform, Events = _events, State = _hub, Clock = clock, Features = _features, Test = test,
                NoLauncher = Host.Env("MANTLE_NO_LAUNCHER") == "1" || !SurfaceHost.Builds(ShellRestParts.Launcher),
                Closing = () => _shutdown.Started, Log = l => log("mantle: " + l),
                // the UI thread runs its jobs in order, so this one ends after the wake's own, which made them again
                MadeAgain = surfaces == null ? null : async () => await surfaces.OnUiAsync(_ => "") is { Length: > 0 } bad ? bad : null,
                // lane r17-wintap: the same gate as ShellGuard's Blocked, and the hook's solo Win tap toggles the launcher
                // (main.js toggleLauncher('the Win key'); the Alt+Space road)
                Blocked = () => _platform!.BlockedReason(),
                OnWinTap = () => { if (_surfaceControl is { } sc) _ = SurfaceControl.ToggleFromKey(sc, "launcher", "the Win key", log); else log("mantle: the Win key: the surfaces are not set up, so the launcher did not open"); },
                Parts = new ShellRestParts(new ShellRestPartsOptions {
                    Made = () => surfaces?.Made ?? Array.Empty<string>(),
                    BarOpen = () => _barOpen,
                    HideLauncher = why => surfaces?.PostUi(() => surfaces.Set?.HideForRest(ShellRestParts.Launcher, why)),
                    Wallpaper = why => _walls?.Owner.Rest(why) ?? false,   // lane n-wall-player
                }),
            });
            _rest.TrimSoon("60 s after start");
        });
        // ---- bar shell wiring (lane n-bar): the edge brings the bar up over a listed game (Bar/Frame/BarWindow.Frame.cs, RevealGate)
        parts.Run("bargames", "The bar over a game", () => { if (_window is { } bar) bar.Games = () => Games; });
        // ---- end bar shell wiring
        // ---- wallpapers wiring (lane n-wall-player): the one owner of the wallpaper library; the desktop layer plays what it
        // says. It hears battery, lock and sleep from what already watches them, a rest from the hold above.
        parts.Run("wallpapers", "Wallpapers", () => {
            _walls = new Mantle.App.Features.Wallpapers.WallpaperHost(_platform, loop, change => _hub!.Set(change), live, l => log("wallpapers: " + l));
            _offs.Add(_walls);
            _offs.Add(_events!.Subscribe<Mantle.Core.Features.QuickSettings.Readout>(Mantle.Core.Features.QuickSettings.BarReadouts.BatteryEvent, r => _walls?.Owner.Battery(r.Json())));
            if (_readouts?.Battery is { } power) _walls.Owner.Battery(power);
            SessionWindow.Power = what => _hostLoop?.Post(() => _walls?.Power(what));
            if (SessionWindow.NoLock != "") _walls.Power(new(null, null, SessionWindow.NoLock));
            _walls.Owner.Start();
            // the window that shows it (lane n-wall-window): the tray, the launcher, the desktop's menu and Settings all send wallpaper.open
            _offs.Add(Catalogs.Register(_bus, Mantle.App.Surfaces.WallpapersIsland.WallpapersSurface.Commands = new Mantle.Core.Features.Wallpapers.Window.WallpaperWindowCommands(
                _surfaceControl, () => _walls?.Owner.Walls is { } w ? new Mantle.Core.Features.Wallpapers.Window.LibraryShelf(w, test) : null,
                () => _walls?.Owner.Reason ?? "the wallpaper library is not open yet", Host.Files, Host.Paths.DataRoot, () => Mantle.App.Shell.Glass.DesktopPublish.Follow) {
                    Browser = page => test ? "Test run, nothing opened" : Mantle.App.Surfaces.WallpapersIsland.WallpapersSurface.InBrowser(page, log),   // lane n-welcome
                }));
            Mantle.App.Surfaces.WallpapersIsland.WallpapersSurface.DidNotOpen = why => _hostLoop?.Post(() => _tray?.Notice("Wallpapers did not open", why));
        });
        // ---- end wallpapers wiring
        // ---- unfold wiring (lane n-unfold): the lock and the unlock, from the same window that tells the wallpapers
        parts.Run("unfoldlock", "Unfold at the lock", () => {
            if (!test) SessionWindow.Power += what => { if (what.Locked is { } locked) _hostLoop?.Post(() => Mantle.Core.Features.Unfold.SessionSignals.Shared.Raise(locked)); };
        });
        // ---- end unfold wiring
        // ---- welcome wiring (lane n-welcome): 1.2 s after the bar's first frame a due welcome opens; a game, a pause or a lock
        // holds it, and the end of one is heard here. Nothing of it runs before the bar is drawn.
        parts.Run("welcome", "The welcome", () => {
            var welcome = new Mantle.Core.Features.Welcome.WelcomeCommands(new() {
                Host = Host.Welcome, Surfaces = _surfaceControl!, Clock = clock, Log = l => log("welcome: " + l),
                Busy = () => _rest?.RestingWhy ?? Games.PlayingWhy
                    ?? (!test && Mantle.App.Features.Unfold.UnfoldSystem.Locked() == true ? "the PC is locked" : _tray?.Paused == true ? "Windows' taskbar was put back" : null),
            });
            _offs.Add(welcome); _offs.Add(Catalogs.Register(_bus, welcome));
            _offs.Add(_events!.Subscribe<RestSignal>("mantle.rest", _ => welcome.Changed()));
            if (_features?.GameWatch is { } games) _offs.Add(games.OnChange(_ => welcome.Changed()));
            Mantle.Core.Features.Unfold.SessionSignals.Shared.Locked += _ => welcome.Changed();
            Host.BarReady += () => _hostLoop?.Post(welcome.BarReady);
            if (Host.BarDrawn) welcome.BarReady();
        });
        // ---- end welcome wiring
        // SC-126 (lane r17-wintap): every wake and unlock asks the sidecar to put its hooks back; a failed re-install is the
        // Win key piece until a later one works
        parts.Run("hooks", "The check of the Win key", () => {
            _hookHealth = new HookHealth(_platform, _hub, l => log("mantle: " + l), () => _platform!.BlockedReason());
        });

        // KEY-029: Esc for an open pop-up stays out of the app in front; as every outside watch, only live or when a test asks
        parts.Run("esc", "Esc in pop-ups", () => {
            if (!live && !Host.Args.Has("test-popwatch")) return;
            Mantle.App.Shell.Popups.EscKeep.Wire(loop, new Mantle.Core.Keys.EscLease(_platform, loop, Mantle.App.Shell.Popups.EscKeep.Front, l => log("mantle: " + l)));
            // the Esc of a listed game in front is the game's, also with a pop-up open
            var games = new GameOrRest(_features?.GameWatch, Mantle.App.Shell.Popups.EscKeep.Game);
            _offs.Add(games);
            _offs.Add(_events!.Subscribe<RestSignal>("mantle.rest", sig => games.Rest(sig.On)));
        });

        // the clear-up after closed windows stops every thread for a moment: not while a listed game is in front
        parts.Run("tidy", "The clear-up of closed windows", () => {
            var games = new GameOrRest(_features?.GameWatch, Mantle.App.Shell.Windowing.WindowTidy.Game);
            _offs.Add(games);
            _offs.Add(_events!.Subscribe<RestSignal>("mantle.rest", sig => games.Rest(sig.On)));
        });

        // SAFE-020..024: crash recovery with the native record (MantleNative.exe, never Electron)
        _supervisor = new Supervisor(new SupervisorOptions {
            DataRoot = Host.Paths.DataRoot, Files = Host.Files, Host = loop, SidecarExe = sidecarExe,
            ExePath = Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, "MantleNative.exe"),
            Argv = Host.Args.Raw, Live = live, Test = test, Supervise = Host.Args.Supervise, NoSupervise = Host.Args.NoSupervise,
            ProfileName = Host.Args.ValueOf("profile-name"), AdoptPid = Host.Env("MANTLE_SUPERVISOR_PID"), Log = log,
            Spawn = SpawnSupervisor, Procs = new Mantle.Core.Platform.SupervisorProcs(),
        });
        Environment.SetEnvironmentVariable("MANTLE_SUPERVISOR_PID", null);   // never handed on to the sidecar or to apps
        var sup = _supervisor.Start();
        log($"mantle: crash recovery {(sup.On ? "on" : "off")} ({sup.Via}): {sup.Why}");
        // 4 s, as in main.js: the bar is up by then, so the pop-up is not the first thing on the screen
        if (_supervisor.TakeNotice(rec.At, rec.Restarted, Clock, rec.Words) is { } crashed) {
            crashTold = true;
            _tray?.Request();
            loop.Delay(TimeSpan.FromSeconds(4), () => { if (!_shutdown.Started) _look?.Say(crashed.Title, crashed.Words, () => _tray?.Notice(crashed.Title, crashed.Words)); });
        }

        // CORE-020, LOG-019: Mantle's memory and its helper programs', 30 s after start and every 30 min; none while it rests
        parts.Run("memory", "The memory record", () => {
            _memory = new MemoryLine(loop, () => new (string, int?)[] { ("sidecar", _platform!.Status is { Ready: true } st ? st.Info?.Pid : null), ("crash watcher", _supervisor?.WatcherPid) }, log);
            _offs.Add(_memory);
            _offs.Add(_events!.Subscribe<RestSignal>("mantle.rest", sig => _memory?.Rest(sig.On)));
            _memory.Start();
        });

        // SAFE-017: the dirty-start guard runs BEFORE the sidecar records a new "original"
        var dirty = DirtyStart.Judge(live, ShellStateNote.Read(Host.StateFile));
        if (dirty.RunRestore) {
            var (ok, why) = DirtyStart.RunScript(Host.RestoreScript, Host.StateFile);
            _dirtyNote = " " + DirtyStart.Outcome(ok, Host.RecoveryCommand, why);
        } else if (dirty.Note != null) _dirtyNote = " " + dirty.Note;

        // CORE-023/SAFE-002: every ready asks the protocol age first (with retries), then takes the shell (live only)
        _platform.OnReady(() => _ = OnReadyAsync());
        _platform.Start();
        log(parts.Finished);   // tools/ci.ps1 looks for it: anything thrown above ends the job without it
    }

    /// Alt+Space (ShellShortcuts.Launcher): it toggles the "launcher" surface.
    const string ShellShortcutsKey = Mantle.Core.Keys.ShellShortcuts.Launcher;

    // ---- bar presses during a rest (lane n-bar-panels): what a press on the bar opens while a game runs, and its way back

    /// Host thread, before any surface is made: the feature host hears which surface a press opened, and may have the one
    /// window a feature needs made for it (Mantle Settings, the app volumes).
    void PressesDuringRest(FeatureHost features)
    {
        var loop = _hostLoop!;
        if (_surfaces is not { } surfaces) return;
        surfaces.PressedOpen = (name, open) => loop.Post(() => features.PressedOpen(name, open));
        features.ReadyWindow = name => {
            if (!Shell.Hosting.SurfaceHost.Builds(name)) return System.Threading.Tasks.Task.FromResult<string?>(null);
            var made = new System.Threading.Tasks.TaskCompletionSource<string?>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            if (!surfaces.PostUi(() => {
                try { made.TrySetResult(surfaces.Set is not { } set ? "Mantle is still starting" : set.Ready(name, "a press on the bar") is { Ok: false } no ? no.Said : null); }
                catch (Exception e) { made.TrySetResult(PlatformWords.Why(e)); }
            })) made.TrySetResult("Mantle is closing");
            return made.Task;
        };
        features.DropWindow = name => surfaces.PostUi(() => surfaces.Set?.Gone(name));
    }

    // ---- end bar presses during a rest

    /// One of Mantle's own windows, for Screen time: can it take the keyboard, is it always on top. Null = not one (any more).
    static Mantle.Core.Features.Usage.UsageOwnWindow? UsageOwnWindow(string hwnd)
    {
        if (Mantle.Core.Features.Usage.UsageApps.NormHwnd(hwnd) is not { } n || !long.TryParse(n, out long h)) return null;
        _ = Native.Win32.GetWindowThreadProcessId((IntPtr)h, out uint pid);
        if (pid != (uint)Environment.ProcessId) return null;
        long ex = (long)Native.Win32.GetWindowLongPtr((IntPtr)h, Native.Win32.GWL_EXSTYLE);
        return new(n, (ex & Native.Win32.WS_EX_NOACTIVATE) == 0, (ex & Native.Win32.WS_EX_TOPMOST) != 0);
    }

    // ---- settings window wiring (lane n-settings-window)
    /// Windows' own Settings, for the few pages only it has. A --test run opens nothing. What comes back is the reason alone:
    /// Settings says what did not happen (Words.WindowsDidNotOpen).
    static string? OpenWindowsPage(string uri, bool test, Action<string> log)
    {
        if (test) return "A test run opens nothing in Windows.";
        try
        {
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
            return null;
        }
        // Windows' own words for the code: the exception's message has the address and the folder in it
        catch (System.ComponentModel.Win32Exception e) { return PlatformWords.Windows(e.NativeErrorCode); }
        catch (Exception e) { log("settings: a Windows page did not open: " + PlatformWords.Kind(e)); return PlatformWords.Why(e); }
    }
    // ---- end settings window wiring

    /// The surface host's start (host thread): the UI thread's copy of ShellState (coalesced), then the AtStart
    /// surfaces made on the UI thread, once the bus, the events, the state and the look exist.
    void StartSurfaces(Action<string> log)
    {
        var hub = _hub!; var loop = _hostLoop!; var surfaces = _surfaces;
        if (surfaces == null) { log("surfaces: the surface host was never made, so no surface is made"); _features?.SurfacesMade("there is no surface host"); return; }
        var feed = _feed = new StateFeed(hub.Current, surfaces.PostUi, log);
        _offs.Add(hub.OnChange(feed.Push));
        // a rest ("mantle.rest" from the rest coordinator): every surface destroyed; the AtStart ones made
        // again on the wake, the others on their next use
        _offs.Add(_events!.Subscribe<RestSignal>("mantle.rest", sig => surfaces.PostUi(() => {
            if (surfaces.Set is not { } set) return;
            var names = sig.On ? set.Rest(sig.Why ?? "a game runs") : set.Wake(sig.Why ?? "the rest is over");
            Host.Log.Line($"surfaces: {(sig.On ? "rest" : "wake")}: {(names.Count == 0 ? "nothing to " + (sig.On ? "destroy" : "make again") : (sig.On ? "destroyed " : "made again ") + string.Join(", ", names))}");
        })));
        // ---- keep ready (lane n-settings-app): Settings, the task manager and Files made ahead and hidden, only while their switch is on
        if (_keepReady is { } ready) _parts!.Run("keepready", "Windows kept ready", () => {
            var clock = new HostClock(null, loop);
            Keep("settings", new(Mantle.App.Surfaces.SettingsIsland.SettingsSurface.Keep, Mantle.App.Surfaces.SettingsIsland.SettingsSurface.Ahead,
                Mantle.App.Surfaces.SettingsIsland.SettingsSurface.DropKept, new Mantle.Core.Features.Desktop.SysStats().CpuNow));
            Keep("taskmgr", new(Mantle.App.Surfaces.TaskManagerWindow.TaskMgrSurface.Keep, Mantle.App.Surfaces.TaskManagerWindow.TaskMgrSurface.Ahead,
                Mantle.App.Surfaces.TaskManagerWindow.TaskMgrSurface.DropKept, new Mantle.Core.Features.Desktop.SysStats().CpuNow));
            // Files opens several: one more is kept hidden, the next open takes it and asks for another
            var files = Keep("files", new(Mantle.App.Surfaces.Files.FilesSurface.Keep, Mantle.App.Surfaces.Files.FilesSurface.Ahead,
                Mantle.App.Surfaces.Files.FilesSurface.DropKept, new Mantle.Core.Features.Desktop.SysStats().CpuNow,
                Mantle.Core.Features.Desktop.LowMemory.Now, Mantle.Core.Features.Desktop.LowMemory.When));
            Mantle.App.Surfaces.Files.FilesSurface.Used = () => clock.Post(files.Used);
            KeepReadyWindow Keep(string name, KeepReadyWindow.Parts parts)
            {
                var one = new KeepReadyWindow(name, ready, clock, parts, log);
                _offs.Add(one);
                _offs.Add(_events!.Subscribe<RestSignal>("mantle.rest", sig => one.Rest(sig.On)));
                if (_features?.GameWatch is { } games)
                {
                    one.Game(games.Now.Front is not null);
                    _offs.Add(games.OnChange(now => one.Game(now.Front is not null)));
                }
                return one;
            }
        });
        // ---- end keep ready
        var wires = new SurfaceWires { PostUi = surfaces.PostUi, PostHost = loop.Post, Bus = _bus!, Events = _events!, Feed = feed, Log = Host.Log };
        // The answer comes back to the host thread, which is still in its start job: a press waits until both are over (lane
        // n-uifix1). The surfaces are made one per UI job (lane n-tools2), so it is given by the last of those, not by this one.
        void Made(string? failed) => loop.Post(() => _features?.SurfacesMade(failed));
        if (!surfaces.PostUi(() => {
            try { surfaces.Start(wires, "start", Made); }
            catch (Exception e) { Made("making them threw " + PlatformWords.Kind(e)); throw; }
        })) { log("surfaces: the UI thread is gone, so no surface was made"); Made("the UI thread is gone"); }
    }

    /// --open=&lt;target&gt; from a second start (main.js 'second-instance'): the allow-list again, then the surface of
    /// that name is shown (made on first use). A --test run also opens the build's test stand-ins.
    async Task OpenAsync(string[] argv)
    {
        var req = OpenRequest.From(argv, Host.Args.Test ? SurfaceHost.TestTargets() : null);
        if (req == null) { Host.Log.Line("mantle: a second start asked for a window, but it did not say which one"); return; }
        if (!req.Ok) { Host.Log.Line(req.Line); return; }
        string? no;
        try {
            if (req.Target == "player") no = await PlayerFromSecondAsync(req.Files).ConfigureAwait(true);
            else if (_surfaceControl is { } sc) no = await sc.RunAsync("show", req.Target!, $"a second start (--open={req.Target})").ConfigureAwait(true) is { Ok: false } a ? a.Said : null;
            else no = "the surfaces are not set up";
        }
        catch (Exception e) {
            Host.Log.Line($"mantle: opening {req.Label} for a second start failed: {PlatformWords.Kind(e)}");
            no = PlatformWords.Why(e);
        }
        Host.Log.Line(no == null ? req.Line : $"mantle: a second start asked for {req.Label} (--open={req.Target}), but it did not open: {no}");
        if (no != null) _tray?.Notice(req.Label + " did not open", no);
    }

    /// How long a file opened with Mantle Player waits for a Mantle that is still starting.
    const int PlayerWaitMs = 20000;

    /// <summary>Files for Mantle Player from a second start; null = opened, else why not. Only the feature opens that window (the
    /// surface alone has nothing to show), and a file opened while Mantle is still starting comes before the feature or the
    /// surface is there, so it waits for both. Host thread.</summary>
    async Task<string?> PlayerFromSecondAsync(IReadOnlyList<string> files)
    {
        var took = System.Diagnostics.Stopwatch.StartNew();
        bool said = false;
        while (true) {
            if (_shutdown.Started) return "Mantle is closing";
            // its own answer says when it is switched off or has no window; only "not there yet" is waited for
            if (Mantle.Core.Features.Player.PlayerFeature.Current is { } player && (!player.Ready || Mantle.App.Surfaces.Player.PlayerShell.IsUp))
                return await player.OpenAsync(files, "the command line").ConfigureAwait(true) is { Ok: false } r ? r.Error ?? "it gave no reason" : null;
            if (took.ElapsedMilliseconds > PlayerWaitMs) return "Mantle Player did not start. Open the file again, or restart Mantle";
            if (!said) { said = true; Host.Log.Line("mantle: Mantle Player is not up yet (Mantle is still starting), so the ask waits for it"); }
            await Task.Delay(100).ConfigureAwait(true);
        }
    }

    // ---- launcher wiring (lane native-launcher)
    /// The tray's "Open launcher" (LAU-006). Null = it was asked; an answer that is not ok comes back as the tray's own notice.
    string? LauncherFromTray(string via)
    {
        if (_surfaceControl is not { } sc) return "Mantle is still starting";
        _features?.NewerPress(via);
        _ = Ask();
        return null;
        async Task Ask()
        {
            string? no;
            try { var a = await sc.RunAsync("show", "launcher", via).ConfigureAwait(true); no = a.Ok ? null : a.Said; }
            catch (Exception e) { no = PlatformWords.Why(e); }
            if (no != null) _tray?.Notice("The launcher did not open", no);
        }
    }
    // ---- end launcher wiring

    /// The tray's "Wallpapers" (lane n-wall-window), answered like the launcher's.
    string? WallpapersFromTray(string via)
    {
        if (_surfaceControl is not { } sc) return "Mantle is still starting";
        _features?.NewerPress(via);
        _ = Ask();
        return null;
        async Task Ask()
        {
            string? no;
            try { var a = await sc.RunAsync("show", "wallpapers", via).ConfigureAwait(true); no = a.Ok ? null : a.Said; }
            catch (Exception e) { no = PlatformWords.Why(e); }
            if (no != null) _tray?.Notice("Wallpapers did not open", no);
        }
    }

    /// --test-surface=&lt;show|hide|toggle&gt;:&lt;name&gt; from a second start (test only): through the surface.* commands. front:&lt;title&gt;
    /// puts Mantle's window of that title in front on purpose, for the tests that a quiet show does not (FrontKeptTests);
    /// keysaway:&lt;title&gt; and raise:&lt;title&gt; are for the test that such a window finds its keys again (TopBarHeldTests).
    async Task SurfaceFromSecondAsync(string spec)
    {
        int c = spec.IndexOf(':');
        string verb = c > 0 ? spec[..c] : "?", name = c > 0 ? spec[(c + 1)..] : spec;
        if (verb == "front") { Host.Log.Line($"mantle: test-surface front:{name}: {Shell.Windowing.QuietShow.FrontOnPurpose(name)}"); return; }
        if (verb == "keysaway") { Host.Log.Line($"mantle: test-surface keysaway:{name}: {Shell.Windowing.KeysHome.LoseOnPurpose(name)}"); return; }
        if (verb == "raise") { Host.Log.Line($"mantle: test-surface raise:{name}: {(Shell.Windowing.QuietShow.Mine(name) is var at && at != IntPtr.Zero ? Native.Focus.Raise(at) : "no visible window of that title")}"); return; }
        if (_bus == null) { Host.Log.Line($"mantle: test-surface {spec}: the command bus is not up"); return; }
        const string who = "a second instance (test)";
        var r = await _bus.CallAsync("surface." + verb, new System.Text.Json.Nodes.JsonObject { ["name"] = name, ["why"] = who }, who).ConfigureAwait(true);
        string said = r.Ok && r.Result.ValueKind == System.Text.Json.JsonValueKind.Object && r.Result.TryGetProperty("said", out var w) ? w.GetString() ?? "" : r.Error ?? "";
        Host.Log.Line($"mantle: test-surface {verb}:{name}: {(r.Ok ? "ok" : "NOT ok")}: {said}");
    }

    /// --test-theme=&lt;mode&gt; from a second start (test only): theme.set {mode}, the call a page makes; the answer is logged.
    async Task ThemeFromSecondAsync(string mode)
    {
        if (_bus == null) { Host.Log.Line($"mantle: test-theme {mode}: the command bus is not up"); return; }
        var r = await _bus.CallAsync("theme.set", new System.Text.Json.Nodes.JsonObject { ["mode"] = mode }, "a second instance (test)").ConfigureAwait(true);
        Host.Log.Line($"mantle: test-theme {mode}: {(r.Ok ? "ok: " + (r.Result.ValueKind == System.Text.Json.JsonValueKind.Undefined ? "(no answer)" : r.Result.GetRawText()) : "NOT ok: " + r.Error)}");
    }

    /// What game mode knows about games now; any thread.
    GameNow Games => _features?.GameWatch.Now ?? GameNow.None;

    /// --test-rest=&lt;on|off&gt;[:&lt;why&gt;] from a second start (test only): host.rest(on, why).
    async Task RestFromSecondAsync(string spec)
    {
        int c = spec.IndexOf(':');
        string verb = c > 0 ? spec[..c] : spec, why = c > 0 && c < spec.Length - 1 ? spec[(c + 1)..] : "a test asked";
        if (verb is not ("on" or "off")) { Host.Log.Line($"mantle: test-rest {spec}: NOT ok: say on or off (--test-rest=on:<why>)"); return; }
        if (_rest == null) { Host.Log.Line($"mantle: test-rest {verb}: NOT ok: the rest is not set up"); return; }
        var a = await _rest.RestAsync(verb == "on", why).ConfigureAwait(true);
        Host.Log.Line($"mantle: test-rest {verb}: {(a.Ok ? "ok" : "NOT ok")}: {a.Text ?? a.Reason}");
    }

    /// The longest a --test-chord=Win+V waits for the clipboard panel to be up.
    const int ChordPanelWaitMs = 10000;

    /// <summary>--test-chord=&lt;chord&gt; from a second start (TEST ONLY: SecondLaunch.Route returns SecondAsk.Chord only when this
    /// instance runs --test, so a live start never gets here). On the host thread. Win+V first waits, at most
    /// <see cref="ChordPanelWaitMs"/>, for the clipboard feature to say its panel is up and it is healthy (clipboard.state
    /// panel:true, ok:true; replayed, so an up panel answers at once): a Win+V that arrives before that is handed to Windows,
    /// as in a live run. The wait is logged, and a timeout too; the chord then fires either way. Other chords fire at once.</summary>
    async Task ChordFromSecondAsync(string chord)
    {
        if (chord == "Win+V" && _events is { } events && _hostLoop is { } loop)
        {
            var up = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var took = System.Diagnostics.Stopwatch.StartNew();
            var sub = events.Subscribe<System.Text.Json.JsonElement>(Mantle.Core.Features.Clipboard.ClipboardFeature.StateEvent, st => {
                if (st.ValueKind == System.Text.Json.JsonValueKind.Object
                    && st.TryGetProperty("panel", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.True
                    && st.TryGetProperty("ok", out var o) && o.ValueKind == System.Text.Json.JsonValueKind.True) up.TrySetResult();
            });
            using var cut = new System.Threading.CancellationTokenSource();
            bool ready = up.Task.IsCompleted || await Task.WhenAny(up.Task, Task.Delay(ChordPanelWaitMs, cut.Token)).ConfigureAwait(true) == up.Task;
            cut.Cancel();
            long ms = took.ElapsedMilliseconds;
            loop.Post(() => {
                sub.Dispose();
                Host.Log.Line(ready
                    ? $"mantle: --test-chord={chord}: waited {ms} ms for the clipboard panel to be up"
                    : $"mantle: --test-chord={chord}: the clipboard panel was not up after {ChordPanelWaitMs} ms (timed out); firing it anyway");
                Host.Log.Line($"mantle: {chord} from a second instance: {_features?.FireChord(chord, "the command line")}");
            });
            return;
        }
        // ---- Win+N / Win+A in a test (lane n-bar): a test run never puts up the hook that hears them
        if (Mantle.Core.Features.BarShell.WinKeyPanels.Letter(chord) is { } letter && _events is { } ev)
        {
            Host.Log.Line($"mantle: {chord} from a second instance: the bar was asked");
            ev.Publish(Mantle.Core.Features.BarShell.WinKeyPanels.Event, Mantle.Core.Features.BarShell.WinKeyPanels.Ask(letter));
            return;
        }
        // ---- end Win+N / Win+A in a test
        // ---- screenshot wiring (lane n-shot-overlay) ----
        if (chord is "Win+Shift+S" or "PrintScreen" && _events is { } evs && _hostLoop is { } host)
        {
            await ScreenshotUpAsync(chord, evs).ConfigureAwait(true);
            host.Post(() => Host.Log.Line($"mantle: {chord} from a second instance: {_features?.FireChord(chord, "the command line")}"));
            return;
        }
        // ---- end screenshot wiring ----
        Host.Log.Line($"mantle: {chord} from a second instance: {_features?.FireChord(chord, "the command line")}");
    }

    // ---- screenshot wiring (lane n-shot-overlay) ----
    /// The same wait for a screenshot chord: at most <see cref="ChordPanelWaitMs"/> for the capture overlay to have made its
    /// windows (screenshot.state surface:true, replayed). Before that the chord is Windows' own, as in a live run.
    async Task ScreenshotUpAsync(string chord, EventHub events)
    {
        var up = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var took = System.Diagnostics.Stopwatch.StartNew();
        using var sub = events.Subscribe<Mantle.Core.Features.Screenshot.ShotNeedSurface>(Mantle.Core.Features.Screenshot.Shot.StateEvent,
            st => { if (st.Surface) up.TrySetResult(); });
        using var cut = new System.Threading.CancellationTokenSource();
        bool ready = await Task.WhenAny(up.Task, Task.Delay(ChordPanelWaitMs, cut.Token)).ConfigureAwait(true) == up.Task;
        cut.Cancel();
        Host.Log.Line(ready ? $"mantle: --test-chord={chord}: waited {took.ElapsedMilliseconds} ms for the capture overlay to be up"
            : $"mantle: --test-chord={chord}: the capture overlay was not up after {ChordPanelWaitMs} ms (timed out); firing it anyway");
    }
    // ---- end screenshot wiring ----

    /// --test-gc from a second start (test only): a full, blocking, compacting collection with the finalizers run, then
    /// another, so whatever WinUI frees on a full GC is gone before the test's next step (the GC-then-theme regression:
    /// SystemBackdrop's base configuration handler threw on a null target after one). Off the UI thread, so a finalizer
    /// that needs the UI thread cannot wait on it; the counts and the heap are logged.
    async Task GcFromSecondAsync()
    {
        static string Counts() => $"{GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}";
        string before = Counts();
        long heap = GC.GetTotalMemory(false);
        await Task.Run(() => {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }).ConfigureAwait(true);
        Host.Log.Line($"mantle: test-gc: ok: a full blocking GC ran (gen 0/1/2 collections {before} -> {Counts()}; managed heap {heap / 1048576.0:0.0} -> {GC.GetTotalMemory(false) / 1048576.0:0.0} MB)");
    }

    async Task OnReadyAsync()
    {
        int n = ++_readies;
        if (_shutdown.Started || _platform == null || _guard == null) return;
        if (_tray?.Paused == true) { Host.Log.Line("mantle: the link to Windows is up, but Mantle is paused (Windows was put back from the tray), so nothing of Windows' was changed"); return; }
        // CORE-018 / LAU-275 (lane n-join): the first ping can be late on a cold start; asked again after 2, 5 and 15 s, Windows untouched meanwhile
        _firstPing ??= new Mantle.Core.Args.FirstPing(_platform.ProtocolAgeAsync, () => _shutdown.Started || _tray?.Paused == true, Task.Delay, _guard.Waiting, Host.Log.Line);
        if (await _firstPing.AskAsync().ConfigureAwait(true) is not { } age) return;   // a newer start, a quit or a pause came meanwhile
        if (!age.Current) { Host.Log.Line("mantle: " + age.Reason); _guard.Unavailable(age.Reason); return; }
        // BAR-151 (lane n-hand5; Bar/Frame/BarWindow.Settle.cs): placed again at 300 ms, 1.5 s and 6 s of every live start (a test may ask for it)
        void Settle() => _window?.SettleAfterStart(() => _shutdown.Started || _guard.Quitting);
        if (Host.Args.Kind != RunKind.Live) { _updates?.Life.LinkReady(); if (Host.Env("MANTLE_TEST_SETTLE") == "1") Settle(); return; }
        // ---- bar shell: paused (lane n-bar): after "Put Windows back" a new sidecar takes nothing again (BAR-155)
        if (!await _guard.SidecarReadyAsync().ConfigureAwait(true)) return;
        // ---- end bar shell: paused
        _updates?.Life.LinkReady();
        Settle();
        if (_features != null) await _features.ApplyLiveAsync("the sidecar is ready").ConfigureAwait(true);
        // KEY-003 / LAU-258 (lane r17-wintap; main.js applyLive step 4): every sidecar start of a live run asks for the
        // solo-Win-tap hook once (a new sidecar holds none); RestCoordinator skips it while resting or blocked
        if (_rest != null && !_guard.Quitting) await _rest.ArmWinTapAsync(n == 1 ? "the sidecar is ready" : "the sidecar started again").ConfigureAwait(true);
    }

    ISupervisorChild SpawnSupervisor(string exe, IReadOnlyList<string> args, Action<string> line, Action<int?> exited)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, WorkingDirectory = AppContext.BaseDirectory };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = System.Diagnostics.Process.Start(psi) ?? throw new SaidException("the supervisor launcher did not start");
        p.EnableRaisingEvents = true;
        p.OutputDataReceived += (_, e) => { if (e.Data != null) _hostLoop?.Post(() => line(e.Data)); };
        p.Exited += (_, _) => { int? c = null; try { c = p.ExitCode; } catch (Exception) { } _hostLoop?.Post(() => exited(c)); };
        p.BeginOutputReadLine();
        return new Child(p.Id);
    }

    sealed class Child : ISupervisorChild { public Child(int pid) { Pid = pid; } public int Pid { get; } }

    string Report(string via, string? recovery)
    {
        var s = _hub!.Current;
        var problems = ShellStateHub.Problems(s).Select(p => new TrayProblem(p.Piece, p.Reason)).ToArray();
        var list = _features?.List() ?? Array.Empty<FeatureInfo>();
        var snap = new ReportSnapshot(DateTimeOffset.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture), typeof(MantleApp).Assembly.GetName().Version?.ToString(), null,
            ".NET " + Environment.Version + ", Windows App SDK", Environment.OSVersion.VersionString, Host.Args.Test, Environment.TickCount64 / 1000.0,
            Array.Empty<ReportDisplay>(), null, TrayModel.Health(problems, Host.Args.Test, false, _platform!.Status.Reason, _platform.GaveUp), recovery,
            _platform.Status.Reason, _platform.Restarts, _platform.GaveUp, list.Count(f => f.Enabled), list.Count(f => !f.Enabled),
            list.Where(f => f.Enabled && !f.Ok && f.Resting == null && !f.Stopped).Select(f => f.Label).ToArray(), _recent.List());
        return TrayReport.Build(snap, Mantle.Core.Logging.LogScrubber.ForThisMachine().Scrub);
    }

    Task RestoreAsync(string why) => _guard?.RestoreAsync(why) ?? Task.CompletedTask;

    // ---- Restart Mantle (CORE-030, 031, lane n-ends). Nothing calls _restarter.ForUpdateAsync: in an update the installer closes Mantle and starts the new one.
    Restarter? _restarter;
    Restarter TheRestarter() => _restarter ??= new Restarter(new RestartOptions {
        ExePath = Environment.ProcessPath, Exists = System.IO.File.Exists, Argv = Host.Args.Raw, Pid = Environment.ProcessId,
        Started = Mantle.Core.Platform.RestartProcess.StartedAt(System.Diagnostics.Process.GetCurrentProcess()),
        ShuttingDown = () => _shutdown.Started, Paused = () => _tray?.Paused == true,
        Start = Mantle.Core.Platform.RestartProcess.Start, Quit = why => Quit(why, ExitCodes.Ok), Log = l => Host.Log.Line("mantle: " + l),
    });
    Task<RestartAnswer> RestartAsync(string why) => TheRestarter().RestartAsync(why);

    // ------------------------------------------------------------------ second launches and session end

    void OnSecondLaunch(string[] argv)
    {
        Host.Log.Line("single instance: a second launch handed off: " + (argv.Length == 0 ? "(no arguments)" : OpenRequest.ForLog(argv)));
        var (ask, value) = SecondLaunch.Route(argv, Host.Args.Test);
        switch (ask) {
            case SecondAsk.Quit: Quit("Mantle was asked to quit (--quit)", 0); break;
            case SecondAsk.Open: _ = OpenAsync(argv); break;
            case SecondAsk.Surface: _ = SurfaceFromSecondAsync(value ?? ""); break;
            case SecondAsk.Theme: _ = ThemeFromSecondAsync(value ?? ""); break;
            case SecondAsk.Rest: _ = RestFromSecondAsync(value ?? ""); break;
            case SecondAsk.Gc: _ = GcFromSecondAsync(); break;
            case SecondAsk.Tray when !string.IsNullOrEmpty(value): Host.Log.Line($"mantle: test-tray: {value}: {((_tray?.Icon as StandInTrayIcon)?.Choose(value!) == true ? "chosen" : "no such row")}"); break;
            case SecondAsk.Tray: Host.Log.Line("mantle: test-tray: " + (_tray?.TestTrayLine() ?? "the tray was never built")); break;
            case SecondAsk.Report:
                if (_tray != null) _ = _tray.CopyReportAsync("a second instance (test)").ContinueWith(t => { if (t.IsFaulted) Host.Log.Line("mantle: test-report failed: " + PlatformWords.Kind(t.Exception)); }, TaskScheduler.Default);
                break;
            case SecondAsk.Chord: _ = ChordFromSecondAsync(value!); break;
            case SecondAsk.Key: Host.Log.Line($"mantle: {value} from a second instance: {_features?.FireKey(value!, "the command line")}"); break;
            case SecondAsk.Crash:
                Host.Log.Line("mantle: test-crash: throwing an uncaught exception on the next tick (test mode)");
                _queue?.PostUi("app work", () => throw new SaidException("test crash asked for by a second instance"));
                break;
            case SecondAsk.Memory:
                if (_memory is { } mem) mem.Write(value ?? "asked");
                else Host.Log.Line($"mantle: memory ({value}): {Environment.WorkingSet / 1048576.0:0.0} MB working set");
                _queue?.PostUi("app work", () => Mantle.App.Shell.Diagnostics.MemoryMeter.Write(value ?? "asked", Host.Log.Line));
                foreach (var f in _hub?.Current.Features ?? System.Collections.Immutable.ImmutableSortedDictionary<string, FeaturePiece>.Empty)
                    Host.Log.Line($"mantle: state ({value}): {f.Key}: {(f.Value.Ok ? "healthy" : "NOT healthy")}{(f.Value.Resting ? " RESTING" : "")}{(f.Value.Stopped ? " STOPPED" : "")}: {f.Value.Reason} | {f.Value.KeysReason}");
                break;
            case SecondAsk.Click: _events?.Publish("bar.test.click", value ?? ""); break;
            case SecondAsk.Unload: Host.Log.Line("mantle: test-unload: nothing to unload"); break;   // TODO(feature-host): IdleUnloader.UnloadAll
            default: Host.Log.Line("mantle: another Mantle tried to start; this one is already running, so that one exited."); break;
        }
    }

    /// The session window's messages, on the UI thread: answered at once, the road runs on the host thread.
    IntPtr OnSession(bool query, IntPtr wParam, IntPtr lParam)
    {
        ulong lp = unchecked((ulong)(long)lParam);
        if (query) { _sessionEnding = true; _hostLoop?.Post(() => _sessionEnd?.Query(lp)); return (IntPtr)1; }
        bool ending = wParam != IntPtr.Zero;
        _sessionEnding = ending;
        var se = _sessionEnd;
        if (se == null || _hostLoop == null) return IntPtr.Zero;
        if (ending) _hostLoop.Post(Mantle.Core.Features.TopBar.TopBarFeature.SessionEnding);   // TOP-258: the strip goes first
        _hostLoop.Post(() => se.End(ending, lp));
        if (ending) {
            // Windows may end the process once this returns: wait for the restore (the road's own 12 s hard stop, plus the
            // hard-stop leave's 2.5 s last ask to the sidecar, lane leave-restore)
            for (int i = 0; i < 150 && !_quitDone.Task.IsCompleted; i++) _quitDone.Task.Wait(100);
        }
        return IntPtr.Zero;
    }

    /// Resume and unlock (host thread): fs watching can miss events across sleep, so the shared look is read once.
    void OnWake(string why)
    {
        if (_look != null) _look.Refresh(why);
        else Host.Log.Line($"mantle: {why}; the look is not up yet, so there is nothing to re-read");
        // powerMonitor 'resume' only: timer.wake (TIMER-047: a timeout can be late across a sleep), gcal.resume (BAR-463) and
        // updates.resume, each started at once; a failed one is one log line (lane r11-app-wiring)
        _ = WakeCalls.RunAsync(_bus, why, Host.Log.Line);
        _hostLoop?.Post(() => _readouts?.Gap(why));   // lane n-bar-qs: a sleep or a lock can drop a watch without a word
        // SC-126 (lane r17-wintap): Windows can drop the low-level hooks across a sleep or a lock without saying so
        if (_hookHealth != null && Host.Args.Kind == RunKind.Live && !_shutdown.Started) _ = _hookHealth.RearmAsync(why);
    }

    /// The bar's links (quick settings, calendar, notifications, media): host-thread work handed to the UI thread. Lane
    /// quit-exit (c): false once the app is leaving (UiExitGate), and work queued before that is dropped if it runs after.
    bool PostBarLink(Action a)
    {
        Mantle.Core.Lifecycle.IdleTally.Hit("ui post (bar link)", a);
        if (!UiExitGate.App.Pass("bar link work")) return false;
        return _queue?.PostUi("app work", () => { if (UiExitGate.App.Pass("bar link work")) a(); }) ?? false;
    }

    /// Log-only (look.md, the look.json timing): a UI-thread job of the look path long enough to be felt is named.
    static void UiTimed(string what, Action job)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        job();
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        if (ms >= SurfaceLink.SlowUiMs) Host.Log.Line(FormattableString.Invariant($"{what} held the UI thread {ms:0} ms"));
    }

    // ------------------------------------------------------------------ the ONE shutdown (CORE-025/026)

    readonly TaskCompletionSource<int> _quitDone = new(TaskCreationOptions.RunContinuationsAsynchronously);

    void Quit(string why, int code, bool crash = false)
    {
        var loop = _hostLoop;
        if (loop == null) { Program.ExitCode = code; LeaveLoop(code, why); return; }
        loop.Post(() => {
            if (_shutdown.Started) { _ = _shutdown.RunAsync(why, code, Array.Empty<Shutdown.Step>()); return; }
            var steps = new List<Shutdown.Step>();
            if (!crash) steps.Add(new("stand the supervisor down", TimeSpan.FromSeconds(1), _ => { _supervisor?.StandDown(why); return Task.CompletedTask; }));
            steps.Add(new("unregister the global shortcuts", TimeSpan.FromSeconds(1), _ => { _hotkeys?.UnregisterAll(); return Task.CompletedTask; }));
            steps.Add(new("destroy the surfaces", TimeSpan.FromSeconds(2), async _ => {
                if (_surfaces == null) return;
                string said = await _surfaces.OnUiAsync(s => { var g = s.Close(why); return g.Count == 0 ? "none was made, so none was destroyed" : "destroyed " + string.Join(", ", g); }).ConfigureAwait(true);
                Host.Log.Line("surfaces: " + said);
            }));
            steps.Add(new("put Windows back", TimeSpan.FromSeconds(10), _ => RestoreAsync(why)));
            // the restore gives the app bar back first (MoreReleases); when it could not run (a test run, the link down) and
            // one is still reserved, it goes here, still BEFORE the sidecar stops (main.js shutdown step 1)
            steps.Add(new("give the app bar back", TimeSpan.FromSeconds(4), async _ => {
                if (_appBar is not { } lease || lease.Reserved == IntPtr.Zero) return;
                var r = await lease.GiveBackAsync().ConfigureAwait(true);
                Host.Log.Line(r.Ok ? "mantle: app bar removed" : $"mantle: the app bar is still registered ({r.Error}); Explorer drops it when the bar's window goes");
            }));
            steps.Add(new("save what is still being saved", TimeSpan.FromSeconds(3), _ => _look?.SavedAsync() ?? Task.CompletedTask));
            steps.Add(new("stop the sidecar", TimeSpan.FromSeconds(4), async _ => { if (_platform != null) await _platform.StopAsync(why).ConfigureAwait(true); }));
            steps.Add(new("destroy the tray", TimeSpan.FromSeconds(1), _ => { _supervisor?.LastLook(); _tray?.Dispose(); (_hotkeys as IDisposable)?.Dispose(); _broadcast?.Dispose(); _look?.Dispose(); foreach (var o in _offs) o.Dispose(); _stores?.Dispose(); return Task.CompletedTask; }));
            // lane leave-restore: on the hard-stop leave only, the sidecar is asked to put Windows back and quit under its own
            // 2.5 s (Shutdown.LastAskDeadline); gone already = no wait. Host thread, like every ProcessPlatform member.
            var last = new Shutdown.LastAsk("the sidecar", Shutdown.LastAskDeadline,
                () => _platform is not { Running: true }, () => _platform!.LeaveAsync(why));
            _shutdown.RunAsync(why, code, steps, last).ContinueWith(t => {
                int exit = t.IsCompletedSuccessfully ? t.Result : code;
                Program.ExitCode = exit;
                _quitDone.TrySetResult(exit);
                LeaveLoop(exit, why);
            }, TaskScheduler.Default);
        });
    }

    /// <summary>
    /// After the road (lane quit-exit): arm the exit guard, then ask the UI thread to close the bar and end the app loop.
    /// Before this lane the hand-off was one unlogged lambda (Close, then Exit): two live quits (11-26 pid 17288, 11-30
    /// pid 18472) logged "shut down" and never ended, and nothing said where it stopped. Now each step is logged, a
    /// step that throws is said and passed, and the guard ends the process if the loop still has not ended.
    /// </summary>
    void LeaveLoop(int code, string why)
    {
        // lane quit-stowed (EM t_65616e): every error thrown from here on is written with its stack (run 46723713771 died
        // 0xC000027B after "asked the app loop to end" and said nothing)
        Mantle.Core.Lifecycle.ExitTrace.Arm(why);
        Host.Exit?.Arm(code, why);
        // lane quit-exit (c): nothing from the host or a watcher reaches the UI thread from now on, and the data files are no
        // longer watched (a look.json write after this point used to queue the bar's handler onto the closed bar: 0xC000027B)
        UiExitGate.App.Close(why);
        ExitStep("stopping the data watcher", () => { Host.Data.Dispose(); Host.Log.Line("exit: the data files are no longer watched"); });
        bool queued = _queue?.TryEnqueue(() => ExitOnUi(code)) == true;
        if (!queued) Host.Log.Line($"exit: the UI thread's queue did not take the exit ({(_queue == null ? "there is none" : "it is shutting down")}); the exit guard ends the process if the app loop does not end");
    }

    /// With a window of ours torn away (Host.Torn) the app loop is not ended: WinUI taking that window down crashed the exit (0xC0000005).
    void ExitOnUi(int code)
    {
        Host.Log.Line($"exit: on the UI thread: closing the bar and ending the app loop (exit code {code})");
        if (Host.Torn is { } torn) {
            Host.Log.Line($"exit: {torn}, and WinUI cannot take such a window down; everything is put back, so the process ends here with exit code {code}");
            Program.EndNow(code);
            return;
        }
        ExitStep("the session window", () => SessionWindow.Destroy(_session));
        ExitStep("the bar window", () => _window?.Close());
        bool asked = ExitStep("Application.Exit", Exit);
        // Application.Exit ends the loop by posting WM_QUIT (DispatcherShutdownMode docs); if it threw, post it ourselves
        if (!asked) ExitStep("PostQuitMessage", () => PostQuitMessage(code));
        Host.Log.Line("exit: asked the app loop to end");
    }

    static bool ExitStep(string what, Action step)
    {
        try { step(); return true; }
        catch (Exception e) { Host.Log.Line($"exit: {what} failed ({PlatformWords.Kind(e)}); going on"); return false; }
    }

    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);

    /// A hidden top-level window: the only kind Windows asks WM_QUERYENDSESSION / WM_ENDSESSION.
    static class SessionWindow
    {
        const uint WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016, WM_POWERBROADCAST = 0x0218, WM_WTSSESSION_CHANGE = 0x02B1;
        const int PBT_APMRESUMEAUTOMATIC = 0x12, WTS_SESSION_UNLOCK = 0x8;
        delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
        static WndProc? _proc;
        static Func<bool, IntPtr, IntPtr, IntPtr>? _on;
        static Action<string>? _wake;
        [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
        [DllImport("wtsapi32.dll")] static extern bool WTSUnRegisterSessionNotification(IntPtr h);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEXW { public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassExW(ref WNDCLASSEXW c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? name);

        // ---- wallpapers wiring (lane n-wall-player): asleep and locked, on this window's thread (WallpaperHost.Power)
        const int PBT_APMSUSPEND = 0x4, WTS_SESSION_LOCK = 0x7;
        internal static Action<Mantle.App.Features.Wallpapers.PowerNote>? Power;
        static void Note(uint m, long w)
        {
            Mantle.App.Features.Wallpapers.PowerNote? n = m == WM_POWERBROADCAST ? w switch { PBT_APMSUSPEND => new(true, null), PBT_APMRESUMEAUTOMATIC => new(false, null), _ => null }
                : m == WM_WTSSESSION_CHANGE ? w switch { WTS_SESSION_LOCK => new(null, true), WTS_SESSION_UNLOCK => new(null, false), _ => null } : null;
            if (n != null) try { Power?.Invoke(n); } catch (Exception) { }
        }
        internal static string NoLock = "";
        // ---- updates wiring: this session's screen, on or off. Windows says the state at once, then each change; a live, installed Mantle only.
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr RegisterPowerSettingNotification(IntPtr h, in Guid setting, int flags);
        [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr registration);
        static IntPtr _screenNotes;
        static void HearScreen(IntPtr h, Action<string> log)
        {
            if (!Host.Installed || Host.Args.Kind != RunKind.Live) return;
            _screenNotes = RegisterPowerSettingNotification(h, Mantle.App.Features.Updates.UpdateWindows.SessionDisplay, 0 /* DEVICE_NOTIFY_WINDOW_HANDLE */);
            if (_screenNotes == IntPtr.Zero) log($"updates: Windows did not promise to say when the screen goes off (error {Marshal.GetLastWin32Error()})");
        }
        // ---- end updates wiring
        static bool NoLockNotes(int error) { NoLock = $"Windows did not promise lock notices, error {error}"; try { Power?.Invoke(new(null, null, NoLock)); } catch (Exception) { } return true; }
        // ---- end wallpapers wiring

        /// <param name="wake">resume from sleep and session unlock (main.js powerMonitor 'resume' / 'unlock-screen'), on this window's thread</param>
        public static object? Create(Action<string> log, Func<bool, IntPtr, IntPtr, IntPtr> on, Action<string> wake)
        {
            try {
                _on = on; _wake = wake;
                _proc = Proc;
                var c = new WNDCLASSEXW { cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc), hInstance = GetModuleHandleW(null), lpszClassName = "MantleNativeSession" };
                if (RegisterClassExW(ref c) == 0) { log($"mantle: the session-end window class was not registered (error {Marshal.GetLastWin32Error()}); a sign-out then ends Mantle without its restore, and the sidecar's own restore on stdin EOF puts Windows back"); return null; }
                IntPtr h = CreateWindowExW(0x00000080 /* WS_EX_TOOLWINDOW */, "MantleNativeSession", "Mantle session", 0x80000000 /* WS_POPUP */, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, c.hInstance, IntPtr.Zero);
                if (h == IntPtr.Zero) { log($"mantle: the session-end window was not made (error {Marshal.GetLastWin32Error()}); the sidecar's own restore covers a sign-out"); return null; }
                log("mantle: listening for Windows sign-out, restart and shut down (session-end window)");
                // the same window hears resume (WM_POWERBROADCAST goes to every top-level window) and, once registered, unlock
                if (!WTSRegisterSessionNotification(h, 0 /* NOTIFY_FOR_THIS_SESSION */) && NoLockNotes(Marshal.GetLastWin32Error()))
                    log($"mantle: unlock notices were not registered (error {Marshal.GetLastWin32Error()}); the shared look is still re-read on resume and on every change");
                HearScreen(h, log);
                return h;
            } catch (Exception e) { log("mantle: the session-end window failed: " + PlatformWords.Kind(e)); return null; }
        }

        public static void Destroy(object? h) { if (h is IntPtr p && p != IntPtr.Zero) { if (_screenNotes != IntPtr.Zero) { UnregisterPowerSettingNotification(_screenNotes); _screenNotes = IntPtr.Zero; } WTSUnRegisterSessionNotification(p); DestroyWindow(p); } }

        static IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            Note(m, (long)w);   // lane n-wall-player
            if (m == WM_POWERBROADCAST && (long)w == Mantle.App.Features.Updates.UpdateWindows.PBT_POWERSETTINGCHANGE) { Mantle.App.Features.Updates.UpdateWindows.Heard(l); return (IntPtr)1; }
            if (m == WM_POWERBROADCAST && (long)w == PBT_APMRESUMEAUTOMATIC) { try { _wake?.Invoke(WakeCalls.Resume); } catch (Exception) { } return (IntPtr)1; }
            if (m == WM_WTSSESSION_CHANGE && (long)w == WTS_SESSION_UNLOCK) { try { _wake?.Invoke(WakeCalls.Unlock); } catch (Exception) { } return IntPtr.Zero; }
            if ((m == WM_QUERYENDSESSION || m == WM_ENDSESSION) && _on != null) {
                try { return _on(m == WM_QUERYENDSESSION, w, l); } catch (Exception) { return m == WM_QUERYENDSESSION ? (IntPtr)1 : IntPtr.Zero; }
            }
            return DefWindowProcW(h, m, w, l);
        }
    }
}
