using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Unfold;
using Xunit;
using static Mantle.Core.Tests.Features.Unfold.FakeWindows;

namespace Mantle.Core.Tests.Features.Unfold;

// lib/features/unfold.test.js: module, unlock, wake and displays.
public class UnfoldFeatureTests
{
    static async Task<(bool Ok, string? Error)> Op(Lab l, string json)
    {
        var a = await l.R.Bus.CallAsync("unfold.test", (JsonObject)JsonNode.Parse(json)!);
        await l.Settle();
        return (a.Ok, a.Error);
    }

    /* ---- module ---- */

    [Fact]
    public void It_is_on_by_default_rests_for_games_takes_no_key_and_has_one_option()
    {
        var a = typeof(UnfoldFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("unfold", "Unfold on unlock and wake", true, true), (a.Name, a.Label, a.DefaultOn, a.Rest));
        Assert.Empty(a.Chords);
        Assert.Empty(a.Observe);
        var o = Assert.Single(UnfoldFeature.Options);
        Assert.Equal(("when", "Play it", "unlock"), (o.Key, o.Label, o.Default.ToString()));
        Assert.Equal(new[] { "Every unlock and wake", "Only when I open the lid or wake it" }, o.Choices.Select(c => c.Label));
    }

    [Fact]
    public void At_start_the_windows_are_made_and_hidden_the_watch_is_asked_for_and_the_cover_is_there() => Lab.Run(async l =>
    {
        Assert.True(l.R.Hub.Piece("unfold").Ok);
        Assert.Equal((1, 0, false), (l.W.Syncs, l.W.Shows, l.W.Up));
        Assert.True(Assert.Single(l.Calls("unfold.watch")).GetProperty("on").GetBoolean());
        Assert.True(l.Cover.State.Available);
        var s = await l.Status();
        Assert.Equal("idle true unlock on open false", $"{s.GetProperty("phase")} {s.GetProperty("on").ToString().ToLowerInvariant()} {s.GetProperty("when")} {s.GetProperty("display")} {s.GetProperty("lid")} {s.GetProperty("locked").ToString().ToLowerInvariant()}");
        Assert.Equal(1, s.GetProperty("windows").GetInt32());
    });

    [Fact]
    public void Stop_lets_go_of_the_cover_the_windows_the_watch_and_every_signal() => Lab.Run(async l =>
    {
        await l.Lock();
        await l.R.Host.StopAllAsync("quit");
        await l.Settle();
        Assert.False(l.Cover.State.Available);
        Assert.Equal((1, false), (l.W.Closes, l.W.Up));
        Assert.False(l.Calls("unfold.watch").Last().GetProperty("on").GetBoolean());
        Assert.Equal(0, l.Token);
        int told = l.W.Orders.Count, lines = l.R.Lines.Count;
        await l.Unlock();
        await l.Lock();
        l.W.Change(l.W.Displays[0]);
        l.W.Die("late news");
        await l.Pass(5000);
        Assert.Equal((told, lines, 1), (l.W.Orders.Count, l.R.Lines.Count, l.W.Shows));
        Assert.Equal(0, l.R.Time.PendingTimers);
    });

