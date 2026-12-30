using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Screenshot;

/// <summary>
/// A --test app with the screenshot card, one step at a time (MANTLE_TEST_SHOTCARD, ShotCardSurface.Test.cs): a "capture" step
/// is the whole real road with the sidecar's made-up picture, a "card" step only draws a card. The card is then read through
/// UI Automation and driven with the real mouse and keyboard.
/// </summary>
internal sealed class ShotCardApp : IDisposable
{
    public const string Title = "Mantle Screenshot card";
    /// A piece of the made-up picture inside one 256 px tile, so its colours are two plain slopes, and exactly twice the card's
    /// small picture (104x66).
    public static readonly Rectangle Cut = new(520, 260, 208, 132);
    public const string CutSize = "208 × 132";

    public BarApp App { get; }
    /// Where this app saves (inside %TEMP%).
    public string Out { get; }
    readonly string _ud, _base;
    int _step;

    /// save: "Also save every screenshot automatically". fileInTheWay: the save folder's path is a file, so no save works.
    public ShotCardApp(string profile, string steps, string theme = "dark", bool save = false, bool fileInTheWay = false, bool wait = true, IDictionary<string, string>? env = null)
    {
        Host.Guard();
        Win32.DpiAware();
        _ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
        _base = _ud + "-shots";
        foreach (var d in new[] { _ud, _base }) if (Directory.Exists(d)) Directory.Delete(d, true);
        Directory.CreateDirectory(Path.Combine(_ud, "features"));
        Directory.CreateDirectory(_base);
        File.WriteAllText(Path.Combine(_ud, "features", "screenshot.json"), "{\"autoSave\":" + (save ? "true" : "false") + "}");
        Out = Path.Combine(_base, "Screenshots");
        if (fileInTheWay) File.WriteAllText(Out, "in the way"); else Directory.CreateDirectory(Out);
        var e = new Dictionary<string, string> { ["MANTLE_SHOT_TEST_DIR"] = Out, ["MANTLE_TEST_SHOTCARD"] = steps };
        if (env != null) foreach (var kv in env) e[kv.Key] = kv.Value;
        Away();
        App = BarApp.Launch(profile, theme, wait: wait, env: e);
        if (!wait) Host.Started(() => Log);   // the bar is hidden at rest, so there is no window to wait for first
        Says("screenshot-card: listening; the window is made on the first card", "the card's surface did not start", 20000);
        Assert.IsTrue(Host.Until(() => Regex.IsMatch(Log, @"features: started [^;\r\n]*\bscreenshot\b"), 15000), "the screenshot feature did not start:\n" + Tail());
    }

    /// One capture of a rect on the real road, as a step.
    public static string Capture(Rectangle r, string mode = "rect") => $$$"""{"capture":{"x":{{{r.X}}},"y":{{{r.Y}}},"w":{{{r.Width}}},"h":{{{r.Height}}},"mode":"{{{mode}}}"}}""";
    public static string Steps(params string[] s) => "[" + string.Join(",", s) + "]";

