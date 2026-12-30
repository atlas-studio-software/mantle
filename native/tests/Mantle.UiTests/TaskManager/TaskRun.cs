using System.Diagnostics;
using System.Drawing;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>One test's task manager: the real app over the real list of processes, in a test instance, where everything that
/// would end, trim or change a process is a dry run. No test here answers a question about a process with yes.</summary>
internal sealed class TaskRun : IDisposable
{
    public const string Title = "Mantle Task Manager";
    public const VirtualKeyShort Ctrl = VirtualKeyShort.CONTROL, Alt = VirtualKeyShort.ALT, Shift = VirtualKeyShort.SHIFT;
    public BarApp App { get; }
    public IntPtr Hwnd { get; private set; }
    public AutomationElement Win { get; private set; } = null!;
    readonly string _ud;

    /// <param name="profile">Puts files into the app's own, empty test profile before it starts; it is given that folder.</param>
    public TaskRun(string name, string theme = "dark", Action<string>? profile = null)
    {
        Host.Guard();
        _ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-taskmgr-" + name);
        if (Directory.Exists(_ud)) Directory.Delete(_ud, true);              // the last run's choices are not this run's
        if (profile != null) { Directory.CreateDirectory(_ud); profile(_ud); }
        App = BarApp.Launch("taskmgr-" + name, theme);
        try { Open(); }
        catch { try { Host.Screenshot("taskmgr-" + name + "-did-not-open"); } finally { Dispose(); } throw; }
    }
    /// The first steps of a test, before its own "using" holds the run: one that fails ends this Mantle, or it stays in
    /// front of every later test.
    public TaskRun Then(Action<TaskRun> steps)
    {
        try { steps(this); return this; }
        catch { Dispose(); throw; }
    }

