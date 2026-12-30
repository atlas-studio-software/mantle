using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// The App history page with made-up apps, over Mantle's own record and over a made-up answer of the administrator helper.
public sealed class AppHistoryPageTests
{
    private const string PadId = @"c:\program files\windowsapps\made.up.notes_1.0.0.0_x64__8wekyb3d8bbwe\notes.exe",
        Pad = "a:" + PadId, Draw = @"a:c:\apps\draw.exe", Svc = "a:file:svc.exe";

    private static string Own(double since, string extra = "") => $$$"""
        {"v":1,"since":{{{since}}},"lastAt":{{{since}}}{{{extra}}},"seen":{},"apps":{
          "{{{PadId.Replace("\\", "\\\\")}}}":{"name":"Contoso Notes","cpuSec":41520,"path":"{{{PadId.Replace("\\", "\\\\")}}}"},
          "c:\\apps\\draw.exe":{"name":"Fabrikam Draw","cpuSec":75.4,"path":"C:\\Apps\\draw.exe"},
          "file:svc.exe":{"name":"svc.exe","cpuSec":2,"path":null} } }
        """;

    private const string Theirs = """
        {"ok":true,"since":"2026-01-02T12:00:00Z","scope":"currentUser","meteredBasis":"Made-up basis","notes":[],"rows":[
          {"name":"Contoso Notes","identity":"Made.Up.Notes_8wekyb3d8bbwe!App","cpuTimeSec":60,"net":1610612736,"metered":0,"nonMetered":1048576,"downloads":2097152,"uploads":null,"tiles":null},
          {"name":"Fabrikam Draw","identity":"\\Device\\HarddiskVolume3\\Apps\\draw.exe","cpuTimeSec":5,"net":null,"metered":null},
          {"name":"Gone","identity":"\\Device\\HarddiskVolume3\\Apps\\gone.exe","cpuTimeSec":1},
          {"name":"Twice","identity":"\\Device\\HarddiskVolume3\\Apps\\twice.exe","cpuTimeSec":1},
          {"name":"Found","identity":"\\Device\\HarddiskVolume3\\Apps\\found.exe","cpuTimeSec":1},
          {"name":"System work","identity":"System work","cpuTimeSec":null},{"junk":1}]}
        """;

    private static double Ms(ManualTime t) => t.GetUtcNow().ToUnixTimeMilliseconds();
    private static AppPaths Disk() => new(() => new[] { "C:", "D:" }, f => f.EndsWith(@"\twice.exe", StringComparison.OrdinalIgnoreCase) || f == @"D:\Apps\found.exe");

