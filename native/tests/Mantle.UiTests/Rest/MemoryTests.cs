using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mantle.UiTests.Wallpapers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Rest;

/// <summary>
/// What Mantle holds at rest (lane n-mem): a --test copy with a picture on the desktop and the see-through look, every surface opened,
/// used for a moment and closed, three times over. The readings are the app's own (--test-memory, MemoryMeter.cs) and all of
/// them are printed. A runner has no graphics chip, so what a chip would hold sits in the program's own memory here.
/// </summary>
[TestClass]
public class MemoryTests
{
    [TestCleanup]
    public void Cleanup() { FrameProbe.CursorAway(); Host.KillAll(); }

    static readonly string[] Surfaces = { "launcher", "settings", "files", "taskmgr", "player", "clips", "wallpapers", "notes", "clipboard", "quick settings", "notifications", "taskview", "switcher" };

    [TestMethod]
    public void Mantle_gives_back_what_its_windows_held_and_three_rounds_of_use_do_not_climb()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-memory-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        string still = Path.Combine(dir, "still.png"), script = Path.Combine(dir, "taskview.json"), sandbox = Path.Combine(dir, "sandbox");
        byte[] picture = Photo(3840, 2160);
        File.WriteAllBytes(still, picture);
        foreach (string n in new[] { "Alpha", "Beta", "Gamma" }) Directory.CreateDirectory(Path.Combine(sandbox, n));
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string clip = Path.Combine(dir, "clip.json");
        File.WriteAllText(clip, JsonSerializer.Serialize(Enumerable.Range(1, 12).Select(i => new { id = "c" + i, kind = "text", ts = now - 60000 * i, pinned = false, bytes = 24, rich = false, chars = 12, lines = 1, text = "Sample item " + i })));
        var env = new Dictionary<string, string> {
            ["LOOK_SYNC_DIR"] = GlassTests.Fixture("memory", still), ["MANTLE_TEST_CLIP"] = clip, ["MANTLE_FILES_SANDBOX"] = sandbox,
            ["MANTLE_TEST_TASKVIEW"] = script, ["MANTLE_TEST_TASKVIEW_KEYS"] = "1", ["MANTLE_TEST_QS"] = QuickSettings.QuickSettingsTests.Fixture,
        };
        using var w = Walls.Up("memory", "light", env, ("p1", "picture", "a.png", picture));
        w.Do("set p1");
        w.Is("picture running p1 loaded 1", "the picture is on the desktop");

