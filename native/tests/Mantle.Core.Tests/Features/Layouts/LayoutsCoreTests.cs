using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Layouts;
using Xunit;

namespace Mantle.Core.Tests.Features.Layouts;

/// Made-up monitors, apps and layouts shared by the layout tests (lib/features/layouts.test.js).
static class Lay
{
    /// 125 %, primary, a top bar of 44 px.
    public static readonly LayoutMonitor M125 = new("1", @"\\.\DISPLAY1", true, 120, new(0, 0, 1920, 1080), new(0, 44, 1920, 1036));
    public static readonly LayoutMonitor M150 = new("2", @"\\.\DISPLAY2", false, 144, new(1920, -200, 2560, 1440), new(1920, -200, 2560, 1392));
    public static readonly LayoutMonitor M100 = new("3", @"\\.\DISPLAY3", false, 96, new(-1280, 0, 1280, 1024), new(-1280, 0, 1280, 984));
    public static readonly LayoutMonitor[] All = [M125, M150, M100];
    public static readonly QuartzExe Quartz = new(@"C:\Demo\browser");
    public const string Code = @"C:\Apps\code\Code.exe";
    public const string Terminal = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App";

    public static LayoutEntry E(string app = "Code", string exe = Code, string? aumid = null, string title = "", string state = "normal",
        LayoutMonitor? mon = null, LayoutRect? rect = null) =>
        new(app, exe, aumid, LayoutsCore.TitleTokens(title), state, false, LayoutsCore.MonKey(mon ?? M125), LayoutsCore.WorkDip(mon ?? M125), rect ?? new(0, 0, 400, 300));

    public static LayoutWindow W(string hwnd, string exe = Code, string title = "", string? aumid = null, LayoutRect? frame = null, string state = "normal",
        LayoutRect? normal = null, string monitor = "1", bool elevated = false, bool ours = true, string desc = "Visual Studio Code", int pid = 10) =>
        new(hwnd, pid, exe) { Title = title, Aumid = aumid ?? "", Frame = frame ?? new(100, 100, 800, 600), Normal = normal ?? new(100, 100, 800, 600),
            State = state, Monitor = monitor, Elevated = elevated, Ours = ours, Desc = desc };

    public static bool Inside(LayoutRect f, LayoutMonitor m) =>
        f.X >= m.Work.X && f.Y >= m.Work.Y && f.X + f.W <= m.Work.X + m.Work.W && f.Y + f.H <= m.Work.Y + m.Work.H;

    public static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
}

public class LayoutsCoreTests
{
    static LayoutPair[] Match(IReadOnlyList<LayoutEntry> e, params LayoutWindow[] w) => LayoutsCore.Match(e, w, null, Lay.Quartz).ToArray();

    // ---- names ----

    [Fact]
    public void A_name_is_trimmed_collapsed_and_kept_to_forty_characters()
    {
        Assert.Equal("Deep work", LayoutsCore.CleanName("  Deep   work ").Name);
        Assert.Null(LayoutsCore.CleanName("   ").Name);
        Assert.Contains("needs a name", LayoutsCore.CleanName("").Reason);
        Assert.Contains("needs a name", LayoutsCore.CleanName(null).Reason);
        Assert.Equal((null, "a layout name can be at most 40 characters"), LayoutsCore.CleanName(new string('x', 41)));
        Assert.Equal(40, LayoutsCore.CleanName(new string('x', 40)).Name!.Length);
        Assert.Equal("a b", LayoutsCore.CleanName("a\u0007b").Name);
        Assert.Equal("Work", LayoutsCore.Find([new SavedLayout("Work", null, [])], "work")!.Name);
        Assert.Null(LayoutsCore.Find([new SavedLayout("Work", null, [])], "play"));
    }

    // ---- title words ----