    private static ShellRig Make(ManualTime time, string? own = null)
    {
        var r = new ShellRig(time);
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, ShellRig.Proc(10, "draw.exe", 100)));
        r.Answer("layouts.windows", """
            {"windows":[
            {"hwnd":"11","aumid":"Made.Up.Notes_8wekyb3d8bbwe!App","exe":"C:\\Windows\\frame.exe","name":"Frame"},
            {"hwnd":12,"aumid":"","exe":"C:\\Other\\draw.exe","name":"Not this one"},
            {"hwnd":13,"exe":"C:\\Apps\\draw.exe","name":"Fabrikam Draw"},
            {"hwnd":14,"exe":"C:\\X\\y.exe","desc":"system WORK"}]}
            """);
        r.Answer("taskview.activate", """{"ok":true}""");
        r.Saved[AppRecord.SaveKey] = JsonNode.Parse(own ?? Own(Ms(time) - 86_400_000))!;
        return r;
    }

    private static async Task<ShellRig> Open(ShellRig r, bool test = false, bool admin = false, Func<ValueTask<OpAnswer>>? setUp = null)
    {
        r.Start(test, admin, setUp, ("apphistory", () => new AppHistoryPage(Disk())), ("settings", () => new SettingsPage()));
        r.Shell.Open("apphistory");
        r.Shell.View(true, true);
        await r.Settle();
        await Files(r);
        return r;
    }
    /// The files are looked up on another thread.
    private static async Task Files(ShellRig r) { for (var i = 0; i < 20; i++) { await Task.Delay(2); await r.Settle(); } }

    private static AppHistoryPage P(ShellRig r) => (AppHistoryPage)r.Shell.Page!;
    private static Table<AppHistoryRow> T(ShellRig r) => (Table<AppHistoryRow>)P(r).Table;
    private static string Names(ShellRig r) => string.Join("|", T(r).Items.Select(i => ((TableItem<AppHistoryRow>)i).Row!.Name));
    private static TableItem<AppHistoryRow> Row(ShellRig r, string key) => T(r)[key] ?? throw new InvalidOperationException($"no row {key}: {string.Join(" ", T(r).Items.Select(i => i.Key))}");
    private static Cell C(ShellRig r, string key, string column) => Row(r, key).Cells[T(r).Heads.ToList().FindIndex(h => h.Id == column)];
    private static string Said(ShellRig r, string key) => Row(r, key).Note?.Text ?? "";
    private static Task<OpAnswer> Do(ShellRig r, string id, string? key = null) => r.Shell.PickAsync(id, key is null ? null : Row(r, key)).AsTask();
    private static async Task All(ShellRig r) { await r.Shell.SetAsync("historyAllProcesses", JsonValue.Create(true)); await r.Settle(); }
    private static string Day(double ms) => DateTimeOffset.FromUnixTimeMilliseconds((long)ms).ToLocalTime().ToString("d");

    // ------------------------------------------------------------------ Mantle's own record

    [Fact]
    public void Mantles_own_record_says_so_and_what_it_cannot_count() => HostLoop.Run(async (loop, time) =>
    {
        var since = Day(Ms(time) - 86_400_000);
        var r = await Open(Make(time), setUp: () => new(OpAnswer.Yes));
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        Assert.Equal("Name|CPU time|Network|Metered network|Tile updates", string.Join("|", T(r).Heads.Select(h => h.Title)));
        Assert.Equal("Contoso Notes", Names(r));        // as Windows: only the apps that came as a package
        Assert.Equal($"Resource usage since {since} for current user account.", P(r).SinceLine.Text);
        Assert.Equal(new HistoryLine($"This is Mantle's own record, kept since {since}: Windows' full app history needs administrator access.", SetUp: true), P(r).SourceLine);
        Assert.Equal("11:32:00", C(r, Pad, "cpu").Text);
        Assert.Equal((true, "Mantle's own record does not count network use per app; Windows' history (administrator access) does"), (C(r, Pad, "net").Missing, C(r, Pad, "net").Tip));
        Assert.Equal("Windows keeps no tile-update count that apps can read", C(r, Pad, "tiles").Tip);
        Assert.Equal("Amount of time spent by the CPU executing instructions", T(r).Heads[1].Tip);
        Assert.True(T(r).Heads[1].Number);

        await All(r);
        Assert.Equal("Contoso Notes|Fabrikam Draw|svc.exe", Names(r));
        Assert.EndsWith(" for current user and system accounts.", P(r).SinceLine.Text);
        Assert.Equal("0:01:15", C(r, Draw, "cpu").Text);
        T(r).SortBy("cpu");
        Assert.StartsWith("Contoso Notes|Fabrikam", Names(r));     // most first

        // no helper to set up: the line stands without the button
        r = await Open(Make(time));
        Assert.False(P(r).SourceLine!.SetUp);
    });

    [Fact]
    public void The_switch_in_Settings_changes_the_list_at_once_both_ways() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time));
        async Task Set(string value)
        {
            r.Shell.Go("settings");
            Assert.True((await r.Shell.PickAsync(SettingsPage.Set("historyAllProcesses", value))).Ok);
            r.Shell.Go("apphistory");
        }
        await Set("true");
        Assert.Equal("Contoso Notes|Fabrikam Draw|svc.exe", Names(r));
        Assert.EndsWith(" for current user and system accounts.", P(r).SinceLine.Text);
        await Set("false");
        Assert.Equal("Contoso Notes", Names(r));
        Assert.EndsWith(" for current user account.", P(r).SinceLine.Text);
    });

    [Fact]
    public void Nothing_is_recorded_from_the_list_of_the_window_before() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time));
        r.Shell.Close();
        Assert.NotNull(r.Kept);
        var before = r.Saved[AppRecord.SaveKey].ToJsonString();
        var gate = new TaskCompletionSource<PlatformReply>();
        r.Own["taskmgr.snapshot"] = _ => new(gate.Task);
        time.Advance(TimeSpan.FromHours(1));
        await Open(r);
        Assert.True(r.Shell.World.Old);
        Assert.Equal(before, r.Saved[AppRecord.SaveKey].ToJsonString());
    });

    [Fact]
    public void The_other_three_columns_are_in_the_headings_menu() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time));
        var menu = string.Join(" ", T(r).HeadMenu().Select(m => m.Label));
        foreach (var title in new[] { "Non-metered network", "Downloads", "Uploads" }) Assert.Contains(title, menu);
        T(r).SetShown("downloads", true);
        Assert.Contains("Downloads", T(r).Heads.Select(h => h.Title));
        Assert.Contains("downloads per app", C(r, Pad, "downloads").Tip);
    });

    [Fact]
    public void The_page_adds_to_the_record_once_a_minute() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time, Own(Ms(time) - 120_000));
        r.Answer("taskmgr.snapshot", ProcRig.Snap(1000, 0, ShellRig.Proc(10, "draw.exe", 100, cpu: 20_000_000)));
        await Open(r);
        await All(r);
        Assert.Equal("0:01:15", C(r, Draw, "cpu").Text);           // running before the record saw it
        r.Answer("taskmgr.snapshot", ProcRig.Snap(2000, 0, ShellRig.Proc(10, "draw.exe", 100, cpu: 70_000_000)));
        await r.Pass(30_000);
        Assert.Equal("0:01:15", C(r, Draw, "cpu").Text);
        for (var i = 0; i < 4; i++) await r.Pass(10_000);
        Assert.Equal("0:01:20", C(r, Draw, "cpu").Text);
        Assert.Contains("80.4", r.Saved[AppRecord.SaveKey]!.ToJsonString());

        r.SaveWhy = "the disk is full";
        for (var i = 0; i < 7; i++) await r.Pass(10_000);
        Assert.Contains("not saved: the disk is full", string.Join("|", r.Shell.Notes.Select(n => n.Text)));
    });

    [Fact]
    public void Nothing_held_yet_and_a_damaged_record() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.Saved.Remove(AppRecord.SaveKey);
        await Open(r);
        Assert.Equal((StateKind.Empty, "No data available"), (r.Shell.State.Kind, r.Shell.State.Text));
        Assert.Contains(Day(Ms(time)), P(r).SinceLine.Text);
        Assert.False(P(r).SourceLine!.Bad);

        r = await Open(Make(time, "[1]"));
        Assert.Equal(StateKind.Empty, r.Shell.State.Kind);
        Assert.True(P(r).SourceLine!.Bad);
        Assert.EndsWith("The saved app history was damaged, so it starts again from now.", P(r).SourceLine!.Text);
    });

    [Fact]
    public void In_a_small_window_the_columns_draw_in() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time));
        r.Shell.Width = 560;
        Assert.Equal(500, T(r).Heads.Sum(h => h.Width));       // as wide as the list of processes is there
        r.Shell.Width = 1040;
        Assert.Equal(690, T(r).Heads.Sum(h => h.Width));
    });

    // ------------------------------------------------------------------ Windows' own

    [Fact]
    public void Windows_own_history_with_the_helper() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        var late = new TaskCompletionSource<PlatformReply>();
        r.Admin["taskmgr.apphistory"] = _ => new(late.Task);
        await Open(r, admin: true);
        Assert.Equal("Reading Windows' own App history (administrator access is set up)...", P(r).SourceLine!.Text);
        Assert.Equal("Contoso Notes", Names(r));
        late.SetResult(ShellRig.Ok(Theirs));
        await Files(r);
        Assert.Null(P(r).SourceLine);
        Assert.Equal($"Resource usage since {Day(DateTimeOffset.Parse("2026-01-02T12:00:00Z").ToUnixTimeMilliseconds())} for current user account.", P(r).SinceLine.Text);
        Assert.Equal("Contoso Notes", Names(r));
        await All(r);
        Assert.Equal("Contoso Notes|Fabrikam Draw|Found|Gone|System work|Twice", Names(r));

        const string notes = "a:Made.Up.Notes_8wekyb3d8bbwe!App", draw = @"a:\Device\HarddiskVolume3\Apps\draw.exe", work = "a:System work";
        Assert.Equal(("0:01:00", "1,536.0 MB", "0 MB"), (C(r, notes, "cpu").Text, C(r, notes, "net").Text, C(r, notes, "metered").Text));
        Assert.Equal("Made-up basis", C(r, notes, "metered").Tip);
        Assert.Equal("Windows did not record live tile or notification traffic for this app", C(r, notes, "tiles").Tip);
        Assert.Equal("Windows did not record network use for this app", C(r, draw, "net").Tip);
        Assert.Equal("Windows did not report CPU time for this app", C(r, work, "cpu").Tip);

        // where the files are: a running process says which drive, else the one drive that has it
        Assert.Equal(@"C:\Apps\draw.exe", Row(r, draw).Row!.Path);
        Assert.Equal(@"D:\Apps\found.exe", Row(r, @"a:\Device\HarddiskVolume3\Apps\found.exe").Row!.Path);
        string Off(string key) => P(r).RowMenu(Row(r, key)).Last().Off ?? "";
        Assert.Equal((AppPaths.InPackage, AppPaths.NotAFile, AppPaths.TwoDrives, AppPaths.NoFile),
            (Off(notes), Off(work), Off(@"a:\Device\HarddiskVolume3\Apps\twice.exe"), Off(@"a:\Device\HarddiskVolume3\Apps\gone.exe")));
        // by its package, by its file, by its shown name
        foreach (var (key, hwnd) in new[] { (notes, "\"11\""), (draw, "13"), (work, "14") })
        {
            await Do(r, "switch", key);
            Assert.Equal(hwnd, r.Calls.Last(c => c.Is("taskview.activate")).Args["hwnd"]!.ToJsonString());
        }
    });

    [Fact]
    public void Windows_own_history_that_cannot_be_read_or_has_a_gap() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        r.AnswerAdmin("taskmgr.apphistory", """{"ok":false,"reason":"the made-up database is locked"}""");
        await Open(r, admin: true);
        Assert.Equal((StateKind.Ready, "Contoso Notes"), (r.Shell.State.Kind, Names(r)));
        Assert.True(P(r).SourceLine!.Bad);
        Assert.StartsWith("Windows' own App history could not be read (", P(r).SourceLine!.Text);
        Assert.EndsWith("so this is Mantle's own record.", P(r).SourceLine!.Text);

        r = Make(time);
        r.AnswerAdmin("taskmgr.apphistory", """{"ok":true,"scope":"allUsers","rows":[],"notes":["network use is missing","tiles are missing"]}""");
        await Open(r, admin: true);
        Assert.Equal(StateKind.Empty, r.Shell.State.Kind);
        Assert.Equal("Windows' App history: network use is missing; tiles are missing.", P(r).SourceLine!.Text);
        Assert.Equal(new HistoryLine("Resource usage since — for all user accounts.", "Windows did not say when its record began"), P(r).SinceLine);
    });

    // ------------------------------------------------------------------ what it does

    [Fact]
    public void The_row_menu() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time));
        await All(r);
        Assert.Equal("Switch to / - / Search online / Properties", P(r).RowMenu(Row(r, Pad)).Words());
        Assert.Equal("Windows did not let Mantle see where this app's file is", P(r).RowMenu(Row(r, Svc)).Last().Off);

        await Do(r, "search", Pad);
        Assert.Contains(r.Opened, o => o.ToString()!.Contains("Contoso%20Notes", StringComparison.Ordinal));
        r.Answer("taskmgr.properties", """{"ok":true}""");
        await Do(r, "properties", Draw);
        Assert.Equal(@"C:\Apps\draw.exe", r.Calls.Last(c => c.Is("taskmgr.properties")).Args["path"]!.GetValue<string>());
        r.Answer("taskmgr.properties", """{"ok":false,"reason":"made-up refusal"}""");
        await Do(r, "properties", Draw);
        Assert.StartsWith("Properties did not open: ", Said(r, Draw));
        await r.Pass(15_100);
        Assert.Equal("", Said(r, Draw));
    });

    [Fact]
    public void Switch_to_brings_its_window_up_or_says_why_not() => HostLoop.Run(async (loop, time) =>
    {
        var r = Make(time);
        var late = new TaskCompletionSource<PlatformReply>();
        r.Own["layouts.windows"] = _ => new(late.Task);
        await Open(r);
        await All(r);
        var going = Do(r, "switch", Svc);
        Assert.Equal("Opening svc.exe...", Said(r, Svc));
        late.SetResult(ShellRig.Ok("""{"windows":[]}"""));
        await going;
        Assert.Equal("svc.exe did not open: svc.exe is not running (no window of it is open on this desktop).", Said(r, Svc));
        Assert.Equal(NoteLook.Bad, Row(r, Svc).Note!.Look);
        Assert.Equal(0, r.Count("taskview.activate"));

        r.Fail("layouts.windows", "made up", PlatformOutcome.Failed);
        await Do(r, "switch", Svc);
        Assert.Contains("Mantle could not list the windows (", Said(r, Svc));

        // a made-up window; the window goes down after it when Settings say so
        r = await Open(Make(time));
        await r.Shell.SetAsync("minimizeOnUse", JsonValue.Create(true));
        T(r).Select(Pad);
        Assert.NotNull(P(r).Enter(Row(r, Pad)));
        await r.Settle();
        Assert.Equal(("", 1, 1), (Said(r, Pad), r.Count("taskview.activate"), r.Minimized));

        r = await Open(Make(time), test: true);
        await Do(r, "switch", Pad);
        Assert.True(r.Calls.Last(c => c.Is("taskview.activate")).Flag("dryRun"));
        Assert.StartsWith("Test Mantle", Said(r, Pad));
        Assert.Equal(0, r.Minimized);
    });

    [Theory]
    [InlineData(Pad, "11", 0)]      // its own dialog is in front already
    [InlineData(Draw, "13", 150)]   // the list gives this one's handle as a number
    [InlineData(Pad, "11", 0, ShellRig.NoAnswer, PlatformOutcome.TimedOut)]      // the answer came too late, the window did not
    public void A_refused_switch_that_worked_after_all_is_not_called_a_failure(string key, string hwnd, int late, string words = ShellRig.KeptFront, PlatformOutcome how = PlatformOutcome.Failed) => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time));
        await All(r);
        await r.Shell.SetAsync("minimizeOnUse", JsonValue.Create(true));
        var (said, _) = await r.Refused(words, ms => ms >= late, () => Do(r, "switch", key), how);
        Assert.True(said.Ok, said.Reason);
        Assert.Equal(("", 1), (Said(r, key), r.Minimized));
        Assert.All(r.Looked, h => Assert.Equal(hwnd, h));
        Assert.InRange(r.Looked.Count, late == 0 ? 1 : 2, late == 0 ? 1 : 7);
    });

    [Theory]
    [InlineData(ShellRig.KeptFront, false, 2, 7)]                                         // another app stays in front
    [InlineData("that window closed before Mantle could switch to it", false, 0, 0)]      // a refusal it does not look at the front for
    [InlineData(ShellRig.KeptFront, true, 0, 0)]                                          // a test run
    [InlineData(ShellRig.NoAnswer, false, 2, 7, PlatformOutcome.TimedOut)]                // no answer in time, and another app stays in front
    public void A_refused_switch_is_said_and_the_task_manager_stays(string words, bool test, int least, int most, PlatformOutcome how = PlatformOutcome.Failed) => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time), test);
        await r.Shell.SetAsync("minimizeOnUse", JsonValue.Create(true));
        var (said, ms) = await r.Refused(words, _ => least == 0, () => Do(r, "switch", Pad), how);
        Assert.Equal((false, "Contoso Notes did not open: " + words, 0), (said.Ok, Said(r, Pad), r.Minimized));
        Assert.InRange(r.Looked.Count, least, most);
        if (least > 0) Assert.InRange(ms, LateSwitch.WaitMs, LateSwitch.WaitMs + 200);
    });

    [Fact]
    public void Delete_usage_history() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time));
        await Do(r, "clear");
        Assert.Null(r.Shell.Asks.Now);              // as Windows: no question
        Assert.Equal("Usage history deleted.", P(r).DeleteLine?.Text);
        Assert.Equal((0, StateKind.Empty), (T(r).Count, r.Shell.State.Kind));
        Assert.Contains(Day(Ms(time)), P(r).SinceLine.Text);
        Assert.Equal("{}", r.Saved[AppRecord.SaveKey]!["apps"]!.ToJsonString());
        await r.Pass(15_100);
        Assert.Null(P(r).DeleteLine);

        r = Make(time);
        await Open(r);
        r.SaveWhy = "the disk is full";
        await Do(r, "clear");
        Assert.Equal(new HistoryLine("Usage history was not deleted: the disk is full.", Bad: true), P(r).DeleteLine);
        Assert.Equal("Contoso Notes", Names(r));

        r = await Open(Make(time), test: true);
        await Do(r, "clear");
        Assert.Equal("Test Mantle: usage history was not deleted.", P(r).DeleteLine?.Text);
        Assert.Equal("Contoso Notes", Names(r));

        // Windows' own cannot be deleted, and it says so
        r = Make(time);
        r.AnswerAdmin("taskmgr.apphistory", Theirs);
        await Open(r, admin: true);
        await Do(r, "clear");
        Assert.Contains("Windows' history, which Mantle cannot delete", P(r).DeleteLine?.Text);
        Assert.Equal("Contoso Notes", Names(r));
    });

    [Fact]
    public void Search_and_the_settings_that_belong_to_it() => HostLoop.Run(async (loop, time) =>
    {
        var r = await Open(Make(time));
        await All(r);
        r.Shell.SetSearch("fabr");
        await r.Pass(1);
        Assert.Equal("Fabrikam Draw", Names(r));
        r.Shell.SetSearch("zzz");
        await r.Pass(1);
        Assert.Equal((StateKind.NoResults, "Clear search"), (r.Shell.State.Kind, r.Shell.State.DoLabel));
        r.Shell.Open("settings");
        await r.Settle();
        var rows = ((SettingsPage)r.Shell.Page!).Cards.SelectMany(c => c.Rows).ToArray();
        Assert.Contains(rows, x => x.Key == "historyAllProcesses");
        Assert.Contains("apphistory", rows.Single(x => x.Key == "startPage").Choices.Select(c => c.Id));
    });
}
