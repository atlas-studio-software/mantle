using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using System.Text.Json;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Clips;

/// <summary>
/// What the Clips tests share: a clips folder of their own under %TEMP%, movies the sidecar makes on the spot (clips.synth: two flat
/// colours, no sound), a bin of their own in place of the Recycle Bin, and the ways to find and press things. Nothing here reads a
/// real Captures or Videos folder, and no key is ever sent to an app: Windows' recorder is played by a file the test keeps growing.
/// </summary>
public abstract class ClipsKit
{
    private protected const string PanelTitle = "Mantle Record", GalleryTitle = "Clips";

    public TestContext TestContext { get; set; } = null!;

    string _root = "";
    private protected string Folder => Path.Combine(_root, "captures");
    private protected string Bin => Path.Combine(_root, "bin");

    [TestInitialize]
    public void Setup()
    {
        Host.Guard();
        Win32.DpiAware();
        _root = Path.Combine(Path.GetTempPath(), "mantle-clips-uitest", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Folder);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (TestContext.CurrentTestOutcome != UnitTestOutcome.Passed && Host.Allowed) Host.Screenshot("clips-failed-" + TestContext.TestName);
        Host.KillAll();
        if (_root.Length > 0) try { Directory.Delete(_root, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- files ---------------------------------------------------------------------------------------------------------------

    static string? _sidecar;
    static string Sidecar => _sidecar ??= FindSidecar();
    static string FindSidecar()
    {
        string beside = Path.Combine(Path.GetDirectoryName(Host.ExePath)!, "Mantle.Sidecar.exe");
        if (File.Exists(beside)) return beside;
        string bin = Path.Combine(Host.RepoRoot, "native", "src", "Mantle.Sidecar", "bin");
        string? built = !Directory.Exists(bin) ? null : Directory.GetFiles(bin, "Mantle.Sidecar.exe", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "ref" + Path.DirectorySeparatorChar)).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        return built ?? throw new AssertFailedException("no built Mantle.Sidecar.exe beside the app or under " + bin);
    }

    static readonly object Making = new();
    static readonly Dictionary<int, string> Made = new();
    static string? _cannot;

    /// A real H.264 movie of `ms`, made once per run and length. A machine without the encoder makes the test Inconclusive.
    static string Movie(int ms)
    {
        lock (Making) {
            if (Made.TryGetValue(ms, out string? have) && File.Exists(have)) return have;
            if (_cannot != null) Assert.Inconclusive("no test movie on this machine, so nothing was proven: " + _cannot);
            string dst = Path.Combine(Path.GetTempPath(), "mantle-clips-uitest", $"movie-{ms}-{Guid.NewGuid():N}.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            string? why = Synth(dst, ms);
            if (why == null) return Made[ms] = dst;
            _cannot = why;
            Assert.Inconclusive("no test movie on this machine, so nothing was proven: " + why);
            return "";
        }
    }

    static string? Synth(string dst, int ms)
    {
        var psi = new ProcessStartInfo(Sidecar) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false) };
        psi.ArgumentList.Add("--passive"); psi.ArgumentList.Add("--parent-pid=" + Environment.ProcessId);
        Process p = Host.Track(Process.Start(psi)!);
        var lines = new BlockingCollection<string>();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lines.Add(e.Data); };
        p.ErrorDataReceived += (_, _) => { };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        try {
            if (Line(lines, 20000, o => o.TryGetProperty("ev", out var v) && v.GetString() == "ready") == null) return "the sidecar did not start in 20 s";
            p.StandardInput.WriteLine(JsonSerializer.Serialize(new { id = 1, cmd = "clips.synth", dst, ms, w = 640, h = 360 }));
            p.StandardInput.Flush();
            JsonElement? r = Line(lines, 90000, o => !o.TryGetProperty("ev", out _) && o.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 1);
            if (r == null) return "the sidecar made no movie in 90 s";
            return File.Exists(dst) && new FileInfo(dst).Length > 0 ? null : r.Value.ToString();
        }
        finally { Host.Kill(p); }
    }

