using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Layouts;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Layouts;

// Putting a layout back and taking it back, on a made-up Windows (lib/features/layouts.test.js, "the engine on a fake
// sidecar"). No real window is read or moved.
public class LayoutsRunTests
{
    /// A made-up Windows: its open windows, the ones that appear later, the ones it will not move.
    sealed class Desk
    {
        public readonly List<LayoutWindow> Open = new();
        public readonly List<(double At, LayoutWindow W)> Later = new();
        public readonly Dictionary<string, string> Refuse = new();
        public List<LayoutMonitor> Monitors = [Lay.M125];
        public readonly List<(string Verb, JsonObject Args)> Calls = new();
        public readonly List<(string Exe, string[] Args)> Started = new();
        public readonly List<string> Log = new();
        public string? Down, StartFails;
        public int DownAfterReads = int.MaxValue;
        public Func<JsonObject, LayoutRect>? Lands;
        public Func<string, bool> Exists = p => !p.Contains("Nope", StringComparison.Ordinal);
        readonly ManualTime _time;
        readonly HostClock _clock;
        public Desk(ManualTime time, params LayoutWindow[] open) { _time = time; _clock = new HostClock(time); Open.AddRange(open); }

        public IEnumerable<JsonObject> Places => Calls.Where(c => c.Verb == "layouts.place").Select(c => c.Args);
        public string[] Placed => Places.Select(a => (string)a["hwnd"]!).ToArray();

        static JsonObject R(LayoutRect r) => new() { ["x"] = r.X, ["y"] = r.Y, ["w"] = r.W, ["h"] = r.H };

        ValueTask<PlatformReply> Send(string verb, JsonObject args, TimeSpan _)
        {
            Calls.Add((verb, args));
            if (Calls.Count(c => c.Verb == "layouts.windows") > DownAfterReads) return new(PlatformReply.Fail(PlatformOutcome.Failed, "sidecar not running"));
            if (Down != null) return new(PlatformReply.Fail(PlatformOutcome.Failed, Down));
            switch (verb) {
                case "layouts.windows": {
                    var ws = Open.Concat(Later.Where(l => _clock.NowMs - Start >= l.At).Select(l => l.W));
                    return Ok(new JsonObject {
                        ["monitors"] = new JsonArray(Monitors.Select(m => (JsonNode)new JsonObject { ["id"] = m.Id, ["device"] = m.Device, ["primary"] = m.Primary, ["dpi"] = m.Dpi, ["bounds"] = R(m.Bounds), ["work"] = R(m.Work) }).ToArray()),
                        ["windows"] = new JsonArray(ws.Select(w => (JsonNode)new JsonObject { ["hwnd"] = w.Hwnd, ["pid"] = w.Pid, ["exe"] = w.Exe, ["aumid"] = w.Aumid, ["title"] = w.Title, ["state"] = w.State,
                            ["ours"] = w.Ours, ["elevated"] = w.Elevated, ["monitor"] = w.Monitor, ["desc"] = w.Desc, ["frame"] = R(w.Frame!.Value), ["normal"] = R(w.Normal!.Value) }).ToArray()),
                    });
                }
                case "layouts.place":
                    if (Refuse.TryGetValue((string)args["hwnd"]!, out string? no)) return new(PlatformReply.Fail(PlatformOutcome.Failed, no));
                    if (args["dryRun"] != null) return Ok(new JsonObject { ["dryRun"] = true, ["would"] = "put its frame at somewhere" });
                    return Ok(new JsonObject { ["placed"] = true, ["already"] = false, ["state"] = args["state"]!.DeepClone(), ["exact"] = true,
                        ["frame"] = Lands != null ? R(Lands(args)) : args["frame"]!.DeepClone() });
                case "launch":
                    return Ok(new JsonObject { ["ok"] = true });
                default:
                    return new(PlatformReply.Fail(PlatformOutcome.Failed, "unknown command " + verb));
            }
            static ValueTask<PlatformReply> Ok(JsonObject o) => new(PlatformReply.Success(Lay.J(o.ToJsonString())));
        }
        double Start => 0;

        public LayoutsRunDeps Deps(bool test = false, bool dryRun = false, Func<bool>? stopped = null) => new(Send, _clock, Exists, (exe, args) => {
            Started.Add((exe, args.ToArray()));
            return new((StartFails == null, StartFails));
        }) { Test = test, DryRun = dryRun, Quartz = Lay.Quartz, Log = Log.Add, Stopped = stopped ?? (() => false) };

        /// Runs a step to its end with the made-up clock moving.
        public async Task<T> Go<T>(Task<T> t)
        {
            for (int i = 0; i < 4000 && !t.IsCompleted; i++) { await Task.Yield(); _time.AdvanceMs(10); }
            Assert.True(t.IsCompleted, "it never finished");
            return await t;
        }
    }

