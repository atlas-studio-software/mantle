using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Mantle.UiTests.Wallpapers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Rest;

/// <summary>What a remote connect leaves behind, one cause at a time: the scale changed there and back, and Task Manager opened and closed.
/// Each round is there and back, so a picture kept per scale grows in the first rounds only, and a leak grows in all of them.
/// These two MEASURE: they fail when a round did not happen, and hold no limit on the memory yet.</summary>
public partial class MemoryTests
{
    const int ScaleRounds = 10;

    /// A --test run: glass, bars and every made window follow the scale. Its desktop layer is NOT made anew (only a live one is).
    [TestMethod]
    public void Scale_and_task_manager_rounds_in_a_test_run()
    {
        LiveShell.CloudOnly();
        string still = Path.Combine(Path.GetTempPath(), "mantle-scale-" + Guid.NewGuid().ToString("N")[..6] + ".png");
        byte[] picture = Photo(3840, 2160);
        File.WriteAllBytes(still, picture);
        try
        {
            using var w = Walls.Up("scale-memory", "light", new Dictionary<string, string> { ["LOOK_SYNC_DIR"] = GlassTests.Fixture("scale-memory", still) }, ("p1", "picture", "a.png", picture));
            w.Do("set p1");
            w.Is("picture running p1 loaded 1", "the picture is on the desktop");
            var t = new Rounds(() => w.Log, tag => (Read(w, tag), Handles(w.Proc)));
            t.Rest("start");
            try
            {
                t.Group("S", "the scale to 125 % and back, no desktop remake", () => { Scale(125); Thread.Sleep(4000); Scale(100); Thread.Sleep(4000); });
                t.Group("T", "Task Manager opened and closed", () => { w.Second("--test-surface=show:taskmgr"); Thread.Sleep(3000); w.Second("--test-surface=hide:taskmgr"); Thread.Sleep(2000); });
            }
            finally { if (FrameProbe.PrimaryScale() != 100) FrameProbe.SetScale(100); t.Say(); }
        }
        finally { File.Delete(still); }
    }

    /// The live shell: the desktop layer hangs under Explorer's and is made anew for each scale, twice a round. Read from outside:
    /// a live Mantle answers no --test-memory.
    [TestMethod]
    public void Desktop_remake_rounds_in_the_live_shell()
    {
        LiveShell.CloudOnly();
        using var m = new LiveShell("scale-memory");
        int Shown() => m.Log.Split("desktop: shown ").Length - 1;
        Assert.IsTrue(Host.Until(() => Shown() > 0, 60000, 200), "the desktop layer was never shown");
        var t = new Rounds(() => m.Log, _ => { m.Proc.Refresh(); return (m.Proc.PrivateMemorySize64 / 1048576.0, m.Proc.HandleCount); });
        void To(int percent)
        {
            int had = Shown();
            Scale(percent);
            Assert.IsTrue(Host.Until(() => Shown() > had, 30000, 100), $"the desktop layer was not made anew at {percent} %\n{t.Table}");
            Thread.Sleep(4000);
        }
        t.Rest("start");
        try { t.Group("L", "the live desktop layer made anew, twice a round", () => { To(125); To(100); }); }
        finally { if (FrameProbe.PrimaryScale() != 100) FrameProbe.SetScale(100); t.Say(); }
    }

    /// The live desktop layer made anew twice a round with a 4K video playing in it: does the old player go with the old layer?
    [TestMethod]
    public void Desktop_remake_rounds_with_a_4K_video_playing()
    {
        LiveShell.CloudOnly();
        byte[] movie = Walls.Movie(6000, 3840, 2160);
        using var m = new LiveShell("video-memory", profile: data =>
        {
            string library = Path.Combine(data, "wallpapers");
            Directory.CreateDirectory(Path.Combine(library, "v1"));
            File.WriteAllBytes(Path.Combine(library, "v1", "a.mp4"), movie);
            var item = new JsonObject { ["id"] = "v1", ["title"] = "Made up v1", ["type"] = "video", ["entry"] = "a.mp4", ["thumb"] = null, ["addedAt"] = "2026-03-04T12:00:00.000Z" };
            File.WriteAllText(Path.Combine(library, "library.json"), new JsonObject { ["version"] = 1, ["selected"] = "v1", ["items"] = new JsonArray(item), ["removed"] = new JsonArray(),
                ["lively"] = new JsonObject { ["importedAt"] = "2026-03-04T12:00:00.000Z" } }.ToJsonString());
        });
        int Playing() => m.Log.Split("wallpaper v1: playing").Length - 1;
        Assert.IsTrue(Host.Until(() => Playing() > 0, 60000, 200), "the video never played:\n" + string.Join('\n', m.Log.Split('\n').Where(l => l.Contains("wallpaper")).TakeLast(20)));
        var t = new Rounds(() => m.Log, _ => { m.Proc.Refresh(); return (m.Proc.PrivateMemorySize64 / 1048576.0, m.Proc.HandleCount); });
        void To(int percent)
        {
            int had = Playing();
            Scale(percent);
            Assert.IsTrue(Host.Until(() => Playing() > had, 40000, 100), $"the video did not play in a new layer at {percent} %\n{t.Table}");
            Thread.Sleep(4000);
        }
        t.Rest("start");
        try { t.Group("W", "the live desktop layer made anew with a 4K video in it, twice a round", () => { To(125); To(100); }); }
        finally { if (FrameProbe.PrimaryScale() != 100) FrameProbe.SetScale(100); t.Say(); }
    }

