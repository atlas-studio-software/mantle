using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.LookAway;
using Xunit;

namespace Mantle.Core.Tests.Features.LookAway;

/// <summary>
/// When the screen blurs and clears. Every case of Electron's lib/features/lookaway.test.js part 1 is here, each under its
/// own name (the first argument of Check), with the same times.
/// </summary>
public class LookDeciderTests
{
    private static readonly Sight NoFace = Sight.Nobody;
    private static Sight Face(double yaw = 0, double pitch = 0, double size = 0.3) => new(true, 0.9, yaw, pitch, size);
    private static void Check(string name, bool ok) => Assert.True(ok, name);

    /// <summary>See and tick every step over [from, to]; the time of the first tick that wanted it, and all ticks.</summary>
    private static (long? First, List<Wanted> Wants) Run(LookDecider c, long from, long to, Func<long, Sight> see, Want want = Want.Cover, Func<long, long?>? input = null)
    {
        long? first = null;
        var wants = new List<Wanted>();
        for (long t = from; t <= to; t += 250)
        {
            if (input?.Invoke(t) is { } at) c.Input(at);
            c.See(see(t), t);
            Wanted d = c.Tick(t);
            wants.Add(d);
            if (d.Want == want) first ??= t;
        }
        return (first, wants);
    }

    private static (long? First, List<Wanted> Wants) Run(LookDecider c, long from, long to, Sight s, Want want = Want.Cover) => Run(c, from, to, _ => s, want);

    private static LookDecider Started(long at = 0) { var c = new LookDecider(); c.Start(at); return c; }

    /// <summary>Started at 0 and used to this pose.</summary>
    private static LookDecider Calibrated(double yaw = 0, double pitch = 0, double size = 0.3, string turn = "normal")
    {
        var c = new LookDecider { Turn = turn };
        c.Start(0);
        for (int i = 0; i < 6; i++) c.See(Face(yaw, pitch, size), 1300 + i * 100);
        return c;
    }

    [Fact]
    public void Helpers()
    {
        Check("angleDiff wraps: 179 vs -179 is 2 degrees apart", Math.Abs(LookDecider.AngleDiff(179, -179)) == 2 && LookDecider.AngleDiff(-179, 179) == 2);
        Check("angleDiff: 0 vs 180 is 180 (never -180)", LookDecider.AngleDiff(0, 180) == 180 && LookDecider.AngleDiff(180, 0) == 180);
        Check("angleDiff: 10 vs -350 is 0", LookDecider.AngleDiff(10, -350) == 0);
        Check("median odd / even / empty", LookDecider.Median([3, 1, 2]) == 2 && LookDecider.Median([4, 1, 2, 3]) == 2.5 && LookDecider.Median([]) is null);
        var d = new LookDecider();
        Check("defaults: delay 1.5 s, quiet 3 s, warm-up 1.2 s, stale 1.6 s", d is { DelayMs: 1500, QuietMs: 3000, WarmupMs: 1200, StaleMs: 1600 });
    }

    [Fact]
    public void A_glance_never_covers_and_a_held_look_away_does()
    {
        LookDecider c = Started();
        var g = Run(c, 2000, 3000, NoFace);
        Run(c, 3250, 3250, Face());
        var after = Run(c, 3500, 3600, Face());
        Check("a 1 s glance never covers", g.First is null && after.First is null);
        var a = Run(c, 4000, 6000, NoFace);
        Check("away held for 1.5 s covers, not before", a.First == 5500);
        Check("the cover says why (away for N ms, no face)", a.Wants[6].Why == "away for 1500 ms (no face)");
    }

    [Fact]
    public void Keyboard_and_mouse_hold_it_off()
    {
        LookDecider c = Started();
        c.Input(3000);
        var r = Run(c, 2500, 7000, NoFace);
        Check("no cover within 3 s of keyboard/mouse input", r.First == 6000);
        Check("the reason while blocked by input says so", r.Wants.Any(d => d.Why == "keyboard or mouse in use"));

        c = new LookDecider { QuietMs = 500 };
        c.Start(0);
        r = Run(c, 2000, 6000, _ => NoFace, input: t => t == 3000 ? 3000 : null);
        Check("input restarts the away clock (away from 2.0 s, input at 3.0 s: cover at 4.5 s)", r.First == 4500);
    }

    [Fact]
    public void Looking_back_reveals_at_once()
    {
        LookDecider c = Started();
        var a = Run(c, 2000, 4000, NoFace);
        c.CoverChanged(true, true);
        var still = Run(c, 4250, 5000, NoFace, Want.Reveal);
        Check("while covered, more away frames do not reveal", still.First is null);
        Check("rate while covered is 10 a second (every frame of the 10 fps camera)", c.Rate(5000) == 10);
        c.See(Face(), 5100);
        Check("the first looking frame while covered says reveal at once", a.First is not null && c.Tick(5100) == new Wanted(Want.Reveal, "he looked back"));
        c.CoverChanged(false, true);
        Check("our own reveal does not ask for a fresh look away", !c.NeedsFreshLook && !c.Covered);
    }

