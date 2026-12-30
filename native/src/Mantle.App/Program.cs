using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core;
using Mantle.Core.Data;
using Mantle.Core.Logging;

namespace Mantle.App;

/// <summary>
/// Everything that runs before XAML: the arguments, the data root, the log, the single-instance
/// claim and the first read of Electron's settings. A second launch on the same data root hands its
/// arguments to the running instance and exits here, without creating a window.
/// </summary>
internal static class Host
{
    public static LaunchArgs Args = null!;
    public static DataPaths Paths = null!;
    public static MantleLog Log = null!;
    public static StartupMarks Marks = null!;
    public static MantleData Data = null!;
    public static SingleInstance Instance = null!;
    public static bool Quiet;
    /// The setup put this copy here (its uninstaller is beside it). Asked once; everything that needs to know reads this.
    public static readonly bool Installed = Mantle.Core.Boot.FirstStart.IsInstalled(AppContext.BaseDirectory);
    /// THE ONE write gate for this run (Data/WriteGate, told about Electron by Safety/TwoShells) and its writer.
    public static WriteGate Gate = null!;
    public static SafeFile Files = null!;
    /// The first-start welcome (lane n-welcome): judged before anything of this start is written into the data folder.
    public static Mantle.Core.Features.Welcome.WelcomeHost Welcome = null!;
    /// Raised on the UI thread after the bar's first frame; what comes too late to hear it asks <see cref="BarDrawn"/>.
    public static event Action? BarReady;
    public static bool BarDrawn { get; private set; }
    public static void SayBarReady() { BarDrawn = true; BarReady?.Invoke(); }
    /// The live-shell lock (Safety/LiveLock, Local\Mantle.LiveShell), held by a --live run for the life of the process; Main's
    /// thread took it and Main's finally lets it go (a named mutex has thread affinity). Null in every other run.
    public static IDisposable? LiveLock;
    /// The last guard of the ONE shutdown (Core Lifecycle/ExitWatch, lane quit-exit): armed when the road has finished;
    /// it ends the process if the app loop or Main does not finish after it. Made in Main before the app loop starts.
    public static Mantle.Core.Lifecycle.ExitWatch? Exit;
    /// A window of ours that another program's end took along, in words; WinUI cannot take such a window down (ExitOnUi).
    public static string? Torn;
    public static string StateFile => Path.Combine(Paths.DataRoot, "shell-state.json");
    public static string RestoreScript => Path.Combine(AppContext.BaseDirectory, "tools", "restore-windows.ps1");
    /// What a person is told to run: native's own script, which ends a hung MantleNative.exe before it runs RestoreScript.
    public static string RescueScript => Path.Combine(AppContext.BaseDirectory, "tools", "restore-windows-native.ps1");
    public static string RecoveryCommand => StartLines.RecoveryCommand(RescueScript) + " -StateFile \"" + StateFile + "\"";
    public static string? Env(string name) => Environment.GetEnvironmentVariable(name);
}

internal static class Program
{
    /// The exit code the ONE shutdown chose (0, or 1 after an uncaught error).
    public static int ExitCode;

