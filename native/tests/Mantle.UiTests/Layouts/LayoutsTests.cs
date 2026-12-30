using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Layouts;

/// <summary>
/// Saved window layouts ([Feature("layouts")]) through the real Mantle menu and the real result pop-up: save by a typed name,
/// restore, Undo from the pop-up, rename, replace, delete, and the menus with nothing saved and switched off.
/// <para>The only window ever moved, listed or saved is the one this test makes: a copy of the UI fixture in
/// %TEMP%\mantle-layouts, which the app itself starts (Mantle's helper refuses every other window in a --test run, and the
/// app starts no other program there). Nothing here depends on what else is open on the runner.</para>
/// </summary>
[TestClass]
public sealed partial class LayoutsTests
{
    const string BarTitle = "Mantle top bar", PopTitle = "Mantle window layouts", FixtureTitle = "Mantle layouts fixture";
    const string FixtureExe = "mantle-layouts-fixture.exe";
    const string LayoutsMenu = "topbar.menu.0.6", SaveMenu = "topbar.menu.0.7";

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);

    [TestCleanup]
    public void Cleanup() => Host.KillAll();

    // ------------------------------------------------------------------ the app and the test's own program

    sealed class App : IDisposable
    {
        public Process Proc = null!;
        public string Ud = "", FixtureDir = "";
        public IntPtr Bar;
        public AutomationElement Win = null!;
        public string Fixture => Path.Combine(FixtureDir, FixtureExe);
        public string LayoutsFile => Path.Combine(Ud, "features", "layouts.json");
        public string Log => Read(Path.Combine(Ud, "mantle-native.log"));

        /// The test's own program, only ever by the path this test copied it to.
        public List<Process> Fixtures() => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(FixtureExe)).Where(p => {
            try { return string.Equals(p.MainModule?.FileName, Fixture, StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
        }).ToList();

        public void Dispose()
        {
            foreach (var p in Fixtures()) Host.Kill(p);
            Host.Kill(Proc);
            try { if (FixtureDir.Length > 0) Directory.Delete(FixtureDir, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("the fixture's folder stays: " + e.Message); }
        }
    }

    static string Read(string f)
    {
        try { using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); }
        catch (IOException) { return ""; }
    }

    static string Tail(string log) => string.Join("\n", log.Split('\n').TakeLast(40));

    /// <param name="saved">layouts.json before the start (given the fixture's path); null = none.</param>
    /// <param name="features">features.json before the start; null = none.</param>
    static App Launch(string profile, Func<string, string>? saved = null, string? features = null, string theme = "light", bool seen = true)
    {
        Host.Guard();
        Win32.DpiAware();
        FrameProbe.CursorAway();   // a pointer resting where the pop-up opens would hold it up
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        string id = Guid.NewGuid().ToString("N")[..6];
        var app = new App {
            Ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile + "-" + id),
            FixtureDir = Path.Combine(Path.GetTempPath(), "mantle-layouts", id),
        };
        Directory.CreateDirectory(Path.Combine(app.Ud, "features"));
        CopyFixture(app.FixtureDir);
        if (saved != null) File.WriteAllText(app.LayoutsFile, saved(app.Fixture));
        if (features != null) File.WriteAllText(Path.Combine(app.Ud, "features.json"), features);
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", "--profile-name=" + profile, "--user-data=" + app.Ud, "--theme=" + theme }) psi.ArgumentList.Add(a);
        if (seen) psi.Environment["MANTLE_TEST_VISIBLE"] = "1"; else psi.Environment.Remove("MANTLE_TEST_VISIBLE");
        psi.Environment["MANTLE_TEST_TOPBAR"] = "app=npp&stats=ok";
        app.Proc = Host.Track(Process.Start(psi)!);
        Assert.IsTrue(Host.Until(() => (app.Bar = FrameProbe.Find(app.Proc.Id, BarTitle)) != IntPtr.Zero || app.Proc.HasExited, 30000) && !app.Proc.HasExited,
            "no '" + BarTitle + "' window:\n" + Tail(app.Log));
        Host.Started(() => app.Log);
        Host.LogContains(() => app.Log, "sidecar ok: ", "Mantle's helper never got ready", 20000);
        Host.LogContains(() => app.Log, "topbar: shown (", "the top bar never showed", 20000);   // "sidecar ready" or "the window is ready": whichever of the two came last
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        app.Win = Host.Uia.FromHandle(app.Bar);
        return app;
    }

    /// The UI fixture under the one name a --test run of window layouts may start: the exe, and the files beside it that it loads.
    static void CopyFixture(string dir)
    {
        var bin = Path.Combine(Host.RepoRoot, "native", "tests", "Mantle.UiFixture", "bin");
        string exe = (Directory.Exists(bin) ? Directory.GetFiles(bin, Host.Fixture.Native, SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null)
            ?? throw new AssertFailedException($"no {Host.Fixture.Native} under {bin} (the UI test project references it, so dotnet test builds it)");
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(Path.GetDirectoryName(exe)!, "Mantle.UiFixture.*").Where(f => !f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        File.Copy(exe, Path.Combine(dir, FixtureExe));
    }

    /// A layout as Electron Mantle saves it: one window of the test's program, at a part of its screen's work area.
    static string Saved(string name, string exe, double x, double y, double w, double h) => new JsonObject {
        ["layouts"] = new JsonArray(new JsonObject {
            ["name"] = name, ["savedAt"] = "2026-12-01T10:00:00.000Z",
            ["entries"] = new JsonArray(new JsonObject {
                ["app"] = "Layouts fixture", ["exe"] = exe, ["aumid"] = null, ["t"] = new JsonArray(), ["state"] = "normal", ["snapped"] = false,
                ["mon"] = null, ["work"] = new JsonObject { ["w"] = 1000, ["h"] = 1000 },   // so the numbers below are thousandths of any screen's work area
                ["rect"] = new JsonObject { ["x"] = x * 1000, ["y"] = y * 1000, ["w"] = w * 1000, ["h"] = h * 1000 },
            }),
        }),
    }.ToJsonString();

    // ------------------------------------------------------------------ the menu

    static AutomationElement Find(App app, string id) => Host.Until(() => app.Win.FindFirstDescendant(cf => cf.ByAutomationId(id)), 4000)
        ?? throw new AssertFailedException("no " + id + " on the top bar; the app's log:\n" + Tail(app.Log));

    static void Press(App app, string id) => Find(app, id).AsButton().Invoke();

    static int Count(string s, string needle)
    {
        int n = 0;
        for (int i = s.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = s.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    /// Does a thing, then waits for one more of a log line than there was before it.
    static void Then(App app, Action act, string line, string why, int ms = 5000)
    {
        int before = Count(app.Log, line);
        act();
        Assert.IsTrue(Host.Until(() => Count(app.Log, line) > before, ms, 50), $"{why}: the log never said \"{line}\"; its end:\n{Tail(app.Log)}");
    }

    static void OpenMenu(App app) => Then(app, () => Press(app, "topbar.title.mantle"), "topbar: menu opened: mantle (", "the Mantle menu did not open");
    static void CloseMenu(App app) => Then(app, () => Press(app, "topbar.title.mantle"), "topbar: menu closed", "the Mantle menu did not close");

    /// Opens a submenu and gives its rows' names, in order; a line between rows is "-".
    static List<string> Sub(App app, string id, string name, int level, int rows)
    {
        Then(app, () => Press(app, id), $"topbar: submenu opened: {name} (level {level}, {rows} rows)", $"the {name} menu is not {rows} rows");
        return Enumerable.Range(0, rows).Select(i => {
            var e = app.Win.FindFirstDescendant(cf => cf.ByAutomationId($"topbar.menu.{level}.{i}"));
            return e == null ? "-" : e.Name;
        }).ToList();
    }

    /// Types a name into the menu's own box and presses Enter, with the bar in front (real keys go nowhere else).
    static void Name(App app, ForegroundGuard guard, string before, string name)
    {
        var box = Find(app, "topbar.menu.namebox").AsTextBox();
        Assert.AreEqual("Layout name", box.Name, "the name box does not say what it is for");
        Assert.AreEqual(before, box.Text, "the name box's first text");
        box.Text = name;
        if (Win32.GetForegroundWindow() != app.Bar)
        {
            const string Active = "topbar: window activated; keys go to ";
            int acts = Count(app.Log, Active);
            guard.Front(app.Bar, "the bar never took the foreground, so its name box cannot get Enter");
            guard.Require(Host.Until(() => Count(app.Log, Active) > acts, 4000), "the activated bar never said where its keys go");
        }
        Assert.AreEqual(name, Find(app, "topbar.menu.namebox").AsTextBox().Text, "the name box lost what was typed when the bar came to the front");
        FrameProbe.Tap(0x0D);
    }

    // ------------------------------------------------------------------ the pop-up and the window

    /// The result pop-up with this headline: its own window, on top of everything, never the one with the keyboard.
    static AutomationElement Pop(App app, string text, bool undo)
    {
        IntPtr h = IntPtr.Zero;
        AutomationElement? root = null;
        string last = "";
        bool ok = Host.Until(() => {
            if (!FrameProbe.Showing(h = FrameProbe.Find(app.Proc.Id, PopTitle))) return false;
            root = Host.Uia.FromHandle(h);
            last = root.FindFirstDescendant(cf => cf.ByAutomationId("layouts.toast"))?.Name ?? "";
            return last == text;
        }, 5000, 50);
        Assert.IsTrue(ok, $"the pop-up never said \"{text}\" (last: \"{last}\"); the app's log:\n{Tail(app.Log)}");
        long ex = GetWindowLongPtr(h, -20).ToInt64();
        Assert.IsTrue((ex & 0x8) != 0 && (ex & 0x08000000) != 0, $"the pop-up is not topmost and unfocusable (ex style 0x{ex:x})");
        Assert.AreEqual(undo, (ex & 0x20) == 0, "the pop-up takes a click when, and only when, Undo is there to press");
        Assert.AreNotEqual(h, Win32.GetForegroundWindow(), "the pop-up took the foreground");
        var b = root!.FindFirstDescendant(cf => cf.ByAutomationId("layouts.toast.undo"));
        Assert.AreEqual(undo, b != null, undo ? "the pop-up offers no Undo" : "the pop-up offers an Undo with nothing to undo");
        return root;
    }

    static Rectangle Rect(IntPtr h) { FrameProbe.GetWindowRect(h, out var r); return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom); }

    static bool Near(Rectangle a, Rectangle b) =>
        Math.Abs(a.Left - b.Left) <= 2 && Math.Abs(a.Top - b.Top) <= 2 && Math.Abs(a.Right - b.Right) <= 2 && Math.Abs(a.Bottom - b.Bottom) <= 2;

    static void At(IntPtr h, Rectangle want, string why) =>
        Assert.IsTrue(Host.Until(() => Near(Rect(h), want), 3000, 50), $"{why}: the window is at {Rect(h)}, not {want}");

    static void Move(IntPtr h, Rectangle to)
    {
        Assert.IsTrue(SetWindowPos(h, IntPtr.Zero, to.X, to.Y, to.Width, to.Height, 0x0014 /* no z-order, no activate */), "the test could not move its own window");
        At(h, to, "the test's own move");
    }

    static JsonArray Stored(App app) => JsonNode.Parse(Read(app.LayoutsFile))?["layouts"] as JsonArray ?? throw new AssertFailedException("layouts.json holds no layouts: " + Read(app.LayoutsFile).Length + " characters");

    static string[] Names(App app) => Stored(app).Select(l => (string)l!["name"]!).ToArray();

    // ------------------------------------------------------------------ the tests

    /// SNAP-118..170: a layout from an older Mantle starts its missing program and places it; a new one is saved by a typed
    /// name, put back, undone from the pop-up, renamed, replaced and deleted, each through the menu and each told once.
    [TestMethod]
    public void A_layout_is_saved_restored_undone_renamed_replaced_and_deleted_from_the_Mantle_menu()
    {
        using var app = Launch("layouts-flow", exe => Saved("Desk", exe, 0.1, 0.2, 0.4, 0.5));
        using var guard = new ForegroundGuard("layouts-flow", app.Proc.Id);

        // restore with the program closed: it is started once, and its window goes to its saved part of the screen
        OpenMenu(app);
        CollectionAssert.AreEqual(new[] { "Desk", "-", "Rename", "Delete" }, Sub(app, LayoutsMenu, "Layouts", 1, 4));
        Host.Screenshot("layouts-menu");
        Then(app, () => Press(app, "topbar.menu.1.0"), "layouts: shown (ok, 0 reason line(s), undo ", "restoring a layout whose program was closed did not end well", 30000);
        var progs = app.Fixtures();
        Assert.AreEqual(1, progs.Count, "the missing program was not started exactly once");
        guard.Own(progs[0].Id);
        IntPtr w = Win32.WindowsOf(progs[0].Id, FixtureTitle).Single();
        Assert.AreEqual("Desk: 1 opened", Host.Uia.FromHandle(FrameProbe.Find(app.Proc.Id, PopTitle)).FindFirstDescendant(cf => cf.ByAutomationId("layouts.toast"))?.Name);
        var work = FrameProbe.WorkArea();
        var first = Rect(w);
        int ww = work.Right - work.Left, wh = work.Bottom - work.Top;
        // the saved part of the screen is the visible frame; GetWindowRect adds Windows' invisible borders (up to about 8 px at 100 %)
        double slack = 12 * Win32.GetDpiForWindow(w) / 96.0;
        Assert.IsTrue(Math.Abs(first.Left - (work.Left + 0.1 * ww)) <= slack && Math.Abs(first.Top - (work.Top + 0.2 * wh)) <= slack
            && Math.Abs(first.Width - 0.4 * ww) <= 2 * slack && Math.Abs(first.Height - 0.5 * wh) <= 2 * slack,
            $"the started window is at {first}, not at 10 %, 20 %, 40 % x 50 % of the work area {ww}x{wh}");

        // save where it stands now, by a typed name
        var a = new Rectangle(work.Left + 60, work.Top + 80, 520, 380);
        Move(w, a);
        OpenMenu(app);
        CollectionAssert.AreEqual(new[] { "New layout…", "-", "Replace Desk" }, Sub(app, SaveMenu, "Save layout…", 1, 3));
        Press(app, "topbar.menu.1.0");
        Then(app, () => Name(app, guard, "", "Work"), "-> layouts.save: ok", "Enter in the name box saved nothing", 12000);
        Pop(app, "Saved Work: 1 window (Mantle.UiFixture)", undo: false);
        CollectionAssert.AreEqual(new[] { "Desk", "Work" }, Names(app));
        Assert.IsFalse(Read(app.LayoutsFile).Contains(FixtureTitle, StringComparison.OrdinalIgnoreCase), "a window title was written to layouts.json");

        // the name is taken now: a second save under it is refused, the bar says why (the log holds no words about a layout,
        // only that it was refused), and the file is as it was
        string kept = Read(app.LayoutsFile);
        OpenMenu(app);
        Sub(app, SaveMenu, "Save layout…", 1, 4);
        Press(app, "topbar.menu.1.0");
        Then(app, () => Name(app, guard, "", "work"), "-> layouts.save: refused", "a second layout with the same name was not refused");
        const string Taken = "Save layout: there is already a layout with that name: pick it under Save layout > Replace to overwrite it";
        string said = "";
        Assert.IsTrue(Host.Until(() => (said = Find(app, "topbar.note").Name) == Taken, 4000), $"the bar does not say why the save was refused; it says \"{said}\"");
        Assert.AreEqual(kept, Read(app.LayoutsFile), "a refused save changed layouts.json");

        // restore puts it back; Undo in the pop-up returns it to where it stood
        var b = new Rectangle(work.Left + 300, work.Top + 200, 440, 320);
        Move(w, b);
        OpenMenu(app);
        CollectionAssert.AreEqual(new[] { "Desk", "Work", "-", "Rename", "Delete" }, Sub(app, LayoutsMenu, "Layouts", 1, 5));
        Then(app, () => Press(app, "topbar.menu.1.1"), "layouts: shown (ok, 0 reason line(s), undo offered", "restoring Work did not end well", 12000);
        At(w, a, "Restore");
        var pop = Pop(app, "Work: 1 placed", undo: true);
        Host.Screenshot("layouts-toast");
        Then(app, () => pop.FindFirstDescendant(cf => cf.ByAutomationId("layouts.toast.undo")).AsButton().Invoke(), "layouts: undo pressed", "Undo did nothing");
        At(w, b, "Undo");
        Pop(app, "Work: 1 window back where it was", undo: false);
        Assert.AreEqual(1, app.Fixtures().Count, "a restore of an open program started it again");

        // the pop-up goes by itself
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(FrameProbe.Find(app.Proc.Id, PopTitle)), 10000), "the pop-up did not go away:\n" + Tail(app.Log));

        // rename: the box starts with the old name
        OpenMenu(app);
        Sub(app, LayoutsMenu, "Layouts", 1, 5);
        CollectionAssert.AreEqual(new[] { "Desk…", "Work…" }, Sub(app, "topbar.menu.1.3", "Rename", 2, 2));
        Press(app, "topbar.menu.2.1");
        Then(app, () => Name(app, guard, "Work", "Office"), "-> layouts.rename: ok", "Enter in the name box renamed nothing");
        Pop(app, "Renamed Work to Office", undo: false);
        CollectionAssert.AreEqual(new[] { "Desk", "Office" }, Names(app));

        // replace: the first press only asks, the second saves the window's new place
        string before = Stored(app)[1]!["entries"]!.ToJsonString();
        OpenMenu(app);
        CollectionAssert.AreEqual(new[] { "New layout…", "-", "Replace Desk", "Replace Office" }, Sub(app, SaveMenu, "Save layout…", 1, 4));
        Then(app, () => Press(app, "topbar.menu.1.3"), "topbar: armed: a layout row (layoutSave)", "Replace did not ask first");
        Assert.AreEqual("Click again to replace Office", Find(app, "topbar.menu.1.3").Name);
        Assert.AreEqual(before, Stored(app)[1]!["entries"]!.ToJsonString(), "one press replaced the layout");
        Thread.Sleep(400);   // past the double-click guard
        Then(app, () => Press(app, "topbar.menu.1.3"), "-> layouts.save: ok", "the second press replaced nothing", 12000);
        Pop(app, "Replaced Office: 1 window (Mantle.UiFixture)", undo: false);
        Assert.AreNotEqual(before, Stored(app)[1]!["entries"]!.ToJsonString(), "the replaced layout still holds the old place");

        // delete: the same, and the menu forgets it
        OpenMenu(app);
        Sub(app, LayoutsMenu, "Layouts", 1, 5);
        CollectionAssert.AreEqual(new[] { "Desk", "Office" }, Sub(app, "topbar.menu.1.4", "Delete", 2, 2));
        Then(app, () => Press(app, "topbar.menu.2.0"), "topbar: armed: a layout row (layoutDelete)", "Delete did not ask first");
        Assert.AreEqual("Click again to delete Desk", Find(app, "topbar.menu.2.0").Name);
        CollectionAssert.AreEqual(new[] { "Desk", "Office" }, Names(app), "one press deleted the layout");
        Thread.Sleep(400);
        Then(app, () => Press(app, "topbar.menu.2.0"), "-> layouts.delete: ok", "the second press deleted nothing");
        Pop(app, "Deleted the layout Desk", undo: false);
        CollectionAssert.AreEqual(new[] { "Office" }, Names(app));
        OpenMenu(app);
        CollectionAssert.AreEqual(new[] { "Office", "-", "Rename", "Delete" }, Sub(app, LayoutsMenu, "Layouts", 1, 4));
        CloseMenu(app);

        string own = string.Join("\n", app.Log.Split('\n').Where(l => l.Contains("layouts:", StringComparison.Ordinal)
            || new[] { "armed: ", "disarmed: ", "menu pick: ", "menu note: ", "note: " }.Any(k => l.Contains("topbar: " + k, StringComparison.Ordinal))));
        foreach (var no in new[] { FixtureTitle, "Office", "Desk", FixtureExe }) Assert.IsFalse(own.Contains(no, StringComparison.OrdinalIgnoreCase), $"window layouts wrote \"{no}\" in the log");
        Assert.IsFalse(app.Proc.HasExited, "the app exited");
    }

    /// SNAP-164..167: the pop-up stands in the middle of its display by the bar, stays while the pointer rests on it, goes 2 s
    /// after the pointer leaves, and a double-click on Undo is one undo.
    [TestMethod]
    public void The_pop_up_stands_by_the_bar_stays_under_the_pointer_and_a_double_click_undoes_once()
    {
        using var app = Launch("layouts-hold", exe => Saved("Desk", exe, 0.1, 0.1, 0.4, 0.4));
        using var guard = new ForegroundGuard("layouts-hold", app.Proc.Id);
        OpenMenu(app);
        Sub(app, LayoutsMenu, "Layouts", 1, 4);
        Then(app, () => Press(app, "topbar.menu.1.0"), "layouts: shown (ok, 0 reason line(s), undo ", "restoring a layout whose program was closed did not end well", 30000);
        guard.Own(app.Fixtures().Single().Id);
        IntPtr w = Win32.WindowsOf(app.Fixtures().Single().Id, FixtureTitle).Single();
        var saved = Rect(w);
        var work = FrameProbe.WorkArea();
        var away = new Rectangle(work.Left + 60, work.Top + 80, 440, 320);

        Move(w, away);
        OpenMenu(app);
        Sub(app, LayoutsMenu, "Layouts", 1, 4);
        Then(app, () => Press(app, "topbar.menu.1.0"), "layouts: shown (ok, 0 reason line(s), undo offered", "restoring Desk did not end well", 12000);
        var shown = Stopwatch.StartNew();
        var pop = Pop(app, "Desk: 1 placed", undo: true);
        At(w, saved, "Restore");
        IntPtr h = FrameProbe.Find(app.Proc.Id, PopTitle);
        var at = Rect(h);
        Assert.IsTrue(Math.Abs((at.Left + at.Right) / 2 - (work.Left + work.Right) / 2) <= 2, $"the pop-up at {at} is not in the middle of its display");
        var undo = pop.FindFirstDescendant(cf => cf.ByAutomationId("layouts.toast.undo"));
        var b = undo.BoundingRectangle;
        Assert.IsTrue(b.Top > work.Top + (work.Bottom - work.Top) * 2 / 3 && b.Bottom < work.Bottom, $"the pop-up's button at {b} does not stand just above the bottom bar (work area to {work.Bottom})");

        // the pointer rests on it: past its time (8.6 s with Undo) it is still there, whole
        FrameProbe.MoveTo(b.Left + b.Width / 2, b.Top + b.Height / 2);
        int hidden = Count(app.Log, "layouts: hidden (");
        Assert.IsFalse(Host.Until(() => Count(app.Log, "layouts: hidden (") > hidden, 9300 - (int)shown.ElapsedMilliseconds, 100), "the pop-up went away under the pointer:\n" + Tail(app.Log));
        Assert.IsTrue(FrameProbe.Showing(h), "the pop-up is gone under the pointer");

        // a double-click: one undo, and the window goes back once
        Then(app, () => { ZOrder.Click(b.Left + b.Width / 2, b.Top + b.Height / 2); ZOrder.Click(b.Left + b.Width / 2, b.Top + b.Height / 2); }, "layouts: undo pressed", "a click on Undo did nothing");
        At(w, away, "Undo");
        Pop(app, "Desk: 1 window back where it was", undo: false);
        Assert.AreEqual(1, Count(app.Log, "layouts: undo pressed"), "a double-click on Undo was two undos");

        // the pointer leaves the next one: it fades 2 s later, long before its own 8.6 s
        OpenMenu(app);
        Sub(app, LayoutsMenu, "Layouts", 1, 4);
        Then(app, () => Press(app, "topbar.menu.1.0"), "layouts: shown (ok, 0 reason line(s), undo offered", "restoring Desk again did not end well", 12000);
        FrameProbe.MoveTo(b.Left + b.Width / 2, b.Top + b.Height / 2);
        FrameProbe.MoveTo(FrameProbe.ScreenW / 2, FrameProbe.ScreenH / 3);   // a real move: a set cursor position gives the pop-up no leave
        Then(app, () => { }, "layouts: hidden (faded)", "the pop-up did not go after the pointer left", 5000);
    }

    /// Nothing saved yet: the menu says how to start, and Save offers only a new one. A program that is gone is said, not skipped.
    [TestMethod]
    public void With_nothing_saved_the_menu_says_so_and_a_save_with_no_window_to_save_says_why()
    {
        using var app = Launch("layouts-empty");
        using var guard = new ForegroundGuard("layouts-empty", app.Proc.Id);
        OpenMenu(app);
        CollectionAssert.AreEqual(new[] { "No layouts yet: Save layout… names what is on screen" }, Sub(app, LayoutsMenu, "Layouts", 1, 1));
        Assert.IsFalse(Find(app, "topbar.menu.1.0").IsEnabled, "the line about no layouts can be pressed");
        CloseMenu(app);
        OpenMenu(app);
        CollectionAssert.AreEqual(new[] { "New layout…" }, Sub(app, SaveMenu, "Save layout…", 1, 1));
        Press(app, "topbar.menu.1.0");
        Then(app, () => Name(app, guard, "", "Work"), "layouts: shown (warn, 1 reason line(s), undo no", "a save with nothing to save was not told", 12000);
        var pop = Pop(app, "Work: not saved", undo: false);
        StringAssert.StartsWith(pop.FindFirstDescendant(cf => cf.ByAutomationId("layouts.toast.line.0"))?.Name ?? "", "there are no windows on screen to save");
        Assert.IsFalse(File.Exists(app.LayoutsFile), "a save that saved nothing wrote layouts.json");
        Assert.AreEqual(0, app.Fixtures().Count, "a save started a program");
    }

    /// A saved program that is no longer there: the pop-up names it with the reason, and there is nothing to undo.
    [TestMethod]
    public void A_program_that_is_gone_is_said_in_the_pop_up_and_offers_no_undo()
    {
        using var app = Launch("layouts-gone", exe => Saved("Desk", exe.Replace(FixtureExe, "gone\\" + FixtureExe, StringComparison.Ordinal), 0.1, 0.1, 0.5, 0.5));
        OpenMenu(app);
        Sub(app, LayoutsMenu, "Layouts", 1, 4);
        Then(app, () => Press(app, "topbar.menu.1.0"), "layouts: shown (warn, 1 reason line(s), undo no", "a restore with its program gone was not told", 12000);
        var pop = Pop(app, "Desk: 1 not found", undo: false);
        Assert.AreEqual("Layouts fixture isn't installed any more", pop.FindFirstDescendant(cf => cf.ByAutomationId("layouts.toast.line.0"))?.Name);
    }

    /// Switched off in the tray: both menus say it in one line that cannot be pressed.
    [TestMethod]
    public void Switched_off_both_menus_say_so_and_nothing_can_be_picked()
    {
        using var app = Launch("layouts-off", exe => Saved("Desk", exe, 0.1, 0.1, 0.5, 0.5), "{\"layouts\":false}");
        foreach (var (id, name) in new[] { (LayoutsMenu, "Layouts"), (SaveMenu, "Save layout…") })
        {
            OpenMenu(app);
            CollectionAssert.AreEqual(new[] { "Window layouts are switched off in the tray" }, Sub(app, id, name, 1, 1), name);
            Assert.IsFalse(Find(app, "topbar.menu.1.0").IsEnabled, name + ": the line can be pressed");
            CloseMenu(app);
        }
        Assert.AreEqual(0, app.Fixtures().Count, "a switched-off run started a program");
    }
}
