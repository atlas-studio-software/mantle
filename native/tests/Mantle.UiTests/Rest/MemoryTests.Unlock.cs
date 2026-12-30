using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.UiTests.Wallpapers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Rest;

/// <summary>What an unlock leaves behind: openings played whole, openings ended by input, the rest of what Mantle does when it hears of a
/// lock and an unlock, and the two panels a person opens after it. Nothing here locks the PC: the opening takes its signals from the
/// file MANTLE_TEST_UNFOLD names, and the two notices go to Mantle's own hidden window alone.</summary>
public partial class MemoryTests
{
    const int Times = 8;
    const int Debounce = 3000;   // UNF-017: an unlock within 3 s of the last one shows nothing, on purpose

    [TestMethod]
    public void Unlocks_do_not_climb_over_a_picture()
    {
        using var u = new Unlocks("unlock-picture", w => { w.Do("set p1"); w.Is("picture running p1 loaded 1", "the picture is on the desktop"); }, ("p1", "picture", "a.png", Photo(3840, 2160)));
        u.Rest("start");
        u.Group("A", "a whole opening", u.Whole, true);
        u.Group("B", "an opening ended by input", u.Ended, true);
        u.Group("C", "the lock and unlock notices", u.Notices);
        u.Group("D", "notifications, quick settings, closed", u.Panels);
        u.Say();
    }

    [TestMethod]
    public void Unlocks_do_not_climb_over_a_video()
    {
        using var u = new Unlocks("unlock-video", w => { w.Do("set v1"); w.Is("video running v1 loaded 1", "the video is on the desktop"); }, ("v1", "video", "a.mp4", Walls.Movie(6000, 1920, 1080)));
        u.Rest("start");
        u.Group("A", "a whole opening", u.Whole, true);
        u.Group("C", "the lock and unlock notices", u.Notices);
        u.Group("E", "the notices and a whole opening at once", u.Together, true);
        u.Say();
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
        int _n, _drawn;

        public Unlocks(string name, Action<Walls> set, (string Id, string Type, string Entry, byte[] Bytes) wall)
        {
            Directory.CreateDirectory(_dir);
            _script = Path.Combine(_dir, "unfold.json");
            string still = Path.Combine(_dir, "still.png");
            File.WriteAllBytes(still, wall.Type == "picture" ? wall.Bytes : Photo(3840, 2160));
            _w = Walls.Up(name, "light", new Dictionary<string, string> {
                ["LOOK_SYNC_DIR"] = GlassTests.Fixture(name, still), ["MANTLE_TEST_UNFOLD"] = _script, ["MANTLE_TEST_QS"] = QuickSettings.QuickSettingsTests.Fixture,
            }, wall);
            set(_w);
            Assert.IsTrue(Host.Until(() => (int)Send("state")["windows"]! > 0, 30000, 200), "no overlay window was made ahead\n" + _w.Tail());
            // the processor does the card's work: the same device, chain and textures, and a runner's stand-in for a card is too slow for the time a card is given
            Send("tech", tech: "software");
        }

        public (double Mb, int Handles, int Threads) Take(string tag)
        {
            double mb = Read(_w, tag);
            var m = Regex.Match(_w.Log, $@"memory meter \({Regex.Escape(tag)}\): total: .*threads (\d+), handles (\d+)");
            Assert.IsTrue(m.Success, $"the reading \"{tag}\" has no threads and handles");
            var r = (mb, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            _table.Add(string.Create(CultureInfo.InvariantCulture, $"UNLOCK {tag,-12} {r.mb,7:0.0} MB {r.Item2,6} handles {r.Item3,4} threads"));
            return r;
        }

        /// The last window went, Mantle has tidied up after it.
        public (double Mb, int Handles, int Threads) Rest(string tag) { Thread.Sleep(75000); return Take(tag); }

        /// Eight rounds; at rest after the second and after the last.
        public (double Mb, int Handles) Group(string name, string what, Action once, bool opens = false)
        {
            _table.Add($"UNLOCK {name}: {what}");
            (double Mb, int Handles, int Threads) second = default;
            _drawn = 0;
            for (int i = 1; i <= Times; i++)
            {
                once();
                Thread.Sleep(1500);
                Take($"{name}{i}");
                if (i == 2) second = Rest($"{name}2 rest");
            }
            var last = Rest($"{name}{Times} rest");
            _table.Add(string.Create(CultureInfo.InvariantCulture, $"UNLOCK {name}: rounds 3 to {Times} left {last.Mb - second.Mb:0.0} MB and {last.Handles - second.Handles} handles"));
            if (opens) Assert.IsTrue(_drawn >= Times - 2, $"only {_drawn} of {Times} openings of {name} were drawn in full, so what one leaves is not proven");
            return (last.Mb - second.Mb, last.Handles - second.Handles);
        }

        bool _said;
        public void Say()
        {
            _said = true;
            foreach (string l in _table) Console.WriteLine(l);
            foreach (string l in _w.Log.Split('\n').Where(l => l.Contains("tidy: "))) Console.WriteLine(l.TrimEnd());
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
            if ((string?)last["technique"] is "gpu" or "software") _drawn++;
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

        public void Ended()
        {
            int had = (int)Send("state")["finishes"]!;
            Unlock();
            // into the opening, as a hand on the mouse comes; a play that input ends keeps no numbers, so that it was playing is what says it was drawn
            bool playing = Host.Until(() => (string?)Send("state")["phase"] == "playing", 3000, 30);
            Thread.Sleep(600);
            playing &= (string?)Send("state")["phase"] == "playing";
            Assert.IsTrue(Host.Until(() => { if (!Seen()) return true; Send("fire", "input"); return false; }, 8000, 30), "the input did not take the overlay away\n" + _w.Tail());
            var state = Send("state");
            Assert.AreEqual(had + 1, (int)state["finishes"]!, "the input did not end the opening: " + state["history"]?.ToJsonString());
            _table.Add("UNLOCK   ended by input " + (playing ? "while it played" : "before it played"));
            if (playing) _drawn++;
        }

        /// WM_WTSSESSION_CHANGE to Mantle's own hidden window, as Windows posts it: the wallpaper pauses and plays again, the look is read again.
        public void Notices() => Notices(() => Thread.Sleep(1000));

        /// Both at once, as at a real unlock.
        public void Together() => Notices(Whole);

        void Notices(Action unlocked)
        {
            const uint Change = 0x02B1;
            IntPtr h = Win32.WindowsOf(_w.Proc.Id, "Mantle session", true).FirstOrDefault();
            Assert.AreNotEqual(IntPtr.Zero, h, "Mantle's session window is not there");
            string playing = _w.State;
            Assert.IsTrue(Win32.PostMessageW(h, Change, (IntPtr)7 /* WTS_SESSION_LOCK */, IntPtr.Zero));
            Host.Until(() => _w.State != playing, 5000, 50);
            string paused = _w.State;
            if (paused == playing) _table.Add($"UNLOCK the wallpaper did not pause for the lock: \"{paused}\"");
            Thread.Sleep(1000);
            Assert.IsTrue(Win32.PostMessageW(h, Change, (IntPtr)8 /* WTS_SESSION_UNLOCK */, IntPtr.Zero));
            unlocked();
            _w.Is(playing, $"the wallpaper plays again after the unlock (it was \"{paused}\")");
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
            if (!_said) foreach (string l in _table) Console.WriteLine(l);
            _w.Dispose();
            _moving.Dispose();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }
    }
}
