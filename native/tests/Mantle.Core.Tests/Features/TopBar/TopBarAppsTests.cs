using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Features.AppPower;
using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>App power's rows and panels in the CPU / RAM / GPU dropdowns, from ui/topbar/apppower.test.js with the same
/// made-up apps. What the page test pressed with a mouse is pressed here on the model; the drawing is Mantle.UiTests'.</summary>
public class TopBarAppsTests
{
    const double MB = 1048576, GB = 1073741824;

    /// The page test's fake bridge: seven made-up apps, answers held back until Answer().
    sealed class Bench
    {
        public double Now = 1000;
        public readonly TopBarApps M;
        public readonly List<(string Name, JsonObject Args)> Calls = new();
        public readonly HashSet<string> Fail = new();
        public readonly Dictionary<string, JsonObject> St = new();
        public JsonObject Freed = new() { ["ok"] = true, ["freed"] = 210 * MB };
        public JsonObject Caps = new() { ["gpus"] = 1, ["gpuLow"] = true, ["gpuLowWhy"] = null, ["gpuPref"] = false };
        public bool Hold, Silent, Throws, Test, Off;
        public string? Quiet;
        public int Draws;
        readonly List<Action> _held = new();
        static readonly (string K, string L, int N, bool? Shared, string? Why, string? Deny, double Cpu, double Mem, double Gpu)[] Apps =
        {
            ("k1", "Quartz", 13, false, null, null, 5.4, 1610, 3.1),
            ("k2", "Service Host", 43, null, "Windows protects this process", null, 3.2, 640, 0.4),
            ("k3", "PowerShell", 3, true, null, "Windows didn’t let Mantle change PowerShell: it runs as administrator", 2.1, 260, 0.2),
            ("k4", "MsMpEng", 1, null, "Windows protects this process", null, 1.4, 210, 0),
            ("k5", "Mantle", 6, null, "This is Mantle", null, 0.9, 180, 1.8),
            ("k6", "Code", 9, true, null, null, 0.8, 900, 0.1),
            ("k7", "Rocket League", 1, null, "Mantle never changes games or anti-cheat", null, 0.7, 2100, 40),
        };
        public Bench()
        {
            foreach (var a in Apps) St[a.K] = new JsonObject { ["set"] = AppPowerSet.Default.ToJson(), ["remembered"] = false };
            M = new TopBarApps(() => Now, Call, () => Draws++);
        }
        JsonObject Row(string k)
        {
            var a = Apps.First(x => x.K == k);
            return new JsonObject { ["key"] = k, ["label"] = a.L, ["n"] = a.N, ["ctl"] = a.Why == null, ["why"] = a.Why, ["deny"] = a.Deny, ["shared"] = a.Shared,
                ["set"] = St[k]["set"]!.DeepClone(), ["remembered"] = St[k]["remembered"]!.DeepClone(), ["test"] = Test };
        }
        Task<JsonObject?> Call(string name, JsonObject args)
        {
            Calls.Add((name, (JsonObject)args.DeepClone()));
            if (Throws) throw new InvalidOperationException("made up");
            if (Silent) return Task.FromResult<JsonObject?>(null);
            if (!Hold) return Task.FromResult<JsonObject?>(Reply(name, args));
            var t = new TaskCompletionSource<JsonObject?>();
            _held.Add(() => t.SetResult(Reply(name, args)));
            return t.Task;
        }
        public void Answer() { var h = _held.ToArray(); _held.Clear(); foreach (var a in h) a(); }
        JsonObject Reply(string name, JsonObject a)
        {
            var k = (string)a["key"]!;
            if (Fail.Contains(k)) return new JsonObject { ["ok"] = false, ["reason"] = "Windows didn’t let Mantle change Quartz: it runs as administrator", ["row"] = Row(k) };
            var s = St[k];
            switch (name)
            {
                case "apppower.set":
                    foreach (var (f, v) in (JsonObject)a["change"]!) s["set"]![f] = f == "priority" && (string?)v == "normal" ? null : v?.DeepClone();
                    s["remembered"] = !AppPowerRules.Normalize(s["set"]).IsDefault && (bool)a["remember"]!;
                    break;
                case "apppower.remember": s["remembered"] = (bool)a["on"]!; break;
                case "apppower.trim": return (JsonObject)Freed.DeepClone();
                case "apppower.reset": s["set"] = AppPowerSet.Default.ToJson(); s["remembered"] = false; break;
            }
            return new JsonObject { ["ok"] = true, ["row"] = Row(k), ["reason"] = Quiet };
        }
        public JsonObject Json(string kinds = "k1 k2 k3 k4 k5")
        {
            JsonArray Top(string kind) => new(kinds.Split(' ').Select(k =>
            {
                var a = Apps.First(x => x.K == k);
                var b = new JsonObject { ["name"] = $"{a.L.ToLowerInvariant()} ({a.N})" };
                if (kind == "mem") b["bytes"] = a.Mem * MB; else b["pct"] = kind == "cpu" ? a.Cpu : a.Gpu;
                if (!Off) foreach (var (f, v) in Row(k)) b[f] = v?.DeepClone();
                return (JsonNode?)b;
            }).ToArray());
            var o = new JsonObject { ["cpu"] = new JsonObject { ["pct"] = 23.4, ["top"] = Top("cpu") }, ["mem"] = new JsonObject { ["used"] = 9 * GB, ["total"] = 15 * GB, ["top"] = Top("mem") },
                ["gpu"] = new JsonObject { ["pct"] = 7.8, ["top"] = Top("gpu") } };
            if (!Off) o["apppower"] = Caps.DeepClone();
            return o;
        }
        public void Sample(string kinds = "k1 k2 k3 k4 k5") { Now += 1000; M.Sample(Json(kinds)); }
        public Bench Show(string kind) { M.Start(kind); Sample(); return this; }
        public AppRow At(string id) => M.Row("k:" + id)!;
        public IReadOnlyList<AppPart> Panel(string id) => M.Panel(At(id));
        public AppPart Part(string id, string field) => Panel(id).First(p => p.Field == field);
        public void Press(string id, string field, string? value = null) => M.Press("k:" + id, field, value);
        public JsonObject Last(string name) => Calls.Last(c => c.Name == name).Args;
        public string Marks(string id) => string.Join(",", TopBarApps.Marks(M.Kind!, At(id).Set).Select(m => m.Text));
        public string Names => string.Join("|", M.Order.Select(i => M.Row(i)!.Name));
        public string? HotName => M.Hot is { } h ? M.Row(h)!.Name : null;
        public void Keys(params string[] ks) { foreach (var k in ks) Assert.True(M.Key(k), k); }
    }

