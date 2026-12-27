using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.LookAway;

/// <summary>
/// Look away in the real app: the made-up pictures of the folder MANTLE_TEST_LOOKAWAY names stand in for the camera (in a
/// test run nothing else can), and the cover is the unfold's real window. The feature is off unless a test switches it on.
/// </summary>
[TestClass]
public class LookAwayWindowTests
{
    const string Cover = "Mantle unfold";

    sealed class Run : IDisposable
    {
        public readonly BarApp App;
        readonly string _dir = Path.Combine(Path.GetTempPath(), "mantle-lookaway-uitest-" + Guid.NewGuid().ToString("N")[..8]), _ud;

        public Run(string profile, bool on = true, bool pictures = true)
        {
            profile = "uitest-lookaway-" + profile;
            _ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
            Directory.CreateDirectory(_dir);
            foreach (var f in Directory.GetFiles(Stills(), "*.png")) File.Copy(f, Path.Combine(_dir, Path.GetFileName(f)));
            Show("frontal");
            if (Directory.Exists(_ud)) Directory.Delete(_ud, true);
            Directory.CreateDirectory(_ud);
            File.WriteAllText(Path.Combine(_ud, "features.json"), on ? "{\"lookaway\":true}" : "{}");
            App = BarApp.Launch(profile, "light", env: pictures ? new Dictionary<string, string> { ["MANTLE_TEST_LOOKAWAY"] = _dir } : null);
        }

        /// What the camera sees from now on.
        public void Show(string what)
        {
            string tmp = Path.Combine(_dir, "now.tmp");
            File.WriteAllText(tmp, what);
            File.Move(tmp, Path.Combine(_dir, "now.txt"), true);
        }

        public bool Seen()
        {
            bool seen = false;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                seen |= pid == (uint)App.Proc.Id && Win32.Title(h) == Cover && OnScreen(h);
                return !seen;
            }, IntPtr.Zero);
            return seen;
        }

        public string Log()
        {
            var all = new System.Text.StringBuilder();
            foreach (var f in Directory.Exists(_ud) ? Directory.GetFiles(_ud, "*log*") : [])
                try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); all.Append(new StreamReader(s).ReadToEnd()); } catch (IOException) { }
            return all.ToString();
        }
        public string Tail() { string l = Log(); return l.Length > 2500 ? l[^2500..] : l; }
        public void Says(string what, int ms = 20000) => Assert.IsTrue(Host.Until(() => Log().Contains(what, StringComparison.Ordinal), ms, 100), $"the log never said \"{what}\"\n" + Tail());

        public void Dispose()
        {
            App.Dispose();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        static string Stills()
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                foreach (var at in new[] { "tests", "native/tests" })
                    if (Path.Combine(d.FullName, at, "Mantle.Core.Tests/Fixtures/LookAway") is var p && Directory.Exists(p)) return p;
            throw new AssertFailedException("the made-up pictures are not beside the tests");
        }
    }

    [TestMethod]
    public void Looking_away_covers_the_screen_and_looking_back_clears_it()
    {
        using var run = new Run("cover");
        run.Says("the camera is on, ");
        Thread.Sleep(3000);
        Assert.IsFalse(run.Seen(), "a face that looks at the screen was covered\n" + run.Tail());

        run.Show("empty");
        var t = System.Diagnostics.Stopwatch.StartNew();
        Assert.IsTrue(Host.Until(run.Seen, 10000, 20), "nobody there, and no cover\n" + run.Tail());
        long up = t.ElapsedMilliseconds;
        run.Show("frontal");
        t.Restart();
        Assert.IsTrue(Host.Until(() => !run.Seen(), 10000, 20), "the cover stayed though the face is back\n" + run.Tail());
        long down = t.ElapsedMilliseconds;
        Console.WriteLine($"look away: covered after {up} ms (set: 1500), clear after {down} ms");
        Assert.IsTrue(up is >= 1250 and <= 3000, $"covered after {up} ms, set to 1500");
        Assert.IsTrue(down <= 1000, $"clear after {down} ms");
    }

    [TestMethod]
    public void A_camera_that_goes_away_or_freezes_takes_the_cover_down()
    {
        using var run = new Run("gone");
        run.Says("the camera is on, ");
        foreach (var what in new[] { "unplugged", "silent" })
        {
            run.Show("empty");
            Assert.IsTrue(Host.Until(run.Seen, 45000, 50), $"no cover before the camera was {what}\n" + run.Tail());
            run.Show(what);
            Assert.IsTrue(Host.Until(() => !run.Seen(), 15000, 50), $"the cover stayed with the camera {what}\n" + run.Tail());
        }
        Assert.IsFalse(run.App.Proc.HasExited, "Mantle went down with the camera");
    }

    [TestMethod]
    public void A_dead_Mantle_leaves_no_cover()
    {
        using var run = new Run("killed");
        run.Says("the camera is on, ");
        run.Show("empty");
        Assert.IsTrue(Host.Until(run.Seen, 10000, 50), "no cover\n" + run.Tail());
        run.App.Proc.Kill();
        Assert.IsTrue(Host.Until(() => !run.Seen(), 5000, 50), "the cover outlived Mantle");
    }

    [TestMethod]
    public void It_is_off_by_default_and_a_test_without_pictures_opens_no_camera()
    {
        using (var off = new Run("off", on: false))
        {
            off.Show("empty");
            Thread.Sleep(5000);
            Assert.IsFalse(off.Log().Contains("the camera is on", StringComparison.Ordinal), "a camera was opened though nobody switched it on\n" + off.Tail());
            Assert.IsFalse(off.Seen(), "covered though it is off\n" + off.Tail());
        }
        using var bare = new Run("bare", pictures: false);
        bare.Says("in a test the camera only opens with made-up pictures");
        Assert.IsFalse(bare.Log().Contains("the camera is on", StringComparison.Ordinal), bare.Tail());
    }

    static bool OnScreen(IntPtr h) => Win32.IsWindowVisible(h)
        && !(DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0)
        && !(GetLayeredWindowAttributes(h, out _, out byte alpha, out uint flags) && (flags & 2) != 0 && alpha == 0);

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int n);
}
