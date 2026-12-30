using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Snap;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Snap;

// lane n-snap: the snap feature with the panel's window plugged in (SNAP-001, 008, 060..067, 074, 096, 098, 099, 109): who
// holds Win+Z, what reaches the window, and that nothing stays open unseen. A fake window and a fake sidecar; no real ones.
public class SnapSeatTests
{
    sealed class Seat : ISnapSeat
    {
        public bool Alive { get; set; } = true;
        public bool Focused { get; set; }
        public readonly List<SnapShow> Shows = new();
        public readonly List<int> Hides = new();
        public readonly List<SnapNotice> Notices = new();
        public readonly List<string> Clears = new();
        public SnapBox ToDip(SnapBox p) => p;
        public SnapBox? WorkOf(SnapBox d) => SnapBox.Xywh(0, 0, 1920, 1040);
        public bool Show(SnapShow s) { if (Alive) Shows.Add(s); return Alive; }
        public void Hide(int seq) => Hides.Add(seq);
        public bool Notice(SnapNotice n) { if (Alive) Notices.Add(n); return Alive; }
        public void Clear(string why) => Clears.Add(why);
    }

    const string Mon = "{\"id\":\"A\",\"bounds\":{\"x\":0,\"y\":0,\"w\":1920,\"h\":1080},\"work\":{\"x\":0,\"y\":0,\"w\":1920,\"h\":1040},\"dpi\":96,\"scale\":1,\"primary\":true}";
    const string Info = "{\"hwnd\":\"100\",\"exe\":\"paint.exe\",\"app\":\"Paint\",\"title\":\"a drawing\",\"pid\":7,\"resizable\":true," +
        "\"elevatedAboveMantle\":false,\"frame\":{\"x\":200,\"y\":100,\"w\":1200,\"h\":800},\"monitor\":" + Mon + "}";
    const string LeftHalf = "{\"ok\":true,\"hwnd\":\"100\",\"exe\":\"paint.exe\",\"app\":\"Paint\",\"title\":\"a drawing\",\"pid\":7,\"from\":\"normal\",\"to\":\"left\"," +
        "\"action\":\"snap\",\"fit\":true,\"monitor\":" + Mon + ",\"frame\":{\"x\":0,\"y\":0,\"w\":960,\"h\":1040},\"moves\":1,\"ms\":2," +
        "\"assist\":[{\"zone\":{\"name\":\"right\",\"grid\":[2,1],\"cell\":[1,0,1,1]},\"frame\":{\"x\":960,\"y\":0,\"w\":960,\"h\":1040}}]}";
    const string Windows = "[{\"hwnd\":\"100\",\"title\":\"a drawing\",\"exe\":\"paint.exe\"},{\"hwnd\":\"200\",\"title\":\"a letter\",\"exe\":\"write.exe\"}," +
        "{\"hwnd\":\"300\",\"title\":\"someone's window\",\"exe\":\"other.exe\"}]";

    static void T(Func<Rig, Seat, Task> body, bool test = false, bool lab = false) => HostLoop.Run(async (_, time) => {
        var r = new Rig(time, test);
        var seat = new Seat();
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        r.Platform.Answer("snap.monitors", "{\"monitors\":[" + Mon + "]}");
        r.Platform.Answer("snap.info", Info);
        r.Platform.Answer("snap.move", LeftHalf);
        r.Platform.Answer("snap.zone", LeftHalf.Replace("\"assist\":[", "\"none\":["));
        r.Platform.Answer("windows", Windows);
        r.Platform.Answer("focus", "{\"ok\":true}");
        var a = typeof(SnapFeature).GetCustomAttribute<FeatureAttribute>()!;
        r.Host.Load(new[] { FeatureDescriptor.Of(a, () => new SnapFeature(new SnapFeature.Host(seat, lab))) });
        await r.Host.Installed;
        await Settle(r, () => r.Hub.Current.Features.TryGetValue("snap", out var p) && p.Ok);
        await body(r, seat);
    });