    static string Words(IEnumerable<AppPart> p) => string.Join(" / ", p.Where(x => !x.Hidden).SelectMany(x => new[] { x.Text, x.Help, x.Aside }.Concat(x.Options?.Select(o => o.Text) ?? Array.Empty<string>())).Where(x => x != null));

    [Fact]
    public void The_rows_are_App_powers_only_while_it_decorates_the_sample_TOP_111()
    {
        var b = new Bench();
        foreach (var k in new[] { "cpu", "mem", "gpu" }) Assert.True(TopBarApps.Owns(k, (JsonObject)b.Json()[k]!));
        Assert.False(TopBarApps.Owns("net", (JsonObject)b.Json()["cpu"]!));
        Assert.Contains(StatRowKind.Apps, TopBarStatMenu.Rows("mem", b.Json()).Select(r => r.Kind));
        b.Off = true;
        Assert.False(TopBarApps.Owns("cpu", (JsonObject)b.Json()["cpu"]!));
        var rows = TopBarStatMenu.Rows("cpu", b.Json());
        Assert.DoesNotContain(StatRowKind.Apps, rows.Select(r => r.Kind));
        Assert.Contains(rows, r => r.Text == "Quartz (13)" && r.Value == "5%");
        Assert.False(TopBarApps.Owns("cpu", null));
        // opened before the first sample: no rows, and no key taken from the menu
        b.M.Start("cpu"); b.M.Sample(null);
        Assert.Empty(b.M.Order);
        Assert.False(b.M.Key("ArrowDown"));
    }

