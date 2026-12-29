using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Mantle.Core;
using Mantle.Core.Boot;
using Mantle.Core.Data;
using Mantle.Core.Lifecycle;
using Mantle.Core.Logging;
using Mantle.Core.Platform;
using Words = Mantle.Core.Boot.FirstStart;

namespace Mantle.App.Surfaces.FirstStart;

/// <summary>
/// The start of an installed Mantle that was given no flags (Core Boot/FirstStart decides; this does). Called by Main before
/// anything else exists. It either hands back the live arguments, or shows the question in a process of its own: no sidecar,
/// no host, no hooks, its log in %TEMP%, and the answer the only thing written in the settings folder. A yes starts
/// `MantleNative.exe --live --log=...` as a new process, so the live Mantle starts exactly as the sign-in task starts it.
/// </summary>
internal sealed class FirstStartRun : IFirstStartHost
{
    /// Set while this process is only the question: MantleApp shows it instead of the bar.
    public static FirstStartRun? Asking { get; private set; }
    /// --test only: show the question without an installed copy, keep the answer in the test folder, start nothing.
    /// `--test-first-start=no-autostart` also plays a start at sign-in that Windows refused.
    public const string TestFlag = "test-first-start";

    readonly LaunchArgs _args;
    readonly DataPaths _paths;
    readonly MantleLog _log;
    readonly string _exe, _liveLog, _version;
    FirstStartWindow? _window;
    FirstOutcome? _outcome;
    bool _broken;                       // the window failed; the reason is in the log only

    public string? Note { get; }
    /// What the window is doing right now, for the log line when it throws.
    public string Step { get; set; } = "being made";

