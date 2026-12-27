using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

// "Get ready to game", the decisions: ported from Electron's lib/features/taskmgr.test.js (:119-142).
public class GameCoreTests
{
    static TaskGroups Groups(int mantlePid, params string[] procs)
    {
        using var d = JsonDocument.Parse(ShellRig.Snap(1000, procs));
        return TaskMgrCore.BuildGroups(TaskSnapshot.Parse(d.RootElement), null, mantlePid);
    }
    static Dictionary<string, GameTick> Ticks(params string[] files) => files.ToDictionary(f => @"c:\apps\" + f, f => new GameTick(true, true, f));
    static string Json(IEnumerable<string> a) => JsonSerializer.Serialize(a);

    static readonly TaskGroups Mixed = Groups(100,
        ShellRig.Proc(20, "draw.exe", 300, windows: 1), ShellRig.Proc(30, "notes.exe", 50), ShellRig.Proc(40, "Spotify.exe", 200, windows: 1),
        ShellRig.Proc(50, "VALORANT-Win64-Shipping.exe", 900, windows: 1), ShellRig.Proc(60, "Lively.exe", 80), ShellRig.Proc(70, "dwm.exe", 90),
        ShellRig.Proc(80, "vgc.exe", 20), ShellRig.Proc(100, "MantleNative.exe", 70, windows: 1));

    static TaskGroup By(string file) => Mixed.Groups.Single(g => g.File == file);

    [Fact]
    public void Only_a_ticked_app_that_may_be_closed_is_planned_whatever_else_is_ticked()
    {
        var plan = GameCore.PlanFree(Mixed.Groups, Ticks("draw.exe", "spotify.exe", "valorant-win64-shipping.exe", "lively.exe", "dwm.exe", "vgc.exe", "mantlenative.exe", "gone.exe"));
        var a = Assert.Single(plan);
        Assert.Equal((@"c:\apps\draw.exe", 20, true), (a.Identity, a.Root, a.Reopen));
        Assert.Empty(GameCore.PlanFree(Mixed.Groups, new Dictionary<string, GameTick>()));
        Assert.Empty(GameCore.PlanFree(Mixed.Groups, new Dictionary<string, GameTick> { [@"c:\apps\draw.exe"] = new(false, true, "draw") }));
    }

    [Fact]
    public void What_cannot_be_ticked_says_why_and_what_is_never_closed_is_not_listed()
    {
        Assert.Null(GameCore.TickWhy(By("draw.exe")));
        Assert.Contains("Spotify card", GameCore.TickWhy(By("Spotify.exe")));
        Assert.Equal("A game", GameCore.TickWhy(By("VALORANT-Win64-Shipping.exe")));
        Assert.Equal(TaskMgrCore.AntiCheatWhy, GameCore.TickWhy(By("vgc.exe")));
        Assert.NotNull(GameCore.TickWhy(By("Lively.exe")));
        Assert.NotNull(GameCore.TickWhy(By("dwm.exe")));
        Assert.Equal(new[] { "VALORANT-Win64-Shipping.exe", "draw.exe", "Spotify.exe", "Lively.exe", "notes.exe", "vgc.exe" }, GameCore.Listed(Mixed.Groups).Select(g => g.File));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --a \"b c\" d", "C:\\Program Files\\App\\app.exe|--a|b c|d")]
    [InlineData("app.exe a\\\\\"b c\" \"x\"\"y\" \\\\\\\"q", "app.exe|a\\b c|x\"y|\\\"q")]
    [InlineData("C:\\x\\a.exe  --flag=C:\\dir\\ ", "C:\\x\\a.exe|--flag=C:\\dir\\")]
    [InlineData("\"C:\\a b\\c.exe\"", "C:\\a b\\c.exe")]
    [InlineData("a.exe \"\" last", "a.exe||last")]
    [InlineData("\"C:\\a b\\c.exe", "C:\\a b\\c.exe")]
    public void A_command_line_is_taken_apart_as_Windows_does_it(string line, string want) => Assert.Equal(Json(want.Split('|')), Json(GameCore.SplitCmdline(line)));

    [Fact]
    public void No_command_line_has_no_parts()
    {
        Assert.Empty(GameCore.SplitCmdline(null));
        Assert.Empty(GameCore.SplitCmdline("  "));
    }