    [Fact]
    public void A_row_has_the_apps_name_its_count_its_reading_and_why_it_cannot_be_changed_TOP_112()
    {
        var b = new Bench().Show("cpu");
        Assert.Equal("Quartz (13)|Service Host (43)|PowerShell (3)|MsMpEng|Mantle (6)", b.Names);
        Assert.Equal(("5%", true, "Quartz (13)"), (b.At("k1").Value, b.At("k1").Ctl, b.At("k1").Spoken));
        var p = b.At("k2");
        Assert.Equal((false, "Service Host (43): Windows protects this process"), (p.Ctl, p.Spoken));
        Assert.Equal(new AppLine("Windows protects this process"), Assert.Single(p.Lines));
        Assert.Equal("This is Mantle", Assert.Single(b.At("k5").Lines).Text);
        Assert.Equal(new AppLine("Windows didn’t let Mantle change PowerShell: it runs as administrator", true), Assert.Single(b.At("k3").Lines));
        b.M.Toggle("k:k2");      // TOP-132
        Assert.Null(b.M.Open);
        b.Show("mem");
        Assert.Equal("1.6 GB", b.At("k1").Value);
        Assert.Equal("Mantle leaves this one alone", new AppRow("x:a", null, "a", "a", "", false, null, null, AppPowerSet.Default, false, true, null, false, false, null).Lines[0].Text);
    }

    [Fact]
    public void Each_dropdown_shows_its_own_marks_and_the_leaf_shows_in_all_three_TOP_113()
    {
        var s = new AppPowerSet(true, "belownormal", 25, true, 512 * 1048576L, true, "saving");
        string M(string k, AppPowerSet x) => string.Join(",", TopBarApps.Marks(k, x).Select(m => m.Text + (m.Cap ? "*" : "") + (m.Leaf ? "~" : "")));
        Assert.Equal("Efficiency mode~,CPU ↓,CPU 25%*", M("cpu", s));
        Assert.Equal("Efficiency mode~,RAM ↓,RAM 512 MB*", M("mem", s));
        Assert.Equal("Efficiency mode~,GPU ↓,GPU saver", M("gpu", s));
        Assert.Equal("CPU ↑", M("cpu", AppPowerSet.Default with { Priority = "abovenormal" }));
        Assert.Equal("GPU max", M("gpu", AppPowerSet.Default with { GpuPref = "performance" }));
        Assert.Equal("Efficiency mode · Priority: Below normal · CPU limit 25% · Lower memory priority · Memory limit 512 MB · Lower graphics priority · Graphics: Power saving", TopBarApps.Summary(s));
        Assert.Equal("", TopBarApps.Summary(AppPowerSet.Default));
    }

    [Fact]
    public void One_panel_is_open_at_a_time_and_a_press_folds_it_TOP_114()
    {
        var b = new Bench().Show("cpu");
        b.M.Toggle("k:k1");
        Assert.Equal(("k:k1", null), (b.M.Open, b.M.At));       // the mouse opened it: the keyboard stays where it was
        b.M.Toggle("k:k3", keys: true);
        Assert.Equal(("k:k3", new AppStop("eco")), (b.M.Open, b.M.At!.Value));
        b.M.Toggle("k:k3");
        Assert.Null(b.M.Open);
        b.M.Toggle("k:k1"); b.M.Start("mem");
        Assert.Null(b.M.Open);
    }

