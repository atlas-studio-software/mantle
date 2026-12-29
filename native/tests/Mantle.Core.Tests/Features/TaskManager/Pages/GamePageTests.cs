using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

// "Get ready to game" on the page, for function as Electron's ui/taskmgr/taskmgr.page.test.js and lib/features/taskmgr.test.js.
public class GamePageTests
{
    const string Draw = @"c:\apps\draw.exe", Notes = @"c:\apps\notes.exe", Gone = @"c:\apps\gone.exe";
    static readonly string PDraw = ShellRig.Proc(20, "draw.exe", 300, windows: 1, desc: "Fabrikam Draw"), PNotes = ShellRig.Proc(30, "notes.exe", 50, desc: "Contoso Notes"),
        PSpotify = ShellRig.Proc(40, "Spotify.exe", 200, windows: 1), PMantle = ShellRig.Proc(100, "MantleNative.exe", 70, windows: 1), PDwm = ShellRig.Proc(70, "dwm.exe", 90);

    static readonly string Twice = ShellRig.Snap(1000, PDraw, ShellRig.Proc(21, "draw.exe", 100, windows: 1, desc: "Fabrikam Draw"), PNotes, PMantle);

    static void T(Func<ShellRig, GamePage, Task> body, Action<ShellRig>? first = null, bool test = false, bool exists = true) => HostLoop.Run(async (_, time) =>
    {
        var r = new ShellRig(time) { MantlePid = 100 };
        r.Answer("taskmgr.snapshot", ShellRig.Snap(1000, PDraw, PNotes, PSpotify, PMantle, PDwm));
        r.Own[GameCore.CmdlineVerb] = a => new(ShellRig.Ok("""{"path":"C:\\Apps\\draw.exe","cmdline":"\"C:\\Apps\\draw.exe\" --open \"my plan\""}"""));
        r.Answer("taskmgr.close", """{"done":true,"how":"wm_close"}""");
        r.Answer(GameCore.CarryVerb, "{}");
        first?.Invoke(r);
        r.Start(test, pages: new (string, Func<TaskPage>)[] { ("processes", () => new ListPage("Processes", 10)), ("game", () => new GamePage { Exists = _ => exists }) });
        r.Shell.View(true, true, false);
        r.Shell.Open("game");
        await r.Settle();
        await body(r, (GamePage)r.Shell.Page!);
        r.Shell.Close();
    });

    static async Task Do(ShellRig r, string id) { _ = r.Shell.PickAsync(id); await r.Settle(); }
    static GameRow Row(GamePage p, string identity) => p.Rows.Single(x => x.Identity == identity);
    static PageCommand Free(GamePage p) => p.Commands.Single(c => c.Do == GamePage.Free);
    static string[] Said(GamePage p) => p.Lines.Select(l => (l.Bad ? "! " : "") + l.Text).ToArray();
    static JsonObject Tick(bool on = true, bool reopen = false, string name = "Fabrikam Draw") => new() { ["on"] = on, ["reopen"] = reopen, ["name"] = name };
    static Action<ShellRig> Ticked(bool reopen = false, string id = Draw) => r => r.Saved["ticks"] = new JsonObject { [id] = Tick(true, reopen) };
    static int Closes(ShellRig r) => r.Count("taskmgr.close");
    static async Task Later(ShellRig r) { for (int i = 0; i < 8; i++) await r.Pass(1000); }