    [Fact]
    public void The_warm_up_and_old_pictures_decide_nothing()
    {
        LookDecider c = Started(1000);
        Judged v = c.See(NoFace, 1500);
        Check("a frame in the warm-up is ignored", v == new Judged(Verdict.Ignored, "camera warming up") && c.Last is null);
        Check("tick in the warm-up says warming up", c.Tick(1500).Why == "camera warming up");
        var r = Run(c, 1500, 4500, NoFace);
        Check("warm-up frames do not start the away clock (first trusted 2.25 s, cover 3.75 s)", r.First == 3750);

        c = Started();
        Run(c, 2000, 3000, NoFace);
        Check("a fresh frame after the delay covers", c.Tick(4500).Want == Want.Cover);
        Check("a stale frame (older than 1.6 s) decides nothing", c.Tick(4700) == new Wanted(Want.Nothing, "no fresh frame"));
        c.CoverChanged(true, true);
        c.See(Face(), 5000);
        Check("a stale looking frame while covered does not reveal (only a fresh one)", c.Tick(6700).Want == Want.Nothing && c.Tick(6500).Want == Want.Reveal);

        c = new LookDecider();
        Check("see before start is ignored", c.See(NoFace, 5000).Verdict == Verdict.Ignored);
        Check("rate before start is 0", c.Rate(5000) == 0);
    }

    [Fact]
    public void After_input_took_it_down_a_new_look_away_is_needed()
    {
        LookDecider c = Started();
        Run(c, 2000, 4000, NoFace);
        c.CoverChanged(true, true);
        c.CoverChanged(false, false);
        Check("after an input reveal, needFresh is set", c.NeedsFreshLook && !c.Covered);
        var r = Run(c, 4250, 9000, NoFace);
        Check("no new cover while he stays away after an input reveal", r.First is null);
        Check("its reason says it waits for a look", r.Wants[^1].Why.Contains("waiting for a look"));
        Run(c, 9250, 9250, Face());
        Check("a look clears needFresh", !c.NeedsFreshLook);
        Check("then a fresh away streak covers after the delay", Run(c, 9500, 12000, NoFace).First == 11000);
    }

    [Fact]
    public void Working_on_in_a_new_pose_is_learned()
    {
        LookDecider c = Calibrated();
        Run(c, 2000, 4000, Face(40));
        Check("a turned head is away once calibrated", c.Last!.Value.Why == "head turned");
        c.CoverChanged(true, true);
        c.CoverChanged(false, false);
        var js = new List<Judged>();
        for (int i = 0; i < 5; i++) { long t = 4250 + i * 250; c.Input(t); js.Add(c.See(Face(40), t)); }
        Check("working in the new pose: frames 1-4 stay away", js.Take(4).All(j => j.Verdict == Verdict.Away));
        Check("the 5th steady frame while working relearns his usual pose", js[4].Verdict == Verdict.Looking && js[4].Why.Contains("learned again"));
        Check("the usual pose is now the new one", c.Usual!.Value.Yaw == 40 && !c.NeedsFreshLook);

        c = Calibrated();
        c.CoverChanged(true, true); c.CoverChanged(false, false);
        for (int i = 0; i < 8; i++) c.See(Face(40), 4250 + i * 250);
        Check("without input there is no relearning", c.Usual!.Value.Yaw == 0 && c.NeedsFreshLook);

        c = Calibrated();
        for (int i = 0; i < 8; i++) { long t = 2000 + i * 250; c.Input(t); c.See(Face(40), t); }
        Check("typing while turned (no input reveal) never relearns the pose", c.Usual!.Value.Yaw == 0);
    }

    [Fact]
    public void A_wobbling_pose_is_not_learned()
    {
        LookDecider c = Calibrated();
        c.CoverChanged(true, true); c.CoverChanged(false, false);
        for (int i = 0; i < 12; i++) { long t = 4250 + i * 250; c.Input(t); c.See(Face(i % 2 == 0 ? 30 : 60), t); }
        Assert.Equal(0, c.Usual!.Value.Yaw);
        Assert.True(c.NeedsFreshLook);
    }

    [Fact]
    public void A_face_too_small_is_someone_else()
    {
        LookDecider c = Calibrated(size: 0.3);
        Check("a face under half his usual size is away", c.See(Face(0, 0, 0.1), 2000).Why == "a face too small to be him");
        Check("a face of 2/3 his usual size is him", c.See(Face(0, 0, 0.2), 2100).Verdict == Verdict.Looking);
    }