    [Fact]
    public void The_CPU_panel_sends_each_change_and_shows_it_TOP_119_TOP_120_TOP_121_TOP_125()
    {
        var b = new Bench().Show("cpu");
        b.M.Toggle("k:k1");
        Assert.Equal("Efficiency mode / Runs it on less power, so the apps you’re using come first / Priority / Low / Below normal / Normal / Above normal / CPU limit / of your whole CPU / No limit / 75% / 50% / 25% / 10% / Remember for this app", Words(b.Panel("k1")));
        Assert.True(b.Part("k1", "remember").On);
        Assert.Equal("normal", b.Part("k1", "priority").Picked);
        b.Press("k1", "eco");
        Assert.Equal("""{"key":"k1","change":{"eco":true},"remember":true}""", b.Last("apppower.set").ToJsonString());
        Assert.True(b.Part("k1", "eco").On);
        Assert.Equal("Efficiency mode", b.Marks("k1"));
        Assert.Equal("low", b.Part("k1", "priority").Picked);    // TOP-120: Efficiency mode runs it at Low
        b.Press("k1", "priority", "belownormal");
        Assert.Equal("belownormal", (string)b.Last("apppower.set")["change"]!["priority"]!);
        b.Press("k1", "cpuCap", "25");
        Assert.Equal("""{"cpuCap":25}""", b.Last("apppower.set")["change"]!.ToJsonString());
        Assert.Equal("Efficiency mode,CPU ↓,CPU 25%", b.Marks("k1"));
        Assert.Equal("Applies fully after Quartz restarts", b.Panel("k1").First(p => p.Field == "shared" && !p.Hidden).Text);
        int n = b.Calls.Count;
        b.Press("k1", "cpuCap", "25"); b.Press("k1", "cpuCap", "33"); b.Press("k1", "gpuLow"); b.Press("k2", "eco");
        Assert.Equal(n, b.Calls.Count);                          // already picked, not offered, another panel's, protected
        b.Sample();
        Assert.Equal("Efficiency mode,CPU ↓,CPU 25%", b.Marks("k1"));
        b.M.Toggle("k:k3"); b.Press("k3", "cpuCap", "50");
        Assert.True(b.Part("k3", "shared").Hidden);              // its processes all take the limit now
    }

    [Fact]
    public void Five_resorted_samples_leave_the_open_panel_its_place_and_the_keyboard_alone_TOP_117()
    {
        var b = new Bench().Show("cpu");
        b.M.Toggle("k:k1"); b.M.Landed(new AppStop("cpuCap", "50"));
        var shape = TopBarApps.Shape(b.Panel("k1"));
        foreach (var o in new[] { "k6 k3 k1 k2 k4", "k2 k6 k7 k5 k4", "k5 k1 k6 k7 k3", "k7 k6 k5 k4 k1", "k3 k2 k1 k6 k5" })
        {
            b.Sample(o);
            Assert.Equal((0, "k:k1", new AppStop("cpuCap", "50")), (b.M.Order.ToList().IndexOf("k:k1"), b.M.Open, b.M.At!.Value));
            Assert.Equal(shape, TopBarApps.Shape(b.Panel("k1")));
            Assert.Equal(!o.Contains("k1"), b.At("k1").Stale);
        }
        Assert.Equal(b.M.Order.Count, b.M.Order.Distinct().Count());
        b.Keys("Escape");
        b.M.Hover("k:k1"); b.M.Leave(); b.Sample("k3 k1");
        Assert.Equal("PowerShell (3)|Quartz (13)", b.Names);     // nothing holds them: sorted again
        b.M.Enter(); b.M.Hover("k:k1"); b.Sample("k1 k3");
        Assert.Equal("PowerShell (3)|Quartz (13)", b.Names);     // the pointer does
        b.M.Leave(); b.Sample("k1 k3");
        Assert.Equal("Quartz (13)|PowerShell (3)", b.Names);
        b.Keys("ArrowDown", "ArrowDown"); b.Sample("k3 k1");
        Assert.Equal(("Quartz (13)|PowerShell (3)", "PowerShell (3)"), (b.Names, b.HotName));   // and so does a key
    }

