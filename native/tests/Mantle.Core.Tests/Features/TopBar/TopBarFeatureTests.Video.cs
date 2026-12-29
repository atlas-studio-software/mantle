using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

// Step aside for a video or another full-screen window, the peek that cannot work, and the meters' push gate, all with
// made-up windows, media sessions and samples.
public sealed partial class TopBarFeatureTests
{
    static async Task Front(Rig r, string hwnd, string exe, bool full, string? desc = null, string? game = null, string kind = "focus")
    {
        var o = new JsonObject { ["kind"] = kind, ["hwnd"] = hwnd, ["exe"] = @"C:\x\" + exe, ["desc"] = desc ?? "Sample " + hwnd, ["fullscreen"] = full };
        if (game != null) o["game"] = JsonNode.Parse(game);
        r.Platform.Raise("topbar", o.ToJsonString());
        await Tick(r, 100);
    }
    static JsonObject Media(params (string Id, bool Playing)[] s) => new()
    {
        ["ok"] = true, ["reason"] = null,
        ["sessions"] = new JsonArray(s.Select(x => (JsonNode?)new JsonObject { ["aumid"] = x.Id, ["playing"] = x.Playing, ["status"] = x.Playing ? "playing" : "paused" }).ToArray()),
    };
    static JsonElement State(Rig r) => (JsonElement)r.Events.ReplayValue("topbar.state")!;
    static async Task<JsonElement> StatusOf(Rig r) => (await r.Bus.CallAsync("topbar.status", new JsonObject())).Result;

    [Fact]
    public void A_full_screen_video_steps_aside_keeps_the_strip_and_latches_until_it_leaves_full_screen_TOP_276_277_288() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        f.OnMedia(Media(("Chrome", true), ("Sample.Music_abcdefghijklm!App", true)));
        await Front(r, "20", "chrome.exe", full: false, desc: "Sample Browser");
        Assert.False(f.StepAside);   // a windowed browser playing leaves the bar where it is
        int rel = Calls(r, "topbar.release"), res = Calls(r, "topbar.reserve");

        await Front(r, "20", "chrome.exe", full: true, kind: "geometry");
        Assert.Equal("video", f.Kind);
        Assert.False(Vis(r)[^1].Show);
        Assert.True(r.Logged("stepped aside (app id): a full-screen window is playing video (matched by browser); the top bar stepped aside until it leaves full screen"), string.Join("\n", r.Lines));
        Assert.Equal("Sample Browser is playing video full screen; the top bar stepped aside until it leaves full screen", State(r).GetProperty("signal").GetString());
        Assert.Equal(("Sample Browser", "browser"), (State(r).GetProperty("video").GetProperty("app").GetString(), State(r).GetProperty("video").GetProperty("how").GetString()));
        Assert.Contains(r.Platform.Calls, c => c.Verb == "topbar.stats" && c.ArgsJson.Contains("false"));

        // paused, or its session gone: no flicker
        int shows = Vis(r).Length;
        f.OnMedia(Media(("Chrome", false)));
        await Tick(r, 100);
        f.OnMedia(Media());
        await Front(r, "20", "chrome.exe", full: true, desc: "Sample Browser");
        Assert.Equal("video", f.Kind);
        Assert.Equal(shows, Vis(r).Length);

        await Front(r, "20", "chrome.exe", full: false, kind: "geometry");
        Assert.False(f.StepAside);
        Assert.Null(f.Video);
        Assert.True(Vis(r)[^1].Show);
        Assert.True(r.Logged("back (geometry): the video left full screen"), string.Join("\n", r.Lines));
        Assert.Equal(JsonValueKind.Null, State(r).GetProperty("video").ValueKind);
        // the strip was never let go or asked for again
        Assert.Equal((rel, res), (Calls(r, "topbar.release"), Calls(r, "topbar.reserve")));
        Assert.True(f.Reserve.Reserved);
        Assert.DoesNotContain(r.Lines, l => l.Contains("Sample Browser"));
    }, test: false);

    [Fact]
    public void Mantle_Players_full_screen_picture_has_the_screen_to_itself_until_it_ends_or_another_app_comes_in_front() => T(async (r, s) =>
    {
        async Task Own() { r.Platform.Raise("topbar", """{"kind":"focus","hwnd":"40","exe":"C:\\x\\mantle.exe","desc":"Mantle","self":true,"fullscreen":true}"""); await Tick(r, 100); }
        var f = await Up(r, s);
        await Front(r, "41", "sample.exe", full: false);
        int rel = Calls(r, "topbar.release");
        await Own();
        Assert.False(f.StepAside);                      // a window of Mantle's in front moves nothing by itself
        TopBarFeature.PlayerFull(true); await Tick(r, 100);
        Assert.Equal("video", f.Kind);
        Assert.False(Vis(r)[^1].Show);
        Assert.True(r.Logged("stepped aside (Mantle Player): a full-screen window is playing video (matched by its own word); the top bar stepped aside until it leaves full screen"), string.Join("\n", r.Lines));

        await Front(r, "41", "sample.exe", full: false);
        Assert.False(f.StepAside);
        Assert.True(Vis(r)[^1].Show);
        Assert.True(r.Logged("back (focus): the video lost the foreground"), string.Join("\n", r.Lines));
        await Own();
        Assert.Equal("video", f.Kind);                  // back to the picture, which is still full screen

        TopBarFeature.PlayerFull(false); await Tick(r, 100);
        Assert.False(f.StepAside);
        Assert.True(r.Logged("back (Mantle Player): the video left full screen"), string.Join("\n", r.Lines));
        Assert.Equal(rel, Calls(r, "topbar.release"));  // the strip was never let go
    }, test: false);

    [Fact]
    public void Another_window_in_front_ends_the_video_and_a_new_full_screen_one_is_still_aside_for_a_new_reason_TOP_263_276() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        await Front(r, "21", "vlc.exe", full: true, desc: "Sample Player");
        Assert.Equal("video", f.Kind);
        int pubs = r.Events.Published.Count(p => p.Name == "topbar.state");
        await Front(r, "22", "sample.exe", full: true, desc: "Sample Viewer");
        Assert.Equal("full", f.Kind);
        Assert.True(r.Logged("still stepped aside (app id): a full-screen window has the screen; the top bar stepped aside until it leaves full screen"), string.Join("\n", r.Lines));
        Assert.True(r.Events.Published.Count(p => p.Name == "topbar.state") > pubs);
        Assert.Equal("Sample Viewer", State(r).GetProperty("full").GetProperty("app").GetString());
        await Front(r, "23", "sample.exe", full: false);
        Assert.False(f.StepAside);
        Assert.True(r.Logged("back (focus): the full-screen window lost the foreground"));
        Assert.DoesNotContain(r.Lines, l => l.Contains("Sample Player") || l.Contains("Sample Viewer"));
    });

    [Fact]
    public void Music_elsewhere_is_no_video_and_a_session_that_starts_later_is_TOP_275_279() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        f.OnMedia(Media(("Sample.Music_abcdefghijklm!App", true)));
        await Front(r, "24", "chrome.exe", full: true);
        Assert.Equal("full", f.Kind);
        f.OnMedia(Media(("Sample.Music_abcdefghijklm!App", true), ("Chrome", true)));
        await Tick(r, 100);
        Assert.Equal("video", f.Kind);
    });

    [Fact]
    public void The_media_sessions_come_from_the_one_media_service_and_a_missing_one_is_said_once_TOP_279() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        Assert.Equal("this Mantle hands features no media sessions", (await StatusOf(r)).GetProperty("media").GetProperty("reason").GetString());
        Action<JsonObject>? push = null; bool off = false;
        f.UseMedia(() => Media(("Chrome", true)), fn => { push = fn; return new Gone(() => off = true); });
        var st = await StatusOf(r);
        Assert.True(st.GetProperty("media").GetProperty("ok").GetBoolean());
        Assert.Equal("Chrome", st.GetProperty("media").GetProperty("playing")[0].GetString());
        var bad = new JsonObject { ["ok"] = false, ["reason"] = "Windows refused" };
        push!(bad); push(bad);
        Assert.Single(r.Lines, l => l.Contains("media sessions unavailable (Windows refused); full-screen video is recognised by known players only"));
        await Front(r, "25", "vlc.exe", full: true);
        Assert.Equal("video", f.Kind);   // a known player still counts
        await r.Host.StopAllAsync("test over");
        Assert.True(off);
    });
    sealed class Gone(Action fn) : IDisposable { public void Dispose() => fn(); }

    [Fact]
    public void A_full_screen_windows_app_id_is_asked_once_and_the_cover_note_waits_for_it_TOP_278() => T(async (r, s) =>
    {
        var f = await Up(r, s, before: x => x.Platform.Answer("jumplist.shortcut", "{\"appid\":\"Sample.Web_abc!Main\"}"));
        await r.Bus.CallAsync("topbar.overGames", new JsonObject { ["on"] = true });
        f.OnMedia(Media(("sample.web_abc!main", true)));
        // the sidecar calls it a game, and the bar may stay over games: the cover note would be wrong for a moment
        await Front(r, "26", "samplehost.exe", full: true, game: "{\"stepAside\":true,\"signal\":\"x\"}");
        Assert.Equal("app id", f.Video!.How);
        Assert.Equal("video", f.Kind);
        Assert.DoesNotContain(r.Lines, l => l.Contains("stays over its top 28 DIP"));
        await Front(r, "27", "sample.exe", full: false);
        await Front(r, "26", "samplehost.exe", full: true);
        Assert.Equal("video", f.Kind);
        Assert.Equal(1, Calls(r, "jumplist.shortcut"));
    });

    [Fact]
    public void An_app_id_Windows_will_not_say_leaves_the_exe_name_and_is_logged_TOP_278() => T(async (r, s) =>
    {
        var f = await Up(r, s, before: x => x.Platform.Handle("jumplist.shortcut", _ => No("timed out")));
        await Front(r, "28", "sample.exe", full: true);
        Assert.True(r.Logged("could not ask Windows which app the full-screen window 28 is (timed out); its video is matched by exe name only"), string.Join("\n", r.Lines));
        Assert.Equal("full", f.Kind);
        f.OnMedia(Media(("sample.exe", true)));
        await Tick(r, 100);
        Assert.Equal("video", f.Kind);
    });

    [Fact]
    public void An_app_id_question_that_throws_or_never_ends_is_given_up_and_said_so_TOP_278() => T(async (r, s) =>
    {
        var f = await Up(r, s, before: x => x.Platform.Handle("jumplist.shortcut", _ => throw new InvalidOperationException("the helper is gone")));
        await Front(r, "33", "sample.exe", full: true);
        Assert.True(r.Logged("could not ask Windows which app the full-screen window 33 is (something went wrong in Mantle: try again in a moment); its video is matched by exe name only"), string.Join("\n", r.Lines));
        Assert.False(r.Logged("the helper is gone"), string.Join("\n", r.Lines));   // the raw text stays out of the log
        await Front(r, "33", "sample.exe", full: false);

        r.Platform.Answer("jumplist.shortcut", "{\"appid\":\"Late.App!Main\"}");
        var answer = r.Platform.Hold("jumplist.shortcut");
        await Front(r, "34", "sample.exe", full: true);
        Assert.False(r.Logged("full-screen window 34"));
        await Tick(r, 5200);
        Assert.True(r.Logged("could not ask Windows which app the full-screen window 34 is (no answer in 5 s); its video is matched by exe name only"), string.Join("\n", r.Lines));
        f.OnMedia(Media(("sample.exe", true)));
        await Tick(r, 100);
        Assert.Equal("video", f.Kind);   // by its exe name

        // the answer that comes after all changes nothing, and the next window is asked about
        answer();
        await Tick(r, 100);
        Assert.Equal("video", f.Kind);
        await Front(r, "34", "sample.exe", full: false);
        int asked = Calls(r, "jumplist.shortcut");
        await Front(r, "35", "other.exe", full: true);
        Assert.Equal(asked + 1, Calls(r, "jumplist.shortcut"));
    });

    [Fact]
    public void Hidden_by_hand_wins_over_a_video_a_full_screen_window_and_over_games_TOP_284_285() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        r.Host.FireChord("Win+Alt+T");
        await Tick(r, 100);
        const string words = "hidden by hand: Win+Alt+T or \"Show top bar\" in quick settings brings it back";
        Assert.Equal(words, State(r).GetProperty("signal").GetString());
        await Front(r, "30", "vlc.exe", full: true);
        Assert.Equal(("hidden", words), (f.Kind, State(r).GetProperty("signal").GetString()));
        await Front(r, "31", "sample.exe", full: true);
        Assert.Equal("hidden", f.Kind);
        await Front(r, "32", "sample.exe", full: false);
        Assert.Equal("hidden", f.Kind);
        await r.Bus.CallAsync("topbar.overGames", new JsonObject { ["on"] = true });
        await Tick(r, 100);
        Assert.Equal("hidden", f.Kind);
        Assert.False(Vis(r)[^1].Show);
        // shown by hand while a video has the screen: aside for the video now
        await Front(r, "30", "vlc.exe", full: true);
        r.Host.FireChord("Win+Alt+T");
        await Tick(r, 100);
        Assert.Equal("video", f.Kind);
        Assert.False(Vis(r)[^1].Show);
    });

    [Fact]
    public void A_game_verdict_steps_aside_none_never_does_and_over_a_game_it_says_so_once_TOP_264() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        await Front(r, "40", "sample.exe", full: false, game: "{\"stepAside\":true,\"signal\":\"a full-screen game\"}");
        Assert.Equal("game", f.Kind);
        await Front(r, "40", "sample.exe", full: false);   // an old sidecar: no verdict
        Assert.False(f.StepAside);
        await r.Bus.CallAsync("topbar.overGames", new JsonObject { ["on"] = true });
        await Front(r, "41", "sample.exe", full: true, desc: "Sample Game", game: "{\"stepAside\":true,\"signal\":\"a full-screen game\"}");
        await Front(r, "41", "sample.exe", full: true, desc: "Sample Game", game: "{\"stepAside\":true,\"signal\":\"a full-screen game\"}");
        Assert.False(f.StepAside);
        Assert.Single(r.Lines, l => l.Contains("the top bar stays over its top 28 DIP"));
        Assert.DoesNotContain(r.Lines, l => l.Contains("Sample Game"));
        var cover = (await StatusOf(r)).GetProperty("cover");
        Assert.Equal(("Sample Game", 28), (cover.GetProperty("app").GetString(), cover.GetProperty("coveredDip").GetInt32()));
        await Front(r, "42", "sample.exe", full: false);
        Assert.Equal(JsonValueKind.Null, (await StatusOf(r)).GetProperty("cover").ValueKind);
    });

    [Fact]
    public void The_edge_is_watched_only_while_hidden_and_a_game_or_the_switch_ends_it_TOP_289_305() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        Assert.False(f.PeekWatching);
        r.Host.FireChord("Win+Alt+T");
        await Tick(r, 100);
        Assert.True(f.PeekWatching);
        await r.Bus.CallAsync("topbar.testPeek", new JsonObject { ["x"] = 700, ["y"] = 400 });
        await Tick(r, 200);
        await r.Bus.CallAsync("topbar.testPeek", new JsonObject { ["x"] = 700, ["y"] = 0 });
        await Tick(r, 700);
        Assert.True(f.PeekShown);
        r.Host.SetEnabled("topbar", false, "the tray");
        await Tick(r, 100);
        Assert.False(f.PeekWatching);
        Assert.False(f.PeekShown);
        Assert.True(r.Logged("peek: stopped watching the top edge: the top bar was switched off in the tray"), string.Join("\n", r.Lines));
        Assert.False(Vis(r)[^1].Show);
    });

    [Fact]
    public void An_edge_that_cannot_be_watched_is_said_in_the_state_the_health_and_the_log_TOP_304() => T(async (r, s) =>
    {
        s.Cur = null;
        var f = await Up(r, s);
        Assert.True(r.Hub.Piece("topbar").Ok);   // shown: nobody needs the edge
        r.Host.FireChord("Win+Alt+T");
        await Tick(r, 100);
        const string why = "the cursor position could not be read (denied)";
        Assert.Equal((false, why), (State(r).GetProperty("peek").GetProperty("ok").GetBoolean(), State(r).GetProperty("peek").GetProperty("reason").GetString()));
        Assert.Equal("the top bar is hidden by hand and cannot peek at the top edge: " + why, r.Hub.Piece("topbar").Reason);
        await Tick(r, 1000);
        Assert.Single(r.Lines, l => l.Contains("peek: cannot peek at the top edge: " + why));
        s.Cur = (700, 600);
        await Tick(r, 200);
        Assert.True(r.Hub.Piece("topbar").Ok, r.Hub.Piece("topbar").Reason);
        Assert.True(State(r).GetProperty("peek").GetProperty("ok").GetBoolean());
        Assert.True(r.Logged("peek: the top edge is watched again"));
        // the buttons are read at the edge: unreadable ones fail it the same way
        s.Btn = new(false, Reason: "denied");
        s.Cur = (700, 0);
        await Tick(r, 700);
        Assert.False(f.PeekShown);
        Assert.Equal("the top bar is hidden by hand and cannot peek at the top edge: the mouse buttons cannot be read (denied), so a peek could land in the middle of a drag", r.Hub.Piece("topbar").Reason);
        r.Host.FireChord("Win+Alt+T");   // the way back works although the bar is not healthy
        await Tick(r, 100);
        Assert.True(r.Hub.Piece("topbar").Ok, r.Hub.Piece("topbar").Reason);
    });

    // ------------------------------------------------------------------ the meters
    static int StatPushes(Rig r) => r.Events.Published.Count(p => p.Name == "topbar.stats");
    static async Task Sample(Rig r, int cpu, string? extra = null)
    {
        r.Platform.Raise("topbarstats", "{\"cpu\":{\"pct\":" + cpu + "}" + extra + "}");
        await Tick(r, 50);
    }

    [Fact]
    public void Samples_that_draw_the_same_are_held_and_an_open_menu_gets_the_newest_at_once_TOP_226_325() => T(async (r, s) =>
    {
        await Up(r, s);
        await Sample(r, 10);
        int n = StatPushes(r);
        await Sample(r, 10); await Sample(r, 10);
        Assert.Equal(n, StatPushes(r));
        await Sample(r, 11);
        Assert.Equal(n + 1, StatPushes(r));
        await Sample(r, 11);
        Assert.Equal(n + 1, StatPushes(r));
        await r.Bus.CallAsync("topbar.menuState", new JsonObject { ["open"] = true, ["height"] = 300 });
        Assert.Equal(n + 2, StatPushes(r));   // the held one, now
        await Sample(r, 11); await Sample(r, 11);
        Assert.Equal(n + 4, StatPushes(r));   // every one while a menu is open
        await r.Bus.CallAsync("topbar.menuState", new JsonObject { ["open"] = false });
        await Sample(r, 11);
        int m = StatPushes(r);
        await Sample(r, 11);
        Assert.Equal(m, StatPushes(r));
        await Tick(r, 5000);
        await Sample(r, 11);
        Assert.Equal(m + 1, StatPushes(r));   // the heartbeat
        await Sample(r, 11, ",\"detail\":{\"kind\":\"cpu\"}");
        Assert.Equal(m + 2, StatPushes(r));
    });

    [Fact]
    public void Samples_stop_while_it_is_aside_except_a_pause_and_a_peek_TOP_323_324() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        await Sample(r, 10);
        await Front(r, "50", "vlc.exe", full: true);
        Assert.Equal("a video has the screen", ((TopBarStats)r.Events.Published.Last(p => p.Name == "topbar.stats").Payload!).Paused);
        int n = StatPushes(r);
        await Sample(r, 12);
        Assert.Equal(n, StatPushes(r));
        r.Platform.Raise("topbarstats", "{\"paused\":true,\"reason\":\"the screen is off\"}");
        await Tick(r, 50);
        Assert.Equal(n + 1, StatPushes(r));
        await Front(r, "51", "sample.exe", full: false);
        await Sample(r, 12);
        Assert.Equal(n + 2, StatPushes(r));
        Assert.False(f.StepAside);
    });

    [Fact]
    public void Meters_that_cannot_start_say_so_on_the_bar_TOP_323() => T(async (r, s) =>
    {
        await Up(r, s, before: x => x.Platform.Handle("topbar.stats", _ => No("no counters")));
        Assert.Contains(r.Events.Published, p => p.Name == "topbar.note" && ((TopBarNote)p.Payload!).Text == "System stats are unavailable: no counters");
    });
}
