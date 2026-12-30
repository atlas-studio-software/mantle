using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.UiTests.Wallpapers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Rest;

/// <summary>What an unlock leaves behind: openings played whole, and the two panels a person opens after it. Nothing here locks the PC:
/// the opening takes its signals from the file MANTLE_TEST_UNFOLD names.</summary>
public partial class MemoryTests
{
    const int Times = 8;
    const int Debounce = 3000;   // UNF-017: an unlock within 3 s of the last one shows nothing, on purpose

    // The limits for rounds 3 to 8 together, at rest. Measured on a runner: -0.4 MB and 3 handles for the openings, 2.1 MB and 0 handles for the panels.
    // What would trip them: an opening that keeps its drawn picture of the screen (about 8 MB each at 1920x1080), or a panel that keeps
    // more than 10 handles a time. An opening that keeps only the compressed copy (2.3 MB each, 14 MB in all) trips it too:
    // the growth measured was -0.5 to +2.1 MB.
    const double UnlocksLeaveAtMost = 10;
    const int UnlocksLeaveHandlesAtMost = 60;

    [TestMethod]
    public void Unlocks_do_not_climb_over_a_picture()
    {
        using var u = new Unlocks();
        u.Rest("start");   // what the start itself left goes first, or it hides what the openings leave
        var opened = u.Group("A", "a whole opening", u.Whole);
        var panels = u.Group("D", "notifications, quick settings, closed", u.Panels);
        u.Say();
        Assert.AreEqual(Times, u.DrawnInFull, "not every opening was drawn in full, so what one leaves is not proven\n" + u.Table);
        foreach (var (what, left) in new[] { ("whole openings", opened), ("notifications and quick settings", panels) })
        {
            Assert.IsTrue(left.Mb <= UnlocksLeaveAtMost, string.Create(CultureInfo.InvariantCulture, $"rounds 3 to {Times} of {what} left {left.Mb:0.0} MB, more than {UnlocksLeaveAtMost}\n{u.Table}"));
            Assert.IsTrue(left.Handles <= UnlocksLeaveHandlesAtMost, $"rounds 3 to {Times} of {what} left {left.Handles} handles, more than {UnlocksLeaveHandlesAtMost}\n{u.Table}");
        }
    }

    sealed class Unlocks : IDisposable
    {
        const string Title = "Mantle unfold";
        readonly string _dir = Path.Combine(Path.GetTempPath(), "mantle-memory-" + Guid.NewGuid().ToString("N")[..6]);
        readonly string _script;
        readonly Walls _w;
        readonly List<string> _table = new();
        readonly Stopwatch _since = Stopwatch.StartNew();   // since the last unlock
        readonly WindowsAnimations _moving = new(true);     // the runners have them off, and an opening is then a short fade that takes no picture
        int _n;

        public int DrawnInFull { get; private set; }
        public string Table => string.Join('\n', _table);

        public Unlocks()
        {
            Directory.CreateDirectory(_dir);
            _script = Path.Combine(_dir, "unfold.json");
            string still = Path.Combine(_dir, "still.png");
            byte[] picture = Photo(3840, 2160);
            File.WriteAllBytes(still, picture);
            _w = Walls.Up("unlock-picture", "light", new Dictionary<string, string> {
                ["LOOK_SYNC_DIR"] = GlassTests.Fixture("unlock-picture", still), ["MANTLE_TEST_UNFOLD"] = _script, ["MANTLE_TEST_QS"] = QuickSettings.QuickSettingsTests.Fixture,
            }, ("p1", "picture", "a.png", picture));
            _w.Do("set p1");
            _w.Is("picture running p1 loaded 1", "the picture is on the desktop");
            Assert.IsTrue(Host.Until(() => (int)Send("state")["windows"]! > 0, 30000, 200), "no overlay window was made ahead\n" + _w.Tail());
            // the processor does the card's work: the same device, chain and textures, and a runner's stand-in for a card is too slow for the time a card is given
            Send("tech", tech: "software");
        }