    public string Log()
    {
        var sb = new StringBuilder();
        foreach (var f in Directory.GetFiles(_ud, "*.log").OrderBy(x => x, StringComparer.Ordinal))
            try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); sb.Append(new StreamReader(s).ReadToEnd()); }
            catch (IOException) { }
        return sb.ToString();
    }

    /// A second start of this profile, which hands its argument to the running app.
    public void Second(string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={App.Profile}", $"--user-data={_ud}", arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        if (p.WaitForExit(15000)) return;
        Host.Kill(p);                                                        // not left behind for the next test
        Assert.Fail("the second start (" + arg + ") did not exit in 15 s");
    }

    public void Open()
    {
        Host.LogContains(Log, "taskmgr: listening for", "the task manager never said it was ready", 15000);
        int before = Opens().Count;
        var sw = Stopwatch.StartNew();
        Second("--test-surface=show:taskmgr");
        object? h = null;
        Host.Until(() => (h = Win32.WindowsOf(App.Proc.Id, Title).Select(x => (object)x).FirstOrDefault()) != null, 10000);
        Assert.IsNotNull(h, "no \"" + Title + "\" window; log: " + string.Join(" / ", Log().Split('\n').Where(l => l.Contains("taskmgr")).TakeLast(12).Select(l => l.Trim())));
        Hwnd = (IntPtr)h!;
        Win = Host.Uia.FromHandle(Hwnd);
        El("taskmgr.island", 8000);
        Until(() => Rows().Count > 3, "the list of processes never came", 20000);
        bool soon = sw.ElapsedMilliseconds < 3000;                           // after 3 s without rows the line says that instead of a time
        Front();
        // NOTE-906, NOTE-907: this open wrote one timing line, with all three times in it, the last never before the second
        Until(() => Opens().Count > before, "the log has no line on how long this open took", 5000);
        var all = Opens();
        Assert.AreEqual(before + 1, all.Count, "one open wrote more than one timing line: " + string.Join(" / ", all.Select(l => l.Trim())));
        if (!soon && all[^1].Contains("interactive unknown (rows not drawn within 3 s)", StringComparison.Ordinal)) return;
        var m = System.Text.RegularExpressions.Regex.Match(all[^1], @": shown (\d+), painted (\d+), interactive (\d+) ms");
        Assert.IsTrue(m.Success, "the line on this open does not have its three times: " + all[^1].Trim());
        Assert.IsTrue(int.Parse(m.Groups[3].Value) >= int.Parse(m.Groups[2].Value), "its rows were there before its first frame: " + all[^1].Trim());
    }
    /// The timing lines only, "opened (cold|warm) via ...". The feature says at once, in a line of its own, by what it was opened: "opened (...)".
    List<string> Opens() => Log().Split('\n').Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"taskmgr: opened \((cold|warm)[^)]*\) via ")).ToList();
    bool HasKeys() { try { return Host.Uia.FocusedElement()?.Properties.ProcessId.ValueOrDefault == App.Proc.Id; } catch (Exception) { return false; } }
    /// The window is in front with the keyboard in it, as in Files' tests: by itself, or by a click on its foot, where nothing is pressed.
    public void Front()
    {
        if (!Host.Until(() => Win32.GetForegroundWindow() == Hwnd, 1500)) Mouse.Click(Mid(El("taskmgr.count")));
        Until(() => Win32.GetForegroundWindow() == Hwnd, () => "the task manager did not come to the front (" + Host.InFront(App.Proc) + ")");
        Until(HasKeys, "nothing in the task manager has the keyboard");
    }
    /// The window that a key of the test opened is the one looked at from now on.
    public void Again()
    {
        Until(Up, "no window of the task manager");
        Hwnd = Win32.WindowsOf(App.Proc.Id, Title)[0];
        Win = Host.Uia.FromHandle(Hwnd);
        El("taskmgr.island", 8000);
        Front();
    }
    /// What the app itself said last that bears on a failure (counts, ids and states only), and whether it still runs.
    public string Tail()
    {
        string gone = "";
        try { if (App.Proc.HasExited) gone = "Mantle has ENDED (" + App.Proc.ExitCode + "); "; } catch (InvalidOperationException) { }
        try
        {
            var all = Log().Split('\n').Select(l => l.Trim()).ToList();
            var keep = all.Where(l => l.Contains("taskmgr") || l.Contains("exit") || l.Contains("UNHANDLED")).TakeLast(12).ToList();
            if (all.FirstOrDefault(l => l.Contains("UNHANDLED")) is { } u && !keep.Contains(u)) keep.Insert(0, u);
            return "; " + gone + "log: " + string.Join(" / ", keep);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "; " + gone + "log: could not be read"; }
    }
    public bool Up() => Win32.WindowsOf(App.Proc.Id, Title).Count > 0;

    // ---- finding things ----

    public AutomationElement? Try(string id, int ms = 0)
    {
        AutomationElement? F() { try { return Win.FindFirstDescendant(cf => cf.ByAutomationId(id)); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or TimeoutException) { return null; } }
        return ms <= 0 ? F() : Host.Until(F, ms, 50);
    }
    public AutomationElement El(string id, int ms = 4000)
    {
        if (Try(id, ms) is { } e) return e;
        Host.Screenshot(App.Profile + "-failed");
        throw new AssertFailedException($"no {id} in the task manager; ids: {string.Join(", ", Ids())}{Tail()}");
    }
    public bool Has(string id) => Try(id) is { } e && Shown(e);
    public static bool Shown(AutomationElement e) { try { return !e.BoundingRectangle.IsEmpty; } catch (Exception) { return false; } }
    public IEnumerable<string> Ids()
    {
        var l = new List<string>();
        foreach (var e in Win.FindAllDescendants())
            try { if (e.Properties.AutomationId.ValueOrDefault is { } id && id.StartsWith("taskmgr.") && !l.Contains(id)) l.Add(id); } catch (Exception) { }
        return l;
    }
    public static string NameOf(AutomationElement? e) => FilesRun.NameOf(e);
    public string Text(string id) => NameOf(Try(id));
    /// The rail says this page is the one on screen. The title does not: it always reads "Task Manager".
    public bool On(string page) => Status(Try("taskmgr.rail." + page)) == "open";
    public static string Status(AutomationElement? e) { try { return e?.Properties.ItemStatus.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }

    /// The process rows on screen, top to bottom: the whole ones. UI Automation cuts a row the list hides half of down to the part
    /// that shows, which is inside the list too: a point aimed from that part's top lands beside the row.
    public List<AutomationElement> Rows()
    {
        var list = Try("taskmgr.list");
        if (list == null) return new();
        var box = list.BoundingRectangle;
        int whole = 32 * FrameProbe.PrimaryScale() / 100 - 1;
        return list.FindAllDescendants(cf => cf.ByAutomationId("taskmgr.row"))
            .Where(e => { try { var r = e.BoundingRectangle; return !r.IsEmpty && r.Height >= whole && r.Top >= box.Top - 1 && r.Bottom <= box.Bottom + 1; } catch (Exception) { return false; } })
            .OrderBy(e => { try { return e.BoundingRectangle.Top; } catch (Exception) { return int.MaxValue; } }).ToList();
    }
    /// What a row is called, without the numbers a screen reader hears after it.
    public static string Called(AutomationElement e) => NameOf(e).Split(", ")[0];
    public List<string> Names() => Rows().Select(Called).ToList();
    public AutomationElement? Picked() => Rows().FirstOrDefault(FilesRun.IsPicked);
    public AutomationElement? Focused() { try { return Host.Uia.FocusedElement(); } catch (Exception) { return null; } }
    public string FocusedId() { try { return Focused()?.Properties.AutomationId.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }

    // ---- doing things ----

    public void Until(Func<bool> f, string why, int ms = 5000) => Until(f, () => why, ms);
    /// <param name="why">asked only when it failed, so it can say what was there then</param>
    public void Until(Func<bool> f, Func<string> why, int ms = 5000)
    {
        if (Host.Until(() => { try { return f(); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or FlaUI.Core.Exceptions.ElementNotAvailableException) { return false; } }, ms, 50)) return;
        string said = why();                                                 // before the picture, which takes a moment
        Host.Screenshot(App.Profile + "-failed");
        throw new AssertFailedException($"{said}; page \"{Text("taskmgr.title")}\", {Rows().Count} rows, state \"{Text("taskmgr.state")}\", keys on \"{FocusedId()}\", ids: {string.Join(", ", Ids())}{Tail()}");
    }
    public static Point Mid(AutomationElement e) { var r = e.BoundingRectangle; return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); }
    /// A point on a row's name, clear of the buttons and the empty end.
    public static Point On(AutomationElement row) { var r = row.BoundingRectangle; return new Point(r.X + Math.Min(90, r.Width / 3), r.Y + Math.Min(16, r.Height / 2)); }
    public void Click(string id)
    {
        var was = Rectangle.Empty;
        Host.Until(() => { var b = El(id).BoundingRectangle; bool still = b == was && b.Width > 0; was = b; return still; }, 2000, 60);
        Mouse.Click(Mid(El(id)));
    }
    public void Key(VirtualKeyShort k, params VirtualKeyShort[] with)
    {
        foreach (var m in with) Keyboard.Press(m);
        try { Keyboard.Type(k); } finally { foreach (var m in with.Reverse()) Keyboard.Release(m); }
        Thread.Sleep(60);
    }
    /// A real click on a row, so the window is in front and the list has the keys.
    public AutomationElement Pick(int at)
    {
        FilesRun.MoveTo(On(Rows()[at]));                                     // the order stands still while the pointer is on the list
        Thread.Sleep(200);
        Mouse.Click(Mouse.Position);
        Until(() => Picked() != null, "a click did not choose the row");
        return Picked()!;
    }
    /// A double click on the chosen row that the window has surely dealt with: a key sent right after a click can overtake it, but
    /// clicks stay in order, so once the search box has taken the next one, whatever the double click opened is there. Then the
    /// row is clicked again and the list has the keys.
    public void DoubleClickAndBack(Action still)
    {
        var at = On(Picked()!);
        Mouse.DoubleClick(at);
        Click("taskmgr.find");
        Until(() => FocusedId() == "taskmgr.find", "a click in the search box after the double click did not reach it");
        Assert.IsNull(Try("taskmgr.menu"), "the double click opened a menu");
        still();
        Mouse.Click(at);
        Until(() => FocusedId() == "taskmgr.list" && Picked() != null, "a click on the row did not give the list the keys");
    }
    public void Search(string words)
    {
        Click("taskmgr.find");
        El("taskmgr.find").AsTextBox().Text = words;
    }
    public Rectangle Bounds() => El("taskmgr.island").BoundingRectangle;
    public void Resize(int w, int h)
    {
        Win.Patterns.Transform.Pattern.Resize(w, h);
        Thread.Sleep(300);
    }
    public void Shot(string name) => Host.Screenshot("taskmgr-" + name);
    public void Dispose() => App.Dispose();
}