    static JsonElement? Line(BlockingCollection<string> lines, int ms, Func<JsonElement, bool> want)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
            if (lines.TryTake(out string? l, 200) && l.StartsWith('{')) {
                JsonElement o = JsonDocument.Parse(l).RootElement;
                if (want(o)) return o;
            }
        return null;
    }

    /// The name Windows gives a clip of `title` made at `at`.
    private protected static string VideoName(string title, DateTime at) => $"{title} {at.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture)}.mp4";
    private protected static string ShotName(string title, DateTime at) => $"{title} {at.ToString("M_d_yyyy h_mm_ss tt", CultureInfo.GetCultureInfo("en-US"))}.png";

    private protected string AddVideo(string title, DateTime at, int ms = 3000) => Put(VideoName(title, at), Movie(ms));
    string Put(string name, string from)
    {
        string to = Path.Combine(Folder, name);
        File.Copy(from, to);
        return to;
    }

    private protected string AddShot(string title, DateTime at, Color colour)
    {
        string to = Path.Combine(Folder, ShotName(title, at));
        using var b = new Bitmap(640, 360, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b)) g.Clear(colour);
        b.Save(to, ImageFormat.Png);
        return to;
    }

    /// Two videos and a screenshot from today, one video from yesterday: two day groups, newest first.
    private protected void AddUsual(DateTime? now = null)
    {
        DateTime t = now ?? DateTime.Now;
        AddVideo("Harbor", t.AddSeconds(-30));
        AddShot("Lagoon", t.AddSeconds(-40), Color.FromArgb(60, 150, 110));
        AddVideo("Meadow", t.AddSeconds(-50));
        AddVideo("Canyon", t.AddDays(-1));
    }

    // ---- the app -------------------------------------------------------------------------------------------------------------

    private protected BarApp Launch(string profile, string theme = "dark", bool fakeRecorder = false, bool watch = false, bool away = false)
    {
        var env = new Dictionary<string, string> {
            ["MANTLE_SIDECAR_EXE"] = Sidecar, ["MANTLE_CLIPS_TEST_FOLDER"] = Folder, ["MANTLE_CLIPS_TEST_BIN"] = Bin, ["MANTLE_REC_TEST_SHOW"] = "1",
        };
        if (fakeRecorder) env["MANTLE_CLIPS_TEST_FAKEREC"] = "1";
        var extra = new List<string>();
        if (watch) extra.Add("--test-popwatch");
        if (away) extra.Add("--test-popwatch-away");
        BarApp app = BarApp.Launch(profile, theme, env: env, extra: extra);
        Assert.IsTrue(Host.Until(() => AppLog.Of(app).Contains("listening; no window until Win+G or the gallery"), 20000), "Clips did not start up:\n" + Tail(app));
        return app;
    }

    private protected static string Tail(BarApp app) => string.Join("\n", AppLog.Of(app).Split('\n')
        .Where(x => x.Contains("clip", StringComparison.OrdinalIgnoreCase) || x.Contains("record", StringComparison.OrdinalIgnoreCase) || x.Contains("gallery") || x.Contains("test-")).TakeLast(30));

    /// A second start of the same profile: the app's own test hooks.
    private protected static void Second(BarApp app, string arg)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + app.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={app.Profile}", $"--user-data={ud}", arg }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(15000), "the second start (" + arg + ") did not exit in 15 s");
    }

    private protected static void WinG(BarApp app) => Second(app, "--test-chord=Win+G");

    private protected static void OpenPanel(BarApp app)
    {
        WinG(app);
        Assert.IsTrue(Host.Until(() => El(app, PanelTitle, "clips.rec.rec") != null, 15000), "Win+G opened no record panel:\n" + Tail(app));
        Settle(app, PanelTitle, "clips.rec.rec");
    }

    private protected static void OpenGallery(BarApp app)
    {
        Second(app, "--test-surface=show:clips");
        Assert.IsTrue(Host.Until(() => El(app, GalleryTitle, "clips.gal.close") != null, 20000), "the gallery did not open:\n" + Tail(app));
        Settle(app, GalleryTitle, "clips.gal.close");
        IntPtr h = Handle(app, GalleryTitle);
        Assert.IsTrue(ZOrder.Foreground(h), "the gallery could not be given the keyboard");
    }

    /// Its opening motion is over: the same place twice, 150 ms apart.
    private protected static void Settle(BarApp app, string title, string id)
    {
        Rectangle last = default;
        Host.Until(() => {
            Rectangle now = At(app, title, id);
            bool still = !now.IsEmpty && now == last;
            last = now;
            return still;
        }, 5000, 150);
    }

    // ---- finding and pressing ------------------------------------------------------------------------------------------------

    private protected static IntPtr Handle(BarApp app, string title) => Win32.WindowsOf(app.Proc.Id, title).Where(Win32.IsWindowVisible).FirstOrDefault();

    private protected static AutomationElement? El(BarApp app, string title, string id)
    {
        try {
            IntPtr h = Handle(app, title);
            if (h == IntPtr.Zero) return null;
            AutomationElement? e = Host.Uia.FromHandle(h)?.FindFirstDescendant(cf => cf.ByAutomationId(id));
            return e != null && !e.IsOffscreen ? e : null;
        } catch (Exception e) when (BarApp.Gone(e)) { return null; }
    }

    private protected static AutomationElement Need(BarApp app, string title, string id, int ms = 8000)
    {
        AutomationElement? e = null;
        Assert.IsTrue(Host.Until(() => (e = El(app, title, id)) != null, ms), $"no {id} on \"{title}\":\n{Tail(app)}");
        return e!;
    }

    static T? Read<T>(BarApp app, string title, string id, Func<AutomationElement, T> what)
    {
        try { return El(app, title, id) is { } e ? what(e) : default; } catch (Exception e) when (BarApp.Gone(e)) { return default; }
    }

    private protected static string Name(BarApp app, string title, string id) => Read(app, title, id, e => e.Name) ?? "";
    private protected static string Status(BarApp app, string title, string id) => Read(app, title, id, e => e.Properties.ItemStatus.ValueOrDefault) ?? "";
    private protected static string Tip(BarApp app, string title, string id) => Read(app, title, id, e => e.HelpText) ?? "";
    private protected static bool Enabled(BarApp app, string title, string id) => Read(app, title, id, e => e.IsEnabled);
    private protected static Rectangle At(BarApp app, string title, string id) => Read(app, title, id, e => e.BoundingRectangle);
    private protected static double Value(BarApp app, string title, string id) => Read(app, title, id, e => e.Patterns.RangeValue.Pattern.Value.Value);

    private protected static void Click(AutomationElement e)
    {
        Rectangle r = e.BoundingRectangle;
        Assert.IsFalse(r.IsEmpty, "nothing to click: the control has no size");
        Mouse.Click(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
    }

    private protected static void Press(BarApp app, string title, string id)
    {
        AutomationElement e = Need(app, title, id);
        Assert.IsTrue(Host.Until(() => Enabled(app, title, id), 5000), id + " is disabled:\n" + Tail(app));
        Click(e);
    }

    private protected static void NameIs(BarApp app, string title, string id, Func<string, bool> ok, string want, int ms = 8000)
    {
        string last = "";
        Assert.IsTrue(Host.Until(() => ok(last = Name(app, title, id)), ms), $"{id} should say {want}; it says \"{last}\"\n{Tail(app)}");
    }

    /// The cards that exist now, by their spoken names.
    private protected static List<(string Id, string Name)> Cards(BarApp app)
    {
        try {
            IntPtr h = Handle(app, GalleryTitle);
            if (h == IntPtr.Zero) return new();
            return Host.Uia.FromHandle(h).FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                .Select(b => (Id: b.Properties.AutomationId.ValueOrDefault ?? "", b.Name)).Where(b => b.Id.StartsWith("clips.gal.card.", StringComparison.Ordinal))
                .OrderBy(b => int.Parse(b.Id["clips.gal.card.".Length..], CultureInfo.InvariantCulture)).ToList();
        } catch (Exception e) when (BarApp.Gone(e)) { return new(); }
    }

    private protected static string Titles(BarApp app) => string.Join(",", Cards(app).Select(c => c.Name.Split(',')[0]));

    private protected static void TitlesAre(BarApp app, string want, int ms = 10000)
    {
        string last = "";
        Assert.IsTrue(Host.Until(() => (last = Titles(app)) == want, ms), $"the cards should be [{want}]; they are [{last}]\n{Tail(app)}");
    }

    private protected static AutomationElement Card(BarApp app, string title)
    {
        string id = "";
        Assert.IsTrue(Host.Until(() => (id = Cards(app).FirstOrDefault(c => c.Name.StartsWith(title + ",", StringComparison.Ordinal)).Id ?? "").Length > 0, 8000),
            $"no card \"{title}\"; there are [{Titles(app)}]\n{Tail(app)}");
        return Need(app, GalleryTitle, id);
    }

    /// Open a clip by clicking its card, and wait until the viewer stands.
    private protected static void OpenClip(BarApp app, string title)
    {
        Click(Card(app, title));
        NameIs(app, GalleryTitle, "clips.gal.title", s => s == title, $"\"{title}\"");
        Settle(app, GalleryTitle, "clips.gal.back");
    }

    /// The open video has its length: the player really read the file. No decoder: Inconclusive, with the viewer's own reason.
    private protected static void Plays(BarApp app, string length = "0:03")
    {
        Host.Until(() => Name(app, GalleryTitle, "clips.gal.time").EndsWith("/ " + length, StringComparison.Ordinal) && Enabled(app, GalleryTitle, "clips.gal.play")
            || Name(app, GalleryTitle, "clips.gal.bad").Length > 0, 15000);
        string bad = Name(app, GalleryTitle, "clips.gal.bad");
        if (bad.Length > 0) Assert.Inconclusive($"this machine cannot play the test movie, so nothing was proven: \"{bad}\"\n{Tail(app)}");
        NameIs(app, GalleryTitle, "clips.gal.time", s => s.EndsWith("/ " + length, StringComparison.Ordinal), "a length of " + length);
    }

    private protected static void ToastSays(BarApp app, string start, int ms = 10000) =>
        NameIs(app, GalleryTitle, "clips.gal.toast", s => s.StartsWith(start, StringComparison.Ordinal), $"\"{start}...\"", ms);

    private protected static void Gone(BarApp app, string title, string why, int ms = 8000) =>
        Assert.IsTrue(Host.Until(() => Handle(app, title) == IntPtr.Zero, ms), $"\"{title}\" is still up after {why}\n{Tail(app)}");

    /// Windows' recorder as Mantle sees it: a new file that keeps growing until it is stopped.
    private protected sealed class Growing : IDisposable
    {
        readonly CancellationTokenSource _stop = new();
        readonly Task _task;
        public Growing(string path)
        {
            _task = Task.Run(async () => {
                await using var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                var some = new byte[4096];
                while (!_stop.IsCancellationRequested) {
                    f.Write(some); f.Flush(true);
                    await Task.Delay(250);
                }
            });
        }
        public void Dispose() { _stop.Cancel(); _task.Wait(5000); }
    }
}