    [Fact]
    public void How_an_app_starts_again_or_why_it_cannot()
    {
        static bool Yes(string _) => true;
        var r = GameCore.ReopenPlanOf(@"C:\A\a.exe", "\"C:\\A\\a.exe\" --x --type=renderer", null, Yes);
        Assert.Equal((@"C:\A\a.exe", Json(new[] { "--x" }), null, null), (r.Exe, Json(r.Args), r.Note, r.Why));
        r = GameCore.ReopenPlanOf(@"C:\Program Files\WindowsApps\X\x.exe", "x", null, Yes);
        Assert.Null(r.Exe); Assert.Contains("Store app", r.Why);
        r = GameCore.ReopenPlanOf(null, null, "Windows did not let Mantle read it (it runs as administrator)", Yes);
        Assert.Null(r.Exe); Assert.Contains("administrator", r.Why);
        r = GameCore.ReopenPlanOf(@"C:\A\a.exe", "a", null, _ => false);
        Assert.Null(r.Exe); Assert.Contains("no longer where", r.Why);
        r = GameCore.ReopenPlanOf(@"C:\A\a.exe", null, null, Yes);
        Assert.Equal(@"C:\A\a.exe", r.Exe); Assert.Empty(r.Args); Assert.Contains("without arguments", r.Note);
        r = GameCore.ReopenPlanOf(PlatformReply.Fail(PlatformOutcome.Failed, "Windows denied access"), Yes);
        Assert.Null(r.Exe); Assert.Contains("Windows denied access", r.Why);
    }

    [Fact]
    public void Ticks_go_to_the_settings_and_come_back_and_a_broken_one_is_left_out()
    {
        var ticks = new Dictionary<string, GameTick> { [@"c:\apps\draw.exe"] = new(true, false, "Fabrikam Draw"), ["file:notes.exe"] = new(true, true, "Contoso Notes") };
        Assert.Equal(ticks, GameCore.ReadTicks(JsonNode.Parse(GameCore.WriteTicks(ticks).ToJsonString())));
        var odd = GameCore.ReadTicks(JsonNode.Parse("""{"c:\\apps\\a.exe":{"on":true},"b":7,"c":{"on":false},"d":{"on":"yes"},"":{"on":true}}"""));
        Assert.Equal(("a", true), (Assert.Single(odd).Value.Name, odd.Values.Single().On));
        Assert.Empty(GameCore.ReadTicks(null));
        Assert.Empty(GameCore.ReadTicks(JsonNode.Parse("[1]")));
    }

    [Fact]
    public void The_words_name_the_game_the_time_and_each_reason_once()
    {
        Assert.Equal("VALORANT", GameCore.GameOf("resting while VALORANT runs"));
        Assert.Equal("VALORANT", GameCore.GameOf("VALORANT runs"));
        Assert.Equal("a game", GameCore.GameOf("game mode is on"));
        Assert.Equal("a game", GameCore.GameOf(null));
        Assert.Equal("Wed 9:41 PM", GameCore.At(new DateTimeOffset(2026, 11, 11, 21, 41, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), TimeZoneInfo.Utc));
        Assert.Equal(new[] { "A, C: busy", "B: gone" }, GameCore.Grouped(new[] { ("A", "busy"), ("B", "gone"), ("C", "busy") }));
    }

    static string[] Story(string json) => GameStory.Lines((JsonObject)JsonNode.Parse(json)!, TimeZoneInfo.Utc).Select(l => (l.Bad ? "! " : "") + l.Text).ToArray();

    [Fact]
    public void The_last_game_start_is_told_in_its_own_words()
    {
        const string at = "\"at\":1794433260000,\"game\":\"VALORANT\"";     // Wed 2026-11-11 21:41 UTC
        const string head = "When VALORANT started (Wed 9:41 PM): ";
        Assert.Equal(new[] { head + "freed about 300 MB", "! Contoso Mail: It did not close", "Fabrikam Draw was started again after the game", "! Contoso Notes was not started again: its exe is gone (updated or moved)" },
            Story("{" + at + ""","freed":314572800,"results":[{"name":"Fabrikam Draw","ok":true,"state":"closed"},{"name":"Contoso Mail","ok":true,"state":"still-running","why":"It did not close"}],"reopened":{"results":[{"name":"Fabrikam Draw","ok":true},{"name":"Contoso Notes","ok":false,"why":"its exe is gone (updated or moved)"}]}}"""));
        Assert.Equal(new[] { head + "nothing ticked was running" }, Story("{" + at + ",\"none\":\"" + GameCore.NothingTicked + "\"}"));
        Assert.Equal(new[] { "! " + head + "nothing was closed: the process list could not be read" }, Story("{" + at + ",\"none\":\"nothing was closed: the process list could not be read\"}"));
        Assert.Equal(new[] { head + "test Mantle, nothing was closed" }, Story("{" + at + ",\"dryRun\":true,\"results\":[{\"name\":\"A\",\"state\":\"dry\"}]}"));
        Assert.Equal(new[] { head + "asked 1 app to close", "! A: " + GameStory.Unknown }, Story("{" + at + ",\"results\":[{\"name\":\"A\",\"ok\":true,\"state\":\"closing\"}]}"));
        Assert.Equal(new[] { "After VALORANT (Wed 9:41 PM)", "A was started again after the game" }, Story("{" + at + ",\"reopened\":{\"results\":[{\"name\":\"A\",\"ok\":true}]}}"));
        Assert.Empty(Story("{}"));
    }
}