    [DllImport("Microsoft.ui.xaml.dll")]
    static extern void XamlCheckProcessRequirements();

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint code);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    /// The exit guard's end (lane quit-exit): only after the road has put Windows back, so nothing is left undone that
    /// the process could still do; the log is written and flushed line by line, the single-instance claim and the live
    /// lock are named mutexes that Windows hands on as abandoned (SingleInstance.TryClaim and LiveLock.TryTake take those).
    internal static void EndNow(int code) => TerminateProcess(GetCurrentProcess(), unchecked((uint)code));

    /// PLAY-013: a double-clicked video or song never vanishes without a word. Never in a test run: the box would reach the user.
    static void Box(LaunchArgs args, bool there)
    {
        if (args.Test || OpenRequest.BoxLine(args.OpenRequest, there) is not { } words) return;
        MessageBoxW(0, words, "Mantle Player", 0x10030);                       // OK, warning sign, in front
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    /// A line for whoever started us (a console, a redirected pipe); a WinExe with neither just drops it.
    static void Say(TextWriter w, string line) { try { w.WriteLine(line); w.Flush(); } catch (IOException) { } catch (ObjectDisposedException) { } }

    [STAThread]
    static int Main(string[] mainArgs)
    {
        if (mainArgs is [Mantle.Core.Features.Files.Menu.FilesMenu.Switch]) return Mantle.Core.Features.Files.Menu.FilesMenuHost.Run();   // Files' "More": other apps' menu commands, never in Mantle itself
        var argv = Environment.GetCommandLineArgs();
        var args = LaunchArgs.Parse(argv);
        if (!args.Ok) {
            // no data root is known yet, so nothing is written: the reason goes to stderr only (lib/args.js ArgError)
            Say(Console.Error, "mantle: " + args.Errors[0] + (args.Errors.Count > 1 ? $" (and {args.Errors.Count - 1} more: {string.Join("; ", System.Linq.Enumerable.Skip(args.Errors, 1))})" : ""));
            return ExitCodes.BadArgs;
        }
        // lane n-install: an INSTALLED Mantle started with no flags asks once, then starts live (PKG-001..007, BOOT-009)
        var first = Mantle.App.Surfaces.FirstStart.FirstStartRun.Before(args);
        if (first.Exit is { } answered) return answered;
        args = first.Args;
        if (args.Kind == RunKind.Refused) {
            Say(Console.Out, StartLines.LiveGate);   // CORE-001: before any window or platform exists
            return ExitCodes.BadArgs;
        }
        if (args.Kind is RunKind.Live or RunKind.Test or RunKind.Scratch) StartTurn.Take();   // not a --quit or --open message: those leave at once
        // Restart Mantle (CORE-030, lane n-ends): before the log, the data and the claim, wait for the Mantle that started this one
        string? followed = null;
        if (args.AfterExit is { } old && args.Kind is RunKind.Live or RunKind.Test or RunKind.Scratch) {
            using var before = new Mantle.Core.Platform.OldMantleProcess();
            var (go, said) = Mantle.Core.Lifecycle.RestartWait.Run(old, before, () => Mantle.Core.Platform.RestartProcess.Signal(old), Mantle.Core.Lifecycle.Restarter.OldLimit);
            if (!go) { Say(Console.Error, "mantle: " + said); return ExitCodes.Failed; }
            followed = said;
        }
        if (args.BenchOut != null) {
            try { Directory.CreateDirectory(args.BenchOut); } catch (Exception e) { Console.Error.WriteLine("mantle-native: --bench-out cannot be made (" + Mantle.Core.Platform.PlatformWords.Why(e) + ")"); }
        }

        var paths = DataPaths.Resolve(args, Host.Env, Path.GetTempPath());
        // LOG-001: --log=<path> is the file (appending, the folder made), and every line still reaches the terminal.
        // Electron's own mantle.log in the user's profile is never taken over: native keeps its own file there.
        string logFile = paths.LogFile;
        string? logNote = null;
        if (args.LogPath is { } wanted) {
            string full = Path.GetFullPath(wanted);
            bool electrons = paths.IsUserProfile && string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(paths.DataRoot).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(full).StartsWith("mantle.log", StringComparison.OrdinalIgnoreCase);
            if (electrons) logNote = $"--log={wanted} names Electron Mantle's own log, so native logs to {logFile} instead";
            else logFile = full;
        }
        var scrubber = LogScrubber.ForThisMachine();
        var log = new MantleLog(logFile, new LogOptions {
            Echo = args.LogPath != null ? (line => Say(Console.Out, line)) : null,
            Scrub = scrubber,
            MirrorFile = args.BenchOut != null ? Path.Combine(args.BenchOut, "native-log.txt") : null,
        });
        log.Start($"===== mantle-native start {DateTimeOffset.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture)} pid {Environment.ProcessId}: {OpenRequest.ForLog(args.Raw)}");
        var marks = new StartupMarks(log);
        marks.Add("main");
        log.Line($"data root: {paths.DataRoot} ({paths.Why}); shared look: {paths.LookSyncDir}");
        if (followed != null) log.Line(followed);
        foreach (var u in args.Unknown) log.Line("argument not understood (ignored): " + u);
        if (logNote != null) log.Line(logNote);
        var rejections = new Mantle.Core.Lifecycle.RejectionLog(log.Line);
        // lane quit-capture (EM t_21d774): last-chance lines straight to the log FILE, for a process that dies on its way out
        // (CI run 46609759508: the log ends at "exit: asked the app loop to end" and nothing says why)
        Mantle.Core.Lifecycle.LastChance.Arm(logFile, scrubber.Scrub);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Mantle.Core.Lifecycle.LastChance.Write(e.IsTerminating ? "unhandled exception (AppDomain, terminating)" : "unhandled exception (AppDomain)", e.ExceptionObject as Exception);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            Mantle.Core.Lifecycle.LastChance.Write($"process exit (Program.ExitCode {ExitCode}, Environment.ExitCode {Environment.ExitCode})", null);
        TaskScheduler.UnobservedTaskException += (_, e) => {
            rejections.Note(e.Exception.GetBaseException());
            Mantle.Core.Lifecycle.LastChance.Write("unobserved task exception" + (Mantle.Core.Lifecycle.UiExitGate.App.Closed ? " (after the exit began)" : ""), e.Exception.GetBaseException());
            e.SetObserved();
        };

        string key = InstanceKey.For(paths.DataRoot);
        var claim = SingleInstance.TryClaim(key, out string claimWhy);
        if (claim == null) {
            bool sent = SingleInstance.SendToOwner(key, args.Raw, TimeSpan.FromSeconds(5), out string sendWhy);
            log.Line(sent
                ? $"single instance: another MantleNative already runs on this data root; {sendWhy}; this one exits"
                : $"single instance: another MantleNative holds this data root but the hand-off failed: {sendWhy}; this one exits");
            int handoff = ExitCodes.Ok;
            if (args.Kind == RunKind.Quit) {
                if (sent) Say(Console.Out, "mantle: asked the running Mantle to put Windows back and quit.");
                handoff = sent ? ExitCodes.Ok : ExitCodes.Failed;
            } else if (args.Kind == RunKind.Open) {
                // a --test start may also --open the build's test stand-in surfaces; everything else keeps Electron's allow-list
                var req = args.Test ? OpenRequest.From(args.Raw, Mantle.App.Shell.Hosting.SurfaceHost.TestTargets()) : args.OpenRequest;
                if (req is not { Ok: true }) { Say(Console.Error, req?.Line ?? "mantle: --open needs a value"); handoff = ExitCodes.OpenRefused; }
                else if (sent) Say(Console.Out, $"mantle: asked the running Mantle ({paths.DataRoot}) to open its {req.Label}.");
                else { Say(Console.Error, OpenRequest.NotRunningLine(req)); Box(args, true); handoff = ExitCodes.OpenNotRunning; }
            } else {
                Say(Console.Error, $"mantle: another instance is already using {paths.DataRoot}; this one is exiting");
            }
            log.Dispose();
            return handoff;
        }
        log.Line("single instance: " + claimWhy + (claim.Note != null ? " (" + claim.Note + ")" : ""));
        if (args.Kind == RunKind.Quit) {
            // CORE-009: a message, not an instance; nothing answered on this data root
            string none = $"mantle: no Mantle is running (nothing answered on {paths.DataRoot}), so there is nothing to quit.";
            log.Line(none);
            Say(Console.Out, none);
            claim.Dispose();
            log.Dispose();
            return ExitCodes.Failed;
        }
        if (args.Kind == RunKind.Open) {
            string line = OpenRequest.NotRunningLine(args.OpenRequest);
            log.Line(line);
            Say(Console.Error, line);
            claim.Dispose();
            log.Dispose();
            Box(args, false);
            return ExitCodes.OpenNotRunning;
        }
        if (args.Kind == RunKind.Live) {
            // NEVER TWO SHELLS (SAFE-038): Electron Mantle running live owns the taskbar, the hooks and the app bar
            string electron = Mantle.Core.Safety.TwoShells.ElectronProfile(Host.Env);
            string? refusal = Mantle.Core.Safety.TwoShells.Verdict(Mantle.Core.Safety.TwoShells.Probe(electron, Mantle.Core.Safety.TwoShells.InstalledExe(Host.Env)));
            if (refusal != null) {
                log.Line("mantle: " + refusal);
                Say(Console.Error, "mantle: " + refusal);
                claim.Dispose();
                log.Dispose();
                return ExitCodes.Failed;
            }
            // ONE SHELL AT A TIME (lane r12-boot): the lock native HOLDS while it is the live shell, so a second native --live
            // (on another data root, which the single-instance claim does not see) and, later, Electron refuse
            var live = Mantle.Core.Safety.LiveLock.TryTake(out string? liveWhy, log.Line);
            if (live == null) { log.Line("mantle: " + liveWhy); Say(Console.Error, "mantle: " + liveWhy); claim.Dispose(); log.Dispose(); return ExitCodes.Failed; }
            Host.LiveLock = live;   // held for the life of the process; Main's thread took it
            log.Line("live shell: holding " + live.Name + (live.Note != null ? " (" + live.Note + ")" : ""));
            foreach (var l in StartLines.LiveLines(Host.RescueScript, System.IO.Path.Combine(paths.DataRoot, "shell-state.json"))) { log.Line(l); Say(Console.Out, l); }
            var (_, countdown) = StartWake.Countdown(true, console: false);   // a WinExe has no console to press Ctrl+C in
            log.Line("mantle: " + countdown);
        }
        foreach (var t in args.IgnoredTestSwitches()) log.Line($"{t} is ignored: it works only with --test");

        Host.Args = args; Host.Paths = paths; Host.Log = log; Host.Marks = marks; Host.Instance = claim;
        Host.Quiet = TestQuiet.Wanted(args, Host.Env);
        log.Line(TestQuiet.Describe(args, Host.Env));

        Host.Gate = Mantle.Core.Safety.TwoShells.Gate(paths, args, Host.Env);
        Host.Files = new SafeFile(Host.Gate);
        log.Line("writes: " + Host.Gate.Describe());
        // the welcome (WEL-001..013): judged here, before MantleData makes the profile's files, or every profile would look used
        void WelLog(string l) => log.Line("welcome: " + l);
        Host.Welcome = new(new Mantle.Core.Features.Welcome.WelcomeRecorder(Mantle.Core.Features.Welcome.FirstRun.Judge(paths.DataRoot, args.Test, args.FirstRun),
            paths.DataRoot, args.Test, Host.Files, WelLog), packaged: Host.Installed, WelLog);
        Host.Welcome.Record(holdsLock: true);

        var data = new MantleData(paths, log);
        data.Load();
        Host.Data = data;
        marks.Add("data-read");

        // DATA-043: the same identity as Electron's Mantle (main.js setAppUserModelId), before any window exists, so its
        // notification settings and its taskbar group stay the ones he has. Mantle runs without it; the log says why.
        int idSet = SetCurrentProcessExplicitAppUserModelID(Mantle.Core.Features.WindowList.RunningWindows.MantleAumid);
        if (idSet < 0) log.Line($"Windows refused Mantle's app identity (0x{idSet:X8}): its windows and notifications may show as a separate app");

        int code = 0;
        var exit = Host.Exit = new Mantle.Core.Lifecycle.ExitWatch(log.Line, EndNow);
        try {
            XamlCheckProcessRequirements();
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Microsoft.UI.Xaml.Application.Start(p => {
                var ctx = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(ctx);
                StartTurn.GiveBackLater(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread(), log.Line);
                _ = new MantleApp();
            });
            exit.LoopEnded();
            log.Line("exit: the app loop ended");
            code = ExitCode;
        } catch (Exception e) {
            exit.LoopEnded();
            log.Line("exit: FAILED: " + Mantle.Core.Platform.PlatformWords.Trace(e, 14));
            code = 1;
        } finally {
            data.Dispose();
            Host.LiveLock?.Dispose();   // the thread that took it (Main's), before the claim
            claim.Dispose();
            exit.MainDone();
            log.Dispose();
        }
        return code;
    }
}