    [Fact]
    public void A_failed_change_springs_back_and_says_why_on_the_row_TOP_131()
    {
        var b = new Bench().Show("cpu");
        b.M.Toggle("k:k1"); b.Press("k1", "cpuCap", "25"); b.Sample();
        b.Fail.Add("k1"); b.Hold = true;
        b.Press("k1", "cpuCap", "10");
        Assert.Equal("10", b.Part("k1", "cpuCap").Picked);       // at once
        b.Sample();
        Assert.Equal("10", b.Part("k1", "cpuCap").Picked);       // a sample in between does not undo it
        b.Answer();
        Assert.Equal("25", b.Part("k1", "cpuCap").Picked);
        Assert.Equal(new AppLine("Windows didn’t let Mantle change Quartz: it runs as administrator", true), Assert.Single(b.At("k1").Lines));
        b.Now += 60000; Assert.Single(b.At("k1").Lines);         // it stays while the panel is open
        b.M.Toggle("k:k1"); Assert.Empty(b.At("k1").Lines);
        b.Hold = false; b.Fail.Clear();
        foreach (var way in new[] { true, false })
        {
            (b.Silent, b.Throws) = (way, !way);
            b.Press("k1", "eco");
            Assert.Equal((false, "Mantle didn’t answer, so nothing changed"), (b.At("k1").Set.Eco, b.At("k1").Lines[0].Text));
        }
        Assert.True(b.Draws > 0);
    }

    [Fact]
    public void A_change_that_took_but_was_not_saved_says_so_quietly_and_a_rows_note_goes_after_20_seconds_TOP_131()
    {
        var b = new Bench().Show("cpu");
        b.Quiet = "It is not kept for next time: the disk is full";
        b.M.Toggle("k:k1"); b.Press("k1", "eco"); b.Quiet = null;
        Assert.True(b.At("k1").Set.Eco);                                          // it took
        var l = Assert.Single(b.At("k1").Lines);
        Assert.Equal((false, true, "It is not kept for next time: the disk is full"), (l.Bad, l.Status, l.Text));
        // a failed press whose panel is folded before the answer: the words stay on the row for 20 s
        b.Hold = true; b.Fail.Add("k1"); b.Press("k1", "cpuCap", "25"); b.M.Toggle("k:k1"); b.Answer();
        Assert.True(Assert.Single(b.At("k1").Lines).Bad);
        b.Now += TopBarApps.NoteMs; Assert.Single(b.At("k1").Lines);
        b.Now += 1; Assert.Empty(b.At("k1").Lines);
        Assert.Equal(20000, TopBarApps.NoteMs);
    }

    [Fact]
    public void Two_changes_in_flight_do_not_undo_each_other_TOP_131()
    {
        var b = new Bench().Show("cpu");
        b.M.Toggle("k:k1"); b.Hold = true;
        b.Press("k1", "cpuCap", "25"); b.Press("k1", "eco"); b.Press("k1", "cpuCap", "50");
        Assert.Equal(("50", true), (b.Part("k1", "cpuCap").Picked, b.Part("k1", "eco").On));
        b.Answer();
        Assert.Equal(("50", true), (b.Part("k1", "cpuCap").Picked, b.Part("k1", "eco").On));
        // an answer no sample agrees with gives way after 3 s
        b.St["k1"]["set"] = AppPowerSet.Default.ToJson(); b.Sample();
        Assert.True(b.At("k1").HasRule);
        b.Now += TopBarApps.OverMs; b.Sample();
        Assert.False(b.At("k1").HasRule);
    }