    [Fact]
    public void Every_app_is_listed_biggest_first_and_a_locked_one_says_why() => T((r, p) =>
    {
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        Assert.Equal(new[] { "draw.exe", "Spotify.exe", "notes.exe" }, p.Rows.Select(x => x.File));     // no Mantle, nothing of Windows
        Assert.Equal("300 MB", Row(p, Draw).Frees);
        Assert.Equal(("Fabrikam Draw", false, false, null), (Row(p, Draw).Name, Row(p, Draw).Ticked, Row(p, Draw).CanReopen, Row(p, Draw).Note));
        var spotify = p.Rows.Single(x => x.File == "Spotify.exe");
        Assert.Contains("Spotify card", spotify.Lock);
        Assert.Equal(spotify.Lock, spotify.Note);
        Assert.Null(p.Extra);
        Assert.Null(p.Blank);
        Assert.Empty(p.Lines);
        Assert.Equal("Tick at least one app below first", Free(p).Off);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_tick_shows_at_once_is_saved_by_the_apps_path_and_comes_off_again() => T(async (r, p) =>
    {
        await Do(r, GamePage.TickPrefix + Draw);
        Assert.True(Row(p, Draw).Ticked);
        Assert.Equal("""{"on":true,"reopen":false,"name":"Fabrikam Draw"}""", r.Saved["ticks"][Draw]!.ToJsonString());
        Assert.Equal("300 MB ticked", p.Extra);
        Assert.Equal((null, "Close the ticked app now"), (Free(p).Off, Free(p).Tip));
        await Do(r, GamePage.TickPrefix + Notes);
        Assert.Equal("Close the 2 ticked apps now", Free(p).Tip);
        Assert.Equal("350 MB ticked", p.Extra);
        await Do(r, GamePage.TickPrefix + Draw);
        Assert.False(Row(p, Draw).Ticked);
        Assert.Equal(new[] { Notes }, ((JsonObject)r.Saved["ticks"]).Select(x => x.Key));
        Assert.Equal(0, Closes(r));                                     // a tick closes nothing
        Assert.DoesNotContain(r.Log, l => l.Contains("draw", StringComparison.OrdinalIgnoreCase) || l.Contains("Fabrikam"));
    });

    [Fact]
    public void Quick_ticks_are_all_kept() => T(async (r, p) =>
    {
        _ = r.Shell.PickAsync(GamePage.TickPrefix + Draw);
        _ = r.Shell.PickAsync(GamePage.TickPrefix + Notes);
        await r.Settle();
        Assert.Equal(new[] { Draw, Notes }, ((JsonObject)r.Saved["ticks"]).Select(x => x.Key).Order());
    });

    [Fact]
    public void A_tick_that_was_not_saved_goes_back_and_says_why() => T(async (r, p) =>
    {
        var a = r.Shell.Page!.DoAsync(GamePage.TickPrefix + Draw, null);
        await r.Settle();
        var no = await a;
        Assert.Equal((false, "Nothing was saved: the disk is full"), (no.Ok, no.Reason));
        Assert.False(Row(p, Draw).Ticked);
        no = await r.Shell.Page.DoAsync(GamePage.Auto, null);
        Assert.Equal((false, "Nothing was saved: the disk is full"), (no.Ok, no.Reason));
        Assert.False(p.AutoOn);
    }, r => r.SaveWhy = "the disk is full");

    [Fact]
    public void What_is_not_in_the_list_or_is_locked_cannot_be_ticked() => T(async (r, p) =>
    {
        foreach (var id in new[] { @"c:\apps\spotify.exe", @"c:\apps\nobody.exe", "", new string('x', 2000) })
            Assert.False((await p.DoAsync(GamePage.TickPrefix + id, null)).Ok);
        Assert.Contains("Spotify card", (await p.DoAsync(GamePage.TickPrefix + @"c:\apps\spotify.exe", null)).Reason);
        Assert.False(r.Saved.ContainsKey("ticks"));
    });

    [Fact]
    public void Reopen_it_is_for_a_ticked_app_and_is_checked_at_once() => T(async (r, p) =>
    {
        Assert.False(Row(p, Draw).CanReopen);
        Assert.Equal(0, r.Count(GameCore.CmdlineVerb));
        await Do(r, GamePage.TickPrefix + Draw);
        Assert.True(Row(p, Draw).CanReopen);
        await Do(r, GamePage.ReopenPrefix + Draw);
        Assert.True(Row(p, Draw).Reopen);
        Assert.Equal("300 MB ticked", p.Extra);                          // the answer came at once and counted nothing twice
        Assert.True(r.Saved["ticks"][Draw]!["reopen"]!.GetValue<bool>());
        Assert.Equal(("Cannot reopen: A Store app: Mantle cannot start it from its exe (open it from Start after the game)", true), (Row(p, Draw).Note, Row(p, Draw).Bad));
        int asked = r.Count(GameCore.CmdlineVerb);
        await Later(r);
        Assert.Equal((1, 1), (asked, r.Count(GameCore.CmdlineVerb)));   // once for each run of the app
    }, r => r.Own[GameCore.CmdlineVerb] = _ => new(ShellRig.Ok("""{"path":"C:\\Program Files\\WindowsApps\\X\\draw.exe","cmdline":"x"}""")));

    // Two runs of one program are two groups with one path. Two rows of the same name broke the page (step 90).
    [Fact]
    public void An_app_that_runs_twice_is_one_row_with_one_tick_that_frees_and_closes_both() => T(async (r, p) =>
    {
        Assert.Equal(new[] { "draw.exe", "notes.exe" }, p.Rows.Select(x => x.File));
        Assert.Equal("400 MB", Row(p, Draw).Frees);
        await Do(r, GamePage.TickPrefix + Draw);
        Assert.Equal("400 MB ticked", p.Extra);
        Assert.Equal("Close the ticked app now", Free(p).Tip);
        await Do(r, GamePage.Free);
        await Later(r);
        Assert.Equal(2, Closes(r));
    }, r => r.Answer("taskmgr.snapshot", Twice));

    [Fact]
    public void An_app_that_runs_twice_is_asked_once_how_it_starts_again() => T(async (r, p) =>
    {
        Assert.True(Row(p, Draw).Reopen);
        await Later(r);
        Assert.Equal(1, r.Count(GameCore.CmdlineVerb));                 // not each run in turn, again and again
    }, r => { r.Answer("taskmgr.snapshot", Twice); Ticked(true)(r); });

    [Fact]
    public void An_app_that_can_start_again_has_no_warning_and_one_whose_program_moved_has()
    {
        T((r, p) => { Assert.Equal((null, false), (Row(p, Draw).Note, Row(p, Draw).Bad)); return Task.CompletedTask; }, Ticked(true));
        T((r, p) => { Assert.Contains("Cannot reopen: its exe is no longer where", Row(p, Draw).Note); return Task.CompletedTask; }, Ticked(true), exists: false);
        T((r, p) => { Assert.Contains("Windows denied access", Row(p, Draw).Note); Assert.True(Row(p, Draw).Bad); return Task.CompletedTask; },
            r => { Ticked(true)(r); r.Fail(GameCore.CmdlineVerb, "Windows denied access"); });
    }

    [Fact]
    public void A_ticked_app_that_is_not_running_stays_so_its_tick_can_come_off() => T(async (r, p) =>
    {
        var row = Row(p, Gone);
        Assert.Equal((true, false, "Not running now", ""), (row.Ticked, row.Running, row.Note, row.Frees));
        Assert.Equal(row, p.Rows[^1]);
        Assert.Equal((null, "None of the ticked apps is running now"), (Free(p).Off, Free(p).Tip));
        await Do(r, GamePage.Free);
        Assert.Equal(new[] { GameCore.NothingTicked }, Said(p));
        Assert.Equal(0, Closes(r));
        await Do(r, GamePage.TickPrefix + Gone);
        Assert.DoesNotContain(p.Rows, x => x.Identity == Gone);
        Assert.Empty((JsonObject)r.Saved["ticks"]);
    }, Ticked(id: Gone));

    [Fact]
    public void An_app_run_as_administrator_says_it_may_not_close() => T((r, p) =>
    {
        Assert.Equal("Runs as administrator: Mantle may not be allowed to close it", p.Rows.Single(x => x.File == "tool.exe").Note);
        return Task.CompletedTask;
    }, r => r.Answer("taskmgr.snapshot", """{"t":1000,"cpus":4,"procs":[{"pid":20,"ppid":1,"created":"5","file":"tool.exe","path":null,"session":1,"pws":1048576,"cpu":0,"windows":1}]}"""));

    [Fact]
    public void Free_up_RAM_closes_only_the_ticked_apps_gently_and_counts_what_really_ended() => T(async (r, p) =>
    {
        int snaps = r.Count("taskmgr.snapshot");
        await Do(r, GamePage.Free);
        Assert.True(r.Count("taskmgr.snapshot") > snaps);               // it looks again first
        var sent = r.Calls.Where(c => c.Verb == "taskmgr.close").ToArray();
        Assert.Equal((1, 20, false, false), (sent.Length, sent[0].Args["root"]!.GetValue<int>(), sent[0].Flag("force"), sent[0].Flag("dryRun")));
        Assert.DoesNotContain(r.Calls, c => c.Admin || c.Verb.Contains("kill") || c.Verb == "taskmgr.endpid");
        Assert.Equal(new[] { "Free up RAM · freed about 0 MB, 1 still closing", "Fabrikam Draw reopens after your next game, if one starts within 30 minutes" }, Said(p));
        var carry = r.Calls.Single(c => c.Verb == GameCore.CarryVerb).Args;
        Assert.Equal("""{"apps":[{"identity":"c:\\apps\\draw.exe","name":"Fabrikam Draw","exe":"C:\\Apps\\draw.exe","args":["--open","my plan"]}],"cannot":[]}""", carry.ToJsonString());
        r.Answer("taskmgr.snapshot", ShellRig.Snap(9000, PNotes, PSpotify, PMantle));
        await Later(r);
        Assert.Equal("Free up RAM · freed about 300 MB", Said(p)[0]);
        await r.Pass((int)GameCore.ArmMs);                              // the promise is over, so it is not said any more
        Assert.Single(Said(p));
        Assert.DoesNotContain(r.Log, l => l.Contains("draw", StringComparison.OrdinalIgnoreCase) || l.Contains("my plan") || l.Contains("Fabrikam"));
    }, Ticked(true));

    [Fact]
    public void An_app_that_stays_open_says_so_and_frees_nothing() => T(async (r, p) =>
    {
        await Do(r, GamePage.Free);
        await Later(r);
        Assert.Equal("Free up RAM · freed about 0 MB", Said(p)[0]);
        Assert.StartsWith("! Fabrikam Draw: It did not close", Said(p)[1]);
        Assert.Equal(2, Said(p).Length);                                // nor a word about reopening it
    }, Ticked(true));

    [Fact]
    public void A_refused_close_says_why_and_is_never_tried_as_administrator() => T(async (r, p) =>
    {
        await Do(r, GamePage.Free);
        Assert.Equal(new[] { "Free up RAM · freed about 0 MB", "! Fabrikam Draw: Windows denied access" }, Said(p));
        Assert.Equal(0, r.Count(GameCore.CarryVerb));
        Assert.DoesNotContain(r.Calls, c => c.Admin);
    }, r => { Ticked(true)(r); r.Fail("taskmgr.close", "Windows denied access"); });

    [Fact]
    public void Two_presses_are_one_and_the_button_says_it_is_busy() => T(async (r, p) =>
    {
        var held = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.close"] = _ => new(held.Task);
        await Do(r, GamePage.Free);
        Assert.Equal(("Freeing...", "Asking the ticked apps to close"), (Free(p).Label, Free(p).Off));
        Assert.Equal("Already freeing up RAM", (await p.DoAsync(GamePage.Free, null)).Reason);
        held.SetResult(ShellRig.Ok("""{"done":true,"how":"wm_close"}"""));
        await r.Settle();
        Assert.Equal((1, "Free up RAM", null), (Closes(r), Free(p).Label, Free(p).Off));
    }, Ticked());

    [Fact]
    public void Without_a_fresh_list_nothing_is_closed() => T(async (r, p) =>
    {
        r.Fail("taskmgr.snapshot", "Windows did not answer");
        var a = p.DoAsync(GamePage.Free, null);
        await r.Settle();
        Assert.Equal("Nothing was closed: the process list could not be read", (await a).Reason);
        Assert.Equal(0, Closes(r));
        Assert.Null(Free(p).Off);
    }, Ticked());

    [Fact]
    public void A_test_Mantle_only_tries_it_dry_and_promises_nothing() => T(async (r, p) =>
    {
        await Do(r, GamePage.Free);
        Assert.All(r.Calls.Where(c => c.Verb == "taskmgr.close"), c => Assert.True(c.Flag("dryRun")));
        Assert.Equal("Test Mantle: nothing was closed", Said(p)[0]);
        Assert.Equal(0, r.Count(GameCore.CarryVerb));
    }, r => { Ticked()(r); r.Answer("taskmgr.close", """{"done":false,"how":"wm_close"}"""); }, test: true);

    [Fact]
    public void An_app_that_cannot_come_back_is_told_after_the_close() => T(async (r, p) =>
    {
        await Do(r, GamePage.Free);
        Assert.Contains("! Fabrikam Draw will not reopen: its exe is no longer where it ran from (updated or moved)", Said(p));
        Assert.Equal("""[{"identity":"c:\\apps\\draw.exe","name":"Fabrikam Draw","why":"its exe is no longer where it ran from (updated or moved)"}]""",
            r.Calls.Single(c => c.Verb == GameCore.CarryVerb).Args["cannot"]!.ToJsonString());
    }, Ticked(true), exists: false);

    [Fact]
    public void The_switch_is_the_one_in_Mantle_Settings_and_follows_a_change_made_there() => T(async (r, p) =>
    {
        Assert.False(p.AutoOn);
        await Do(r, GamePage.Auto);
        Assert.True(p.AutoOn);
        Assert.Equal("true", r.Saved["autoFree"].ToJsonString());
        r.Saved["autoFree"] = JsonValue.Create(false);
        await Later(r);
        Assert.False(p.AutoOn);
        r.Saved["lastAuto"] = JsonNode.Parse("""{"at":1794433260000,"game":"VALORANT","none":"Nothing ticked is running right now."}""")!;
        await Later(r);
        Assert.Equal(new[] { "When VALORANT started (Wed 9:41 PM): nothing ticked was running" }, Said(p));
    });

    [Fact]
    public void The_line_settles_when_the_game_ends_and_a_way_back_that_has_been_is_not_promised_again() => T(async (r, p) =>
    {
        await Do(r, GamePage.Free);
        Assert.Contains("Fabrikam Draw reopens after your next game, if one starts within 30 minutes", Said(p));
        var at = r.Time.GetUtcNow().ToUnixTimeMilliseconds() + 2000;
        r.Saved["lastAuto"] = JsonNode.Parse($$"""{"at":{{at}},"game":"VALORANT","freed":0,"results":[{"name":"Contoso Notes","state":"closing"}]}""")!;
        await Later(r);
        Assert.Contains(Said(p), l => l.EndsWith("asked 1 app to close", StringComparison.Ordinal));
        r.Saved["lastAuto"] = JsonNode.Parse($$"""{"at":{{at}},"game":"VALORANT","freed":52428800,"results":[{"name":"Contoso Notes","state":"closed"}],"reopened":{"results":[{"name":"Fabrikam Draw","ok":true}]} }""")!;
        await Later(r);
        Assert.Contains(Said(p), l => l.EndsWith("freed about 50 MB", StringComparison.Ordinal));
        Assert.Contains("Fabrikam Draw was started again after the game", Said(p));
        Assert.DoesNotContain(Said(p), l => l.Contains("reopens after your next game", StringComparison.Ordinal) || l.Contains("to close", StringComparison.Ordinal));
    }, Ticked(true));

    [Fact]
    public void The_search_finds_a_name_or_a_path_and_an_empty_list_says_which_kind_it_is() => T(async (r, p) =>
    {
        r.Shell.SetSearch("fabri");
        Assert.Equal(new[] { Draw }, p.Rows.Select(x => x.Identity));
        r.Shell.SetSearch(@"apps\notes");
        Assert.Equal(new[] { Notes }, p.Rows.Select(x => x.Identity));
        r.Shell.SetSearch("zzz");
        Assert.Equal("No results for “zzz”.", p.Blank);
        r.Shell.SetSearch("");
        Assert.Null(p.Blank);
        r.Answer("taskmgr.snapshot", ShellRig.Snap(9000, PMantle, PDwm));
        await Later(r);
        Assert.Equal("No apps that can be closed are running right now.", p.Blank);
    });

    [Fact]
    public void It_does_not_read_or_close_anything_while_it_is_hidden() => T(async (r, p) =>
    {
        r.Shell.View(false, false, false);
        await r.Pass(1000);
        int calls = r.Calls.Count;
        await Later(r);
        Assert.Equal(calls, r.Calls.Count);
    }, Ticked(true));

    [Fact]
    public void Both_pages_are_start_page_choices_and_open_the_window() => HostLoop.Run(async (_, time) =>
    {
        var r = new ShellRig(time);
        r.Saved["tm"] = new JsonObject { ["startPage"] = "performance" };
        r.Start(pages: new (string, Func<TaskPage>)[] { ("processes", () => new ListPage("Processes", 10)), ("performance", () => new PerformancePage()), ("game", () => new GamePage()), ("settings", () => new SettingsPage()) });
        r.Shell.View(true, true, false);
        r.Shell.Open();
        await r.Settle();
        Assert.Equal("performance", r.Shell.PageId);
        r.Shell.Open("settings");
        await r.Settle();
        var row = ((SettingsPage)r.Shell.Page!).Cards.SelectMany(c => c.Rows).Single(x => x.Key == "startPage");
        Assert.Equal(new[] { "processes", "performance", "game" }, row.Choices.Select(c => c.Id));
        Assert.Equal("Performance", row.Words);
        await r.Shell.PickAsync(SettingsPage.Set("startPage", "game"));
        r.Shell.Open();
        Assert.Equal("game", r.Shell.PageId);
        r.Shell.Close();
    });
}