    [Fact]
    public void A_title_is_kept_as_eight_hex_hashes_of_its_words_only()
    {
        var t = LayoutsCore.TitleTokens("layouts.js - mantle - Visual Studio Code");
        Assert.Equal(6, t.Count);
        Assert.All(t, h => Assert.Matches("^[0-9a-f]{8}$", h));
        Assert.Equal(LayoutsCore.TitleTokens("Inbox"), LayoutsCore.TitleTokens("(3) Inbox a 2026"));
        Assert.Equal(LayoutsCore.TitleTokens("MANTLE"), LayoutsCore.TitleTokens("Mantle mantle"));
        double same = LayoutsCore.TitleScore(t, LayoutsCore.TitleTokens("features.js - mantle - Visual Studio Code"));
        double other = LayoutsCore.TitleScore(t, LayoutsCore.TitleTokens("index.js - webapp - Visual Studio Code"));
        Assert.True(same > other, $"{same} > {other}");
        Assert.Equal(0, LayoutsCore.TitleScore([], t));
    }

    // ---- rects ----

    [Fact]
    public void A_rect_is_kept_in_DIP_of_the_work_area_and_comes_back_to_the_same_pixels()
    {
        var f = new LayoutRect(7, 44, 953, 1036);
        var rel = LayoutsCore.RelRect(f, Lay.M125);
        Assert.Equal(new LayoutRect(5.6, 0, 762.4, 828.8), rel);
        Assert.Equal(f, LayoutsCore.AbsRect(rel, LayoutsCore.WorkDip(Lay.M125), Lay.M125));
        foreach (int dpi in new[] { 96, 120, 144, 168, 192 }) {
            var m = Lay.M125 with { Dpi = dpi };
            var g = new LayoutRect(101, 53, 777, 555);
            Assert.Equal(g, LayoutsCore.AbsRect(LayoutsCore.RelRect(g, m), LayoutsCore.WorkDip(m), m));
        }
        Assert.Equal(new LayoutRect(-1270, 10, 400, 300), LayoutsCore.AbsRect(new(10, 10, 400, 300), LayoutsCore.WorkDip(Lay.M100), Lay.M100));
    }

    [Fact]
    public void Halves_stay_halves_on_another_monitor_and_full_height_stays_full()
    {
        LayoutRect l = new(0, 44, 960, 1036), r = new(960, 44, 960, 1036);
        LayoutRect On(LayoutRect f, LayoutMonitor m) => LayoutsCore.AbsRect(LayoutsCore.RelRect(f, Lay.M125), LayoutsCore.WorkDip(Lay.M125), m);
        LayoutRect l2 = On(l, Lay.M150), r2 = On(r, Lay.M150);
        Assert.Equal(1920, l2.X);
        Assert.Equal(l2.X + l2.W, r2.X);
        Assert.Equal(1920 + 2560, r2.X + r2.W);
        var tiny = LayoutsCore.AbsRect(new(10, 10, 5, 5), LayoutsCore.WorkDip(Lay.M125), Lay.M125);
        Assert.Equal((120d, 60d), (tiny.W, tiny.H));
        Assert.Equal(1392, l2.H);
        var full = On(l, Lay.M125 with { Work = new(0, 0, 1920, 1080) });   // the top bar hidden
        Assert.Equal((0d, 1080d), (full.Y, full.H));
    }

    [Fact]
    public void A_rect_is_kept_inside_the_work_area_and_never_bigger()
    {
        Assert.Equal(new LayoutRect(1520, 44, 400, 300), LayoutsCore.FitInto(new(1800, -50, 400, 300), Lay.M125.Work));
        var huge = LayoutsCore.FitInto(new(0, 0, 5000, 5000), Lay.M125.Work);
        Assert.Equal((1920d, 1036d), (huge.W, huge.H));
    }

    // ---- monitors ----