    [Fact]
    public void Arrows_Enter_Tab_Left_and_Escape_work_the_rows_and_the_panel_TOP_133_TOP_134()
    {
        var b = new Bench().Show("cpu");
        Assert.False(b.M.Key("Enter")); Assert.False(b.M.Key("Escape"));
        b.Keys("ArrowUp"); Assert.Equal("Mantle (6)", b.HotName);
        b.Keys("ArrowDown"); Assert.Equal("Quartz (13)", b.HotName);
        b.Keys("ArrowDown", "Enter"); Assert.Null(b.M.Open);     // protected: nothing opens, and the menu does not get Enter
        b.Keys("ArrowDown"); Assert.Equal("PowerShell (3)", b.HotName);
        b.Keys("Enter"); Assert.Equal(("k:k3", new AppStop("eco")), (b.M.Open, b.M.At!.Value));
        b.Keys("Tab"); Assert.Equal(new AppStop("priority", "normal"), b.M.At);
        b.Keys("ArrowRight", "ArrowRight", "Enter");             // the last chip stays the last
        Assert.Equal(("k3", "abovenormal"), ((string)b.Last("apppower.set")["key"]!, (string)b.Last("apppower.set")["change"]!["priority"]!));
        b.Keys("ArrowDown"); Assert.Equal(new AppStop("cpuCap", "0"), b.M.At);
        b.Keys("ArrowLeft"); Assert.Equal((null, "PowerShell (3)", true), (b.M.Open, b.HotName, b.M.Keyboard));
        b.Keys("ArrowRight"); Assert.Equal("k:k3", b.M.Open);
        Assert.True(b.M.Key("Tab", shift: true)); Assert.Equal(new AppStop("reset"), b.M.At);
        b.Keys("Tab"); Assert.Equal(new AppStop("eco"), b.M.At);
        b.Keys("ArrowUp"); Assert.Equal(("k:k3", null), (b.M.Open, b.M.At));   // back on its row
        b.Keys("Tab"); Assert.Equal(new AppStop("eco"), b.M.At);
        b.Keys("ArrowDown", "ArrowDown", "ArrowDown", "ArrowDown", "ArrowDown"); Assert.Equal(new AppStop("reset"), b.M.At);
        Assert.False(b.M.Key("q"));
        b.Keys("Escape"); Assert.Null(b.M.Open);
        Assert.False(b.M.Key("Escape"));                         // the second one closes the dropdown
    }

    [Fact]
    public void The_RAM_panel_frees_memory_and_says_what_a_limit_can_do_TOP_122_TOP_123_TOP_124()
    {
        var b = new Bench().Show("mem");
        b.M.Toggle("k:k1");
        Assert.Equal("Lower memory priority / When memory runs short, Windows takes it from this app first / Free up memory / Memory limit / If Quartz needs more, it may close or crash / Off / 512 MB / 1 GB / 2 GB / 4 GB / Remember for this app", Words(b.Panel("k1")));
        Assert.True(b.Part("k1", "memCap").Warn);
        b.Press("k1", "memLow"); Assert.Equal("RAM ↓", b.Marks("k1"));
        b.Hold = true; b.Press("k1", "trim");
        Assert.Equal(("Freeing up…", true), (b.Part("k1", "trim").Text, b.Part("k1", "trim").Off));
        int n = b.Calls.Count; b.Press("k1", "trim"); Assert.Equal(n, b.Calls.Count);
        b.Answer(); b.Hold = false;
        Assert.Equal(("Free up memory", "Freed 210 MB"), (b.Part("k1", "trim").Text, b.Part("k1", "trim").Help));
        b.Freed["freed"] = 0; b.Press("k1", "trim"); Assert.Equal("Nothing more to free right now", b.Part("k1", "trim").Help);
        b.Freed["text"] = "Made-up words"; b.Press("k1", "trim"); Assert.Equal("Made-up words", b.Part("k1", "trim").Help);
        b.Silent = true; b.Press("k1", "trim"); b.Silent = false;
        Assert.Equal((null, "Mantle didn’t answer, so nothing was freed"), (b.Part("k1", "trim").Help, b.At("k1").Lines[0].Text));
        b.Press("k1", "memCap", (512 * 1048576L).ToString());
        Assert.Equal("""{"memCap":536870912}""", b.Last("apppower.set")["change"]!.ToJsonString());
        Assert.Equal("RAM ↓,RAM 512 MB", b.Marks("k1"));
        Assert.False(b.Part("k1", "shared").Hidden);
    }