        (double Mb, int Handles, int Threads) Take(string tag)
        {
            double mb = Read(_w, tag);
            var m = Regex.Match(_w.Log, $@"memory meter \({Regex.Escape(tag)}\): total: .*threads (\d+), handles (\d+)");
            Assert.IsTrue(m.Success, $"the reading \"{tag}\" has no threads and handles");
            var r = (mb, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            _table.Add(string.Create(CultureInfo.InvariantCulture, $"UNLOCK {tag,-12} {r.mb,7:0.0} MB {r.Item2,6} handles {r.Item3,4} threads"));
            return r;
        }

        string[] Tidied() => _w.Log.Split('\n').Where(l => l.Contains("tidy: ")).ToArray();

        /// The last window went, Mantle has tidied up after it: 10 s after that window, 60 s after the last tidy at most (TidyPlan).
        public (double Mb, int Handles, int Threads) Rest(string tag)
        {
            int had = Tidied().Length;
            Host.Until(() => Tidied().Length > had, 75000, 500);   // none: it ran before this line, and 75 s is past any other
            Thread.Sleep(5000);
            return Take(tag);
        }

        /// Eight rounds; at rest after the second and after the last. Answers what the rounds between them left.
        public (double Mb, int Handles) Group(string name, string what, Action once)
        {
            _table.Add($"UNLOCK {name}: {what}");
            (double Mb, int Handles, int Threads) second = default;
            for (int i = 1; i <= Times; i++)
            {
                once();
                Thread.Sleep(1500);
                Take($"{name}{i}");
                if (i == 2) second = Rest($"{name}2 rest");
            }
            var last = Rest($"{name}{Times} rest");
            _table.Add(string.Create(CultureInfo.InvariantCulture, $"UNLOCK {name}: rounds 3 to {Times} left {last.Mb - second.Mb:0.0} MB and {last.Handles - second.Handles} handles"));
            return (last.Mb - second.Mb, last.Handles - second.Handles);
        }

        bool _said;
        public void Say()
        {
            _said = true;
            Console.WriteLine(Table);
            foreach (string l in Tidied()) Console.WriteLine(l.TrimEnd());
            var state = Send("state");
            Console.WriteLine($"UNLOCK drawn by {state["drawnBy"]}, plays {state["plays"]}, skips {state["skips"]}, ended early {state["finishes"]}; last {state["last"]?.ToJsonString()}");
        }

        // ---- the rounds

        bool Seen() => Win32.WindowsOf(_w.Proc.Id, Title).Count > 0;

        void Unlock()
        {
            if (_since.ElapsedMilliseconds <= Debounce) Thread.Sleep(Debounce + 50 - (int)_since.ElapsedMilliseconds);
            Send("fire", "lock");
            Assert.IsTrue(Host.Until(Seen, 5000, 20), "the lock did not put the overlay up\n" + _w.Tail());
            Send("fire", "unlock");
            _since.Restart();
        }

        /// Whether the opening was drawn from the picture of the screen: a short fade holds nothing, so it would prove nothing here.
        void Drawn(JsonObject state)
        {
            var last = state["last"]!;
            _table.Add($"UNLOCK   drawn by {last["technique"]}, picture {last["pictureMB"]} MB, {last["stats"]?["frames"] ?? 0} frames, {last["totalMs"]} ms, ended by {last["finishedBy"] ?? "itself"}");
            if ((string?)last["technique"] is "gpu" or "software") DrawnInFull++;
            else _table.Add($"UNLOCK   not in full: {last["fallback"]}");
        }

        public void Whole()
        {
            int had = (int)Send("state")["plays"]!;
            Unlock();
            Assert.IsTrue(Host.Until(() => !Seen(), 8000, 30), "the overlay stayed on the screen after the unlock\n" + _w.Tail());
            var state = Send("state");
            Assert.AreEqual(had + 1, (int)state["plays"]!, "the unlock was not a play: " + state["history"]?.ToJsonString());
            Drawn(state);
        }

        public void Panels()
        {
            _w.Second("--test-chord=Win+N"); Thread.Sleep(2000);
            _w.Second("--test-chord=Win+A"); Thread.Sleep(2000);
            _w.Second("--test-chord=Win+A"); Thread.Sleep(1500);
        }

        /// One order for unfold.test, and its answer.
        JsonObject Send(string op, string? ev = null, string? tech = null)
        {
            int n = ++_n;
            ScriptFile.Put(_script, new JsonObject { ["n"] = n, ["op"] = op, ["event"] = ev, ["tech"] = tech, ["from"] = "ui test" }.ToJsonString(), forgetAnswer: false);
            JsonObject? got = null;
            Assert.IsTrue(Host.Until(() => (got = ScriptFile.Answer(_script)) != null && (int?)got["n"] == n && (bool?)got["ok"] == true, 30000, 30), $"the app did not take {op} {ev}: {got?.ToJsonString()}\n{_w.Tail()}");
            return got!["result"] as JsonObject ?? new JsonObject();
        }

        public void Dispose()
        {
            if (!_said) Console.WriteLine(Table);
            _w.Dispose();
            _moving.Dispose();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }
    }
}
