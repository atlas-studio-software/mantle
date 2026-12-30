using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TopBar;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

// The settings, the tray switch, the strip Windows refuses, the drag guard, the status answer and the power commands.
public sealed partial class TopBarFeatureTests
{
    static PlatformReply No(string why) => PlatformReply.Fail(PlatformOutcome.Failed, why);
    static string GuardArgs(Rig r) => r.Platform.Calls.Last(c => c.Verb == "topbar.guard").ArgsJson;

    [Fact]
    public void The_settings_page_hides_it_and_keeps_it_over_games_at_once_TOP_206_207() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        await r.Host.SetOptionAsync("topbar", "hidden", JsonDocument.Parse("true").RootElement, "Mantle Settings");
        await Tick(r, 100);
        Assert.Equal(("hidden", true), (f.Kind, f.Hidden));
        Assert.True(r.Logged("hidden by hand (Mantle Settings)"), string.Join("\n", r.Lines));
        await r.Host.SetOptionAsync("topbar", "hidden", JsonDocument.Parse("false").RootElement, "Mantle Settings");
        await Tick(r, 100);
        Assert.False(f.StepAside);
        await Front(r, "60", "sample.exe", full: true, game: "{\"stepAside\":true,\"signal\":\"a full-screen game\"}");
        Assert.True(f.StepAside);
        await r.Host.SetOptionAsync("topbar", "overGames", JsonDocument.Parse("true").RootElement, "Mantle Settings");
        await Tick(r, 100);
        Assert.False(f.StepAside);
        Assert.True(State(r).GetProperty("overGames").GetBoolean());
        Assert.True(r.Logged("keep the top bar over full-screen games: true (Mantle Settings)"));
    });

    [Fact]
    public void The_overGames_command_saves_re_decides_and_answers_TOP_320() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        await Front(r, "61", "sample.exe", full: true, game: "{\"stepAside\":true,\"signal\":\"a full-screen game\"}");
        var a = (await r.Bus.CallAsync("topbar.overGames", new JsonObject { ["on"] = true })).Result;
        Assert.Equal("{\"ok\":true,\"overGames\":true,\"stepAside\":false}", a.GetRawText());
        Assert.False(f.StepAside);
        a = (await r.Bus.CallAsync("topbar.overGames", new JsonObject { ["on"] = false })).Result;
        Assert.Equal("{\"ok\":true,\"overGames\":false,\"stepAside\":true}", a.GetRawText());
        Assert.True(State(r).GetProperty("stepAside").GetBoolean());
    });

    [Fact]
    public void Switched_off_in_the_tray_everything_stops_and_on_runs_the_whole_start_TOP_208_209_210() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        int rel = Calls(r, "topbar.release");
        r.Host.SetEnabled("topbar", false, "the tray");
        await Tick(r, 100);
        Assert.False(Vis(r)[^1].Show);
        Assert.Equal(rel + 1, Calls(r, "topbar.release"));
        Assert.All(new[] { "topbar.watch", "topbar.guard", "topbar.stats" }, v => Assert.Contains("\"on\":false", r.Platform.Calls.Last(c => c.Verb == v).ArgsJson));
        var st = await StatusOf(r);
        Assert.Equal("the top bar is switched off in the tray", st.GetProperty("guard").GetProperty("reason").GetString());
        // hidden by hand while it is off: remembered only
        int shows = Vis(r).Length, res = Calls(r, "topbar.reserve");
        await r.Bus.CallAsync("topbar.hidden", new JsonObject { ["on"] = true, ["via"] = "quick settings" });
        await r.Bus.CallAsync("topbar.hidden", new JsonObject { ["on"] = false, ["via"] = "quick settings" });
        await Tick(r, 200);
        Assert.True(r.Logged("the top bar is switched off in the tray, so it is only remembered: hidden when it is switched on"), string.Join("\n", r.Lines));
        Assert.True(r.Logged("so it is only remembered: shown when it is switched on"));
        Assert.Equal((shows, res), (Vis(r).Length, Calls(r, "topbar.reserve")));
        r.Host.SetEnabled("topbar", true, "the tray");
        await Tick(r, 500);
        Assert.True(Vis(r)[^1].Show);
        Assert.Equal(res + 1, Calls(r, "topbar.reserve"));
        Assert.All(new[] { "topbar.watch", "topbar.guard", "topbar.stats" }, v => Assert.Contains("\"on\":true", r.Platform.Calls.Last(c => c.Verb == v).ArgsJson));
        Assert.True(f.Reserve.Reserved);
    }, test: false);

    [Fact]
    public void A_strip_Windows_refuses_is_said_at_once_with_the_reason_TOP_244() => T(async (r, s) =>
    {
        var f = await Up(r, s, before: x => x.Platform.Handle("topbar.reserve", _ => No("the edge is taken")));
        const string why = "the strip could not be reserved (the edge is taken), so maximised windows go under the bar";
        Assert.Equal((false, why), (f.Reserve.Reserved, f.Reserve.Reason));
        Assert.Equal("maximised windows can go under the top bar: " + why, r.Hub.Piece("topbar").Reason);   // no 20 s grace for an answer
        Assert.True(Vis(r)[^1].Show);
    }, test: false);

    [Fact]
    public void The_drag_guard_gets_the_bars_own_rectangle_and_names_no_app_TOP_254_256() => T(async (r, s) =>
    {
        await Up(r, s);
        Assert.Contains("\"on\":true,\"bar\":[0,0,2304,42]", GuardArgs(r));
        r.Platform.Raise("topbar", "{\"kind\":\"guard\",\"ok\":true,\"how\":\"moved\",\"title\":\"Sample Title\",\"exe\":\"sample.exe\"}");
        r.Platform.Raise("topbar", "{\"kind\":\"guard\",\"ok\":false,\"dryRun\":true,\"how\":\"moved\"}");
        r.Platform.Raise("topbar", "{\"kind\":\"guard\",\"ok\":false,\"how\":\"resized\",\"reason\":\"it runs as administrator\"}");
        await Tick(r, 50);
        Assert.True(r.Logged("put a window back below the bar (moved)"));
        Assert.True(r.Logged("would have put a window back below the bar (moved)"));
        Assert.True(r.Logged("could not put a window back below the bar (resized): it runs as administrator"));
        Assert.DoesNotContain(r.Lines, l => l.Contains("Sample Title") || l.Contains("sample.exe"));
    }, test: false);

    [Fact]
    public void In_a_test_run_the_guard_only_measures_and_a_guard_that_fails_is_said_on_the_bar_TOP_255() => T(async (r, s) =>
    {
        await Up(r, s);
        var g = (await StatusOf(r)).GetProperty("guard");
        Assert.Equal((true, "passive: drags into the strip are measured and logged, nothing is moved"), (g.GetProperty("ok").GetBoolean(), g.GetProperty("reason").GetString()));
        r.Platform.Handle("topbar.guard", _ => No("hook refused"));
        r.Host.SetEnabled("topbar", false, "the tray"); await Tick(r, 100);
        r.Host.SetEnabled("topbar", true, "the tray"); await Tick(r, 500);
        Assert.Contains(r.Events.Published, p => p.Name == "topbar.note" && ((TopBarNote)p.Payload!).Text == "A window dragged into the top bar will not be put back: hook refused");
    });

    [Fact]
    public void The_guard_is_off_while_hidden_by_hand_and_on_again_when_shown_TOP_257() => T(async (r, s) =>
    {
        await Up(r, s);
        r.Host.RouteChord("Win+Alt+T", "hook");
        await Tick(r, 200);
        Assert.Contains("\"on\":false", GuardArgs(r));
        Assert.Equal("off while the top bar is hidden by hand (Win+Alt+T shows it)", (await StatusOf(r)).GetProperty("guard").GetProperty("reason").GetString());
        r.Host.RouteChord("Win+Alt+T", "hook");
        await Tick(r, 200);
        Assert.Contains("\"on\":true", GuardArgs(r));
    }, test: false);

    [Fact]
    public void A_display_change_places_it_again_at_the_open_menus_height_and_counts_TOP_239() => T(async (r, s) =>
    {
        await Up(r, s);
        await r.Bus.CallAsync("topbar.menuState", new JsonObject { ["open"] = true, ["height"] = 300 });
        int res = Calls(r, "topbar.reserve"), guard = Calls(r, "topbar.guard");
        await Tick(r, 3000);   // past Mantle's own work-area move
        await r.Bus.CallAsync("topbar.display", new JsonObject { ["kind"] = "metrics", ["changed"] = new JsonArray("bounds"), ["primary"] = true });
        await Tick(r, 6000);
        Assert.Contains(r.Events.Published, p => p.Name == "topbar.place" && p.Payload is TopBarPlace { Height: 300 } pl && pl.Why.StartsWith("display changed"));
        Assert.True(Calls(r, "topbar.reserve") > res);
        Assert.True(Calls(r, "topbar.guard") > guard);
        var d = (await StatusOf(r)).GetProperty("display");
        Assert.NotEqual("0", d.GetProperty("runs").GetString());
        Assert.NotEqual("0", d.GetProperty("events").GetString());
    }, test: false);

    [Fact]
    public void A_window_that_could_not_be_cropped_is_logged_once_and_in_the_status_TOP_219() => T(async (r, s) =>
    {
        Assert.Null(TopBarRules.ShapeWhy(28, 28, false, null));
        Assert.Null(TopBarRules.ShapeWhy(39, 28, true, null));
        var why = TopBarRules.ShapeWhy(38.7, 28, false, "refused")!;
        Assert.Equal("the window is 39 DIP tall and could not be cropped to 28 (refused), so its bottom 11 DIP swallow clicks", why);
        await Up(r, s);
        for (int i = 0; i < 2; i++) await r.Bus.CallAsync("topbar.placed", new JsonObject { ["hwnd"] = "123", ["scale"] = 1.5, ["shape"] = why, ["glass"] = "still" });
        Assert.Single(r.Lines, l => l.Contains(why));
        var st = await StatusOf(r);
        Assert.Equal((false, why, "still"), (st.GetProperty("shape").GetProperty("ok").GetBoolean(), st.GetProperty("shape").GetProperty("reason").GetString(), st.GetProperty("glass").GetString()));
        await r.Bus.CallAsync("topbar.placed", new JsonObject { ["hwnd"] = "123", ["scale"] = 1.5 });
        Assert.True((await StatusOf(r)).GetProperty("shape").GetProperty("ok").GetBoolean());
    });

    [Fact]
    public void Hello_state_and_status_answer_in_Electrons_shape_TOP_306_307() => T(async (r, s) =>
    {
        await Up(r, s);
        await Front(r, "70", "chrome.exe", full: true, desc: "Sample Browser");
        var h = (await r.Bus.CallAsync("topbar.hello", new JsonObject())).Result;
        foreach (var k in new[] { "focus", "stats", "note", "stepAside", "overGames", "hidden", "chord", "peek" }) Assert.True(h.TryGetProperty(k, out _), k);
        Assert.Equal("Win+Alt+T", h.GetProperty("chord").GetString());
        Assert.Equal(State(r).GetRawText(), (await r.Bus.CallAsync("topbar.state", new JsonObject())).Result.GetRawText());
        var st = await StatusOf(r);
        foreach (var k in new[] { "watch", "stats", "guard", "reserve", "menu", "shape", "drift", "glass", "hints", "stepAside", "stepKind", "stepSignal", "cover", "video", "videoEnd", "media", "display", "ending", "peek", "focus" })
            Assert.True(st.TryGetProperty(k, out _), k);
        Assert.Equal(("70", "Sample Browser", true), (st.GetProperty("focus").GetProperty("hwnd").GetString(), st.GetProperty("focus").GetProperty("app").GetString(), st.GetProperty("focus").GetProperty("fullscreen").GetBoolean()));
        var p = st.GetProperty("peek");
        Assert.Equal((2, 500, 600, 100), (p.GetProperty("bandDip").GetInt32(), p.GetProperty("dwellMs").GetInt32(), p.GetProperty("graceMs").GetInt32(), p.GetProperty("pollMs").GetInt32()));
    });

    [Fact]
    public void Focus_title_and_geometry_each_re_judge_and_Mantles_own_windows_do_not_count_TOP_321() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        await Front(r, "80", "sample.exe", full: false, desc: "Sample App");
        r.Platform.Raise("topbar", "{\"kind\":\"title\",\"hwnd\":\"80\",\"title\":\"made up\"}");
        await Tick(r, 50);
        Assert.Contains("made up", ((TopBarFocus)r.Events.Published.Last(p => p.Name == "topbar.focus").Payload!).Json);
        r.Platform.Raise("topbar", "{\"kind\":\"title\",\"hwnd\":\"81\",\"title\":\"another window\"}");   // not the focused one
        await Tick(r, 50);
        Assert.DoesNotContain("another window", ((TopBarFocus)r.Events.Published.Last(p => p.Name == "topbar.focus").Payload!).Json);
        await Front(r, "80", "sample.exe", full: true, kind: "geometry");
        Assert.Equal("full", f.Kind);
        await Front(r, "80", "sample.exe", full: false, kind: "geometry");
        Assert.False(f.StepAside);
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"99\",\"self\":true}");
        await Tick(r, 50);
        Assert.Equal("80", (await StatusOf(r)).GetProperty("focus").GetProperty("hwnd").GetString());
        Assert.DoesNotContain(r.Lines, l => l.Contains("made up") || l.Contains("Sample App"));
    });

    static TopBarFocus FocusNow(Rig r) => (TopBarFocus)r.Events.Published.Last(p => p.Name == "topbar.focus").Payload!;

    [Fact]
    public void A_title_that_brings_new_menus_replaces_them_and_a_plain_title_keeps_them_TOP_014() => T(async (r, s) =>
    {
        await Up(r, s);
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"80\",\"title\":\"one\",\"menu\":{\"items\":[{\"label\":\"File\"}]}}");
        await Tick(r, 50);
        r.Platform.Raise("topbar", "{\"kind\":\"title\",\"hwnd\":\"80\",\"title\":\"two\",\"menu\":{\"items\":[{\"label\":\"Not said\"}]}}");   // no menuChanged: the menus stay
        await Tick(r, 50);
        Assert.Equal(("two", "File"), Now());
        r.Platform.Raise("topbar", "{\"kind\":\"title\",\"hwnd\":\"80\",\"title\":\"three\",\"menuChanged\":true,\"menu\":{\"items\":[{\"label\":\"Window\"}]}}");
        await Tick(r, 50);
        Assert.Equal(("three", "Window"), Now());
        r.Platform.Raise("topbar", "{\"kind\":\"title\",\"hwnd\":\"80\",\"title\":\"four\",\"menuChanged\":true}");                          // its menus are gone
        await Tick(r, 50);
        Assert.Null(FocusNow(r).MenuJson);

        (string, string) Now()
        {
            var f = FocusNow(r);
            return ((string)JsonNode.Parse(f.Json!)!["title"]!, (string)JsonNode.Parse(f.MenuJson!)!["items"]![0]!["label"]!);
        }
    });

    [Fact]
    public void Geometry_turns_Zoom_into_Restore_size_and_back_TOP_015() => T(async (r, s) =>
    {
        await Up(r, s);
        await Front(r, "80", "sample.exe", full: false);
        Assert.Equal("Zoom", SizeRow());
        r.Platform.Raise("topbar", "{\"kind\":\"geometry\",\"hwnd\":\"80\",\"zoomed\":true}");
        await Tick(r, 50);
        Assert.Equal("Restore size", SizeRow());
        r.Platform.Raise("topbar", "{\"kind\":\"geometry\",\"hwnd\":\"81\",\"zoomed\":false}");   // another window's
        await Tick(r, 50);
        Assert.Equal("Restore size", SizeRow());
        r.Platform.Raise("topbar", "{\"kind\":\"geometry\",\"hwnd\":\"80\",\"zoomed\":false}");
        await Tick(r, 50);
        Assert.Equal("Zoom", SizeRow());

        string SizeRow() => TopBarModel.AppMenu((JsonObject)JsonNode.Parse(FocusNow(r).Json!)!).Single(i => i.Act == "zoom").Label!;
    });

    [Fact]
    public void Stepping_aside_closes_an_open_menu_and_coming_back_does_not_TOP_017() => T(async (r, s) =>
    {
        var f = await Up(r, s);
        await Front(r, "80", "sample.exe", full: false);
        Assert.Empty(Closes());
        await Front(r, "80", "sample.exe", full: true, kind: "geometry");
        Assert.True(f.StepAside);
        Assert.Equal(new[] { "stepped aside" }, Closes());
        await Front(r, "80", "sample.exe", full: false, kind: "geometry");
        Assert.False(f.StepAside);
        Assert.Single(Closes());

        string[] Closes() => r.Events.Published.Where(p => p.Name == "topbar.close").Select(p => ((TopBarClose)p.Payload!).Why).ToArray();
    });

    [Fact]
    public void A_focus_watch_that_fails_is_the_bars_health_TOP_322() => T(async (r, s) =>
    {
        await Up(r, s, before: x => x.Platform.Handle("topbar.watch", _ => No("the hook was refused")));
        Assert.Equal("the top bar cannot follow the focused app: the hook was refused", r.Hub.Piece("topbar").Reason);
    });

    sealed class PowerShellFake : ITopBarShell
    {
        public readonly List<string> Spawned = new(); public string? Fail;
        public string? Open(string uri) => null;
        public (string Version, string Release, string Cpu, double RamBytes) Machine() => ("0", "0", "Sample CPU", 1);
        public string? Spawn(string exe, IReadOnlyList<string> args) { Spawned.Add(System.IO.Path.GetFileName(exe) + " " + string.Join(' ', args)); return Fail; }
    }

    [Fact]
    public void Restart_shut_down_and_sign_out_ask_first_and_a_refusal_is_said_TOP_315() => T(async (r, s) =>
    {
        var sh = new PowerShellFake();
        await Up(r, s, shell: sh);
        async Task<string> P(string a, bool yes = false)
        {
            var o = (await r.Bus.CallAsync("topbar.power", new JsonObject { ["action"] = a, ["confirmed"] = yes })).Result;
            return o.GetProperty("ok").GetBoolean() ? "ok" : o.GetProperty("reason").GetString()!;
        }
        Assert.Equal("Restart asks first: press Enter on it twice", await P("restart"));
        Assert.Equal("Shut down asks first: press Enter on it twice", await P("shutdown"));
        Assert.Equal("Sign out asks first: press Enter on it twice", await P("signout"));
        Assert.Empty(sh.Spawned);
        Assert.Equal("ok", await P("restart", true));
        Assert.Equal("ok", await P("shutdown", true));
        Assert.Equal("ok", await P("signout", true));
        Assert.Equal(3, sh.Spawned.Count);
        sh.Fail = "Windows refused";
        Assert.Equal("Restart did not happen: Windows refused", await P("restart", true));
        Assert.Equal("Hibernate did not happen: Windows refused", await P("hibernate"));
        r.Platform.Handle("session", _ => No("not allowed on this PC"));
        Assert.Equal("Sleep did not happen: not allowed on this PC", await P("sleep"));
        Assert.StartsWith("there is no power action called", await P("explode", true));
    }, test: false);
}