    [Fact]
    public void Remember_and_Back_to_normal_TOP_128_TOP_129()
    {
        var b = new Bench().Show("cpu");
        b.M.Toggle("k:k1");
        Assert.True(b.Part("k1", "reset").Hidden);
        b.Press("k1", "remember");                               // nothing set yet: the next change carries it
        Assert.Empty(b.Calls); Assert.False(b.Part("k1", "remember").On);
        b.Press("k1", "eco");
        Assert.False((bool)b.Last("apppower.set")["remember"]!);
        Assert.False(b.Part("k1", "remember").On);
        b.Press("k1", "remember");
        Assert.Equal("""{"key":"k1","on":true}""", b.Last("apppower.remember").ToJsonString());
        Assert.True(b.Part("k1", "remember").On);
        b.Fail.Add("k1"); b.Press("k1", "remember"); b.Fail.Clear();
        Assert.True(b.Part("k1", "remember").On); Assert.Single(b.At("k1").Lines);
        b.Press("k1", "reset");
        Assert.Equal("""{"key":"k1"}""", b.Last("apppower.reset").ToJsonString());
        Assert.Equal(("", true, true), (b.Marks("k1"), b.Part("k1", "reset").Hidden, b.Part("k1", "remember").On));
        b.Sample(); Assert.Equal("", b.Marks("k1"));
    }

    [Fact]
    public void The_GPU_panel_offers_only_what_this_PC_can_do_TOP_126_TOP_127()
    {
        var b = new Bench().Show("gpu");
        b.M.Toggle("k:k1");
        Assert.Equal("Lower graphics priority / Other apps get the graphics chip first / Windows can’t put a hard limit on graphics use. / Remember for this app", Words(b.Panel("k1")));
        b.Press("k1", "gpuLow"); Assert.Equal("GPU ↓", b.Marks("k1"));
        var one = TopBarApps.Shape(b.Panel("k1"));
        b.Caps["gpus"] = 2; b.Caps["gpuPref"] = true; b.Sample();
        Assert.NotEqual(one, TopBarApps.Shape(b.Panel("k1")));
        Assert.Contains("Graphics preference / Let Windows decide / Power saving / High performance", Words(b.Panel("k1")));
        b.Press("k1", "gpuPref", "saving"); Assert.Equal("GPU ↓,GPU saver", b.Marks("k1"));
        b.Caps["gpuLow"] = false; b.Sample();
        Assert.Equal("Not available here: Windows doesn’t let Mantle change it on this PC", b.Part("k1", "gpuLowWhy").Help);
        b.Caps["gpuLowWhy"] = "The graphics driver said no"; b.Sample();
        Assert.Equal("Not available here: the graphics driver said no", b.Part("k1", "gpuLowWhy").Help);
        b.Caps["gpuLowWhy"] = null; b.Caps["gpus"] = null; b.Sample();
        Assert.Equal("Not available yet: Mantle is still checking what this PC’s graphics allow", b.Part("k1", "gpuLowWhy").Help);
    }

    [Fact]
    public void A_test_copy_says_so_in_the_panel_TOP_130()
    {
        var b = new Bench().Show("cpu");
        Assert.DoesNotContain(TopBarApps.TestWords, Words(b.Panel("k1")));
        b.Test = true; b.Sample();
        Assert.EndsWith(TopBarApps.TestWords, Words(b.Panel("k1")));
    }

    [Fact]
    public void An_app_that_becomes_protected_folds_its_panel_and_a_change_shows_in_the_other_dropdowns()
    {
        var b = new Bench().Show("cpu");
        b.M.Toggle("k:k1", keys: true); b.Press("k1", "eco");
        b.M.Start("mem"); b.Sample();
        Assert.Equal("Efficiency mode", b.Marks("k1"));
        b.M.Toggle("k:k1", keys: true);
        var o = b.Json(); var e = (JsonObject)o["mem"]!["top"]![0]!; e["ctl"] = false; e["why"] = "Windows protects this process";
        b.Now += TopBarApps.OverMs + 1; b.M.Sample(o);
        Assert.Equal((null, null, "Windows protects this process"), (b.M.Open, b.M.At, b.At("k1").Lines[0].Text));
    }

    [Fact]
    public void No_panel_uses_jargon()
    {
        var b = new Bench { Test = true };
        b.Caps["gpus"] = 2; b.Caps["gpuPref"] = true;
        foreach (var k in new[] { "cpu", "mem", "gpu" })
        {
            b.Show(k);
            Assert.DoesNotMatch(new Regex(@"working set|job object|EcoQoS|QoS|affinity|HRESULT|0x|registry|\bPID\b", RegexOptions.IgnoreCase), Words(b.Panel("k1")));
        }
    }
}