    [Fact]
    public void Turns_count_from_his_own_usual_pose()
    {
        LookDecider c = Started();
        int[] yaws = [8, 10, 12, 10, 10];
        for (int i = 0; i < 5; i++) c.See(Face(yaws[i]), 1300 + i * 100);
        Check("his usual pose is the median of looking frames (yaw 10)", c.Usual!.Value.Yaw == 10);
        Verdict V(double y, double p = 0) => c.See(Face(y, p), 3000).Verdict;
        Check("normal: 26 degrees from his pose is away", V(36) == Verdict.Away && V(-16) == Verdict.Away);
        Check("normal: 20 degrees is the between band", V(30) == Verdict.Between);
        Check("normal: 18 degrees is looking", V(28) == Verdict.Looking);
        Check("normal: pitch 21 is away (head tilted), 16 between, 15 looking", c.See(Face(10, 21), 3000).Why == "head tilted" && V(10, 16) == Verdict.Between && V(10, 15) == Verdict.Looking);
        c.Turn = "small";
        Check("small: 19 degrees is away", V(29) == Verdict.Away);
        Check("small: 14 is between, 13 looking", V(24) == Verdict.Between && V(23) == Verdict.Looking);
        c.Turn = "never";
        Check("never: a 90 degree turn is looking", V(100) == Verdict.Looking && V(10, 60) == Verdict.Looking);
        Check("never: no face is still away", c.See(NoFace, 3000).Verdict == Verdict.Away);
        LookDecider c2 = Calibrated(turn: "bogus");
        Check("an unknown turn setting acts as normal", c2.See(Face(26), 3000).Verdict == Verdict.Away && c2.See(Face(18), 3000).Verdict == Verdict.Looking);

        c = Calibrated(30);
        Check("his own turned pose is looking (relative, not to the camera axis)", c.See(Face(30), 2000).Verdict == Verdict.Looking);
        Check("facing the camera is then away (30 from his pose)", c.See(Face(0), 2100).Verdict == Verdict.Away);
        c = Calibrated(179);
        Check("a pose near +-180 wraps: -179 is looking", c.See(Face(-179), 2000).Verdict == Verdict.Looking);
    }

    [Fact]
    public void Turns_wait_until_the_usual_pose_is_known()
    {
        LookDecider c = Started();
        for (int i = 0; i < 3; i++) c.See(Face(0), 1300 + i * 100);
        Judged j = c.See(Face(80), 1700);
        Check("before minKeep (4) looking frames a turn does not count", j.Verdict == Verdict.Looking && j.Why.Contains("not calibrated"));
        Check("before calibration no face is still away", c.See(NoFace, 1800).Verdict == Verdict.Away);
        c.See(Face(0), 1900);
        Check("after minKeep a turn counts", c.See(Face(80), 2000).Verdict == Verdict.Away);
    }

    [Fact]
    public void Near_the_edge_nothing_starts_or_ends()
    {
        LookDecider c = Calibrated();
        Run(c, 2000, 2000, Face(40));
        var b = Run(c, 2250, 3000, Face(20));
        Check("between frames neither start nor end a streak (awaySince kept)", c.AwaySince == 2000 && b.First is null);
        Check("between frames do not cover", b.Wants.All(d => d.Want == Want.Nothing));
        c.See(Face(40), 3500);
        Check("an away frame after the band covers on the original clock", c.Tick(3500).Want == Want.Cover);
        c.CoverChanged(true, true);
        c.See(Face(20), 3750);
        Check("between while covered does not reveal", c.Tick(3750).Want == Want.Nothing);
        c.See(Face(5), 4000);
        Check("looking while covered reveals", c.Tick(4000).Want == Want.Reveal);
        c.CoverChanged(false, true);
        Run(c, 4250, 6000, Face(20));
        Check("between alone never starts a streak", c.AwaySince is null);
    }

    [Fact]
    public void Pausing_and_how_often_to_look()
    {
        LookDecider c = Started();
        Check("rate watching, idle: 3", c.Rate(2000) == 3);
        c.See(NoFace, 2000);
        Check("rate during an away streak: 4", c.Rate(2000) == 4);
        c.Input(2100);
        Check("rate while he types: 1", c.Rate(2200) == 1);
        Run(c, 5200, 7000, NoFace);
        c.CoverChanged(true, true);
        c.Input(7100);
        Check("rate while covered: 10 (even right after input)", c.Rate(7100) == 10);
        c.Pause("screen locked");
        Check("pause() while covered says reveal with the reason", c.Tick(7200) == new Wanted(Want.Reveal, "paused: screen locked"));
        Check("rate while paused: 0", c.Rate(7200) == 0);
        Check("a frame while paused is ignored", c.See(Face(), 7300).Verdict == Verdict.Ignored);
        c.CoverChanged(false, true);
        Check("paused and not covered: nothing to do, with the reason", c.Tick(7400) == new Wanted(Want.Nothing, "paused: screen locked"));
        c.Start(8000);
        Check("start after a pause warms up again", c.See(NoFace, 8500).Verdict == Verdict.Ignored && c.Paused == "");
    }

    [Fact]
    public void Due_says_when_the_blur_could_come_without_a_new_picture()
    {
        LookDecider c = Started();
        Assert.Null(c.DueIn(1000));
        c.See(NoFace, 2000);
        Assert.Equal(1500, c.DueIn(2000));
        c.Input(2200);
        Assert.Equal(2500, c.DueIn(2700));   // three seconds after the key, later than the delay
        c.See(Face(), 2800);
        Assert.Null(c.DueIn(2800));
    }
}
