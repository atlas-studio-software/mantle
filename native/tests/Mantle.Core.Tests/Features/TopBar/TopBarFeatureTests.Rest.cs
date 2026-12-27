using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

// The game rest (the whole feature stops and comes back), the menu read of a window, the paused details and the log's words.
public sealed partial class TopBarFeatureTests
{
    [Fact]
    public void A_game_rest_stops_the_whole_bar_lets_the_strip_go_and_the_end_starts_it_again_TOP_202() => T(async (r, s) =>
    {
        await Up(r, s);
        int strips = Calls(r, "topbar.reserve"), let = Calls(r, "topbar.release");
        Assert.Equal(1, strips);
        Assert.Equal(new[] { "topbar" }, await r.Host.RestAllAsync("a game runs"));
        await Tick(r, 200);
        Assert.False(Vis(r)[^1].Show);
        Assert.Equal(let + 1, Calls(r, "topbar.release"));
        foreach (var verb in new[] { "topbar.watch", "topbar.guard", "topbar.stats" })
            Assert.Contains("\"on\":false", r.Platform.Calls.Last(c => c.Verb == verb).ArgsJson);
        Assert.True(r.Hub.Piece("topbar").Resting);
        Assert.Equal("resting while a game runs", r.Hub.Piece("topbar").Reason);
        Assert.False((await r.Bus.CallAsync("topbar.state")).Ok);
        int still = r.Platform.Calls.Count;
        await Tick(r, 6000);
        Assert.Equal(still, r.Platform.Calls.Count);   // nothing of it runs while it rests

        Assert.Equal(new[] { "topbar" }, await r.Host.WakeAllAsync("the game ended"));
        await Tick(r, 50);
        await r.Bus.CallAsync("topbar.placed", new JsonObject { ["hwnd"] = "456", ["scale"] = 1.5 });
        await Tick(r, 400);
        Assert.True(Vis(r)[^1].Show);
        Assert.Equal(strips + 1, Calls(r, "topbar.reserve"));
        Assert.True(r.Hub.Piece("topbar").Ok);
    }, test: false);

    [Fact]
    public void The_window_a_menu_was_read_from_is_allowed_and_no_other_one_is_TOP_310() => T(async (r, s) =>
    {
        await Up(r, s);
        r.Platform.Answer("topbar.uia", "{\"ok\":true,\"menu\":{\"source\":\"uia\",\"hwnd\":\"77\",\"items\":[{\"label\":\"File\",\"pos\":0}]}}");
        r.Platform.Answer("topbar.uiaInvoke", "{\"ok\":true}");
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"21\",\"exe\":\"C:\\\\x\\\\app.exe\",\"uia\":\"try\"}");
        await Tick(r, 200);
        Assert.Equal("{\"hwnd\":\"21\"}", r.Platform.Calls.Single(c => c.Verb == "topbar.uia").ArgsJson);
        async Task<string> Pick(string hwnd)
        {
            var a = (await r.Bus.CallAsync("topbar.uiaInvoke", new JsonObject { ["hwnd"] = hwnd, ["path"] = new JsonArray(0, 1) })).Result;
            return a.GetProperty("ok").GetBoolean() ? "ok" : a.GetProperty("reason").GetString()!;
        }
        Assert.Equal("ok", await Pick("77"));   // the menu's own window, not the one in front
        Assert.Equal("ok", await Pick("21"));
        Assert.Equal("that window is no longer the app in front, so nothing was sent to it; open the menu again", await Pick("78"));
        Assert.Equal(2, Calls(r, "topbar.uiaInvoke"));
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"30\",\"exe\":\"C:\\\\x\\\\b.exe\",\"uia\":\"not needed\"}");
        await Tick(r, 200);
        Assert.StartsWith("that window is no longer the app in front", await Pick("77"));   // another app came to the front
    }, test: false);

    [Fact]
    public void Details_are_refused_with_the_reason_while_the_bar_is_aside_TOP_327() => T(async (r, s) =>
    {
        await Up(r, s);
        async Task<JsonElement> Detail(string kind) => (await r.Bus.CallAsync("topbar.statsDetail", new JsonObject { ["kind"] = kind })).Result;
        foreach (var kind in new[] { "cpu", "mem", "gpu", "net", "ping" })
        {
            Assert.True((await Detail(kind)).GetProperty("ok").GetBoolean());
            Assert.Contains($"\"detail\":\"{kind}\"", r.Platform.Calls.Last(c => c.Verb == "topbar.stats").ArgsJson);
        }
        await r.Bus.CallAsync("topbar.hidden", new JsonObject { ["on"] = true });
        await Tick(r, 200);
        int asked = Calls(r, "topbar.stats");
        Assert.Equal("the stats are paused while the top bar is hidden by hand", (await Detail("cpu")).GetProperty("reason").GetString());
        Assert.Equal(asked, Calls(r, "topbar.stats"));
    }, test: false);

    [Fact]
    public void No_line_of_the_log_names_an_app_a_game_a_title_or_a_window_class_TOP_332() => T(async (r, s) =>
    {
        string scan = "{\"procs\":[]}";
        await Up(r, s);
        r.Platform.Handle("gamemode.scan", _ => Json(scan));
        r.Platform.Handle("jumplist.shortcut", _ => Json("{\"ok\":true,\"appId\":\"Maple.Player_77\"}"));
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"21\",\"exe\":\"C:\\\\x\\\\maple.exe\",\"title\":\"Maple secret\",\"cls\":\"MapleWnd\",\"uia\":\"try\"}");
        await Tick(r, 300);
        r.Platform.Raise("topbar", "{\"kind\":\"focus\",\"hwnd\":\"21\",\"exe\":\"C:\\\\x\\\\maple.exe\",\"title\":\"Maple secret\",\"cls\":\"MapleWnd\",\"full\":true}");
        await Tick(r, 1200);
        scan = Valorant;
        await Tick(r, 1200);
        scan = "{\"procs\":[]}";
        await Tick(r, 1200);
        Assert.Contains(r.Lines, l => l.Contains("a known game running", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Lines, l => l.Contains("maple", StringComparison.OrdinalIgnoreCase) || l.Contains("valorant", StringComparison.OrdinalIgnoreCase));
    }, test: false);

    /// Every rectangle comes from the primary display's own bounds: the drag guard's strip and the edge that peeks.
    [Fact]
    public void A_primary_display_that_does_not_start_at_zero_works_TOP_240() => T(async (r, s) =>
    {
        (s.X, s.Y, s.WorkY) = (1500, -300, -258);
        var f = await Up(r, s);
        Assert.Contains("\"bar\":[1500,-300,3804,-258]", GuardArgs(r));
        await r.Bus.CallAsync("topbar.hidden", new JsonObject { ["on"] = true });
        await Tick(r, 200);
        s.Cur = (2500, 0);     // a zero-based edge would be here
        await Tick(r, 900);
        Assert.False(f.PeekShown);
        s.Cur = (2500, -300);  // the display's own top edge
        await Tick(r, 900);
        Assert.True(f.PeekShown);
    }, test: false);
}