    static void On(Func<ManualTime, Task> body) => HostLoop.Run(async (_, time) => await body(time));

    static readonly LayoutRect Small = new(0, 44, 10, 10);
    static LayoutWindow Q => Lay.W("11", Lay.Quartz.Candidates[1], "Video 5 - Quartz", frame: Small, normal: Small, pid: 1);
    static LayoutWindow N => Lay.W("12", @"C:\Apps\notes\Notes.exe", "Biology - Notes", frame: Small, normal: Small, pid: 2);
    static LayoutWindow Admin => Lay.W("13", @"C:\Apps\admin\Tool.exe", frame: Small, normal: Small, pid: 3);
    static LayoutWindow Other => Lay.W("99", @"C:\Other\Unrelated.exe", "not in the layout", frame: Small, normal: Small, pid: 9);
    static LayoutWindow Term => Lay.W("21", @"C:\WT\WindowsTerminal.exe", "PowerShell", Lay.Terminal, Small, normal: Small, pid: 4);

    static SavedLayout Work => new("Work", null, [
        Lay.E("Quartz", Lay.Quartz.Candidates[1], title: "Video 4 - Quartz"),
        Lay.E("Notes", @"C:\Apps\notes\Notes.exe", title: "Biology - Notes"),
        Lay.E("Terminal", @"C:\WT\WindowsTerminal.exe", Lay.Terminal),
        Lay.E("Notion", @"C:\Nope\Notion.exe"),
        Lay.E("Admin tool", @"C:\Apps\admin\Tool.exe"),
    ]);

