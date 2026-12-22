using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Switcher;
using Xunit;

namespace Mantle.Core.Tests.Features.Switcher;

// lane r9-switcher: the [Feature("switcher")] service (lib/switcher.js start, applyHook, onEvent, COMMANDS, the
// settings switches) on the feature host's test rig: a fake sidecar and a fake overlay, never the real ones.
// SWI-122, SWI-123 (the store half), SWI-127, SWI-137, SWI-140, SWI-144 and the hand-back with no surface.
public class SwitcherFeatureTests
{
    sealed class Overlay : ISwitcherOverlay
    {
        public readonly List<string> Calls = new();
        public bool Alive { get; set; } = true;
        /// The page-side half of the last message, and a drawing that fails.
        public readonly List<SwitcherOpenMsg> Opens = new();
        public string? Throws;
        public string? Place(int x, int y, int w, int h, bool show) { if (Throws == "place") throw new InvalidOperationException("no window"); Calls.Add(show ? "show" : "place"); return null; }
        public void Send(string name, object payload)
        {
            if (Throws == name) throw new InvalidOperationException("the canvas is gone");
            Calls.Add(name);
            if (payload is SwitcherOpenMsg m) Opens.Add(m);
        }
        public ThumbResult SyncThumbs(IReadOnlyList<PreviewBox> boxes, double dpr, int originX, int originY) { Calls.Add("thumbs"); return new(true, null, boxes.Count); }
        public void ClearThumbs(string why) => Calls.Add("clear");
        public double ScaleFor(PhysRect mon) => 1;
        public IReadOnlyList<PhysRect> Displays => new[] { new PhysRect(0, 0, 1920, 1080) };
        public PhysRect PrimaryMon => new(0, 0, 1920, 1080);
        public PhysRect PrimaryWork => new(0, 0, 1920, 1040);
    }

