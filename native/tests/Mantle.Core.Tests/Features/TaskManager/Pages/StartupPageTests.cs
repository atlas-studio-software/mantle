using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Features.TaskManager.Pages;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features.TaskManager.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.TaskManager.Pages;

/// <summary>Task Manager's Startup apps page over made-up entries (files-taskmgr.md, TM-359..387). Nothing here can reach a real one.</summary>
public class StartupPageTests
{
    const string List = "startup.list", Set = "startup.set", Meta = "taskmgr.startupmeta", Impact = "taskmgr.startupimpact";
    static readonly Func<ValueTask<OpAnswer>> SetUp = () => new(OpAnswer.Yes);

    static string Entry(string item, string name, bool on, string label = "Registry, this user", string? command = null, string disabledAt = "null") =>
        $$"""{"item":"{{item}}","name":"{{name}}","source":"hkcu","sourceLabel":"{{label}}","scope":"user","command":"{{command ?? $"C:\\\\Apps\\\\{item}.exe --quiet"}}","enabled":{{(on ? "true" : "false")}},"disabledAt":{{disabledAt}},"canToggle":true}""";
    static readonly double When = new DateTimeOffset(2026, 11, 2, 15, 4, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
    static string[] Some(bool syncOn = true) => new[]
    {
        Entry("sync", "Northwind Sync", syncOn),
        Entry("mail", "Contoso Mail", true, "Startup folder, this user"),
        Entry("draw", "Fabrikam Draw", false, disabledAt: When.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        Entry("chat", "Contoso Chat", true, "Registry, every user"),
        Entry("old", "Old Helper", false),
    };
    static string Items(string[] rows, string problems = "") => $$"""{"ok":true,"elevated":false,"items":[{{string.Join(",", rows)}}],"problems":[{{problems}}]}""";
    static string File(string item, string? publisher) =>
        $$"""{"command":"C:\\Apps\\{{item}}.exe --quiet","path":"C:\\Apps\\{{item}}.exe","publisher":{{(publisher is null ? "null" : $"\"{publisher}\"")}},"impact":null,"diskIO":null,"cpuMs":null}""";
    static string Files(string bios = "7.4") => $$"""
        {"biosSec":{{bios}},"rows":[{{File("sync", "Northwind")}},{{File("mail", "Contoso")}},{{File("draw", "Fabrikam")}},{{File("chat", "Contoso")}},
          {"command":"C:\\Apps\\old.exe --quiet","path":null,"publisher":null}],"why":{"impact":"administrators only"},"ms":3}
        """;
    const string Measured = """
        {"ok":true,"source":"wdi","note":null,"rows":[
          {"item":"sync","name":"Northwind Sync","impact":"High","cpuMs":2100,"diskIO":39845888,"enabled":true},
          {"item":"mail","name":"Contoso Mail","impact":"Low","cpuMs":120,"diskIO":1048576,"enabled":true},
          {"item":"draw","name":"Fabrikam Draw","impact":"High","cpuMs":900,"diskIO":2097152,"enabled":false}]}
        """;

    static void T(Func<ShellRig, Task> body, Action<ShellRig>? first = null, bool test = false, bool admin = true, Func<ValueTask<OpAnswer>>? setUp = null) => HostLoop.Run(async (_, time) =>
    {
        var r = new ShellRig(time);
        r.Answer("taskmgr.snapshot", ShellRig.Snap(1000, ShellRig.Proc(10, "sync.exe")));
        r.Answer(List, Items(Some()));
        r.Answer(Meta, Files());
        r.AnswerAdmin(Impact, Measured);
        r.Answer("taskmgr.properties", """{"ok":true}""");
        r.Own[Set] = a => new(ShellRig.Ok(a["dryRun"] is null ? """{"ok":true,"item":{"enabled":false}}""" : """{"ok":true,"dryRun":true,"wouldBe":false,"wouldRefuse":null}"""));
        first?.Invoke(r);
        await Open(r, test, admin, setUp);
        await body(r);
        r.Shell.Close();
    });
    static async Task Open(ShellRig r, bool test = false, bool admin = true, Func<ValueTask<OpAnswer>>? setUp = null)
    {
        r.Start(test, admin, setUp, ("startup", () => new StartupPage()), ("details", () => new ListPage("Details", 60)));
        r.Shell.Open("startup");
        r.Shell.View(true, true);
        await r.Settle(); await r.Settle();
    }

    static Table<StartupRow> Tab(ShellRig r) => (Table<StartupRow>)r.Shell.Page!.Table!;
    static TableItem<StartupRow> Row(ShellRig r, string item) => Tab(r)["s" + item] ?? throw new InvalidOperationException("no row " + item);
    static string[] Order(ShellRig r) => Tab(r).Rows.Select(i => i.Row!.Item).ToArray();
    static Cell Cell(ShellRig r, string item, string column)
    {
        if (!Tab(r).IsShown(column)) Tab(r).SetShown(column, true);
        return Row(r, item).Cells[Tab(r).Heads.ToList().FindIndex(h => h.Id == column)];
    }
    static string Said(ShellRig r, string item) => Row(r, item).Note?.Text ?? "";
    static string Bar(ShellRig r) => string.Join(" / ", r.Shell.Commands.Skip(1).Select(c => c.Off is null ? c.Label : $"({c.Label})"));
    static Task<OpAnswer> Pick(ShellRig r, string id, string? item = null) => r.Shell.PickAsync(id, item is null ? null : Row(r, item)).AsTask();
    static ShellRig.Sent[] Sets(ShellRig r) => r.Calls.Where(c => c.Is(Set)).ToArray();

    // ---------------------------------------------------------------- the list

    [Fact]
    public void Every_entry_is_drawn_in_four_columns_by_name_with_the_BIOS_time() => T(r =>
    {
        Assert.Equal("Startup apps", r.Shell.Title);
        Assert.Equal("Last BIOS time: 7.4 seconds", r.Shell.Page!.Extra);
        Assert.Equal(new[] { "Name", "Publisher", "Status", "Startup impact" }, Tab(r).Heads.Select(h => h.Title));
        Assert.Equal(new[] { "chat", "mail", "draw", "sync", "old" }, Order(r));
        Assert.Equal(new[] { "Northwind Sync", "Northwind", "Enabled", "High" }, Row(r, "sync").Cells.Select(c => c.Text));
        Assert.Null(Row(r, "sync").Cells[0].Mark);
        // off: Windows measured it once, but it costs nothing now
        Assert.Equal(new[] { "Fabrikam Draw", "Fabrikam", "Disabled", "None" }, Row(r, "draw").Cells.Select(c => c.Text));
        Assert.NotNull(Row(r, "draw").Cells[0].Mark);
        Assert.Empty(r.Shell.Notes);
        return Task.CompletedTask;
    });

    [Fact]
    public void Its_files_are_asked_for_by_the_lists_own_commands_once() => T(async r =>
    {
        var asked = r.Calls.Where(c => c.Is(Meta)).ToArray();
        Assert.Equal(5, Assert.Single(asked).Args["commands"]!.AsArray().Count);
        Assert.True(r.Calls.FindIndex(c => c.Is(List)) < r.Calls.FindIndex(c => c.Is(Meta)));
        Assert.All(r.Calls.Where(c => c.Is(Impact)), c => Assert.True(c.Admin));
        // a new entry brings its own question
        r.Answer(List, Items(Some().Append(Entry("new", "Contoso New", true)).ToArray()));
        for (var i = 0; i < 11; i++) await r.Pass(1000);
        await r.Settle();
        Assert.Equal(2, r.Count(Meta));
        Assert.Equal(6, r.Calls.Last(c => c.Is(Meta)).Args["commands"]!.AsArray().Count);
    });

    [Fact]
    public void Impact_sorts_by_weight_not_by_letter() => T(r =>
    {
        Tab(r).SortBy("impact");
        var words = Tab(r).Rows.Select(i => i.Row!.Impact).OfType<string>().Distinct().ToArray();
        Assert.True(words.SequenceEqual(new[] { "High", "Low", "None" }) || words.SequenceEqual(new[] { "None", "Low", "High" }), string.Join(" ", words));
        return Task.CompletedTask;
    });

    [Fact]
    public void The_other_columns_are_chosen_from_the_heading_and_kept() => T(async r =>
    {
        r.Shell.ShowHeadMenu();
        var titles = Tab(r).Choices().Select(c => c.Title).ToArray();
        Assert.All(new[] { "Publisher", "Status", "Startup impact", "Startup type", "Disk I/O at startup", "CPU at startup", "Running now", "Disabled time", "Command line" }, t => Assert.Contains(t, titles));
        r.Shell.CloseMenu();
        Assert.Equal("Registry", Cell(r, "sync", "type").Text);
        Assert.Equal("Registry, this user", Cell(r, "sync", "type").Tip);
        Assert.Equal("Folder", Cell(r, "mail", "type").Text);
        Assert.Equal("38.0 MB", Cell(r, "sync", "diskIO").Text);
        Assert.Equal("2,100 ms", Cell(r, "sync", "cpuMs").Text);
        Assert.Equal("Running", Cell(r, "sync", "running").Text);
        Assert.Equal(("", false), (Cell(r, "mail", "running").Text, Cell(r, "mail", "running").Missing));
        Assert.Equal("", Cell(r, "sync", "disabledAt").Text);
        Assert.Equal("11/2/2026 3:04 PM", Cell(r, "draw", "disabledAt").Text);
        Assert.Equal(@"C:\Apps\sync.exe --quiet", Cell(r, "sync", "cmdline").Text);
        await r.Settle();
        r.Shell.Close();
        await Open(r);                                                       // the next window
        Assert.Equal(10, Tab(r).Heads.Count);
    });

    [Fact]
    public void What_is_not_known_is_a_dash_with_its_reason() => T(r =>
    {
        Assert.True(Cell(r, "old", "publisher").Missing);
        Assert.Contains("names no publisher", Cell(r, "old", "publisher").Tip);
        Assert.Equal("Windows did not record when it was disabled", Cell(r, "old", "disabledAt").Tip);
        Assert.Equal("Mantle could not tell whether it is running", Cell(r, "old", "running").Tip);
        Assert.True(Cell(r, "chat", "impact").Missing);
        Assert.Contains("Windows has not measured this one yet", Cell(r, "chat", "impact").Tip);
        Assert.True(Cell(r, "chat", "cpuMs").Missing);
        Assert.StartsWith("Windows has not measured its CPU time at startup", Cell(r, "chat", "cpuMs").Tip);
        Assert.True(Cell(r, "chat", "diskIO").Missing);
        Assert.StartsWith("Windows has not measured its disk use at startup", Cell(r, "chat", "diskIO").Tip);
        return Task.CompletedTask;
    });

    [Fact]
    public void Without_the_administrator_helper_the_impact_says_what_it_needs() => T(r =>
    {
        Assert.True(Cell(r, "sync", "impact").Missing);
        Assert.Contains("keeps it for administrators", Cell(r, "sync", "impact").Tip);
        Assert.Contains("Set up administrator access", Cell(r, "sync", "impact").Tip);
        Assert.All(new[] { "cpuMs", "diskIO" }, c => Assert.Equal(Cell(r, "sync", "impact").Tip, Cell(r, "sync", c).Tip));
        Assert.Equal("None", Cell(r, "draw", "impact").Text);
        Assert.Equal(StateKind.Ready, r.Shell.State.Kind);
        return Task.CompletedTask;
    }, admin: false);

    [Fact]
    public void A_measurement_that_fails_says_why() => T(r =>
    {
        Assert.Contains("could not be read through the administrator helper", Cell(r, "sync", "impact").Tip);
        Assert.Contains("the file is locked", Cell(r, "sync", "impact").Tip);
        return Task.CompletedTask;
    }, r => r.Admin[Impact] = _ => new(PlatformReply.Fail(PlatformOutcome.Failed, "the file is locked")));

    [Fact]
    public void An_unknown_BIOS_time_is_said_in_words() => T(r =>
    {
        Assert.Equal("Last BIOS time: Windows did not record it on this PC", r.Shell.Page!.Extra);
        return Task.CompletedTask;
    }, r => r.Answer(Meta, Files("null")));

    [Fact]
    public void A_list_that_cannot_be_read_says_why_and_none_is_not_a_failure()
    {
        T(r =>
        {
            Assert.Equal(StateKind.Failed, r.Shell.State.Kind);
            Assert.Contains("the registry did not answer", r.Shell.State.Text);
            Assert.Equal(0, r.Count(Meta));
            return Task.CompletedTask;
        }, r => r.Fail(List, "the registry did not answer"));
        T(r =>
        {
            Assert.Equal((StateKind.Empty, "There are no startup items to display."), (r.Shell.State.Kind, r.Shell.State.Text));
            return Task.CompletedTask;
        }, r => r.Answer(List, Items(Array.Empty<string>())));
    }

    [Fact]
    public void Half_a_list_is_shown_with_what_is_missing() => T(async r =>
    {
        Assert.Equal(5, Order(r).Length);
        Assert.Contains(r.Shell.Notes, n => n.Text == "Part of this list could not be read: the startup folder is not there");
        r.Shell.Go("details");
        Assert.Empty(r.Shell.Notes);
        await r.Settle();
    }, r => r.Answer(List, Items(Some(), "\"the startup folder is not there\"")));

    [Fact]
    public void Details_that_cannot_be_read_leave_the_list_and_say_so() => T(r =>
    {
        Assert.Equal(5, Order(r).Length);
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains("startup details") && n.Text.Contains("it crashed"));
        Assert.Contains("it crashed", Cell(r, "sync", "publisher").Tip);
        Assert.Null(r.Shell.Page!.Extra);
        return Task.CompletedTask;
    }, r => r.Fail(Meta, "it crashed"));

    [Fact]
    public void It_is_read_every_ten_seconds_and_only_on_screen() => T(async r =>
    {
        int was = r.Count(List);
        for (var i = 0; i < 21; i++) await r.Pass(1000);
        Assert.InRange(r.Count(List) - was, 1, 3);
        r.Shell.Go("details");
        await r.Settle();
        was = r.Count(List);
        for (var i = 0; i < 21; i++) await r.Pass(1000);
        Assert.Equal(was, r.Count(List));
    });

    [Fact]
    public void Keys_letters_and_search() => T(async r =>
    {
        var t = Tab(r);
        t.Press(TableKey.Home, 5); t.Press(TableKey.Down, 5);
        Assert.Equal("smail", t.Selected!.Key);
        t.Press(TableKey.End, 5);
        Assert.Equal("sold", t.Selected!.Key);
        t.Letter('n', 5000); t.Letter('o', 5100);
        Assert.Equal("ssync", t.Selected!.Key);
        Assert.Equal(TableAsk.Menu, t.Press(TableKey.Menu, 5));
        var before = r.Calls.Count;
        await r.Shell.EnterAsync();                                           // Enter does nothing here
        Assert.Equal((before, 0), (r.Calls.Count, r.Opened.Count));
        r.Shell.SetSearch("fabrikam");
        Assert.Equal(new[] { "draw" }, Order(r));
        r.Shell.SetSearch("northwind");
        Assert.Equal(new[] { "sync" }, Order(r));
        r.Shell.SetSearch("zzzz");
        Assert.Equal(StateKind.NoResults, r.Shell.State.Kind);
    });

    // ---------------------------------------------------------------- the bar and the menu

    [Fact]
    public void The_bar_and_the_menu_go_by_the_entry() => T(r =>
    {
        Assert.Equal("(Enable) / (Properties)", Bar(r));
        Assert.Contains("choose an app first", r.Shell.Commands[1].Off);
        Tab(r).Select("ssync");
        Assert.Equal("Disable / Properties", Bar(r));
        Tab(r).Select("sdraw");
        Assert.Equal("Enable / Properties", Bar(r));
        Tab(r).Select("sold");
        Assert.Equal("Enable / (Properties)", Bar(r));
        Assert.Equal("Windows did not say where its file is", r.Shell.Commands[2].Off);
        r.Shell.ShowRowMenu("ssync");
        Assert.Equal("Disable / - / Open file location / Search online / Properties", r.Shell.Menu!.Model.Items.Words());
        r.Shell.ShowRowMenu("sdraw");
        Assert.Equal("Enable / - / Open file location / Search online / Properties", r.Shell.Menu!.Model.Items.Words());
        r.Shell.ShowRowMenu("sold");
        Assert.Equal("Enable / - / (Open file location) / Search online / (Properties)", r.Shell.Menu!.Model.Items.Words());
        return Task.CompletedTask;
    });

    [Fact]
    public void Open_file_location_search_online_and_properties() => T(async r =>
    {
        await Pick(r, "reveal", "sync");
        await Pick(r, "search", "sync");
        Assert.Equal((Outside.Reveal, @"C:\Apps\sync.exe"), r.Opened[0]);
        Assert.Equal(Outside.Url, r.Opened[1].What);
        Assert.EndsWith("q=Northwind%20Sync", r.Opened[1].Arg);
        Tab(r).Select("ssync");
        await Pick(r, "props");
        Assert.Equal(@"C:\Apps\sync.exe", (string?)r.Calls.Last(c => c.Is("taskmgr.properties")).Args["path"]);
        Assert.Empty(r.Shell.Notes);
        r.OpenWhy = "it is not there";
        await Pick(r, "reveal", "sync");
        Assert.Contains(r.Shell.Notes, n => n.Text.Contains("The file location did not open") && n.Text.Contains("it is not there"));
        Assert.Empty(Sets(r));
    });

    // ---------------------------------------------------------------- the switch

    [Fact]
    public void Disable_is_found_out_first_then_done_and_the_list_is_read_again() => T(async r =>
    {
        r.Own[Set] = a =>
        {
            if (a["dryRun"] is not null) return new(ShellRig.Ok("""{"ok":true,"dryRun":true,"wouldBe":false,"wouldRefuse":null}"""));
            r.Answer(List, Items(Some(syncOn: false)));
            return new(ShellRig.Ok("""{"ok":true,"item":{"enabled":false}}"""));
        };
        Tab(r).Select("ssync");
        await Pick(r, "disable");
        await r.Settle();
        Assert.Equal(new[] { true, false }, Sets(r).Select(c => c.Flag("dryRun")));
        Assert.All(Sets(r), c => Assert.Equal(("sync", false), ((string?)c.Args["item"], (bool?)c.Args["on"])));
        Assert.Equal(("Disabled", NoteLook.Good), (Said(r, "sync"), Row(r, "sync").Note!.Look));
        Assert.Equal(("Disabled", "None"), (Cell(r, "sync", "status").Text, Cell(r, "sync", "impact").Text));
        Assert.Equal("Enable / Properties", Bar(r));
        Assert.Null(r.Shell.Asks.Now);
        await r.Pass(15100);
        Assert.Equal("", Said(r, "sync"));
    });

    [Theory, InlineData("disable", "sync", "Disabling..."), InlineData("enable", "draw", "Enabling...")]
    public void While_it_is_being_done_the_row_says_so_and_the_switch_waits(string op, string item, string busy) => T(async r =>
    {
        var wait = new TaskCompletionSource<PlatformReply>();
        r.Own[Set] = a => a["dryRun"] is null ? new(wait.Task) : new(ShellRig.Ok("""{"ok":true,"dryRun":true}"""));
        Tab(r).Select("s" + item);
        var going = Pick(r, op);
        await r.Settle();
        Assert.Equal(busy, Said(r, item));
        Assert.Contains("Mantle is still waiting", r.Shell.Commands[1].Off);
        wait.SetResult(ShellRig.Ok("""{"ok":true}"""));
        await going;
        Assert.Null(r.Shell.Commands[1].Off);
    });

    [Fact]
    public void Enable_from_the_menu_and_a_stale_menu_does_nothing_twice() => T(async r =>
    {
        await Pick(r, "enable", "draw");
        Assert.All(Sets(r), c => Assert.Equal(("draw", true), ((string?)c.Args["item"], (bool?)c.Args["on"])));
        Assert.Equal("Enabled", Said(r, "draw"));
        await Pick(r, "enable", "sync");                                      // already on
        Assert.Equal(2, Sets(r).Length);
    });

    [Theory, InlineData("disable", "sync", "Test Mantle: not disabled."), InlineData("enable", "draw", "Test Mantle: not enabled.")]
    public void A_test_Mantle_only_finds_out(string op, string item, string said) => T(async r =>
    {
        await Pick(r, op, item);
        Assert.True(Assert.Single(Sets(r)).Flag("dryRun"));
        Assert.Equal(said, Said(r, item));
    }, test: true);

    [Fact]
    public void A_question_of_the_helper_is_asked_and_a_yes_is_sent_once()
    {
        static void Asks(ShellRig r) => r.Own[Set] = a => new(ShellRig.Ok(a["confirmed"] is null
            ? """{"ok":false,"needsConfirm":true,"title":"Turn off Northwind Sync?","text":"Files stop syncing.","button":"Turn off"}""" : """{"ok":true}"""));
        T(async r =>
        {
            var going = Pick(r, "disable", "sync");
            await r.Settle();
            Assert.Equal(("Turn off Northwind Sync?", "Turn off"), (r.Shell.Asks.Now!.Title, r.Shell.Asks.Now.Question.Ok));
            r.Shell.Asks.Now.Cancel();
            await going;
            Assert.Single(Sets(r));
            Assert.Equal("", Said(r, "sync"));
        }, Asks);
        T(async r =>
        {
            var going = Pick(r, "disable", "sync");
            await r.Settle();
            await r.Shell.Asks.Now!.PressAsync("ok");
            await going;
            Assert.Equal(new[] { false, true }, Sets(r).Select(c => c.Flag("confirmed")));
            Assert.Equal("Disabled", Said(r, "sync"));
        }, Asks);
    }

    [Theory]
    [InlineData("""{"ok":true,"dryRun":true,"wouldBe":true,"wouldRefuse":"Changing this entry needs administrator rights."}""")]
    [InlineData("""{"ok":false,"needsAdmin":true,"reason":"Changing this entry needs administrator rights."}""")]
    public void An_entry_for_every_user_says_so_and_offers_nothing_that_would_not_help(string answer) => T(async r =>
    {
        await Pick(r, "disable", "chat");
        Assert.Single(Sets(r));
        Assert.DoesNotContain(Sets(r), c => c.Admin);
        var n = Row(r, "chat").Note!;
        Assert.StartsWith("Not disabled: Changing this entry needs administrator rights. It is a startup entry for every user of this PC", n.Text);
        Assert.Equal((NoteLook.Bad, null), (n.Look, n.Do));
    }, r => r.Answer(Set, answer), admin: false, setUp: SetUp);

    [Fact]
    public void The_helpers_own_finding_is_said_in_a_test_Mantle() => T(async r =>
    {
        r.Answer(Set, """{"ok":true,"dryRun":true,"reason":"Windows would keep it off"}""");
        await Pick(r, "enable", "draw");
        Assert.Equal("Windows would keep it off", Said(r, "draw"));
        await r.Pass(15100);
        Assert.Equal("", Said(r, "draw"));
    }, test: true);

    [Fact]
    public void The_columns_have_Electrons_widths() => T(r =>
    {
        foreach (var c in new[] { "type", "diskIO", "cpuMs", "running", "disabledAt", "cmdline" }) Tab(r).SetShown(c, true);
        var w = Tab(r).Heads.ToDictionary(h => h.Id, h => h.Width);
        Assert.True(w["name"] >= 200);
        Assert.Equal(new double[] { 190, 96, 120, 110, 130, 110, 100, 150, 280 },
            new[] { "publisher", "status", "impact", "type", "diskIO", "cpuMs", "running", "disabledAt", "cmdline" }.Select(c => w[c]));
        return Task.CompletedTask;
    });

    [Fact]
    public void Turning_on_that_fails_has_its_reason() => T(async r =>
    {
        r.Own[Set] = a => new(ShellRig.Ok(a["dryRun"] is null ? """{"ok":false,"reason":"The entry is gone"}""" : """{"ok":true,"dryRun":true}"""));
        await Pick(r, "enable", "draw");
        Assert.Equal(("Not enabled: The entry is gone", NoteLook.Bad), (Said(r, "draw"), Row(r, "draw").Note!.Look));
    });

    [Fact]
    public void A_failure_has_its_reason_and_stays() => T(async r =>
    {
        r.Own[Set] = a => new(ShellRig.Ok(a["dryRun"] is null ? """{"ok":false,"reason":"The entry is gone"}""" : """{"ok":true,"dryRun":true}"""));
        await Pick(r, "disable", "sync");
        Assert.Equal(("Not disabled: The entry is gone", NoteLook.Bad), (Said(r, "sync"), Row(r, "sync").Note!.Look));
        await r.Pass(30000);
        Assert.StartsWith("Not disabled", Said(r, "sync"));
        Assert.Equal("Enabled", Cell(r, "sync", "status").Text);              // the switch shows what is true
    });
}