    [Fact]
    public void A_restore_moves_only_the_layouts_windows_opens_a_missing_app_once_and_says_the_rest() => On(async time => {
        var d = new Desk(time, Q, N, Admin, Other);
        d.Refuse["13"] = "Admin tool runs as administrator, and Windows does not let Mantle (which does not) move its windows (UIPI)";
        d.Later.Add((1200, Term));
        var r = await d.Go(LayoutsRun.RestoreAsync(Work, d.Deps()));
        Assert.True(r.Ok);
        Assert.Equal("Work: 2 placed, 1 opened, 1 not found, 1 couldn’t be moved", r.Text);
        Assert.DoesNotContain("99", d.Placed);
        Assert.Contains("11", d.Placed);
        Assert.Contains("12", d.Placed);
        Assert.Contains("21", d.Placed);
        Assert.Single(d.Calls, c => c.Verb == "launch");
        Assert.Empty(d.Started);
        Assert.Contains("Notion isn't installed any more", r.Lines!);
        Assert.Contains(r.Lines!, l => l.StartsWith("Admin tool runs as administrator", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Lines!, l => l.Contains("UIPI") || l.Contains("(which does not)"));
        Assert.Equal((1, 1), (r.Counts!.Refused, r.Counts.NotFound));
        Assert.Equal(new[] { "11", "12" }, r.Undo!.Select(u => u.Hwnd).Order());
        Assert.All(r.Undo!, u => Assert.Equal((("normal"), Small), (u.State, u.Frame)));
    });

    [Fact]
    public void An_undo_puts_exactly_those_windows_back_where_they_were() => On(async time => {
        LayoutUndoItem[] items = [new("11", 1, "Quartz", "normal", Small), new("12", 2, "Notes", "normal", Small)];
        var d = new Desk(time, Q, N, Other);
        var u = await d.Go(LayoutsRun.UndoAsync("Work", items, d.Deps()));
        Assert.True(u.Ok);
        Assert.Equal("Work: 2 windows back where they were", u.Text);
        Assert.Empty(u.Lines!);
        Assert.Equal(new[] { "11", "12" }, d.Placed.Order());
        Assert.All(d.Places, a => {
            Assert.Equal("normal", (string)a["state"]!);
            Assert.Equal((0d, 44d), ((double)a["frame"]!["x"]!, (double)a["frame"]!["y"]!));
            Assert.Null(a["dryRun"]);
            Assert.NotNull(a["pid"]);
        });
        d = new Desk(time, Q, N);
        d.Refuse["12"] = "that window has closed";
        u = await d.Go(LayoutsRun.UndoAsync("Work", items, d.Deps()));
        Assert.Equal("Work: 1 window back where it was", u.Text);
        Assert.Equal(new[] { "Notes: that window has closed" }, u.Lines);
        d.Refuse["11"] = "that window has closed";
        u = await d.Go(LayoutsRun.UndoAsync("Work", items, d.Deps()));
        Assert.Equal((true, "Work: no window could be put back", 2), (u.Ok, u.Text, u.Lines!.Count));
        u = await d.Go(LayoutsRun.UndoAsync("Work", [], d.Deps()));
        Assert.False(u.Ok);
        Assert.Contains("nothing to undo", u.Reason);
    });

    [Fact]
    public void A_maximised_or_minimised_window_goes_back_that_way_with_its_restore_size() => On(async time => {
        LayoutRect n1 = new(100, 144, 700, 500), n2 = new(300, 244, 800, 600);
        var d = new Desk(time, N with { Hwnd = "41", State = "max", Frame = new(0, 44, 1920, 1036), Normal = n1 }, Q with { Hwnd = "42", State = "min", Frame = new(-32000, -32000, 160, 28), Normal = n2 });
        var r = await d.Go(LayoutsRun.RestoreAsync(Work with { Entries = Work.Entries.Take(2).ToList() }, d.Deps()));
        Assert.Equal(("max", n1), r.Undo!.Where(u => u.Hwnd == "41").Select(u => (u.State, u.Frame)).Single());
        Assert.Equal(("min", n2), r.Undo!.Where(u => u.Hwnd == "42").Select(u => (u.State, u.Frame)).Single());
        d.Calls.Clear();
        await d.Go(LayoutsRun.UndoAsync("Work", r.Undo, d.Deps()));
        Assert.Equal(new[] { "41:max", "42:min" }, d.Places.Select(a => $"{a["hwnd"]}:{a["state"]}").Order());
    });

    [Fact]
    public void A_dry_run_moves_and_starts_nothing_and_leaves_nothing_to_undo() => On(async time => {
        var d = new Desk(time, Q, N, Admin) { Exists = _ => true };
        var r = await d.Go(LayoutsRun.RestoreAsync(Work, d.Deps(dryRun: true)));
        Assert.Equal("Work (dry run): would place 3, would open 2", r.Text);
        Assert.All(d.Places, a => Assert.True((bool)a["dryRun"]!));
        Assert.Empty(d.Started);
        Assert.DoesNotContain(d.Calls, c => c.Verb == "launch");
        Assert.True(r.Undo is null or { Count: 0 });
    });

    [Fact]
    public void In_a_test_run_the_users_windows_are_only_a_dry_run() => On(async time => {
        var d = new Desk(time, Q with { Ours = false }, N with { Ours = false }, Admin with { Ours = false }) { Exists = _ => true };
        var r = await d.Go(LayoutsRun.RestoreAsync(Work, d.Deps(test: true)));
        Assert.Contains("(dry run): would place 3, would open 2", r.Text);
        Assert.NotEmpty(d.Places);
        Assert.All(d.Places, a => Assert.True((bool)a["dryRun"]!));
        Assert.Empty(d.Started);
        Assert.DoesNotContain(d.Calls, c => c.Verb == "launch");
    });

    [Fact]
    public void An_app_that_shows_no_window_or_does_not_start_is_said_and_never_named_in_the_log() => On(async time => {
        var d = new Desk(time) { Exists = _ => true };
        var r = await d.Go(LayoutsRun.RestoreAsync(Work with { Entries = [Work.Entries[0]] }, d.Deps()));
        Assert.Equal(1, r.Counts!.NotFound);
        Assert.Contains(r.Lines!, l => l.Contains("no window of it showed within 10 s"));
        Assert.Contains("started a program for layout (1 window to place)", d.Log);
        Assert.DoesNotContain(d.Log, l => l.Contains("quartz", StringComparison.OrdinalIgnoreCase) || l.Contains(".exe"));
        Assert.Equal(new[] { Lay.Quartz.Dir }, Assert.Single(d.Started).Args);

        d = new Desk(time) { Exists = _ => true, StartFails = "the program is not there" };
        r = await d.Go(LayoutsRun.RestoreAsync(Work with { Entries = [Work.Entries[1]] }, d.Deps()));
        Assert.Contains(r.Lines!, l => l.Contains("Notes isn't open, and it would not start (the program is not there)"));
    });

    [Fact]
    public void Two_windows_of_one_missing_app_start_it_once_and_both_are_placed() => On(async time => {
        var d = new Desk(time) { Exists = _ => true };
        d.Later.Add((500, N with { Hwnd = "51" }));
        d.Later.Add((900, N with { Hwnd = "52", Title = "Chemistry - Notes" }));
        var r = await d.Go(LayoutsRun.RestoreAsync(new("Two", null, [Work.Entries[1], Lay.E("Notes", @"C:\Apps\notes\Notes.exe", title: "Chemistry - Notes")]), d.Deps()));
        Assert.Single(d.Started);
        Assert.Equal(new[] { "51", "52" }, d.Placed.Distinct().Order());
        Assert.Contains("started a program for layout (2 windows to place)", d.Log);
        Assert.Equal(2, r.Counts!.Opened);
    });

    [Fact]
    public void A_new_window_is_placed_once_it_has_stood_still_and_what_never_came_is_said() => On(async time => {
        SavedLayout two = new("Two", null, [Work.Entries[1], Lay.E("Notes", @"C:\Apps\notes\Notes.exe", title: "Chemistry - Notes")]);
        var d = new Desk(time) { Exists = _ => true };
        var clock = new HostClock(time);
        long placedAt = 0;
        d.Later.Add((1000, N with { Hwnd = "51" }));
        d.Lands = a => { if (placedAt == 0) placedAt = clock.NowMs; return new(0, 44, 400, 300); };
        var r = await d.Go(LayoutsRun.RestoreAsync(two, d.Deps()));
        Assert.InRange(placedAt, 1700, 2700);   // shown at 1,000: 700 ms of standing still, seen at the next look
        Assert.Contains("Notes opened 1 window, and this layout had 2", r.Lines!);
        Assert.Equal((1, 1), (r.Counts!.Opened, r.Counts.NotFound));

        d = new Desk(time) { Exists = _ => true, DownAfterReads = 1 };
        r = await d.Go(LayoutsRun.RestoreAsync(Work with { Entries = [Work.Entries[1]] }, d.Deps()));
        string line = Assert.Single(r.Lines!);
        Assert.StartsWith("Notes was started, but its window could not be looked for (", line);
        Assert.DoesNotContain("sidecar", line);
    });

    [Fact]
    public void With_the_helper_down_or_no_monitor_nothing_is_touched_and_the_reason_is_plain() => On(async time => {
        var d = new Desk(time, Q) { Down = "sidecar not running" };
        var r = await d.Go(LayoutsRun.RestoreAsync(Work, d.Deps()));
        Assert.False(r.Ok);
        Assert.Matches(@"could not read the open windows \(.*try again in a moment\)", r.Reason);
        Assert.DoesNotContain("sidecar", r.Reason);
        d = new Desk(time, Q) { Monitors = [] };
        r = await d.Go(LayoutsRun.RestoreAsync(Work, d.Deps()));
        Assert.Equal((false, LayoutsRun.NoMonitors), (r.Ok, r.Reason));
        Assert.Empty(d.Placed);
    });

    [Fact]
    public void A_game_starting_ends_the_wait_for_a_window() => On(async time => {
        var d = new Desk(time) { Exists = _ => true };
        bool stopped = false;
        var t = LayoutsRun.RestoreAsync(Work with { Entries = [Work.Entries[1]] }, d.Deps(stopped: () => stopped));
        for (int i = 0; i < 50; i++) { await Task.Yield(); time.AdvanceMs(10); }
        Assert.Single(d.Started);
        stopped = true;
        for (int i = 0; i < 100 && !t.IsCompleted; i++) { await Task.Yield(); time.AdvanceMs(10); }
        Assert.True(t.IsCompleted);
        Assert.Contains((await t).Lines!, l => l.Contains("window layouts stopped before its window showed"));
    });

    // ---- beyond Electron: the title bar always ends on a live screen ----

    [Fact]
    public void An_undo_onto_a_monitor_that_is_gone_puts_the_window_on_one_that_is_there() => On(async time => {
        var d = new Desk(time, Q);
        var u = await d.Go(LayoutsRun.UndoAsync("Work", [new("11", 1, "Quartz", "normal", new(2400, 100, 800, 600))], d.Deps()));
        Assert.True(u.Ok);
        var f = Assert.Single(d.Places)["frame"]!;
        double x = (double)f["x"]!, y = (double)f["y"]!, w = (double)f["w"]!;
        Assert.True(x >= 0 && x + w <= 1920 && y >= 44 && y < 1080, f.ToJsonString());
    });

    [Fact]
    public void A_window_that_lands_with_its_title_bar_off_every_screen_is_placed_once_more_then_said() => On(async time => {
        int n = 0;
        var d = new Desk(time, N);
        d.Lands = a => ++n == 1 ? new(5000, 5000, 400, 300) : new(100, 100, 400, 300);
        var one = Work with { Entries = [Work.Entries[1]] };
        var r = await d.Go(LayoutsRun.RestoreAsync(one, d.Deps()));
        Assert.Equal(2, d.Placed.Length);
        Assert.Equal(1, r.Counts!.Placed);
        d = new Desk(time, N) { Lands = _ => new(5000, 5000, 400, 300) };
        r = await d.Go(LayoutsRun.RestoreAsync(one, d.Deps()));
        Assert.Equal(2, d.Placed.Length);
        Assert.Contains(r.Lines!, l => l.Contains(LayoutsRun.OffScreen));
    });
}