    /// A 4K video held for 90 s, and played again, three times over.
    [TestMethod]
    public void A_4K_video_that_stands_still()
    {
        LiveShell.CloudOnly();
        byte[] movie = Walls.Movie(6000, 3840, 2160);
        using var w = Walls.Up("video-memory", ("v1", "video", "a.mp4", movie));
        void Take(string tag) { w.Proc.Refresh(); Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"ROUNDS P {tag,-18} {w.Proc.PrivateMemorySize64 / 1048576.0,7:0.0} MB {w.Proc.HandleCount,6} handles")); }
        Thread.Sleep(10000);
        Take("no wallpaper");
        w.Do("set v1");
        w.Is("video running v1 loaded 1", "the video is on the desktop", 40000);
        for (int i = 1; i <= 3; i++)
        {
            Thread.Sleep(15000);
            Take($"playing {i}");
            w.Do("pause on");
            w.Is("video paused v1 loaded 1", "it is held");
            Thread.Sleep(10000);
            Take($"held 10 s {i}");
            Thread.Sleep(80000);
            Take($"held 90 s {i}");
            w.Do("pause off");
            w.Is("video running v1 loaded 1", "it goes on");
        }
        Thread.Sleep(15000);
        Take("playing 4");
        foreach (string l in w.Log.Split('\n').Where(l => l.Contains("wallpaper v1: "))) Console.WriteLine(l.TrimEnd());
    }

    static int Handles(Process p) { p.Refresh(); return p.HandleCount; }

    static void Scale(int percent)
    {
        string said = FrameProbe.SetScale(percent);
        Assert.IsTrue(said.StartsWith("ok", StringComparison.Ordinal), $"the scale did not change to {percent} %: {said}");
    }

    /// Rounds of one thing, a reading after each, and a reading at rest (after Mantle tidied up) after the second, the middle and the last one.
    sealed class Rounds(Func<string> log, Func<string, (double Mb, int Handles)> read)
    {
        readonly List<string> _table = new();
        public string Table => string.Join('\n', _table);

        string[] Tidied() => log().Split('\n').Where(l => l.Contains("tidy: ")).ToArray();

        (double Mb, int Handles) Take(string tag)
        {
            var r = read(tag);
            _table.Add(string.Create(CultureInfo.InvariantCulture, $"ROUNDS {tag,-10} {r.Mb,7:0.0} MB {r.Handles,6} handles"));
            return r;
        }

        public (double Mb, int Handles) Rest(string tag)
        {
            int had = Tidied().Length;
            if (!Host.Until(() => Tidied().Length > had, 75000, 500)) _table.Add($"ROUNDS   {tag}: no tidy in 75 s");
            Thread.Sleep(5000);
            return Take(tag);
        }

        public void Group(string name, string what, Action once)
        {
            _table.Add($"ROUNDS {name}: {what}");
            var rest = new Dictionary<int, (double Mb, int Handles)>();
            for (int i = 1; i <= ScaleRounds; i++)
            {
                once();
                Take($"{name}{i}");
                if (i is 2 or ScaleRounds / 2 or ScaleRounds) rest[i] = Rest($"{name}{i} rest");
            }
            foreach (var (from, to) in new[] { (2, ScaleRounds / 2), (ScaleRounds / 2, ScaleRounds) })
                _table.Add(string.Create(CultureInfo.InvariantCulture, $"ROUNDS {name}: rounds {from + 1} to {to} left {rest[to].Mb - rest[from].Mb:0.0} MB and {rest[to].Handles - rest[from].Handles} handles"));
        }

        public void Say()
        {
            Console.WriteLine(Table);
            foreach (string l in Tidied()) Console.WriteLine(l.TrimEnd());
        }
    }
}