    [Fact]
    public void The_monitor_is_found_again_by_place_and_size_then_by_name_then_the_primary()
    {
        Assert.Same(Lay.M150, LayoutsCore.PickMonitor(LayoutsCore.MonKey(Lay.M150), Lay.All).Mon);
        Assert.Equal("device", LayoutsCore.PickMonitor(LayoutsCore.MonKey(Lay.M150) with { W = 3840 }, Lay.All).How);
        Assert.Same(Lay.M125, LayoutsCore.PickMonitor(new("X", true), Lay.All).Mon);
        Assert.Same(Lay.M100, LayoutsCore.PickMonitor(new("X", false, X: -1280, Y: 0), Lay.All).Mon);
        Assert.Equal("fallback", LayoutsCore.PickMonitor(new("X", false, X: 5, Y: 5), Lay.All).How);
        // a replug handed the two outer monitors each other's names
        LayoutMonitor sw150 = Lay.M150 with { Device = Lay.M100.Device }, sw100 = Lay.M100 with { Device = Lay.M150.Device };
        LayoutMonitor[] swapped = [Lay.M125, sw150, sw100];
        var p = LayoutsCore.PickMonitor(LayoutsCore.MonKey(Lay.M100), swapped);
        Assert.Same(sw100, p.Mon);
        Assert.Equal("bounds", p.How);
        Assert.Same(sw150, LayoutsCore.TargetOf(Lay.E(state: "max", mon: Lay.M150, rect: new(0, 0, 800, 600)), swapped)!.Mon);
    }

    [Fact]
    public void A_removed_moved_or_rescaled_monitor_still_gives_a_place_inside_a_live_work_area()
    {
        var left = Lay.E(mon: Lay.M100, rect: new(900, 700, 700, 500));
        var t1 = LayoutsCore.TargetOf(left, [Lay.M125])!;
        Assert.Same(Lay.M125, t1.Mon);
        Assert.True(Lay.Inside(t1.Frame, Lay.M125));
        var moved = Lay.M100 with { Bounds = new(4480, 300, 1280, 1024), Work = new(4480, 300, 1280, 984) };
        var t2 = LayoutsCore.TargetOf(left, [Lay.M125, moved])!;
        Assert.Same(moved, t2.Mon);
        Assert.True(Lay.Inside(t2.Frame, moved));
        var at150 = Lay.M125 with { Dpi = 144 };
        var t3 = LayoutsCore.TargetOf(Lay.E(rect: new(0, 0, 768, 828.8)), [at150])!;
        Assert.Equal(0, t3.Frame.X);
        Assert.True(Math.Abs(t3.Frame.W - 960) <= 1);
        Assert.True(Lay.Inside(t3.Frame, at150));
        var t4 = LayoutsCore.TargetOf(Lay.E(mon: Lay.M150, rect: new(-500, -900, 9000, 9000)), [Lay.M100])!;
        Assert.True(Lay.Inside(t4.Frame, Lay.M100));
        Assert.Null(LayoutsCore.TargetOf(left, []));
    }

    // ---- save ----

    static LayoutScreen Desk() => new(Lay.All, [
        Lay.W("1", title: "x - mantle - Visual Studio Code"),
        Lay.W("2", state: "min"),
        Lay.W("3", state: "max", frame: new(1920, -200, 2560, 1392), normal: new(2000, 0, 900, 700), monitor: "2"),
        Lay.W("4", @"C:\Windows\System32\Taskmgr.exe", elevated: true, desc: "Task Manager"),
        Lay.W("5", frame: new(-30000, -30000, 200, 100)),
        Lay.W("6", ours: false),
    ]);

    [Fact]
    public void A_save_takes_the_windows_on_screen_and_says_what_it_left_out()
    {
        var (entries, left) = LayoutsCore.Snapshot(Desk(), false, Lay.Quartz);
        Assert.Equal(3, entries.Count);
        Assert.Equal((1, 1), (left.Minimized, left.OffScreen));
        Assert.Equal(new[] { "Task Manager" }, left.Elevated);
        var max = entries.Single(e => e.State == "max");
        Assert.Equal(@"\\.\DISPLAY2", max.Mon!.Device);
        Assert.Equal(new LayoutRect(53.33, 133.33, 600, 466.67), max.Rect);
        Assert.Equal("Visual Studio Code", entries[0].App);
        Assert.DoesNotContain("mantle", string.Concat(entries.Select(e => e.ToJson().ToJsonString())));
        var words = LayoutsCore.LeftWords(left);
        Assert.Contains(words, w => w.StartsWith("Task Manager left out: it runs as administrator", StringComparison.Ordinal));
        Assert.Contains(words, w => w.Contains("1 minimised window left out"));
        Assert.Contains("1 window off every screen left out", words);
        var test = LayoutsCore.Snapshot(Desk(), true, Lay.Quartz);
        Assert.Equal((2, 1), (test.Entries.Count, test.Left.Test));
    }