    [Fact]
    public void Without_windows_it_is_down_with_the_reason() => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time);
        r.Platform.Start();
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(UnfoldFeature).GetCustomAttribute<FeatureAttribute>()!, () => new UnfoldFeature(new UnfoldFeature.Host())) });
        await r.Host.Installed;
        Assert.False(r.Hub.Piece("unfold").Ok);
        Assert.Equal("it could not start: the unfold has no windows to draw in", r.Hub.Piece("unfold").Reason);
    });

    [Fact]
    public void The_test_command_is_only_there_in_a_test_run_and_names_what_it_does_not_know()
    {
        Lab.Run(async l =>
        {
            Assert.Equal((false, "unknown test op dance"), await Op(l, "{\"op\":\"dance\"}"));
            Assert.Equal((false, "unknown event quake"), await Op(l, "{\"op\":\"fire\",\"event\":\"quake\"}"));
            Assert.True((await Op(l, "{\"op\":\"fire\",\"event\":\"lock\"}")).Ok);
            Assert.Equal("armed", await l.Phase());
            Assert.True((await Op(l, "{\"op\":\"fire\",\"event\":\"unlock\"}")).Ok);
            Assert.Equal(1, await l.Count("plays"));
            Assert.Empty(l.Calls("unfold.input"));   // a test run does not watch the real keyboard and mouse
            Assert.True((await Op(l, "{\"op\":\"cover\"}")).Ok);
            Assert.Equal("covered", await l.Phase());
            Assert.True((await Op(l, "{\"op\":\"reveal\"}")).Ok);
            Assert.Equal("idle", await l.Phase());
        });
        Lab.Run(async l => Assert.False((await Op(l, "{\"op\":\"state\"}")).Ok), test: false);
    }

    /* ---- unlock ---- */

    [Fact]
    public void A_lock_arms_and_the_unlock_takes_the_picture_under_the_window_plays_and_hides() => Lab.Run(async l =>
    {
        await l.Lock();
        Assert.Equal("armed", await l.Phase());
        Assert.Equal((true, 1, "Arm"), (l.W.Up, l.W.Shows, l.W.Ops()));
        Assert.False(l.W.Orders[0].WasUp);              // told to be black before it shows
        Assert.Empty(l.Calls("backdrop"));              // nothing is pictured while the screen is locked
        Assert.Equal(100, l.Poll);

        bool up = false;
        l.R.Platform.Handle("backdrop", a => { up = l.W.Up; return Lab.Picture(a); });
        l.Locked = false;
        await l.Unlock();
        Assert.True(up);
        Assert.Equal(("Arm,Play,Park", false), (l.W.Ops(), l.W.Up));
        var play = l.W.Last(UnfoldOp.Play);
        Assert.Equal((192, 108, 120, true, false), (play.Picture!.Width, play.Picture.Height, play.Grey, play.WasUp, play.Reduced));
        Assert.Equal("{\"x\":0,\"y\":0,\"w\":192,\"h\":108,\"scale\":1}", l.R.Platform.Calls.Single(c => c.Verb == "backdrop").ArgsJson);
        Assert.InRange(l.R.Platform.Calls.Single(c => c.Verb == "backdrop").Timeout.TotalMilliseconds, 880, 900);

        var s = await l.Status();
        Assert.Equal(("idle", 1, 0), (s.GetProperty("phase").GetString(), s.GetProperty("plays").GetInt32(), s.GetProperty("skips").GetInt32()));
        Assert.Equal((1, "full", "the screen was unlocked"), (s.GetProperty("last").GetProperty("played").GetInt32(), s.GetProperty("drawnBy").GetString(), s.GetProperty("last").GetProperty("why").GetString()));
        Assert.Contains("unfolded after \"the screen was unlocked\": picture ", Assert.Single(l.Lines("unfolded after")));
        Assert.Contains("1 display(s), 66 frames, p95 16.7 ms, dropped 0", l.Lines("unfolded after")[0]);
        Assert.Empty(l.Lines("base64"));
        Assert.Equal(0, l.Token);
    }, test: false, before: l => l.Locked = true);

    [Fact]
    public void The_picture_is_wiped_once_the_window_let_go_of_it() => Lab.Run(async l =>
    {
        l.W.Mute.Add(UnfoldOp.Park);
        await l.Lock();
        await l.Unlock();
        var p = Assert.Single(l.Reader.Made);
        Assert.False(p.Gone);
        l.W.Answer(UnfoldOp.Park);
        await l.Settle();
        Assert.True(p.Gone);
        Assert.All(p.Bgra, b => Assert.Equal(0, b));

        await l.Pass(4000);
        await l.Lock();
        await l.Unlock();
        Assert.False(l.Reader.Made[1].Gone);
        await l.Pass(1000);                             // a window that never lets go does not keep it either
        Assert.True(l.Reader.Made[1].Gone);
    });

    [Fact]
    public void One_unlock_plays_once_and_an_unlock_without_a_lock_does_nothing() => Lab.Run(async l =>
    {
        await l.Unlock();
        Assert.Equal((0, "idle"), (l.W.Orders.Count, await l.Phase()));
        await l.Lock();
        await l.Unlock();
        await l.Display("on");
        await l.Say("{\"what\":\"resume\"}");
        await l.Unlock();
        Assert.Equal(1, await l.Count("plays"));
        // Locked again within 3 s: the second wake shows nothing.
        await l.Lock();
        await l.Unlock();
        Assert.Equal((1, "idle", false), (await l.Count("plays"), await l.Phase(), l.W.Up));
        Assert.Contains("a second wake within 3 s", (await l.Status()).GetProperty("history").ToString());
    });

    [Fact]
    public void A_simpler_drawing_still_counts_and_is_said_once_until_the_full_one_is_back() => Lab.Run(async l =>
    {
        async Task Play() { await l.Pass(4000); await l.Lock(); await l.Unlock(); }
        l.W.Say = (d, o) => Usual(d, o) with { Technique = "fade", Fallback = "the full opening is not built yet" };
        await Play(); await Play();
        var s = await l.Status();
        Assert.Equal((2, 0, "fade", "the full opening is not built yet"), (s.GetProperty("plays").GetInt32(), s.GetProperty("skips").GetInt32(), s.GetProperty("drawnBy").GetString(), s.GetProperty("drawnReason").GetString()));
        Assert.Single(l.Lines("the unfold is drawn the simpler way: the full opening is not built yet"));
        l.W.Say = Usual;
        await Play();
        Assert.Single(l.Lines("the full unfold is drawn again"));
        Assert.Equal(JsonValueKind.Null, (await l.Status()).GetProperty("drawnReason").ValueKind);
    });

    [Fact]
    public void Dropped_frames_are_explained_in_the_log_and_kept_in_the_status() => Lab.Run(async l =>
    {
        l.W.Say = (d, o) => Usual(d, o) with { Stats = new(50, 31.2, 4, 3, 66.4, 90, 0, 1, 2.5), Prep = new(12, 88, 20) };
        await l.Lock();
        await l.Unlock();
        string line = Assert.Single(l.Lines("unfolded after"));
        Assert.Contains("dropped 4 | 3 of them in the first 200 ms, worst 66.4 ms at 90 ms; before the clock: decode 12 ms, build 88 ms, first frame 20 ms; drawing: 0 frame(s) reached it late", line);
        Assert.Contains("priority one class up", line);
        Assert.EndsWith("so: the frames waited on the GPU itself, not on processor time", line);
        var last = (await l.Status()).GetProperty("last");
        Assert.Equal(88, last.GetProperty("prep").GetProperty("buildMs").GetDouble());
        Assert.True(last.GetProperty("loopLagMs").GetInt64() >= 0);
    });

    [Fact]
    public void The_priority_goes_one_up_for_the_play_and_back_however_it_ends() => Lab.Run(async l =>
    {
        l.W.Mute.Add(UnfoldOp.Play);
        await l.Lock();
        Assert.Empty(l.Priorities);
        await l.Unlock();
        Assert.Equal(ProcessPriorityClass.AboveNormal, l.Priority);
        await l.Pass(2700);   // it never answers
        Assert.Equal(new[] { ProcessPriorityClass.AboveNormal, ProcessPriorityClass.Normal }, l.Priorities);
        await l.Lock();
        await l.Pass(3000);
        await l.Unlock();
        Assert.Equal(ProcessPriorityClass.AboveNormal, l.Priority);
        await l.R.Host.StopAllAsync("quit");
        Assert.Equal(ProcessPriorityClass.Normal, l.Priority);
    });

    /* ---- wake ---- */

    [Fact]
    public void Dark_and_on_the_lid_and_a_sleep_each_play_and_a_sleep_with_the_screen_on_does_not() => Lab.Run(async l =>
    {
        await l.Display("off");
        Assert.Equal("armed", await l.Phase());
        await l.Display("on");
        Assert.Equal(1, await l.Count("plays"));
        await l.Pass(4000);
        await l.Display("off");
        await l.Say("{\"what\":\"lid\",\"open\":false}");
        await l.Say("{\"what\":\"lid\",\"open\":true}");
        Assert.Equal(2, await l.Count("plays"));
        await l.Pass(4000);
        await l.Display("on");
        await l.Say("{\"what\":\"suspend\"}");          // this PC says "sleep" late, at the wake
        Assert.Equal("idle", await l.Phase());
        await l.Display("off");
        await l.Say("{\"what\":\"suspend\"}");
        await l.Say("{\"what\":\"resume\"}");
        Assert.Equal(3, await l.Count("plays"));
        Assert.Equal("the PC woke up", (await l.Status()).GetProperty("last").GetProperty("why").GetString());
    });

    [Fact]
    public void What_the_watch_says_at_its_start_only_sets_the_state() => Lab.Run(async l =>
    {
        await l.Say("{\"what\":\"display\",\"state\":\"off\",\"initial\":true}");
        await l.Say("{\"what\":\"lid\",\"open\":false,\"initial\":true}");
        var s = await l.Status();
        Assert.Equal(("idle", "off", "closed"), (s.GetProperty("phase").GetString(), s.GetProperty("display").GetString(), s.GetProperty("lid").GetString()));
        Assert.Equal(0, l.W.Shows);
    });

    [Fact]
    public void Wake_only_waits_for_a_dark_screen_and_for_the_unlock_after_it() => Lab.Run(async l =>
    {
        await l.R.Host.SetOptionAsync("unfold", "when", JsonDocument.Parse("\"wake\"").RootElement.Clone(), "unit");
        await l.Settle();
        Assert.Equal("wake", (await l.Status()).GetProperty("when").GetString());
        await l.Lock();
        Assert.Equal("idle", await l.Phase());
        await l.Display("off");
        Assert.Equal("armed", await l.Phase());
        await l.Display("on");                          // the lock screen is up
        Assert.Equal("armed", await l.Phase());
        Assert.Empty(l.Calls("backdrop"));
        await l.Unlock();
        Assert.Equal(1, await l.Count("plays"));
        await l.Pass(4000);
        await l.Lock();
        await l.Unlock();
        Assert.Equal(1, await l.Count("plays"));
    });

    /* ---- displays ---- */

    [Fact]
    public void Every_display_has_its_own_window_picture_and_play_and_a_removed_one_goes() => Lab.Run(async l =>
    {
        var one = l.W.Displays[0];
        l.W.Change(one, new UnfoldDisplay("2", 192, -20, 256, 144, 1.5));
        Assert.Equal(1, l.W.Syncs);
        await l.Pass(400);
        Assert.Equal(2, l.W.Syncs);
        await l.Lock();
        await l.Unlock();
        Assert.Equal(("Arm,Play,Park", "Arm,Play,Park"), (l.W.Ops("1"), l.W.Ops("2")));
        Assert.Equal((256, 144), (l.W.Orders.Single(o => o is { Display: "2", Op: UnfoldOp.Play }).Picture!.Width, l.W.Orders.Single(o => o is { Display: "2", Op: UnfoldOp.Play }).Picture!.Height));
        Assert.Contains(l.Calls("backdrop"), c => c.ToString() == "{\"x\":192,\"y\":-20,\"w\":256,\"h\":144,\"scale\":1}");
        var last = (await l.Status()).GetProperty("last");
        Assert.Equal((2, 2), (last.GetProperty("displays").GetInt32(), last.GetProperty("played").GetInt32()));
        l.W.Change(one);
        await l.Pass(400);
        Assert.Equal(1, await l.Count("windows"));
    });

    [Fact]
    public void A_display_changed_while_the_screen_is_black_waits_until_it_is_hidden() => Lab.Run(async l =>
    {
        await l.Lock();
        int before = l.W.Syncs;
        l.W.Change(l.W.Displays[0], new UnfoldDisplay("2", 192, 0, 256, 144));
        await l.Pass(400);
        Assert.Equal((before, true), (l.W.Syncs, l.W.Up));
        await l.Unlock();
        Assert.Equal((before + 1, false), (l.W.Syncs, l.W.Up));
        Assert.Equal(2, await l.Count("windows"));
    });
}
