using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Timer;

/// <summary>
/// lane n-timer-notes: one visible --test run for the top bar's two tools, the timer and the notes button. Each run has its
/// own new folder under the temp folder (its log, its settings and, through MANTLE_NOTES_DIR, its notes), so nothing is
/// carried from run to run and the user's own notes are never opened. The app is made up (MANTLE_TEST_TOPBAR). A --test run
/// plays no sound and takes no space on the screen.
/// </summary>
internal sealed class ToolRig : IDisposable
{
    public const string BarTitle = "Mantle top bar", PadTitle = "Quick notes", ToastTitle = "Mantle notifications";

    public Process Proc = null!;
    public string Name = "", Ud = "";
    public string NotesDir => Path.Combine(Ud, "notes");
    public string NotesFile => Path.Combine(NotesDir, "notes.md");
    public IntPtr BarHwnd;
    public AutomationElement Bar = null!;

    public string Log => Read(Path.Combine(Ud, "mantle-native.log"));

    public static string Read(string file)
    {
        try { using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    Dictionary<string, string>? _env;   // this run's own switches, on every start of it
    string _theme = "light";
    string[] _more = [];

    ProcessStartInfo Start(params string[] extra)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "--test", $"--profile-name={Name}", $"--user-data={Ud}", $"--theme={_theme}" }) psi.ArgumentList.Add(a);
        foreach (var a in extra) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        psi.Environment["MANTLE_TEST_TOPBAR"] = "app=npp&stats=ok";
        psi.Environment["MANTLE_NOTES_DIR"] = NotesDir;
        foreach (var (k, v) in _env ?? new()) psi.Environment[k] = v;
        return psi;
    }

    /// <param name="seed">puts files in the run's own folder before the app starts</param>
    /// <param name="env">more environment for the app, e.g. a surface's test switch</param>
    /// <param name="more">more arguments for the app itself, not for a second start</param>
    public static ToolRig Launch(string name, Action<ToolRig>? seed = null, Dictionary<string, string>? env = null, string theme = "light", params string[] more)
    {
        Host.Guard();
        Win32.DpiAware();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        var rig = new ToolRig { Name = name, Ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + name + "-" + Guid.NewGuid().ToString("N")[..6]), _env = env, _theme = theme, _more = more };
        Directory.CreateDirectory(rig.Ud);
        seed?.Invoke(rig);
        var psi = rig.Start(rig._more);
        psi.RedirectStandardOutput = false; psi.RedirectStandardError = false;
        rig.Proc = Host.Track(Process.Start(psi)!);
        try
        {
            Host.Started(() => rig.Log, 40000);
            Host.LogContains(() => rig.Log, "topbar: shown (", "the top bar never showed", 40000);
            Host.LogContains(() => rig.Log, "topbar: the feature knows the window", "the bar's place never reached the feature", 8000);
            rig.BarHwnd = rig.Window(BarTitle);
            Assert.AreNotEqual(IntPtr.Zero, rig.BarHwnd, "no top bar window:\n" + rig.Tail());
            rig.Bar = Host.Uia.FromHandle(rig.BarHwnd);
            return rig;
        }
        catch { rig.Dispose(); throw; }
    }

    /// Its log is kept beside the screenshots: a failure on the runner says what the app did.
    public void Dispose()
    {
        try { File.WriteAllText(Path.Combine(Host.OutDir, $"uitest-{Name}-native-log.txt"), Log); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Host.Kill(Proc);
    }

    /// A second start hands its request to the running app and exits 0 (--test only).
    public void Second(string arg)
    {
        using var p = Process.Start(Start(arg))!;
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        Assert.IsTrue(p.WaitForExit(15000), $"the second start ({arg}) did not exit in 15 s");
        Assert.AreEqual(0, p.ExitCode, $"the second start ({arg}): " + o.Result + e.Result);
    }

    public string Tail() => string.Join("\n", Log.Split('\n').TakeLast(40));

    public int Count(string needle) => Log.Split(needle).Length - 1;

    /// Waits for a line, saying the app's last lines when it never comes.
    public void Says(string needle, string why, int ms = 5000) => Host.LogContains(() => Log, needle, why, ms);

    /// This app's window with this title, shown or not (tool windows are not in every list).
    public IntPtr Window(string title)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) => { GetWindowThreadProcessId(h, out uint pid); if (pid == Proc.Id && Win32.Title(h) == title) { found = h; return false; } return true; }, IntPtr.Zero);
        return found;
    }

    public bool Shown(string title) => Window(title) is var h && h != IntPtr.Zero && Win32.IsWindowVisible(h);

    public static AutomationElement? Peek(AutomationElement win, string id) => win.FindFirstDescendant(cf => cf.ByAutomationId(id));

    public AutomationElement Find(AutomationElement win, string id, int ms = 5000)
    {
        var e = Host.Until(() => Peek(win, id), ms);
        if (e is null) Assert.Fail($"no {id} in {ms} ms\nApp log (last 40 lines):\n{Tail()}");
        return e!;
    }

    public void Press(AutomationElement win, string id)
    {
        var e = Find(win, id);
        Assert.IsTrue(Host.Until(() => e.IsEnabled, 3000), id + " is not enabled");
        e.AsButton().Invoke();
    }

    /// Waits until a control's name passes; a miss says the name it had.
    public void NameIs(AutomationElement win, string id, Func<string, bool> ok, string why, int ms = 5000)
    {
        string got = "(not there)";
        if (!Host.Until(() => ok(got = Peek(win, id)?.Name ?? "(not there)"), ms)) Assert.Fail($"{why}; {id} says \"{got}\"\nApp log (last 40 lines):\n{Tail()}");
    }

    // ---- the top bar's dropdown ----

    public void OpenTimerMenu()
    {
        int n = Count("topbar: tool pressed: timer (open");
        Press(Bar, "topbar.tool.timer");
        Assert.IsTrue(Host.Until(() => Count("topbar: tool pressed: timer (open") > n, 4000), "the timer's menu did not open:\n" + Tail());
        Find(Bar, "topbar.menu.0");
    }

    /// The names of the open dropdown's rows, in order.
    public List<string> Rows() => Bar.FindAllDescendants(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.MenuItem))   // what a menu's row is to a screen reader
        .Where(b => (b.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("topbar.menu.0.", StringComparison.Ordinal)).Select(b => b.Name).ToList();

    public AutomationElement Row(string name)
    {
        var e = Host.Until(() => Bar.FindAllDescendants(cf => cf.ByName(name)).FirstOrDefault(b => (b.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("topbar.menu.", StringComparison.Ordinal)), 4000);
        if (e is null) Assert.Fail($"no row \"{name}\"; the menu has: {string.Join(" | ", Rows())}\n{Tail()}");
        return e!;
    }

    public void Pick(string name) => Row(name).AsButton().Invoke();

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