    [Fact]
    public void A_save_stops_at_forty_windows_and_says_how_many_more_there_were()
    {
        LayoutScreen Of(int n) => new(Lay.All, Enumerable.Range(1, n).Select(i => Lay.W(i.ToString())).ToArray());
        var (entries, left) = LayoutsCore.Snapshot(Of(43), false, Lay.Quartz);
        Assert.Equal((40, 3), (entries.Count, left.Extra));
        Assert.Equal(new[] { "3 more windows left out (a layout keeps 40)" }, LayoutsCore.LeftWords(left));
        Assert.Empty(LayoutsCore.LeftWords(LayoutsCore.Snapshot(Of(40), false, Lay.Quartz).Left));
    }

    [Fact]
    public void What_is_saved_reads_back_the_same_in_Electrons_shape()
    {
        var (entries, _) = LayoutsCore.Snapshot(Desk(), false, Lay.Quartz);
        var l = new SavedLayout("Work", "2026-12-26T10:00:00.000Z", entries);
        string json = new JsonArray(l.ToJson()).ToJsonString();
        var (list, badL, badE) = LayoutsCore.Sanitize(Lay.J(json));
        Assert.Equal((0, 0), (badL, badE));
        Assert.Equal(json, new JsonArray(list[0].ToJson()).ToJsonString());
        var e = Lay.J(json)[0].GetProperty("entries")[0];
        foreach (string key in new[] { "app", "exe", "t", "state", "mon", "work", "rect" }) Assert.True(e.TryGetProperty(key, out _), key);
    }

    // ---- matching ----

    [Fact]
    public void Two_windows_of_one_app_are_told_apart_by_their_title_words()
    {
        LayoutEntry m = Lay.E(title: "a.js - mantle - Visual Studio Code"), a = Lay.E(title: "b.js - webapp - Visual Studio Code");
        LayoutWindow wA = Lay.W("A", @"c:\apps\CODE\code.exe", "server.js - webapp - Visual Studio Code"), wM = Lay.W("M", title: "z.js - mantle - Visual Studio Code");
        var r = Match([m, a], wA, wM);
        Assert.Same(wM, r[0].Window);
        Assert.Same(wA, r[1].Window);
        r = Match([m, a], wA);
        Assert.Null(r[0].Window);
        Assert.Same(wA, r[1].Window);
    }

    [Fact]
    public void An_app_is_the_same_app_by_id_then_path_then_name_but_never_a_shared_host()
    {
        var moved = Match([Lay.E()], Lay.W("X", @"C:\Other\Code.exe"))[0];
        Assert.Equal("X", moved.Window!.Hwnd);
        Assert.Equal(1, moved.Tier);
        Assert.Null(Match([Lay.E(exe: @"C:\a\electron.exe")], Lay.W("X", @"C:\b\electron.exe"))[0].Window);
        Assert.Null(Match([Lay.E(aumid: "Chrome")], Lay.W("X", aumid: "Chrome.Profile2"))[0].Window);
        var calc = Match([Lay.E(exe: @"C:\WindowsApps\v1\CalculatorApp.exe", aumid: "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")],
            Lay.W("X", @"C:\WindowsApps\v2\CalculatorApp.exe", aumid: "microsoft.windowscalculator_8wekyb3d8bbwe!app"))[0];
        Assert.Equal(3, calc.Tier);
        Assert.NotNull(calc.Window);
    }

    [Fact]
    public void With_equal_titles_the_nearest_window_is_taken_and_with_none_every_entry_is_missing()
    {
        LayoutEntry e1 = Lay.E(), e2 = Lay.E();
        LayoutWindow far = Lay.W("F", frame: new(1000, 0, 100, 100)), near = Lay.W("N", frame: new(0, 0, 100, 100));
        LayoutTarget T(double x) => new(Lay.M125, "same", "normal", new(x, 0, 100, 100));
        var r = LayoutsCore.Match([e1, e2], [far, near], [T(0), T(1000)], Lay.Quartz);
        Assert.Same(near, r[0].Window);
        Assert.Same(far, r[1].Window);
        Assert.All(Match([e1, e2]), p => Assert.Null(p.Window));
    }

