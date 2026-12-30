using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Unfold;

/// <summary>
/// The unfold's overlay windows on the screen. Nothing here locks the PC or turns a display off: each signal comes from
/// the file MANTLE_TEST_UNFOLD names, and the app hands it to unfold.test; from there on the windows are the real ones.
/// <para>Contract: one top-level window per display titled "Mantle unfold", made ahead and hidden. It is left out of every
/// capture, so no picture can prove what it draws; what is proven is where it is, that it takes neither the focus nor a
/// click, and that it always goes away.</para>
/// </summary>
[TestClass]
public class UnfoldWindowTests
{
    const string Title = "Mantle unfold";
    const long WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;

    sealed class Run : IDisposable
    {
        public readonly BarApp App;
        readonly string _script = Path.Combine(Path.GetTempPath(), "mantle-unfold-uitest-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        int _n;
        System.Diagnostics.Stopwatch? _unlocked;                           // since the app answered the last unlock

        public Run(string profile)
        {
            App = BarApp.Launch("uitest-unfold-" + profile, "light", env: new Dictionary<string, string> { ["MANTLE_TEST_UNFOLD"] = _script });
            Assert.IsTrue(Host.Until(() => Send("state")["windows"]!.GetValue<int>() > 0, 30000, 200), "no overlay window was made ahead\n" + Tail());
        }

        /// One order for unfold.test, and its answer.
        public JsonObject Send(string op, string? ev = null, string? tech = null)
        {
            string ans = _script + ".out", tmp = _script + ".tmp";
            int n = ++_n;
            File.WriteAllText(tmp, new JsonObject { ["n"] = n, ["op"] = op, ["event"] = ev, ["tech"] = tech, ["from"] = "ui test" }.ToJsonString());
            File.Move(tmp, _script, true);
            JsonObject? got = null;
            Host.Until(() =>
            {
                try { got = File.Exists(ans) ? JsonNode.Parse(File.ReadAllText(ans)) as JsonObject : null; }
                catch (Exception e) when (e is IOException or JsonException) { got = null; }
                return got != null && (int?)got["n"] == n && (bool?)got["ok"] == true;
            }, 30000, 30);
            Assert.IsTrue(got != null && (int?)got["n"] == n && (bool?)got["ok"] == true, $"the app did not take {op} {ev}: " + (got?.ToJsonString() ?? "no answer") + "\n" + Tail());
            return got!["result"] as JsonObject ?? new JsonObject();
        }

        /// How the next opening or cover is drawn: "gpu", "software" or "fade"; null = the best there is.
        public void Draw(string? tech) => Send("tech", tech: tech);

        /// The app's own rule (UNF-017, UnfoldTimes.Debounce): an unlock within 3 s of the last one shows nothing, on purpose.
        const int Debounce = 3000;

        /// One opening, from the lock to the hidden window: what the log keeps of it. A second one is locked only once the rule
        /// above is over, so each is an opening the app owes.
        public JsonObject Open()
        {
            if (_unlocked is { } since && since.ElapsedMilliseconds <= Debounce) Thread.Sleep(Debounce + 50 - (int)since.ElapsedMilliseconds);
            int had = (int)Send("state")["plays"]!;
            Send("fire", "lock");
            Assert.IsTrue(Host.Until(Seen, 5000, 20), "the lock did not put the overlay up\n" + Tail());
            Send("fire", "unlock");
            _unlocked = System.Diagnostics.Stopwatch.StartNew();
            Assert.IsTrue(Host.Until(() => !Seen(), 8000, 30), "the overlay stayed on the screen after the unlock\n" + Tail());
            var state = Send("state");
            Assert.AreEqual(("idle", had + 1), ((string?)state["phase"], (int)state["plays"]!), "the unlock was not a play; what the unfold did: " + state["history"]?.ToJsonString() + "\n" + Tail());
            return state;
        }

        /// Also the hidden ones, which is how they wait.
        public List<IntPtr> Windows()
        {
            var all = new List<IntPtr>();
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == (uint)App.Proc.Id && Win32.Title(h) == Title) all.Add(h);
                return true;
            }, IntPtr.Zero);
            return all;
        }
        public bool Seen() => Windows().Any(OnScreen);

        public string Tail()
        {
            string dir = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile);
            var all = new System.Text.StringBuilder();
            foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, "*log*") : Array.Empty<string>())
                try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); all.Append(new StreamReader(s).ReadToEnd()); } catch (IOException) { }
            var l = all.ToString();
            return l.Length > 2500 ? l[^2500..] : l;
        }

        public void Dispose()
        {
            App.Dispose();
            foreach (var f in new[] { "", ".out", ".tmp" }) try { File.Delete(_script + f); } catch (IOException) { }
        }
    }

    [TestMethod]
    public void The_windows_are_made_ahead_hidden_one_for_each_display()
    {
        using var run = new Run("made");
        Assert.IsFalse(run.Seen(), "an overlay window is on the screen though nothing locked");
        Assert.AreEqual(GetSystemMetrics(80), run.Windows().Count, "one window for each display");
        foreach (var h in run.Windows())
        {
            long ex = GetWindowLongPtrW(h, -20).ToInt64();
            foreach (var (flag, what) in new[] { (WS_EX_TRANSPARENT, "clicks go through it"), (WS_EX_NOACTIVATE, "it never takes the focus"), (WS_EX_TOOLWINDOW, "it is in no window list"), (WS_EX_LAYERED, "it can be made clear"), (WS_EX_TOPMOST, "it is on top") })
                Assert.AreNotEqual(0L, ex & flag, what);
            Assert.IsTrue(GetWindowDisplayAffinity(h, out uint affinity) && affinity == 0x11, $"it is left out of every capture (affinity {affinity:x})");
            var mon = Win32.MonitorRect(h);
            Assert.IsTrue(GetWindowRect(h, out var r));
            Assert.AreEqual((mon.Left, mon.Top, mon.Right, mon.Bottom), (r.Left, r.Top, r.Right, r.Bottom), "it covers its display");
        }
    }

    [TestMethod]
    public void The_lock_puts_it_up_without_the_focus_and_the_unlock_takes_it_away()
    {
        using var run = new Run("lock");
        var front = Win32.GetForegroundWindow();
        run.Send("fire", "lock");
        Assert.IsTrue(Host.Until(run.Seen, 5000, 20), "the lock did not put the overlay up\n" + run.Tail());
        foreach (var h in run.Windows())
        {
            var r = Win32.MonitorRect(h);
            var under = WindowFromPoint(new POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 });
            Assert.IsFalse(run.Windows().Contains(under), "a click in the middle of the display lands on the overlay");
        }
        Assert.AreEqual(front, Win32.GetForegroundWindow(), "the overlay took the focus");

        run.Send("fire", "unlock");
        Assert.IsTrue(Host.Until(() => !run.Seen(), 8000, 30), "the overlay stayed on the screen after the unlock\n" + run.Tail());
        var state = run.Send("state");
        Assert.AreEqual("idle", (string?)state["phase"]);
        Assert.AreEqual(1, (int)state["plays"]! + (int)state["skips"]!, "one unlock is one play, or one skip with its reason");
        Assert.AreEqual(front, Win32.GetForegroundWindow(), "the focus moved while it went away");
    }

    [TestMethod]
    public void A_locked_screen_that_sleeps_and_wakes_is_opened_too_and_nothing_stays()
    {
        using var run = new Run("wake");
        run.Send("fire", "lock");
        run.Send("fire", "displayOff");
        run.Send("fire", "displayOn");
        Assert.IsTrue(run.Seen(), "still locked: it waits for the unlock\n" + run.Tail());
        run.Send("fire", "unlock");
        Assert.IsTrue(Host.Until(() => !run.Seen(), 8000, 30), "the overlay stayed on the screen\n" + run.Tail());
        Thread.Sleep(2000);
        Assert.IsFalse(run.Seen(), "the overlay came back by itself\n" + run.Tail());
    }

    [TestMethod]
    public void A_cover_stays_until_it_is_revealed()
    {
        using var run = new Run("cover");
        run.Send("cover");
        Assert.IsTrue(run.Seen(), "the cover is not on the screen\n" + run.Tail());
        Thread.Sleep(1500);
        Assert.IsTrue(run.Seen(), "the cover went away by itself\n" + run.Tail());
        run.Send("reveal");
        Assert.IsTrue(Host.Until(() => !run.Seen(), 5000, 30), "the cover stayed after the reveal\n" + run.Tail());
    }

    [TestMethod]
    public void The_whole_opening_is_drawn_and_keeps_to_its_time()
    {
        using var moving = new WindowsAnimations(true);
        using var run = new Run("drawn");
        run.Draw("gpu");
        var state = run.Open();
        // the time the card is given is a promise to a real PC; where the processor does the card's work, missing it says nothing
        if (((string?)state["drawnReason"] ?? "").StartsWith("the graphics card took too long", StringComparison.Ordinal) && Wallpapers.Walls.NoCard() is { Length: > 0 } none)
            Assert.Inconclusive($"{none}, so the full opening was not proven: the simpler one played in its place\n" + run.Tail());
        Assert.AreEqual(("gpu", (string?)null), ((string?)state["drawnBy"], (string?)state["drawnReason"]), "the full opening was not drawn\n" + run.Tail());
        var stats = state["last"]!["stats"]!;
        Assert.IsTrue((int)stats["frames"]! * (int)stats["every"]! > 20, "it hardly moved: " + stats.ToJsonString());

        // and once more: what the first one left behind is not in the way
        state = run.Open();
        if (((string?)state["drawnReason"] ?? "").StartsWith("the graphics card took too long", StringComparison.Ordinal) && Wallpapers.Walls.NoCard() is { Length: > 0 } still)
            Assert.Inconclusive($"{still}; the first full opening was drawn, the second was not proven: {state["drawnReason"]}\n" + run.Tail());
        Assert.AreEqual("gpu", (string?)state["drawnBy"], "the second opening\n" + run.Tail());
    }

    [TestMethod]
    public void Each_simpler_drawing_opens_the_screen_too_says_why_and_the_full_one_comes_back()
    {
        using var moving = new WindowsAnimations(true);
        using var run = new Run("simpler");
        foreach (string tech in new[] { "software", "fade" })
        {
            run.Draw(tech);
            var state = run.Open();
            Assert.AreEqual((tech, "a test asked for the simpler unfold"), ((string?)state["drawnBy"], (string?)state["drawnReason"]), tech + "\n" + run.Tail());
            if (tech == "software") Assert.IsTrue(Host.Until(() => run.Tail().Contains("the unfold is drawn the simpler way: a test asked"), 3000, 100), "the log does not say so\n" + run.Tail());   // once for each reason
        }
        run.Draw(null);
        Assert.AreNotEqual("a test asked for the simpler unfold", (string?)run.Open()["drawnReason"], "it stayed with the simpler one\n" + run.Tail());
    }

    [TestMethod]
    public void Any_input_ends_an_opening_and_without_animations_it_is_a_short_fade()
    {
        using (new WindowsAnimations(true))
        {
            using var run = new Run("input");
            run.Draw("software");
            run.Send("fire", "lock");
            Assert.IsTrue(Host.Until(run.Seen, 5000, 20), "the lock did not put the overlay up\n" + run.Tail());
            run.Send("fire", "unlock");
            Assert.IsTrue(Host.Until(() => { if (!run.Seen()) return true; run.Send("fire", "input"); return false; }, 8000, 30), "the input did not take the overlay away\n" + run.Tail());
            var state = run.Send("state");
            Assert.AreEqual(("idle", 1, "input"), ((string?)state["phase"], (int)state["finishes"]!, (string?)state["last"]!["finishedBy"]), "what the unfold did: " + state["history"]?.ToJsonString() + "\n" + run.Tail());
        }
        using (new WindowsAnimations(false))
        {
            using var run = new Run("still");
            var last = run.Open()["last"]!;
            Assert.AreEqual((true, "fade", (string?)null), ((bool)last["reduced"]!, (string?)last["technique"], (string?)last["skipped"]), last.ToJsonString() + "\n" + run.Tail());
            Assert.IsTrue(Host.Until(() => run.Tail().Contains("(a short fade: Windows animation effects are off)"), 3000, 100), "the log does not say so\n" + run.Tail());
        }
    }

    [TestMethod]
    public void The_cover_stays_and_goes_however_it_is_drawn_and_an_opening_plays_after_it()
    {
        using var run = new Run("covers");
        foreach (string tech in new[] { "gpu", "software", "fade" })
        {
            run.Draw(tech);
            run.Send("cover");
            Assert.IsTrue(run.Seen(), $"{tech}: the cover is not on the screen\n" + run.Tail());
            var cover = run.Send("state")["cover"]!;
            Assert.IsTrue((bool)cover["covered"]!, tech + ": " + cover.ToJsonString());
            Thread.Sleep(600);
            Assert.IsTrue(run.Seen(), $"{tech}: the cover went away by itself\n" + run.Tail());
            run.Send("reveal");
            Assert.IsTrue(Host.Until(() => !run.Seen(), 5000, 30), $"{tech}: the cover stayed after the reveal\n" + run.Tail());
        }
        run.Draw(null);
        run.Open();
    }

    [TestMethod]
    public void A_dead_Mantle_leaves_no_window_over_the_screen()
    {
        using var run = new Run("killed");
        run.Send("cover");
        var had = run.Windows();
        Assert.IsTrue(run.Seen(), "the cover is not on the screen\n" + run.Tail());
        run.App.Proc.Kill();
        Assert.IsTrue(Host.Until(() => !had.Any(Win32.IsWindow), 5000, 50), "an overlay window outlived Mantle");
    }

    /// Shown, not cloaked and not clear.
    static bool OnScreen(IntPtr h) => Win32.IsWindowVisible(h)
        && !(DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0)
        && !(GetLayeredWindowAttributes(h, out _, out byte alpha, out uint flags) && (flags & 2) != 0 && alpha == 0);

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Win32.RECT r);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint affinity);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
}