    public string Log
    {
        get
        {
            try { using var fs = new FileStream(Path.Combine(_ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); }
            catch (IOException) { return ""; }
        }
    }

    public string Tail(int lines = 40) => string.Join("\n", Log.Split('\n').TakeLast(lines));
    public void Says(string needle, string why, int ms = 4000) => Assert.IsTrue(Host.Until(() => Log.Contains(needle, StringComparison.Ordinal), ms, 50), $"{why}: in {ms} ms the log never said \"{needle}\"; its end:\n{Tail()}");
    public int Count(string pattern) => Regex.Matches(Log, pattern).Count;

    /// The pointer where no card and no bar is, by a real move (a WinUI window hears no other).
    public static void Away() => ShotApp.MoveTo(new Point(8, 420));

    /// Nobody touched the card yet, so nothing may hold it: WinUI's own first focus did, and such a card never left.
    public void Untouched(int seq) => Assert.IsFalse(Log.Contains($"screenshot-card: #{seq}: held by ", StringComparison.Ordinal), $"card {seq} is held with nobody at it:\n{Tail()}");

    /// The card's window when a person can see it.
    public IntPtr Shown()
    {
        foreach (var h in Win32.WindowsOf(App.Proc.Id, Title)) if (!ShotApp.Cloaked(h)) return h;
        return IntPtr.Zero;
    }

    /// The next step, from a second start of the same profile.
    public void Step()
    {
        _step++;
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={App.Profile}", $"--user-data={_ud}", "--test-surface=show:screenshot-card" }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(20000), "the second start did not exit in 20 s");
        Says($"screenshot-card: test step {_step}", $"step {_step} did not run", 8000);
    }

    /// The next step, then its card on the screen, at rest and laid out. The number is the card's (the feature's capture number).
    public int Card()
    {
        int before = Count(Up);
        Step();
        Assert.IsTrue(Host.Until(() => Count(Up) > before, 20000), $"step {_step} brought no card:\n{Tail()}");
        Assert.IsTrue(Host.Until(() => Shown() != IntPtr.Zero, 4000), $"the card's window of step {_step} is not on the screen:\n{Tail()}");
        Thread.Sleep(450);   // the slide-in is 260 ms
        Assert.IsNotNull(Host.Until(() => Find("shot.card"), 4000), $"no card in the window of step {_step}:\n{Tail()}");
        return int.Parse(Regex.Matches(Log, Up)[^1].Groups[1].Value);
    }
    const string Up = @"screenshot-card: #(\d+): card up \(";

    public AutomationElement? Find(string id)
    {
        var h = Shown();
        if (h == IntPtr.Zero) return null;
        var w = Host.Uia.FromHandle(h);
        return w.FindFirstDescendant(cf => cf.ByAutomationId(id));
    }

    public AutomationElement El(string id, int ms = 3000)
    {
        var e = Host.Until(() => Find(id), ms);
        if (e == null) Assert.Fail($"no {id} on the card; there: [{Ids()}]; the log's end:\n{Tail()}");
        return e!;
    }

    /// What is on the card now, in order.
    public string Ids()
    {
        var h = Shown();
        if (h == IntPtr.Zero) return "no card";
        try
        {
            return string.Join(", ", Host.Uia.FromHandle(h).FindAllDescendants().Select(e => e.Properties.AutomationId.ValueOrDefault ?? "")
                .Where(i => i.StartsWith("shot.card.", StringComparison.Ordinal)).Select(i => i["shot.card.".Length..]).Order(StringComparer.Ordinal));
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or FlaUI.Core.Exceptions.PropertyNotSupportedException) { return "(changing)"; }
    }

    /// The card holds exactly these parts.
    public void Parts(string why, params string[] ids)
    {
        string want = string.Join(", ", ids.Order(StringComparer.Ordinal));
        string got = "";
        if (!Host.Until(() => (got = Ids()) == want, 4000)) Assert.Fail($"{why}: the card has [{got}], not [{want}]; the log's end:\n{Tail()}");
    }

    public string Name(string id) => El(id).Properties.Name.ValueOrDefault ?? "";

    public void Reads(string id, string want, string why, int ms = 4000)
    {
        string got = "";
        if (!Host.Until(() => (got = Find(id)?.Properties.Name.ValueOrDefault ?? "(not there)") == want, ms)) Assert.Fail($"{why}: {id} reads \"{got}\", not \"{want}\"; the log's end:\n{Tail()}");
    }

    public Rectangle Rect(string id = "shot.card") => El(id).BoundingRectangle;

    public double Scale => Win32.GetDpiForWindow(Shown()) / 96.0;

    public static Point Mid(Rectangle r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// A real click in the middle of it (or a double-click).
    public void Click(string id, bool twice = false)
    {
        var p = Mid(Rect(id));
        ShotApp.MoveTo(p);
        Thread.Sleep(150);
        Assert.AreEqual(Shown(), ShotApp.At(p.X, p.Y), $"the pointer over {id} is not over the card's window");
        if (twice) Mouse.DoubleClick(p); else Mouse.Click(p);
    }

    /// The keyboard to the card the way a person gives it: a click on its ground (which presses nothing), then the pointer away.
    public void GiveKeyboard()
    {
        ShotApp.MoveTo(Mid(Rect("shot.card.title")));
        Thread.Sleep(150);
        Mouse.Click(Mouse.Position);
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == Shown(), 2000), "a click on the card did not give it the keyboard:\n" + Tail());
        Away();
        Thread.Sleep(150);
    }

    public string Focused() { try { return Host.Uia.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? ""; } catch (Exception) { return "(none)"; } }

    public void Focus(string id, string why)
    {
        string got = "";
        if (!Host.Until(() => (got = Focused()) == id, 2500)) Assert.Fail($"{why}: the keyboard is on \"{got}\", not {id}; the log's end:\n{Tail()}");
    }

    public void Gone(int seq, string how, int ms = 4000)
    {
        Says($"screenshot-card: #{seq}: card gone ({how}); its picture is dropped", $"card {seq} did not go", ms);
        Assert.IsTrue(Host.Until(() => Shown() == IntPtr.Zero, 2000), "the card says it is gone, but its window is on the screen");
    }