    // ---- Quartz: two exe names, one app ----

    [Fact]
    public void Quartz_is_one_app_under_both_its_exe_names_and_Mantles_own_electron_is_not()
    {
        string qx = Lay.Quartz.Candidates[0], ex = Lay.Quartz.Candidates[1], mantle = @"C:\Demo\mantle-live\node_modules\electron\dist\electron.exe";
        Assert.EndsWith(@"\Quartz.exe", qx);
        Assert.EndsWith(@"\electron.exe", ex);
        Assert.Equal("Quartz", LayoutsCore.AppNameOf(Lay.W("1", qx, desc: "Quartz"), Lay.Quartz));
        Assert.Equal("Quartz", LayoutsCore.AppNameOf(Lay.W("1", ex, desc: "Electron"), Lay.Quartz));
        Assert.NotEqual("Quartz", LayoutsCore.AppNameOf(Lay.W("1", mantle, desc: "Electron"), Lay.Quartz));
        LayoutWindow wQ = Lay.W("Q", qx, "Video 4 - Quartz"), wE = Lay.W("E", ex, "Video 4 - Quartz"), wM = Lay.W("M", mantle, "Video 4 - Quartz");
        var r = Match([Lay.E("Quartz", ex)], wQ)[0];
        Assert.Equal(("Q", 2), (r.Window!.Hwnd, r.Tier));
        r = Match([Lay.E("Quartz", qx)], wE)[0];
        Assert.Equal(("E", 2), (r.Window!.Hwnd, r.Tier));
        Assert.Null(Match([Lay.E("Quartz", ex)], wM)[0].Window);
        Assert.Null(Match([Lay.E("Quartz", qx)], wM, Lay.W("O", @"C:\Tool\electron.exe"))[0].Window);
        Assert.Same(wE, Match([Lay.E("Quartz", qx)], wM, wE)[0].Window);

        LayoutStart Plan(string exe, Func<string, bool> exists) => LayoutsCore.StartPlan(Lay.E("Quartz", exe), exists, Lay.Quartz);
        var p = Plan(ex, f => f == qx || f == ex);
        Assert.Equal(("exe", qx), (p.How, p.Exe));
        Assert.Equal(new[] { Lay.Quartz.Dir }, p.Args);
        p = Plan(qx, f => f == ex);
        Assert.Equal(("exe", ex), (p.How, p.Exe));
        Assert.Equal(("none", "missing"), (Plan(qx, _ => false).How, Plan(qx, _ => false).Kind));
        Assert.Equal(("none", "host"), (Plan(mantle, _ => true).How, Plan(mantle, _ => true).Kind));
    }

    // ---- starting what is missing ----

    [Fact]
    public void A_missing_app_starts_by_its_id_or_its_exe_and_says_why_when_it_cannot()
    {
        Assert.Equal("aumid", LayoutsCore.StartPlan(Lay.E(aumid: Lay.Terminal), _ => true, Lay.Quartz).How);
        var plain = LayoutsCore.StartPlan(Lay.E(), _ => true, Lay.Quartz);
        Assert.Equal(("exe", Lay.Code), (plain.How, plain.Exe));
        Assert.True(plain.Args is null or { Count: 0 });
        var host = LayoutsCore.StartPlan(Lay.E("Tool", @"C:\x\electron.exe"), _ => true, Lay.Quartz);
        Assert.Equal("none", host.How);
        Assert.Contains("can't start it on its own", host.Why);
        var gone = LayoutsCore.StartPlan(Lay.E("Notion", @"C:\Nope\Notion.exe"), _ => false, Lay.Quartz);
        Assert.Equal("none", gone.How);
        Assert.Equal("Notion isn't installed any more", gone.Why);
        var unknown = LayoutsCore.StartPlan(Lay.E("Notes", ""), _ => true, Lay.Quartz);
        Assert.Equal(("none", "Notes isn't open, and the layout does not say which program it is"), (unknown.How, unknown.Why));
    }