        Thread.Sleep(30000);
        double start = Read(w, "start");
        var after = new List<double>();
        int presses = 0;
        for (int round = 1; round <= 3; round++)
        {
            foreach (string s in Surfaces)
            {
                Turn(w, s, true, script, ref presses);
                Thread.Sleep(2500);
                if (round == 1) Read(w, $"r{round} {s} open");
                Turn(w, s, false, script, ref presses);
                Thread.Sleep(1500);
                Read(w, $"r{round} {s} closed");
            }
            Thread.Sleep(75000);                           // the last window went, Mantle has tidied up after it
            after.Add(Read(w, $"r{round} rest"));
        }
        w.Second("--test-gc");
        Thread.Sleep(3000);
        double swept = Read(w, "after a full collection");
        w.Second("--test-rest=on:memory");                 // every surface window goes: what the parked ones cost
        Thread.Sleep(8000);
        double rest = Read(w, "resting for a game");
        Console.WriteLine($"MEMORY (private MB): 30 s after the start {start:0.0}; at rest after round 1 {after[0]:0.0}, round 2 {after[1]:0.0}, round 3 {after[2]:0.0}; after a full collection {swept:0.0}; resting for a game {rest:0.0}");
        foreach (string l in w.Log.Split('\n').Where(l => l.Contains("tidy: "))) Console.WriteLine(l.TrimEnd());
        foreach (var g in w.Log.Split('\n').Where(l => l.Contains("tidy move: ")).GroupBy(l => l[(l.IndexOf("tidy move: ") + 11)..].TrimEnd()).OrderByDescending(g => g.Count()).Take(25)) Console.WriteLine($"MOVE {g.Count()} {g.Key}");   // TEMP mem-3
        string[] all = w.Log.Split('\n'); int at = Array.FindIndex(all, l => l.Contains("memory meter (r2 switcher closed): loaded")), to = Array.FindIndex(all, l => l.Contains("memory meter (r2 rest): total"));   // TEMP mem-3
        foreach (string l in all.Skip(at).Take(to - at).Take(120)) Console.WriteLine("REST " + (l.Length > 170 ? l[..170] : l.TrimEnd()));   // TEMP mem-3
        foreach (string l in w.Log.Split('\n').Where(l => l.Contains("test-surface") && l.Contains("NOT ok")).Distinct()) Console.WriteLine(l.TrimEnd());
    }

    // TEMP mem-3: which part of a bare window stays after it closed
    [TestMethod]
    public void Temp_what_a_bare_window_leaves()
    {
        using var w = Walls.Up("probe", "light", new Dictionary<string, string>(), ("p1", "picture", "a.png", Photo(1920, 1080)));
        Thread.Sleep(8000);
        foreach (string p in new[] { "plain", "plain", "noboth", "notitle", "notitle+nobuttons", "notitle+strips", "notitle+undo", "notitle+undoboth", "notitle+kill", "notitle+dispose" })
        {
            int had = w.Log.Split($"probe ({p}) after 10").Length;
            w.Second("--test-memory=probe-" + p);
            Assert.IsTrue(Host.Until(() => w.Log.Split($"probe ({p}) after 10").Length > had, 40000), "no answer to " + p);
        }
        foreach (string l in w.Log.Split('\n').Where(l => l.Contains("probe ("))) Console.WriteLine(l.TrimEnd());
        int none = 0;                                      // the same window over and over: what each open leaves
        foreach (string s in new[] { "settings", "wallpapers", "taskmgr", "launcher" })
            for (int group = 0; group < 3; group++)
            {
                for (int i = 0; i < 4 * Math.Min(group, 1); i++) { Turn(w, s, true, "", ref none); Thread.Sleep(2000); Turn(w, s, false, "", ref none); Thread.Sleep(1200); }
                w.Second("--test-gc"); Thread.Sleep(2500);
                Read(w, $"{s} after {group * 4}");
            }
    }

    static void Turn(Walls w, string s, bool open, string script, ref int presses)
    {
        switch (s)
        {
            case "clipboard": w.Second("--test-chord=Win+V"); break;
            case "quick settings": w.Second("--test-chord=Win+A"); break;
            case "notifications": w.Second("--test-chord=Win+N"); break;
            case "taskview": Press(script, ++presses); break;
            default: w.Second($"--test-surface={(open ? "show" : "hide")}:{s}"); break;
        }
    }

    /// One press of Win+Tab with five made-up windows, as tools/opens.ps1.
    static void Press(string script, int n)
    {
        const string id = "11111111-1111-1111-1111-111111111111";
        string json = JsonSerializer.Serialize(new { n, press = true, list = new {
            list = Enumerable.Range(1, 5).Select(i => new { hwnd = "700" + i, title = "Sample window " + i, minimized = false, hung = false, desktop = id }),
            others = Array.Empty<int>(),
            desktops = new { ok = true, canWrite = true, writeReason = (string?)null, current = id, list = new[] { new { id, name = "Desktop 1" } } } } });
        File.WriteAllText(script + ".tmp", json);
        Assert.IsTrue(Host.Until(() => { try { File.Move(script + ".tmp", script, true); return true; } catch (IOException) { return false; } }, 3000), "Task View's script file stayed in use");
    }

    /// The app's own reading; every line of it is printed. Answers its private bytes in MB.
    static double Read(Walls w, string tag)
    {
        w.Second("--test-memory=" + tag);
        Assert.IsTrue(Host.Until(() => w.Log.Contains($"memory meter ({tag}): loaded: "), 15000), $"no reading \"{tag}\":\n{w.Tail()}");
        string[] lines = w.Log.Split('\n').Where(l => l.Contains($"memory meter ({tag}): ") || l.Contains($"mantle: memory ({tag}): ")).ToArray();
        foreach (string l in lines) Console.WriteLine(l.TrimEnd());
        var m = Regex.Match(string.Join('\n', lines), @"total: private ([\d.]+) MB");
        Assert.IsTrue(m.Success, $"the reading \"{tag}\" has no total");
        return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// A made-up picture of a photo's size.
    static byte[] Photo(int w, int h)
    {
        using var b = new Bitmap(w, h);
        using (var g = Graphics.FromImage(b))
        using (var fill = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, w, h), Color.SteelBlue, Color.Khaki, 40f)) g.FillRectangle(fill, 0, 0, w, h);
        using var m = new MemoryStream();
        b.Save(m, ImageFormat.Png);
        return m.ToArray();
    }
}