    /// The whole card is on the screen in its corner, no wider or narrower than it may be, and everything on it is inside it,
    /// one under the other.
    public Rectangle Whole(string what)
    {
        Rectangle r = default;
        double s = Scale;
        var work = FrameProbe.WorkArea();
        // the size settles a frame after the words change
        Assert.IsTrue(Host.Until(() => { var a = Rect(); Thread.Sleep(120); r = Rect(); return a == r; }, 3000), what + ": the card's size never settled");
        Assert.IsTrue(r.Width >= 240 * s - 2 && r.Width <= 372 * s + 2, $"{what}: the card is {r.Width / s:0} DIP wide (240 to 372)");
        Assert.AreEqual(work.Right - 12 * s, r.Right, 2, $"{what}: not 12 from the right edge");
        double lift = Lift();
        Assert.AreEqual(work.Bottom - (12 + lift) * s, r.Bottom, 2, $"{what}: the card's bottom edge, with a lift of {lift}");
        var rows = new List<(string Id, Rectangle R)>();
        foreach (var id in new[] { "picture", "title", "preview", "status", "warn", "save", "folder", "copyPath", "close" })
        {
            if (Find("shot.card." + id)?.BoundingRectangle is not { IsEmpty: false } e) continue;
            Assert.IsTrue(e.Left >= r.Left && e.Top >= r.Top && e.Right <= r.Right && e.Bottom <= r.Bottom, $"{what}: {id} at {e} is outside the card at {r}");
            rows.Add((id, e));
        }
        for (int i = 0; i < rows.Count; i++)
            for (int j = i + 1; j < rows.Count; j++)
            {
                var x = Rectangle.Intersect(rows[i].R, rows[j].R);
                Assert.IsTrue(x.Width <= 1 || x.Height <= 1, $"{what}: {rows[i].Id} at {rows[i].R} and {rows[j].Id} at {rows[j].R} are on top of each other");
            }
        // the window's shape lets all of it through: the card is under the pointer along each edge
        var win = Shown();
        foreach (var p in new[] { new Point(r.Left + 3, r.Y + r.Height / 2), new Point(r.Right - 4, r.Y + r.Height / 2), new Point(r.X + r.Width / 2, r.Top + 3), new Point(r.X + r.Width / 2, r.Bottom - 4) })
            Assert.AreEqual(win, ShotApp.At(p.X, p.Y), $"{what}: the card's edge at {p} is not the card's window (card {r}); there: \"{Win32.Title(ShotApp.At(p.X, p.Y))}\"");
        // and it ends there, one pixel out for the soft edge: the shadow round the card is only seen, the pointer belongs to what
        // lies under it (SHOT-405). While the card slides in the shape is larger: wait for its own.
        int mx = r.X + r.Width / 2, my = r.Y + r.Height / 2;
        foreach (var p in new[] { new Point(r.Left - 2, my), new Point(mx, r.Top - 2), new Point(r.Right + 1, my), new Point(mx, r.Bottom + 1),
            new Point((int)(r.Left - 5 * s), r.Y + r.Height / 2), new Point((int)(r.Left - 15 * s), r.Y + r.Height / 2), new Point(r.X + r.Width / 2, (int)(r.Top - 5 * s)),
            new Point(r.X + r.Width / 2, (int)(r.Top - 15 * s)), new Point((int)(r.Right + 5 * s), r.Y + r.Height / 2), new Point(r.X + r.Width / 2, (int)(r.Bottom + 5 * s)) })
        {
            Host.Until(() => ShotApp.At(p.X, p.Y) != win, 1500);
            var there = ShotApp.At(p.X, p.Y);
            Assert.IsFalse(there == win || Win32.Title(there) == "Mantle card shadow", $"{what}: the card's shadow at {p} takes the pointer (card {r}); there: \"{Win32.Title(there)}\"");
        }
        return r;
    }

    /// The lift the card says it stands at (DIP above the corner).
    public double Lift()
    {
        var m = Regex.Matches(Log, @"screenshot-card: (?:placed: card \S+ DIP, lift (\d+)|(?:the bar came up|the bar went|a pop-up of the bar opened or closed): the card goes to (\d+) DIP)");
        if (m.Count == 0) return 0;
        var g = m[^1].Groups;
        return double.Parse(g[1].Success ? g[1].Value : g[2].Value);
    }

    /// The card with its shadow and a little of what is around it: native/out/ui/shotcard-<name>.png.
    public void Picture(string name)
    {
        var r = Rect();
        r.Inflate((int)(24 * Scale), (int)(24 * Scale));
        r.Intersect(new Rectangle(0, 0, FrameProbe.ScreenW, FrameProbe.ScreenH));
        FlaUI.Core.Capturing.Capture.Rectangle(r).ToFile(Path.Combine(Host.OutDir, "shotcard-" + name + ".png"));
    }

    /// How light the card's empty ground is (0 to 255): the strip above its words.
    public double Ground()
    {
        var r = Rect();
        double s = Scale;
        return Host.Luminance(new Rectangle((int)(r.X + 20 * s), (int)(r.Y + 4 * s), (int)(r.Width - 70 * s), Math.Max(2, (int)(5 * s))));
    }

    public string[] Files() => Directory.Exists(Out) ? Directory.GetFiles(Out, "*.png") : [];

    public void Dispose()
    {
        Away();
        try { File.WriteAllText(Path.Combine(Host.OutDir, "shotcard-" + App.Profile + ".log"), Log); } catch (IOException) { }
        App.Dispose();
        try { Directory.Delete(_base, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