    // A failure carries the host's last log lines, so a cloud run (which keeps only the test message) says why.
    static void T(Func<Rig, Task> body, bool test = false) => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time, test);
        try { await body(r); }
        catch (Exception e) { throw new Xunit.Sdk.XunitException(e.Message + " || host log: " + string.Join(" / ", r.Lines.TakeLast(25))); }
    });

    static FeatureDescriptor D(SwitcherFeature.Host h) =>
        FeatureDescriptor.Of(typeof(SwitcherFeature).GetCustomAttribute<FeatureAttribute>()!, () => new SwitcherFeature(h));

    static async Task Settle(Rig r, Func<bool> done, int rounds = 200)
    {
        for (int i = 0; i < rounds && !done(); i++) { await Task.Yield(); r.Time.AdvanceMs(5); }
    }

    static IEnumerable<string> Asks(Rig r) =>
        r.Platform.Calls.Where(c => c.Verb == "hotkey" && c.ArgsJson.Contains("\"altTab\"", StringComparison.Ordinal)).Select(c => c.ArgsJson);

    static async Task<Mantle.Core.Commands.CommandResult> Call(Rig r, string verb, string args = "{}") =>
        await r.Bus.CallAsync("switcher." + verb, JsonNode.Parse(args) as JsonObject);

    // The overlay rigs come with a bar that opens Win+N / Win+A; the bare one has neither (the app today).
    static SwitcherFeature.Host H(Rig r, Overlay? o = null, Func<bool?>? alt = null)
    {
        var clock = new HostClock(r.Time);
        return new SwitcherFeature.Host(o, () => 4, alt, () => clock.NowMs, clock, OnWinKey: o is null ? null : _ => { });
    }

    static async Task Up(Rig r, SwitcherFeature.Host h)
    {
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"installed\":true,\"altTab\":true,\"winKeys\":true,\"tracking\":true,\"reason\":null}");
        r.Host.Load(new[] { D(h) });
        await r.Host.Installed;
        await Settle(r, () => Asks(r).Any());
    }

    [Fact]
    public void The_feature_is_switcher_on_by_default_rests_for_games_and_takes_no_host_chord()
    {
        var a = typeof(SwitcherFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal("switcher", a.Name);
        Assert.True(a.DefaultOn);
        Assert.True(a.Rest);
        Assert.Empty(a.Chords);                                  // Alt+Tab is the sidecar's own switch, not a host chord
        Assert.Empty(a.Observe);
    }

    [Fact]
    public void With_no_surface_and_no_bar_panels_Alt_Tab_and_Win_N_A_are_asked_back_for_Windows() => T(async r =>
    {
        await Up(r, H(r));
        Assert.Equal("{\"altTab\":false,\"winKeys\":false}", Asks(r).Last());
        var st = await Call(r, "status");
        Assert.True(st.Ok);
        Assert.Equal(SwitcherFeature.NoOverlay, st.Result.GetProperty("overlay").GetString());
        Assert.Equal(SwitcherFeature.NoOverlay, st.Result.GetProperty("page").GetProperty("reason").GetString());
        // The page cannot say ready for a window that does not exist.
        await Call(r, "ready");
        await Settle(r, () => false);
        Assert.DoesNotContain("{\"altTab\":true,\"winKeys\":true}", Asks(r));
    });

    [Fact]
    public void A_ready_page_takes_Alt_Tab_and_turning_the_feature_off_hands_both_keys_back() => T(async r =>
    {
        var o = new Overlay();
        await Up(r, H(r, o));
        Assert.Equal("{\"altTab\":false,\"winKeys\":true}", Asks(r).Last());   // page not ready yet
        await Call(r, "ready");
        await Settle(r, () => Asks(r).Last() == "{\"altTab\":true,\"winKeys\":true}");
        Assert.Equal("{\"altTab\":true,\"winKeys\":true}", Asks(r).Last());
        Assert.True(r.Host.TrySetEnabled("switcher", false, "the tray menu").Ok);
        await Settle(r, () => Asks(r).Last() == "{\"altTab\":false,\"winKeys\":false}");
        Assert.Equal("{\"altTab\":false,\"winKeys\":false}", Asks(r).Last());
    });

    [Fact]
    public void A_page_that_went_down_ends_the_session_and_hands_Alt_Tab_back() => T(async r =>
    {
        var o = new Overlay();
        await Up(r, H(r, o));
        await Call(r, "ready");
        await Settle(r, () => Asks(r).Last() == "{\"altTab\":true,\"winKeys\":true}");
        r.Platform.Raise("switcher", "{\"op\":\"open\",\"seq\":5,\"sel\":0,\"list\":[{\"hwnd\":11,\"title\":\"a\"}]}");
        await Settle(r, () => o.Calls.Contains("switcher.session"));
        await Call(r, "down", "{\"reason\":\"the switcher page stopped responding\"}");
        await Settle(r, () => Asks(r).Last() == "{\"altTab\":false,\"winKeys\":true}");
        Assert.Equal("{\"altTab\":false,\"winKeys\":true}", Asks(r).Last());
        Assert.Contains("clear", o.Calls);
        var st = await Call(r, "status");
        Assert.True(st.Result.GetProperty("page").GetProperty("failed").GetBoolean());
    });

    [Fact]
    public void Settings_refuse_an_empty_patch_and_a_change_is_stored_and_asked_for() => T(async r =>
    {
        var o = new Overlay();
        await Up(r, H(r, o));
        await Call(r, "ready");
        var bad = await Call(r, "set", "{\"altTab\":\"no\"}");
        Assert.False(bad.Result.GetProperty("ok").GetBoolean());
        Assert.Equal(SwitcherFeature.EmptyPatch, bad.Result.GetProperty("reason").GetString());
        var off = await Call(r, "set", "{\"altTab\":false}");
        Assert.True(off.Result.GetProperty("ok").GetBoolean());
        Assert.False(off.Result.GetProperty("altTab").GetBoolean());
        Assert.Equal("false", r.Stores.Get("features\\switcher.json").Snapshot().GetProperty("altTab").GetRawText());
        await Settle(r, () => Asks(r).Last() == "{\"altTab\":false,\"winKeys\":true}");
        Assert.Equal("{\"altTab\":false,\"winKeys\":true}", Asks(r).Last());
        Assert.True(r.Logged("Mantle's Alt+Tab off"));
        var same = await Call(r, "set", "{\"altTab\":false}");
        Assert.True(same.Result.GetProperty("ok").GetBoolean());
    });

    [Fact]
    public void A_saved_switch_that_is_not_true_or_false_reads_as_on_with_a_stated_reason()
    {
        var s = new MemoryStore("features\\switcher.json");
        s.SetAsync("altTab", JsonValue.Create("off")).AsTask().Wait();
        s.SetAsync("winKeys", JsonValue.Create(false)).AsTask().Wait();
        var (settings, note) = SwitcherFeature.ReadSettings(s);
        Assert.Equal(new SwitcherSettings(true, false), settings);
        Assert.Equal("the saved altTab was not true or false, so it is at the default (on)", note);
        var p = SwitcherFeature.Patch(JsonDocument.Parse("{\"altTab\":true,\"winKeys\":1}").RootElement);
        Assert.True(p.AltTab);
        Assert.Null(p.WinKeys);
        Assert.Null(p.Error);
        Assert.Equal(SwitcherFeature.EmptyPatch, SwitcherFeature.Patch(JsonDocument.Parse("{}").RootElement).Error);
    }

    [Fact]
    public void A_sidecar_session_is_drawn_and_the_stuck_overlay_guard_takes_it_down_when_the_sidecar_goes_quiet() => T(async r =>
    {
        var o = new Overlay();
        bool alt = true;
        await Up(r, H(r, o, () => alt));
        await Call(r, "ready");
        await Settle(r, () => Asks(r).Last() == "{\"altTab\":true,\"winKeys\":true}");
        r.Platform.Raise("switcher", "{\"op\":\"open\",\"seq\":3,\"sel\":1,\"ms\":200,\"list\":[{\"hwnd\":11,\"title\":\"a\"},{\"hwnd\":12,\"title\":\"b\"}]}");
        await Settle(r, () => o.Calls.Contains("switcher.session"));
        Assert.Contains("switcher.session", o.Calls);
        var st = await Call(r, "status");
        var win = SwitcherLayout.Layout(2, 1920, 1080);
        var painted = await Call(r, "painted", $"{{\"seq\":3,\"vw\":{win.W},\"vh\":{win.H},\"dpr\":1,\"boxes\":[{{\"hwnd\":\"11\",\"x\":1,\"y\":1,\"w\":50,\"h\":30}}]}}");
        Assert.True(painted.Ok);
        Assert.Equal(1, painted.Result.GetProperty("thumbs").GetInt32());
        await Settle(r, () => o.Calls.Contains("show"));
        Assert.Contains("show", o.Calls);
        Assert.Equal(3, st.Result.GetProperty("session").GetProperty("seq").GetInt32());
        // The sidecar never says commit or cancel; Alt goes up.
        alt = false;
        await Settle(r, () => o.Calls.Contains("clear"), rounds: 600);
        Assert.True(r.Logged("Alt has been up for 600 ms and the sidecar never said this Alt+Tab ended"));
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb == "hotkey" && c.ArgsJson.Contains("\"pick\"", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Lines, l => l.Contains("\"a\"", StringComparison.Ordinal));
    });

    [Fact]
    public void A_game_rest_asks_Alt_Tab_and_Win_N_A_back_through_the_hand_back() => T(async r =>
    {
        var o = new Overlay();
        await Up(r, H(r, o) with { HandBack = a => r.Platform.CallAsync("hotkey", a) });
        await Call(r, "ready");
        await Settle(r, () => Asks(r).Last() == "{\"altTab\":true,\"winKeys\":true}");
        await r.Host.RestAllAsync("VALORANT runs");
        await Settle(r, () => Asks(r).Last() == "{\"altTab\":false,\"winKeys\":false}");
        Assert.Equal("{\"altTab\":false,\"winKeys\":false}", Asks(r).Last());
    });

    [Fact]
    public void Quitting_ends_the_session_clears_previews_and_asks_Alt_Tab_back() => T(async r =>
    {
        var o = new Overlay();
        await Up(r, H(r, o) with { HandBack = a => r.Platform.CallAsync("hotkey", a) });
        await Call(r, "ready");
        r.Platform.Raise("switcher", "{\"op\":\"open\",\"seq\":4,\"sel\":0,\"list\":[{\"hwnd\":11,\"title\":\"a\"}]}");
        await r.Host.StopAllAsync("Mantle is quitting");
        Assert.Contains("clear", o.Calls);
        Assert.Contains("switcher.end", o.Calls);
        Assert.Equal("{\"altTab\":false,\"winKeys\":false}", Asks(r).Last());
    });

    /* ---- Alt+Tab is Mantle's only while the window really draws, and Windows' own again by itself on every way it can stop ---- */

    const string Mine = "{\"altTab\":true,\"winKeys\":true}", Back = "{\"altTab\":false,\"winKeys\":true}";
    const string OpenTwo = "{\"op\":\"open\",\"seq\":SEQ,\"sel\":1,\"ms\":1,\"list\":[{\"hwnd\":11,\"title\":\"a\"},{\"hwnd\":12,\"title\":\"b\"}]}";

    static SwitcherFeature.Host P(Rig r, Overlay o) => H(r, o, () => true) with { Proof = true };

    /// What the page answers once it has really drawn the last Alt+Tab it was sent.
    static Task<Mantle.Core.Commands.CommandResult> Draw(Rig r, Overlay o)
    {
        var m = o.Opens.Last();
        return Call(r, "painted", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{{\"seq\":{m.Seq},\"vw\":{m.WinW},\"vh\":{m.WinH},\"dpr\":1,\"boxes\":[]}}"));
    }

    /// Alt+Tab is Mantle's: the window is up and its drawing check has drawn.
    static async Task Taken(Rig r, Overlay o, SwitcherFeature.Host? h = null)
    {
        await Up(r, h ?? P(r, o));
        await Settle(r, () => o.Opens.Count > 0);
        await Draw(r, o);
        await Settle(r, () => Asks(r).Last() == Mine);
        Assert.Equal(Mine, Asks(r).Last());
    }

    static async Task HandedBack(Rig r, string why, int rounds = 200)
    {
        await Settle(r, () => Asks(r).Last() == Back, rounds);
        Assert.Equal(Back, Asks(r).Last());
        var st = await Call(r, "status");
        Assert.False(st.Result.GetProperty("page").GetProperty("ready").GetBoolean());
        Assert.Contains(why, st.Result.GetProperty("page").GetProperty("reason").GetString());
    }

    [Fact]
    public void Alt_Tab_is_not_taken_until_the_window_has_really_drawn() => T(async r =>
    {
        var o = new Overlay { Alive = false };
        await Up(r, P(r, o));
        o.Alive = true;
        await Call(r, "ready");
        await Settle(r, () => o.Opens.Count > 0);
        await Settle(r, () => false, 40);
        Assert.DoesNotContain(Mine, Asks(r));                    // loaded, asked to draw, has not drawn
        var m = Assert.Single(o.Opens);
        Assert.All(m.List, it => Assert.Empty(SwitcherWords.CleanBoxes(new PreviewBox?[] { new(it.Hwnd, 1, 1, 50, 50) }, new[] { it.Hwnd })));   // made up: DWM is asked for nothing
        await Draw(r, o);
        await Settle(r, () => Asks(r).Last() == Mine);
        Assert.Equal(Mine, Asks(r).Last());
        Assert.DoesNotContain("show", o.Calls);                  // the check never comes on screen
        Assert.True(r.Logged("the switcher window draws"));
    });

    [Fact]
    public void A_window_that_never_draws_never_gets_Alt_Tab_and_is_tried_again() => T(async r =>
    {
        var o = new Overlay();
        await Up(r, P(r, o));
        await Settle(r, () => r.Logged("did not draw within 3 s"), 1000);
        Assert.True(r.Logged("Alt+Tab goes back to Windows' own: the switcher window did not draw within 3 s"));
        Assert.DoesNotContain(Mine, Asks(r));
        Assert.Contains("switcher.end", o.Calls);
        await Settle(r, () => o.Opens.Count == 2, 3000);         // 10 s on
        Assert.Equal(2, o.Opens.Count);
        await Draw(r, o);
        await Settle(r, () => Asks(r).Last() == Mine);
        Assert.Equal(Mine, Asks(r).Last());
    });

    [Fact]
    public void An_Alt_Tab_that_is_never_painted_gives_Alt_Tab_back_when_Alt_is_let_go_and_not_before() => T(async r =>
    {
        var o = new Overlay();
        await Taken(r, o);
        r.Platform.Raise("switcher", OpenTwo.Replace("SEQ", "7"));
        await Settle(r, () => r.Logged("did not draw an Alt+Tab within 1.5 s"), 600);
        Assert.True(r.Logged("did not draw an Alt+Tab within 1.5 s"));
        await Settle(r, () => false, 20);
        Assert.Equal(Mine, Asks(r).Last());                      // Alt is still held: the sidecar is the one that switches this
        r.Platform.Raise("switcher", "{\"op\":\"commit\",\"seq\":7,\"via\":\"alt\"}");
        await HandedBack(r, "did not draw an Alt+Tab");
        int before = o.Opens.Count;
        await Settle(r, () => o.Opens.Count > before, 1000);     // and it is checked again, and taken again once it draws
        await Draw(r, o);
        await Settle(r, () => Asks(r).Last() == Mine);
        Assert.Equal(Mine, Asks(r).Last());
    });

    [Fact]
    public void An_Alt_Tab_let_go_before_it_was_judged_is_checked_again_and_a_quick_tap_is_not() => T(async r =>
    {
        var o = new Overlay();
        await Taken(r, o);
        r.Platform.Raise("switcher", OpenTwo.Replace("SEQ", "7"));
        r.Platform.Raise("switcher", "{\"op\":\"commit\",\"seq\":7,\"via\":\"alt\"}");
        await Settle(r, () => false, 600);
        Assert.Equal(2, o.Opens.Count);                          // the start's check and the tap itself
        r.Platform.Raise("switcher", OpenTwo.Replace("SEQ", "8"));
        await Settle(r, () => false, 160);
        r.Platform.Raise("switcher", "{\"op\":\"commit\",\"seq\":8,\"via\":\"alt\"}");
        await Settle(r, () => o.Opens.Count == 4, 600);
        Assert.Equal(4, o.Opens.Count);                          // 800 ms and nothing drawn: checked
        Assert.Equal(Mine, Asks(r).Last());                      // and still Mantle's until the check fails
        await HandedBack(r, "did not draw within 3 s", 1000);
    });

    [Fact]
    public void A_window_that_fails_gives_Alt_Tab_back_at_once() => T(async r =>
    {
        var o = new Overlay();
        await Taken(r, o);
        await Call(r, "down", "{\"reason\":\"the switcher window failed\"}");
        await HandedBack(r, "the switcher window failed");
        Assert.True(r.Logged("Alt+Tab goes back to Windows' own: the switcher window failed"));
        await Settle(r, () => false, 3000);
        Assert.Single(o.Opens);                                  // nothing is drawn on a window that said it is gone
    });

    [Fact]
    public void A_window_that_closed_without_a_word_gives_Alt_Tab_back_at_the_next_Alt_Tab() => T(async r =>
    {
        var o = new Overlay();
        await Taken(r, o);
        o.Alive = false;
        r.Platform.Raise("switcher", OpenTwo.Replace("SEQ", "7"));
        r.Platform.Raise("switcher", "{\"op\":\"commit\",\"seq\":7,\"via\":\"alt\"}");
        await HandedBack(r, "there is no switcher window");
    });

    [Theory]
    [InlineData("switcher.session")]
    [InlineData("switcher.end")]
    [InlineData("place")]
    public void Drawing_that_throws_gives_Alt_Tab_back_when_that_Alt_Tab_ends(string where) => T(async r =>
    {
        var o = new Overlay();
        await Taken(r, o);
        o.Throws = where;
        r.Platform.Raise("switcher", OpenTwo.Replace("SEQ", "7"));
        r.Platform.Raise("switcher", "{\"op\":\"commit\",\"seq\":7,\"via\":\"alt\"}");
        await HandedBack(r, "drawing the switcher failed");
    });

    [Fact]
    public void A_rest_gives_both_back_in_the_middle_of_an_Alt_Tab_and_the_wake_checks_the_window_first() => T(async r =>
    {
        var o = new Overlay();
        await Taken(r, o, P(r, o) with { HandBack = a => r.Platform.CallAsync("hotkey", a) });
        r.Platform.Raise("switcher", OpenTwo.Replace("SEQ", "7"));
        await r.Host.RestAllAsync("VALORANT runs");
        await Settle(r, () => Asks(r).Last() == "{\"altTab\":false,\"winKeys\":false}");
        Assert.Equal("{\"altTab\":false,\"winKeys\":false}", Asks(r).Last());
        Assert.Contains("switcher.end", o.Calls);
        int n = o.Opens.Count;
        await Settle(r, () => false, 3000);
        Assert.Equal(n, o.Opens.Count);                          // nothing is drawn or checked while a game runs
    });

    [Fact]
    public void A_test_run_never_asks_for_the_keyboard_and_only_a_visible_one_may_draw_on_screen() 
    {
        foreach (bool visible in new[] { false, true })
            T(async r =>
            {
                var o = new Overlay();
                r.Platform.Start();
                r.Platform.Answer("hotkey", "{\"installed\":false}");
                r.Host.Load(new[] { D(P(r, o) with { ShowInTest = visible }) });
                await r.Host.Installed;
                await Settle(r, () => o.Opens.Count > 0);
                await Draw(r, o);
                r.Platform.Raise("switcher", OpenTwo.Replace("SEQ", "7"));
                if (visible) await Draw(r, o);
                await Settle(r, () => false, 60);
                Assert.Equal(visible, o.Calls.Contains("show"));
                Assert.DoesNotContain(Asks(r), a => a.Contains("true", StringComparison.Ordinal));
                var lab = await Call(r, "lab", "{\"events\":[]}");
                Assert.Equal(visible, lab.Ok);
            }, test: true);
    }

    [Fact]
    public void The_parked_window_is_sized_once_after_the_window_list_changes_and_nothing_ticks_in_between() => T(async r =>
    {
        var o = new Overlay();
        await Taken(r, o, P(r, o) with { WindowCount = null });
        await Settle(r, () => false, 200);
        int n = o.Calls.Count;
        await Settle(r, () => false, 1000);
        Assert.Equal(n, o.Calls.Count);
        r.Platform.Raise("windows", "{\"list\":[{\"hwnd\":1},{\"hwnd\":2},{\"hwnd\":3}]}");
        await Settle(r, () => false, 200);
        Assert.Equal(n + 1, o.Calls.Count);
        Assert.Equal("place", o.Calls.Last());
        r.Platform.Raise("windows", "{\"list\":[{\"hwnd\":1},{\"hwnd\":2},{\"hwnd\":4}]}");
        await Settle(r, () => false, 200);
        Assert.Equal(n + 1, o.Calls.Count);                      // as many windows: the same size
    });
}