    // ---- a hostile layouts.json: what it may start, and what it costs ----

    [Fact]
    public void A_path_that_is_not_a_plain_local_exe_is_never_started_and_never_even_looked_at()
    {
        var probed = new List<string>();
        bool Exists(string p) { probed.Add(p); return true; }
        string[] bad = [@"\\198.51.100.7\share\evil.exe", "//198.51.100.7/share/evil.exe", @"\\?\UNC\198.51.100.7\s\e.exe", @"\\.\C:\x.exe",
            @"C:\Users\Public\payload.txt", @"C:\Windows\..\Users\Public\x.exe", "calc.exe", "C:x.exe", @"C:\a\b.exe:ads.exe", @"C:\a\" + new string('b', 600) + ".exe"];
        foreach (string exe in bad) {
            var p = LayoutsCore.StartPlan(Lay.E(exe: exe), Exists, Lay.Quartz);
            Assert.Equal(("none", "unsafe"), (p.How, p.Kind));
            Assert.Contains("Mantle will not start it", p.Why);
        }
        Assert.Empty(probed);
        var ok = LayoutsCore.StartPlan(Lay.E(exe: @"D:\Games\Tool.exe"), Exists, Lay.Quartz);
        Assert.Equal(("exe", @"D:\Games\Tool.exe"), (ok.How, ok.Exe));
        int n = probed.Count;
        foreach (string aumid in new[] { @"\\198.51.100.7\share\evil.exe", @"..\..\Windows\System32\calc.exe", @"C:\x.exe", "a/b", new string('x', 129), "a\0b" })
            Assert.Equal("none", LayoutsCore.StartPlan(Lay.E(aumid: aumid, exe: @"\\198.51.100.7\s\f.exe"), Exists, Lay.Quartz).How);
        Assert.Equal(n, probed.Count);
        var back = LayoutsCore.StartPlan(Lay.E(aumid: @"..\evil"), _ => true, Lay.Quartz);
        Assert.Equal(("exe", Lay.Code), (back.How, back.Exe));
    }

    [Fact]
    public void Wrong_types_in_the_file_are_rebuilt_or_dropped_and_counted()
    {
        string good = Lay.E().ToJson().ToJsonString();
        string With(string key, string v) { var o = JsonNode.Parse(good)!.AsObject(); o[key] = JsonNode.Parse(v); return o.ToJsonString(); }
        string e2 = JsonNode.Parse(With("mon", "\"nope\""))!.AsObject() is var o2 && Set(o2, "work", "{\"w\":\"a\"}") && Set(o2, "state", "\"maximised\"") && Set(o2, "app", "{\"x\":null}") ? o2.ToJsonString() : "";
        string json = $"[{{\"name\":\"T\",\"entries\":[{With("t", "{\"length\":2}")},{With("rect", "{\"x\":\"x\",\"y\":0,\"w\":5,\"h\":5}")},"
            + $"{With("rect", "{\"x\":0,\"y\":0,\"w\":5,\"h\":\"7\"}")},{With("exe", "42")},{e2},null,7]}},{{\"name\":\"T\",\"entries\":[]}},{{\"name\":42,\"entries\":[]}},\"x\"]";
        var (list, badL, badE) = LayoutsCore.Sanitize(Lay.J(json));
        var l = Assert.Single(list);
        Assert.Equal((3, 5), (badL, badE));
        Assert.Equal(2, l.Entries.Count);
        Assert.Empty(l.Entries[0].Tokens);
        var e = l.Entries[1];
        Assert.Null(e.Mon);
        Assert.Null(e.Work);
        Assert.Equal(("normal", "An app"), (e.State, e.App));
        var t = LayoutsCore.TargetOf(e, [Lay.M125])!;
        Assert.True(double.IsFinite(t.Frame.X) && double.IsFinite(t.Frame.W));

        static bool Set(JsonObject o, string k, string v) { o[k] = JsonNode.Parse(v); return true; }
    }

    [Fact]
    public void A_file_that_is_not_a_list_is_no_layouts()
    {
        Assert.Empty(LayoutsCore.Sanitize(null).List);
        Assert.Empty(LayoutsCore.Sanitize(Lay.J("{\"a\":1}")).List);
        Assert.Empty(LayoutsCore.Sanitize(Lay.J("[]")).List);
        Assert.Equal(0, LayoutsCore.Sanitize(Lay.J("[]")).BadLayouts);
    }

    [Fact]
    public void A_huge_file_is_cut_to_the_limits_and_stays_cheap()
    {
        var o = Lay.E().ToJson();
        o["app"] = new string('A', 1 << 20);
        o["t"] = JsonNode.Parse("[" + string.Join(",", Enumerable.Range(0, 200_000).Select(i => $"\"{(uint)i * 2654435761u:x8}\"")) + "]");
        var big = Lay.J($"[{{\"name\":\"Big\",\"entries\":[{o.ToJsonString()}]}}]");
        var many = Lay.J("[" + string.Join(",", Enumerable.Range(0, 1000).Select(i =>
            $"{{\"name\":\"L{i}\",\"entries\":[{string.Join(",", Enumerable.Repeat(Lay.E().ToJson().ToJsonString(), 200))}]}}")) + "]");
        var clock = Stopwatch.StartNew();
        var e = LayoutsCore.Sanitize(big).List[0].Entries[0];
        Assert.Equal((16, 64), (e.Tokens.Count, e.App.Length));
        var (list, badL, _) = LayoutsCore.Sanitize(many);
        Assert.Equal((24, 976), (list.Count, badL));
        Assert.All(list, l => Assert.Equal(40, l.Entries.Count));
        LayoutEntry[] e40 = Enumerable.Range(0, 40).Select(i => Lay.E(title: $"doc {i}" + string.Concat(Enumerable.Repeat(" word", 40)))).ToArray();
        LayoutWindow[] w200 = Enumerable.Range(0, 200).Select(i => Lay.W(i.ToString(), title: string.Concat(Enumerable.Repeat($"title {i} ", 30)))).ToArray();
        Assert.Equal(40, LayoutsCore.Match(e40, w200, null, Lay.Quartz).Count(p => p.Window != null));
        // wide on purpose: the runner is shared. The uncut work took many seconds.
        Assert.True(clock.ElapsedMilliseconds < 3000, $"{clock.ElapsedMilliseconds} ms");
    }

    // ---- the summary ----

    static LayoutResult R(string app, string kind, string? why = null, string? note = null) => new(app) { Kind = kind, Why = why, Note = note };

    [Fact]
    public void The_line_the_user_reads_has_the_counts_and_every_reason_its_own_line()
    {
        var s = LayoutsCore.Summarize("Work", [R("A", "placed"), R("B", "already"), R("C", "placed"), R("D", "opened"), R("Notion", "notfound", "Notion isn't installed")]);
        Assert.Equal("Work: 3 placed, 1 opened, 1 not found", s.Text);
        Assert.Equal(new[] { "Notion isn't installed" }, s.Lines);
        Assert.Equal("Work: this layout has no windows", LayoutsCore.Summarize("Work", []).Text);
        Assert.Equal("Code: all 2 windows are already in place", LayoutsCore.Summarize("Code", [R("A", "already"), R("B", "already")]).Text);
        s = LayoutsCore.Summarize("Code", [R("A", "refused", "X runs as administrator"), R("B", "refused", "Y is not responding"), R("C", "placed", note: "it kept a bigger size")]);
        Assert.Equal("Code: 1 placed, 2 couldn’t be moved", s.Text);
        Assert.Equal(3, s.Lines.Count);
        s = LayoutsCore.Summarize("Code", [R("A", "wouldPlace", note: "would put its frame at 0,0 10x10"), R("B", "wouldOpen")], true);
        Assert.Equal("Code (dry run): would place 1, would open 1", s.Text);
        Assert.Single(s.Lines);
    }

    [Fact]
    public void The_log_gets_the_reasons_with_no_app_name()
    {
        var l = LayoutsCore.Unnamed(["Task Manager left out: it runs as administrator"], ["Task Manager"]);
        Assert.Equal("an app left out: it runs as administrator", l[0]);
    }
}