    FirstStartRun(LaunchArgs args, DataPaths paths, MantleLog log, string exe, string? note)
    {
        _args = args; _paths = paths; _log = log; _exe = exe; Note = note;
        _liveLog = args.LogPath ?? paths.LogFile;
        string? said = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(FirstStartRun).Assembly)?.InformationalVersion;
        int plus = said?.IndexOf('+') ?? -1;
        _version = said == null ? "0" : plus < 0 ? said : said[..plus];
    }

    /// <summary>Main's one question: null + args = go on with them; a number = this process is done.</summary>
    public static (int? Exit, LaunchArgs Args) Before(LaunchArgs args)
    {
        bool test = args.Test && args.Has(TestFlag);
        if (args.Kind != RunKind.Refused && !test) return (null, args);
        bool installed = Host.Installed;
        if (!installed && !test) return (null, args);                       // CORE-001: Main says the live-mode line
        var paths = DataPaths.Resolve(args, Host.Env, Path.GetTempPath());
        Func<Consent> read = () => Words.ReadFile(paths.DataRoot);
        FirstPlan plan;
        if (test) { var c = read(); plan = c.Accepted ? new(FirstStep.AsFlagged, "a test run with an answer on record") : new(FirstStep.Ask, "a test of the question", c.Note); }
        else plan = Words.Plan(args, installed, read);
        if (plan.Step == FirstStep.Live) return (null, LaunchArgs.Parse(Words.LiveArgs(args.Raw, paths.LogFile)));
        if (plan.Step != FirstStep.Ask) return (null, args);
        return (Ask(args, paths, plan, test), args);
    }

    static int Ask(LaunchArgs args, DataPaths paths, FirstPlan plan, bool test)
    {
        string scratch = test ? Path.Combine(paths.DataRoot, "first-start") : Path.Combine(Path.GetTempPath(), Words.AskFolder);
        using var log = new MantleLog(Path.Combine(scratch, DataPaths.LogFileName), new LogOptions { Scrub = LogScrubber.ForThisMachine() });
        log.Start($"===== mantle-native first start {DateTimeOffset.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture)} pid {Environment.ProcessId}");
        log.Line("first start: asking, because " + plan.Why);
        string key = InstanceKey.For(scratch);
        using var claim = SingleInstance.TryClaim(key, out string why);
        if (claim == null) {
            bool sent = SingleInstance.SendToOwner(key, args.Raw, TimeSpan.FromSeconds(5), out string sendWhy);
            log.Line("first start: the question is already open" + (sent ? "; it comes to the front" : ", and it did not answer (" + sendWhy + ")") + "; this one exits");
            return ExitCodes.Ok;
        }
        var ask = new FirstStartRun(args, paths, log, Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MantleNative.exe"), plan.Note);
        Host.Args = args; Host.Paths = paths; Host.Log = log; Host.Marks = new StartupMarks(log); Host.Instance = claim;
        Host.Quiet = TestQuiet.Wanted(args, Host.Env);
        using var data = new MantleData(paths, log);
        data.Load();                                                        // the theme only; it reads and never writes
        Host.Data = data;
        Asking = ask;
        try {
            XamlCheckProcessRequirements();
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Microsoft.UI.Xaml.Application.Start(p => {
                var q = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(q));
                _ = new MantleApp();
            });
        } catch (Exception e) { ask._broken = true; log.Line("first start: the window could not be shown (it was " + ask.Step + "): " + PlatformWords.Trace(e, 10)); }
        if (ask._outcome is { } done && !ask._broken) return done.ExitCode;
        return ask._outcome is { } said ? ask.SayPlainly(said) : ask.AskPlainly();
    }

    // ---- the window's side (UI thread) ----

    /// MantleApp.OnLaunched, instead of everything the live Mantle makes.
    public void Open()
    {
        try {
            _window = new FirstStartWindow(this, _args.Test, Host.Quiet, _log.Line);
            _window.Show();
            Step = "open";
            Host.Instance.Listen(_ => _window.ToFront(), err => _log.Line("first start: " + err));
        } catch (Exception e) { Failed(e); }
    }

    /// An error no one caught, in the question's process: never the live shutdown. The plain box asks instead.
    public void Failed(Exception? e)
    {
        _broken = true;
        _log.Line("first start: the window failed while it was " + Step + ": " + (e == null ? "no reason given"
            : PlatformWords.Trace(e, 10) + "; " + PlatformWords.Harmless(e, Environment.UserName, Environment.MachineName)));
        Leave();
    }

    public void Done(FirstOutcome outcome)
    {
        _outcome = outcome;
        _log.Line($"first start: {(outcome.Started ? "Mantle was started" : outcome.ExitCode == 0 ? "not now; nothing was changed" : "Mantle did not start")}{(outcome.Text != null ? "; " + outcome.Title : "")}");
    }

    public void Leave() => Microsoft.UI.Xaml.Application.Current.Exit();

    // ---- the plain Windows box ----

    int AskPlainly()
    {
        if (_args.Test) { _log.Line("first start: a test run never shows the plain box; not now"); return ExitCodes.Failed; }
        int said = MessageBoxW(0, Words.BoxText(Note), Words.Title, MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2 | MB_SETFOREGROUND);
        if (said == 0) _log.Line($"first start: Windows would not show the plain box either ({Marshal.GetLastPInvokeError()}); nothing was changed");
        var outcome = said == IDYES ? FirstAnswer.Yes(this, false) : said == 0 ? FirstAnswer.No with { ExitCode = ExitCodes.Failed } : FirstAnswer.No;
        Done(outcome);
        return SayPlainly(outcome);
    }

    int SayPlainly(FirstOutcome o)
    {
        if (o.Text != null && !_args.Test) MessageBoxW(0, o.Title + "\n\n" + o.Text, Words.Title, MB_ICONWARNING | MB_SETFOREGROUND);
        return o.ExitCode;
    }

    // ---- what a yes does (a worker thread) ----

    public string? Keep(bool autostart)
    {
        // The one write gate, as a live run has it: his settings folder is written by the only shell, never beside Electron's.
        var gate = _args.Test ? Mantle.Core.Safety.TwoShells.Gate(_paths, _args, Host.Env)
            : Mantle.Core.Safety.TwoShells.Gate(_paths, LaunchArgs.Parse(Words.LiveArgs(_args.Raw, _liveLog)), Host.Env);
        var (said, detail) = Words.Save(new SafeFile(gate), _paths.DataRoot, DateTimeOffset.UtcNow, _version, autostart);
        _log.Line(said == null ? "first start: the answer is on record" : "first start: the answer was not kept: " + detail);
        return said;
    }

    public string? RegisterAutostart()
    {
        if (_args.Test) return _args.ValueOf(TestFlag) == "no-autostart" ? "install-autostart: Windows did not allow the task" : null;
        int? code = null;
        string output = "", couldNot = "";
        try {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = AppContext.BaseDirectory,
            };
            foreach (var a in Words.AutostartArgs(AppContext.BaseDirectory, _exe, _liveLog)) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (p.WaitForExit((int)Words.AutostartLimit.TotalMilliseconds)) {
                code = p.ExitCode;
                output = stdout.Wait(2000) ? stdout.Result : "";
                if (code != 0) _log.Line("first start: install-autostart exited " + code + (stderr.Wait(2000) && stderr.Result.Trim().Length > 0 ? ": " + stderr.Result.Trim() : ""));
            } else {
                p.Kill();                                                   // the script this object started, through its own handle; never a tree
                _log.Line("first start: install-autostart did not end in time and was stopped");
            }
        } catch (Exception e) {
            couldNot = "Windows PowerShell, which sets it up, could not be started";
            _log.Line("first start: install-autostart could not run: " + e.GetType().Name);
        }
        string? why = Words.AutostartWhy(code, output, couldNot.Length > 0 ? couldNot : null);
        _log.Line(why == null ? "first start: Mantle starts at sign-in from now on" : "first start: no start at sign-in: " + why);
        return why;
    }

    public string? StartLive()
    {
        if (_args.Test) { _log.Line("first start: a test run starts nothing (--live)"); return null; }
        try {
            var psi = new ProcessStartInfo(_exe) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            foreach (var a in Words.LiveArgs(_args.Raw, _liveLog)) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            _log.Line("first start: started the live Mantle, pid " + p?.Id);
            return null;
        } catch (Exception e) {
            _log.Line("first start: the live Mantle was not started: " + PlatformWords.Kind(e));
            return "Windows could not start its program.";
        }
    }

    const uint MB_YESNO = 0x4, MB_ICONWARNING = 0x30, MB_DEFBUTTON2 = 0x100, MB_SETFOREGROUND = 0x10000;
    const int IDYES = 6;
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern int MessageBoxW(nint owner, string text, string caption, uint type);
    [DllImport("Microsoft.ui.xaml.dll")] static extern void XamlCheckProcessRequirements();
}