    static async Task Settle(Rig r, Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++) { await Task.Yield(); r.Time.AdvanceMs(5); }
        Assert.True(done());
    }

    static void Press(Rig r, string chord) => r.Platform.Raise("chord", "{\"chord\":\"" + chord + "\"}");
    static ValueTask<CommandResult> Call(Rig r, string verb, JsonObject? args = null) => r.Bus.CallAsync("snap." + verb, args ?? new JsonObject());

    [Fact]
    public void Win_Z_is_held_only_while_there_is_a_window_to_answer_it_on_and_the_arrows_always() => T(async (r, seat) =>
    {
        Assert.Contains("Win+Z", r.Host.Wanted().Chords);
        await Call(r, "down", new JsonObject { ["reason"] = "the window did not open" });
        Assert.Equal(new[] { "Win+Down", "Win+Left", "Win+Right", "Win+Up" }, r.Host.Wanted().Chords.OrderBy(c => c, StringComparer.Ordinal));
        var p = r.Hub.Current.Features["snap"];
        Assert.True(p.Ok);
        Assert.True(r.Logged("Win+Z goes back to Windows: the window did not open"));
        Assert.False(r.Host.RouteChord("Win+Z", "a test").Delivered);
        Assert.Empty(seat.Shows);
        await Call(r, "ready");
        Assert.Contains("Win+Z", r.Host.Wanted().Chords);
    });

    // SNAP-100: the key was taken before the start-up check gave up; its answer is as good as the check's.
    [Theory]
    [InlineData("Win+Left", "snap.move")]
    [InlineData("Win+Z", "snap.info")]
    public void A_key_the_helper_answers_makes_a_waiting_feature_well_at_once(string chord, string verb) => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time, false);
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        r.Platform.Handle("snap.monitors", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer in 3000 ms"));
        r.Platform.Answer("snap.info", Info);
        r.Platform.Answer("snap.move", LeftHalf);
        r.Platform.Answer("windows", "[]");
        r.Platform.Answer("focus", "{\"ok\":true}");
        Action giveUp = r.Platform.Hold("snap.monitors"), answer = r.Platform.Hold(verb);
        var a = typeof(SnapFeature).GetCustomAttribute<FeatureAttribute>()!;
        r.Host.Load(new[] { FeatureDescriptor.Of(a, () => new SnapFeature(new SnapFeature.Host(new Seat()))) });
        await r.Host.Installed;
        Press(r, chord);
        await Settle(r, () => r.Platform.Calls.Any(c => c.Verb == verb));
        giveUp();
        await Settle(r, () => r.Hub.Current.Features.TryGetValue("snap", out var p) && !p.Ok && p.Reason == SnapCore.Busy);
        Assert.DoesNotContain(chord, r.Host.Wanted().Chords);
        answer();
        await Settle(r, () => r.Hub.Current.Features["snap"].Ok);
        Assert.Contains(chord, r.Host.Wanted().Chords);
        Assert.Single(r.Platform.Calls, c => c.Verb == "snap.monitors");
    });

    [Fact]
    public void On_the_live_shell_the_keys_line_says_which_key_is_Windows_own_and_why()
    {
        var keys = new[] { "Win+Left", "Win+Z" };
        var f = new FeatureFacts("Snap", true, true, "", keys, false, null, null, null) { ChordsAway = new Dictionary<string, string> { ["Win+Z"] = "the window did not open" } };
        var p = FeatureRules.Piece(f, new KeysView(false, true, null, null, new HashSet<string> { "Win+Left" }, null, false));
        Assert.True(p.Keys);
        Assert.Null(p.Broken);
        Assert.Equal("Win+Left: Mantle's; Win+Z: Windows' own for now (the window did not open)", p.KeysReason);
    }

    [Fact]
    public void Win_Z_draws_the_picker_and_Esc_takes_it_away_and_gives_the_keyboard_back() => T(async (r, seat) =>
    {
        Press(r, "Win+Z");
        await Settle(r, () => seat.Shows.Count == 1);
        SnapShow s = seat.Shows[0];
        Assert.Equal("picker", s.Mode);
        await Call(r, "dismiss", new JsonObject { ["seq"] = s.Seq, ["why"] = "esc" });
        Assert.Equal(new[] { s.Seq }, seat.Hides);
        Assert.Contains(r.Platform.Calls, c => c.Verb == "focus" && c.ArgsJson.Contains("\"100\"", StringComparison.Ordinal));
    });

    [Fact]
    public void A_click_away_does_not_ask_for_the_keyboard() => T(async (r, seat) =>
    {
        Press(r, "Win+Z");
        await Settle(r, () => seat.Shows.Count == 1);
        await Call(r, "dismiss", new JsonObject { ["seq"] = seat.Shows[0].Seq, ["why"] = "away" });
        Assert.Single(seat.Hides);
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb == "focus");
    });

    [Fact]
    public void A_picked_zone_moves_that_window_and_an_arrow_with_room_left_opens_Snap_Assist() => T(async (r, seat) =>
    {
        Press(r, "Win+Z");
        await Settle(r, () => seat.Shows.Count == 1);
        var got = await Call(r, "pick", new JsonObject { ["seq"] = seat.Shows[0].Seq, ["layout"] = "halves", ["zone"] = 0 });
        Assert.True(got.Ok);
        Assert.Contains(r.Platform.Calls, c => c.Verb == "snap.zone" && c.ArgsJson.Contains("\"hwnd\":\"100\"", StringComparison.Ordinal));

        Press(r, "Win+Left");
        await Settle(r, () => seat.Shows.Count == 2);
        SnapShow a = seat.Shows[1];
        Assert.Equal("assist", a.Mode);
        Assert.Equal(2, a.Payload["candidates"]!.AsArray().Count);
        var wrong = await Call(r, "pick", new JsonObject { ["seq"] = a.Seq, ["hwnd"] = "999" });
        Assert.False(wrong.Ok);
        Assert.Equal(SnapPanel.NotOffered, wrong.Error);
    });

    [Fact]
    public void A_notice_reaches_the_window_and_one_nobody_can_see_is_in_the_log() => T(async (r, seat) =>
    {
        r.Platform.Answer("snap.info", Info.Replace("\"resizable\":true", "\"resizable\":false"));
        Press(r, "Win+Z");
        await Settle(r, () => seat.Notices.Count == 1);
        Assert.Equal("Could not snap Paint", seat.Notices[0].Title);
        Assert.Empty(seat.Shows);
        seat.Alive = false;
        Press(r, "Win+Z");
        await Settle(r, () => r.Lines.Any(l => l.Contains("on no screen", StringComparison.Ordinal)));
    });

    [Fact]
    public void A_panel_the_window_cannot_draw_is_ended_and_Win_Z_goes_back_to_Windows() => T(async (r, seat) =>
    {
        seat.Alive = false;
        Press(r, "Win+Z");
        await Settle(r, () => !r.Host.Wanted().Chords.Contains("Win+Z"));
        Assert.Contains("Win+Left", r.Host.Wanted().Chords);
        Assert.Equal(new[] { 1 }, seat.Hides);
    });

    [Fact]
    public void Switched_off_with_the_picker_open_the_window_goes_and_the_chords_go_back() => T(async (r, seat) =>
    {
        Press(r, "Win+Z");
        await Settle(r, () => seat.Shows.Count == 1);
        r.Host.SetEnabled("snap", false, "a test");
        await Settle(r, () => seat.Clears.Count > 0);
        Assert.Single(seat.Hides);
        Assert.Empty(r.Host.Wanted().Chords);
        Press(r, "Win+Left");   // one already on its way when it was switched off
        for (int i = 0; i < 20; i++) { await Task.Yield(); r.Time.AdvanceMs(5); }
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb == "snap.move");
    });

    [Fact]
    public void An_arrow_with_the_picker_open_closes_it_and_moves_the_window_it_was_for() => T(async (r, seat) =>
    {
        Press(r, "Win+Z");
        await Settle(r, () => seat.Shows.Count == 1);
        Press(r, "Win+Left");
        await Settle(r, () => r.Platform.Calls.Any(c => c.Verb == "snap.move"));
        Assert.Contains(seat.Shows[0].Seq, seat.Hides);
        Assert.Contains("\"hwnd\":\"100\"", r.Platform.Calls.Single(c => c.Verb == "snap.move").ArgsJson, StringComparison.Ordinal);
    });

    [Fact]
    public void A_rest_with_the_picker_open_closes_it_and_gives_every_chord_back_until_the_wake() => T(async (r, seat) =>
    {
        Press(r, "Win+Z");
        await Settle(r, () => seat.Shows.Count == 1);
        await r.Host.RestAllAsync("a game");
        Assert.Single(seat.Hides);
        Assert.Empty(r.Host.Wanted().Chords);
        await r.Host.WakeAllAsync("the game ended");
        await Settle(r, () => r.Host.Wanted().Chords.Count() == 5);
    });

    [Fact]
    public void Without_the_keyboard_the_panel_is_told_what_its_foot_says() => T(async (r, seat) =>
    {
        Press(r, "Win+Z");
        await Settle(r, () => seat.Shows.Count == 1);
        var t = Call(r, "shown", new JsonObject { ["seq"] = seat.Shows[0].Seq, ["hwnd"] = "555" });
        Assert.Equal(SnapPanel.NoKeys, (await t).Result.GetProperty("text").GetString());
        Assert.Contains(r.Platform.Calls, c => c.Verb == "focus" && c.ArgsJson.Contains("\"555\"", StringComparison.Ordinal));
        seat.Focused = true;
        Assert.Equal(System.Text.Json.JsonValueKind.Null, (await Call(r, "shown", new JsonObject { ["seq"] = seat.Shows[0].Seq, ["hwnd"] = "555" })).Result.GetProperty("text").ValueKind);
    });

    [Fact]
    public void A_test_run_touches_no_window_unless_its_test_named_it_as_its_own() => T(async (r, seat) =>
    {
        await Call(r, "lab", new JsonObject { ["chord"] = "Win+Z" });
        Assert.Equal(SnapCore.TestTitle, seat.Notices.Single().Title);
        Assert.DoesNotContain(r.Platform.Calls, c => c.Verb is "snap.info" or "snap.move" or "windows");

        var mine = new JsonArray("100", "200");
        var got = await Call(r, "lab", new JsonObject { ["windows"] = mine, ["target"] = "100", ["chord"] = "Win+Left" });
        Assert.Equal("assist", got.Result.GetProperty("mode").GetString());
        Assert.Contains(r.Platform.Calls, c => c.Verb == "snap.move" && c.ArgsJson.Contains("\"hwnd\":\"100\"", StringComparison.Ordinal));
        Assert.Equal("200", (string?)seat.Shows.Single().Payload["candidates"]!.AsArray().Single()!["hwnd"]);   // never the third, which is not its own
    }, test: true, lab: true);

    [Fact]
    public void An_ordinary_test_run_has_no_such_command() => T(async (r, _) => Assert.False((await Call(r, "lab")).Ok), test: true);
}
