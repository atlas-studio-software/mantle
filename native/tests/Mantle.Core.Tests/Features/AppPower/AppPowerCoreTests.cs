using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.Core.Features.AppPower;
using Xunit;
using R = Mantle.Core.Features.AppPower.AppPowerRules;

namespace Mantle.Core.Tests.Features.AppPower;

/// <summary>The pure half of App power, every check of the old build's lib/apppower-core.test.js: which app a row is,
/// the names, what is never offered, the checks on a change and a stored rule, the words, and the decorated sample.</summary>
public class AppPowerCoreTests
{
    static readonly Regex Jargon = new("ecoqos|job object|working set|\\bpid\\b|\\bkey\\b|dryRun|qos|priority class|undefined|null|NaN", RegexOptions.IgnoreCase);
    const string MantleLive = @"C:\Users\user\mantle-live\node_modules\electron\dist\electron.exe";
    const string Own = @"C:\Users\user\mantle-wt\power\node_modules\electron\dist\electron.exe";
    const string Quartz = @"C:\Users\user\browser\node_modules\electron\dist\electron.exe";
    const string QuartzExe = @"C:\Users\user\browser\node_modules\electron\dist\Quartz.exe";
    const string Helm = @"C:\Users\user\helm\node_modules\electron\dist\electron.exe";
    const string Other = @"C:\Users\user\some-app\node_modules\electron\dist\electron.exe";
    const string Chrome = @"C:\c\chrome.exe";
    static readonly string QKey = "electron|" + Quartz.ToLowerInvariant();

    static JsonObject O(string json) => (JsonObject)JsonNode.Parse(json)!;
    static JsonObject Rule(string exe, string? path, string set, string? key = null) =>
        new() { ["key"] = key, ["exe"] = exe, ["path"] = path, ["set"] = O(set) };

    [Fact]
    public void An_app_is_its_exe_name_and_a_shared_runtime_also_its_path()
    {
        Assert.Equal("quartz", R.KeyFor("Quartz", @"C:\x\Quartz.exe"));
        Assert.Equal("quartz", R.KeyFor("quartz.exe", null));
        Assert.Equal(QKey, R.KeyFor("electron", Quartz));
        Assert.NotEqual(R.KeyFor("electron", MantleLive), R.KeyFor("electron", Quartz));
        Assert.Equal(QKey, R.KeyFor("electron", Quartz.Replace('\\', '/').ToUpperInvariant()));
        Assert.Null(R.KeyFor("electron", null));       // it could be any app, Mantle included
        Assert.Null(R.KeyFor("node", ""));
        Assert.Equal(new[] { "dotnet", "electron", "java", "javaw", "node", "py", "python", "pythonw" }, R.Generic.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal("electron", R.ExeOf(null, "electron (13)"));
        Assert.Equal("Quartz", R.ExeOf("Quartz.exe", "x"));
        Assert.Equal(4, R.CountOf(4, "a (9)"));
        Assert.Equal(43, R.CountOf(null, "svchost (43)"));
        Assert.Equal(1, R.CountOf(null, "System"));
    }

    [Theory]
    [InlineData("electron", MantleLive, "Mantle")]
    [InlineData("electron", Own, "Mantle")]
    [InlineData("MantleNative", @"C:\Users\user\apps\MantleNative.exe", "Mantle")]
    [InlineData("electron", Quartz, "Quartz")]
    [InlineData("Quartz", QuartzExe, "Quartz")]
    [InlineData("electron", Helm, "Helm")]
    [InlineData("helm", @"C:\x\helm.exe", "Helm")]
    [InlineData("electron", Other, "some-app (Electron)")]
    [InlineData("svchost", null, "Service Host")]
    [InlineData("MsMpEng", null, "Microsoft Defender")]
    [InlineData("msedge", null, "Microsoft Edge")]
    [InlineData("powershell", null, "PowerShell")]
    [InlineData("MyTool", @"C:\t\MyTool.exe", "MyTool")]
    [InlineData("", null, "This app")]
    public void Apps_have_the_names_people_know(string exe, string? path, string label) => Assert.Equal(label, R.FriendlyName(exe, path, @"C:\other\electron.exe"));

    [Theory]
    [InlineData("System")] [InlineData("svchost")] [InlineData("MsMpEng")] [InlineData("csrss")] [InlineData("lsass")] [InlineData("dwm")]
    [InlineData("audiodg")] [InlineData("explorer")] [InlineData("Memory Compression")] [InlineData("Registry")] [InlineData("smss")]
    [InlineData("wininit")] [InlineData("winlogon")] [InlineData("services")]
    public void Windows_itself_is_never_offered(string exe) =>
        Assert.Equal("Windows protects this process", R.ProtectedWhy(exe, @"C:\Windows\System32\" + exe + ".exe", "ok", exe, Own));

    [Theory]
    [InlineData("electron", MantleLive, "ok", "This is Mantle")]
    [InlineData("electron", Own, "ok", "This is Mantle")]
    [InlineData("Mantle.Sidecar", @"C:\x\Mantle.Sidecar.exe", "ok", "This is Mantle")]
    [InlineData("MantleNative", @"C:\x\MantleNative.exe", "ok", "This is Mantle")]
    [InlineData("SomeAv", @"C:\x\SomeAv.exe", "protected", "Windows protects this process")]
    [InlineData("SomeSvc", @"C:\x\SomeSvc.exe", "system", "Windows protects this process")]
    [InlineData("Tool", @"C:\x\Tool.exe", "admin", "Windows doesn’t let Mantle change Tool: it runs as administrator")]
    [InlineData("SomeGame", @"C:\x\SomeGame.exe", "game", "Mantle never changes games or anti-cheat")]
    [InlineData("electron", Quartz, "ok", null)]
    [InlineData("helm", @"C:\x\helm.exe", "ok", null)]
    [InlineData("chrome", @"C:\x\chrome.exe", "unknown", null)]
    public void A_row_says_why_it_gets_no_controls(string exe, string path, string access, string? why) => Assert.Equal(why, R.ProtectedWhy(exe, path, access, exe, Own));

    [Fact]
    public void Junk_in_a_set_becomes_the_default_and_normal_is_no_priority()
    {
        Assert.Equal(AppPowerSet.Default, R.Normalize(O("{\"eco\":\"yes\",\"priority\":\"realtime\",\"cpuCap\":150,\"memCap\":5,\"gpuPref\":\"x\"}")));
        Assert.Equal(new AppPowerSet(Eco: true, CpuCap: 25, MemLow: true, MemCap: 1 << 30),
            R.Normalize(O("{\"eco\":true,\"priority\":\"normal\",\"cpuCap\":25,\"memLow\":true,\"memCap\":1073741824}")));
        Assert.True(R.Normalize(O("{}")).IsDefault);
        Assert.True(R.Normalize(O("{\"priority\":\"normal\"}")).IsDefault);
        Assert.False(R.Normalize(O("{\"eco\":true}")).IsDefault);
    }

    static readonly AppPowerCaps OneGpu = new(1, true, null, false);
    static AppPowerChange Change(string json, AppPowerSet? cur = null, AppPowerCaps? caps = null) => R.Apply(cur, O(json), caps ?? OneGpu);

    [Fact]
    public void One_field_changes_and_the_others_stay()
    {
        var eco = Change("{\"eco\":true}").Set!;
        Assert.Equal(new AppPowerSet(Eco: true), eco);
        Assert.Equal(new AppPowerSet(Eco: true, CpuCap: 25), Change("{\"cpuCap\":25}", eco).Set);
        Assert.Equal(0, Change("{\"memCap\":0}", new AppPowerSet(MemCap: 1 << 30)).Set!.MemCap);
        Assert.True(Change("{\"cpuCap\":0}").Ok);
        Assert.True(Change("{\"gpuPref\":\"default\"}").Ok);
        Assert.Equal("saving", Change("{\"gpuPref\":\"saving\"}", caps: new(2, false, null, true)).Set!.GpuPref);
    }

    [Theory]
    [InlineData("{\"priority\":\"high\"}", "Mantle never raises an app above “Above normal”: it could freeze the PC")]
    [InlineData("{\"priority\":\"realtime\"}", "Mantle never raises an app above “Above normal”: it could freeze the PC")]
    [InlineData("{\"eco\":true,\"memLow\":true}", "Mantle didn’t understand that change")]
    [InlineData("{\"kill\":true}", "Mantle didn’t understand that change")]
    [InlineData("{}", "Mantle didn’t understand that change")]
    [InlineData("{\"cpuCap\":100}", "A CPU limit is between 1% and 99%")]
    [InlineData("{\"cpuCap\":2.5}", "A CPU limit is between 1% and 99%")]
    [InlineData("{\"memCap\":1024}", "A memory limit is between 64 MB and 64 GB")]
    [InlineData("{\"gpuPref\":\"performance\"}", "This PC has one graphics processor, so there is nothing to choose between")]
    [InlineData("{\"gpuPref\":\"x\"}", "Mantle didn’t understand that graphics preference")]
    public void A_refused_change_says_why_in_plain_words(string change, string why)
    {
        var got = Change(change);
        Assert.False(got.Ok);
        Assert.Equal(why, got.Reason);
        Assert.DoesNotMatch(Jargon, got.Reason!);
    }

    [Fact]
    public void Graphics_priority_is_refused_with_the_reason_Windows_gave() => Assert.Equal("Windows only lets administrators change graphics priority",
        Change("{\"gpuLow\":true}", caps: new(1, false, "Windows only lets administrators change graphics priority", false)).Reason);

    [Fact]
    public void A_rule_in_words()
    {
        Assert.Equal("Efficiency mode, CPU limit 25%", R.Summary(new(Eco: true, CpuCap: 25)));
        Assert.Equal("Lower memory priority, Memory limit 1 GB", R.Summary(new(MemLow: true, MemCap: 1 << 30)));
        Assert.Equal("Normal", R.Summary(new()));
        Assert.Equal(new[] { "412 MB", "1.5 GB", "0 MB" }, new[] { 412d * R.MB, 1536d * R.MB, 0 }.Select(R.Bytes));
    }

    [Fact]
    public void What_Windows_refused_in_words()
    {
        static string? W(string label, long applied, params AppPowerDenied[] d) => R.DenyWords(label, applied, d);
        Assert.Equal("Windows didn’t let Mantle change Quartz: it runs as administrator", W("Quartz", 0, new AppPowerDenied("admin", 3)));
        Assert.Equal("Windows didn’t let Mantle change one of Quartz’s processes: it runs as administrator", W("Quartz", 5, new AppPowerDenied("admin", 1)));
        Assert.Null(W("Quartz", 2, new AppPowerDenied("gone", 4)));
        Assert.Null(W("Quartz", 2));
        Assert.Equal("Windows protects this process", W("X", 0, new AppPowerDenied("protected", 1)));
        Assert.DoesNotMatch(Jargon, W("X", 0, new AppPowerDenied("error", 2))!);
    }

    [Fact]
    public void A_stored_rule_is_checked_before_it_is_used()
    {
        var good = R.Clean(Rule("Quartz", QuartzExe, "{\"eco\":true}", "quartz"))!;
        Assert.True(good.Set.Eco && good.Remember);
        Assert.Null(R.Clean(Rule("svchost", null, "{\"eco\":true}", "svchost")));
        Assert.Null(R.Clean(Rule("electron", MantleLive, "{\"eco\":true}")));
        Assert.Null(R.Clean(Rule("Quartz", QuartzExe, "{\"eco\":true}", "chrome")));
        Assert.Null(R.Clean(Rule("Quartz", QuartzExe, "{}")));
        Assert.Null(R.Clean(Rule("Quartz", @"browser\Quartz.exe", "{\"eco\":true}")));
        Assert.Null(R.Clean(Rule("electron", null, "{\"eco\":true}")));
        Assert.NotNull(R.Clean(Rule("electron", Quartz, "{\"eco\":true}")));
        Assert.Null(R.Clean("junk"));
    }

    [Fact]
    public void A_stored_rule_keeps_the_old_builds_shape() => Assert.Equal(
        "{\"key\":\"chrome\",\"exe\":\"chrome\",\"path\":null,\"label\":\"Google Chrome\",\"set\":{\"eco\":true,\"priority\":null,\"cpuCap\":0,\"memLow\":false,\"memCap\":0,\"gpuLow\":false,\"gpuPref\":\"default\"},\"at\":1766700000123}",
        (R.Clean(Rule("chrome", null, "{\"eco\":true}"))! with { At = 1766700000123 }).ToStored().ToJsonString());

    [Fact]
    public void Autos_rules_go_under_the_users_and_never_reach_a_protected_app()
    {
        var user = R.Clean(Rule("Quartz", QuartzExe, "{\"eco\":true}"))!;
        var table = R.Merge(new[] { user }, new JsonNode?[] { Rule("Quartz", QuartzExe, "{\"priority\":\"low\"}"), Rule("chrome", Chrome, "{\"eco\":true}"), Rule("svchost", null, "{\"eco\":true}") });
        Assert.Equal(new[] { ("quartz", false, true), ("chrome", true, false) }, table.Select(t => (t.Key, t.Auto, t.Remember)));
        Assert.Null(table[0].Set.Priority);
        var sent = R.ForSidecar(table);
        Assert.Equal("Quartz", (string?)sent[0]!["match"]!["exe"]);
        Assert.Equal(QuartzExe, (string?)sent[0]!["match"]!["path"]);
        Assert.False(sent[0]!["set"]!.AsObject().ContainsKey("gpuPref"));
    }

    // ------------------------------------------------------------------ the decorated sample
    static JsonObject Top(string name, string? exe = null, long? n = null, string? path = null, string? access = null, double? pct = null)
    {
        var o = new JsonObject { ["name"] = name };
        if (exe != null) { o["exe"] = exe; o["n"] = n; o["path"] = path; o["access"] = access; }
        o["pct"] = pct;
        return o;
    }

    static JsonObject Sample() => new()
    {
        ["cpu"] = new JsonObject { ["pct"] = 30, ["top"] = new JsonArray(
            Top("svchost (43)", "svchost", 43, @"C:\Windows\System32\svchost.exe", "system", 5), Top("electron (6)", "electron", 6, Quartz, "ok", 4),
            Top("electron (9)", "electron", 9, Own, "ok", 3), Top("Tool", "Tool", 1, @"C:\t\Tool.exe", "admin", 2), Top("electron", "electron", 1, null, "unknown", 1)) },
        ["mem"] = new JsonObject { ["used"] = 1, ["top"] = new JsonArray(Top("chrome (12)")) },
        ["gpu"] = new JsonObject { ["top"] = new JsonArray(Top("electron (6)", "electron", 6, Quartz, "ok", 4)) },
        ["net"] = new JsonObject { ["down"] = 1 },
    };

    static AppPowerLive Live() => new() { OwnExe = Own, Running = true, Caps = OneGpu };
    static (bool Ctl, string? Why, string Label, long N, string? Key) Row(JsonNode? r) => ((bool)r!["ctl"]!, (string?)r["why"], (string)r["label"]!, (long)r["n"]!, (string?)r["key"]);

    [Fact]
    public void The_sample_is_left_alone_while_App_power_is_not_running()
    {
        var s = Sample();
        Assert.Same(s, new AppPowerLive().Decorate(s));
        Assert.Null(Live().Decorate(null));
    }

    [Fact]
    public void Every_meter_row_says_which_app_it_is_and_whether_it_may_be_changed()
    {
        var s = Sample();
        var was = s.ToJsonString();
        var d = Live().Decorate(s)!;
        Assert.Equal(was, s.ToJsonString());
        Assert.Equal(1, (int)d["net"]!["down"]!);
        var rows = d["cpu"]!["top"]!.AsArray();
        Assert.Equal((false, "Windows protects this process", "Service Host", 43, "svchost"), Row(rows[0]));
        Assert.Equal((true, null, "Quartz", 6, QKey), Row(rows[1]));
        Assert.Equal((false, "This is Mantle", "Mantle", 9), (Row(rows[2]).Ctl, Row(rows[2]).Why, Row(rows[2]).Label, Row(rows[2]).N));
        Assert.Equal((false, "Windows doesn’t let Mantle change Tool: it runs as administrator", "Tool", 1, "tool"), Row(rows[3]));
        Assert.Equal((false, "Mantle can’t tell which app this is, so it leaves it alone", "electron", 1, null), Row(rows[4]));
        Assert.Equal("electron (6)", (string?)rows[1]!["name"]);
        Assert.Equal(4, (double)rows[1]!["pct"]!);
        Assert.False((bool)rows[1]!["set"]!["eco"]!);
        Assert.False((bool)rows[1]!["remembered"]!);
        Assert.Equal((true, null, "Google Chrome", 12, "chrome"), Row(d["mem"]!["top"]![0]));     // a row with a name only
        Assert.Equal((true, null, "Quartz", 6, QKey), Row(d["gpu"]!["top"]![0]));
        Assert.Equal("{\"gpus\":1,\"gpuLow\":true,\"gpuLowWhy\":null,\"gpuPref\":false,\"test\":false}", d["apppower"]!.ToJsonString());
        Assert.All(rows, r => Assert.DoesNotMatch(Jargon, Row(r).Why ?? ""));
    }

    [Fact]
    public void A_rule_and_what_Windows_did_with_it_are_on_the_row()
    {
        var live = Live();
        live.Rules[QKey] = R.Clean(Rule("electron", Quartz, "{\"eco\":true,\"cpuCap\":25}"))!;
        live.Status[QKey] = new(4, new[] { new AppPowerDenied("admin", 2) }, false);
        var q = live.Decorate(Sample())!["cpu"]!["top"]![1]!;
        Assert.True((bool)q["set"]!["eco"]!);
        Assert.Equal(25, (int)q["set"]!["cpuCap"]!);
        Assert.True((bool)q["remembered"]!);
        Assert.Equal("Windows didn’t let Mantle change 2 of Quartz’s processes: they run as administrator", (string?)q["deny"]);
        Assert.False((bool)q["shared"]!);      // the limit counts for the whole app after it starts again
        live.Rules[QKey] = live.Rules[QKey] with { Set = new(Eco: true) };
        Assert.Null(live.Row(QKey)!["shared"]);
    }

    [Fact]
    public void The_apps_seen_are_kept_up_to_a_limit_and_Auto_joins_the_table()
    {
        var live = Live();
        live.Decorate(Sample());
        Assert.NotNull(live.Known("chrome"));
        for (int i = 0; i < 400; i++) live.Remember("k" + i, new("k" + i, null, "k" + i));
        Assert.True(live.KnownCount <= 300);
        Assert.Null(live.Known("k0"));
        Assert.NotNull(live.Known("k399"));
        int told = 0;
        live.OnChange = () => told++;
        live.Rules[QKey] = R.Clean(Rule("electron", Quartz, "{\"eco\":true}"))!;
        live.SetAuto(new JsonNode?[] { Rule("chrome", Chrome, "{\"eco\":true}") });
        Assert.Equal(1, told);
        Assert.Equal(new[] { (QKey, false), ("chrome", true) }, live.Table().Select(t => (t.Key, t.Auto)));
    }

    [Fact]
    public void Every_name_the_old_build_knew_is_known()
    {
        (string Exe, string Name)[] all =
        [
            ("svchost", "Service Host"), ("msmpeng", "Microsoft Defender"), ("mpdefendercoreservice", "Microsoft Defender"), ("nissrv", "Microsoft Defender"),
            ("system", "System"), ("dwm", "Desktop Window Manager"), ("explorer", "File Explorer"), ("memory compression", "Memory compression"),
            ("memcompression", "Memory compression"), ("audiodg", "Windows audio"), ("csrss", "Windows client runtime"), ("lsass", "Windows sign-in"),
            ("searchhost", "Windows Search"), ("searchindexer", "Windows Search indexer"), ("msedge", "Microsoft Edge"), ("msedgewebview2", "Edge WebView"),
            ("chrome", "Google Chrome"), ("firefox", "Firefox"), ("opera", "Opera"), ("code", "Visual Studio Code"),
            ("windowsterminal", "Terminal"), ("openconsole", "Terminal"), ("powershell", "PowerShell"), ("pwsh", "PowerShell"),
            ("cmd", "Command Prompt"), ("node", "Node.js"), ("python", "Python"), ("pythonw", "Python"),
            ("py", "Python"), ("java", "Java"), ("javaw", "Java"), ("dotnet", ".NET"),
            ("claude", "Claude Code"), ("quartz", "Quartz"), ("helm", "Helm"), ("spotify", "Spotify"),
            ("discord", "Discord"), ("taskmgr", "Task Manager"), ("runtimebroker", "Runtime Broker"), ("phoneexperiencehost", "Phone Link"),
            ("onedrive", "OneDrive"), ("teams", "Microsoft Teams"), ("ms-teams", "Microsoft Teams"), ("steam", "Steam"),
            ("steamwebhelper", "Steam"), ("obs64", "OBS Studio"), ("winword", "Word"), ("excel", "Excel"),
            ("powerpnt", "PowerPoint"), ("outlook", "Outlook"), ("olk", "Outlook"), ("notepad", "Notepad"),
            ("mspaint", "Paint"), ("vlc", "VLC"),
        ];
        Assert.All(all, a => Assert.Equal(a.Name, R.FriendlyName(a.Exe, null)));
        Assert.Equal(("SomeTool", "This app"), (R.FriendlyName("SomeTool", null), R.FriendlyName("", null)));
    }

    [Fact]
    public void Every_Windows_process_the_old_build_left_alone_is_left_alone()
    {
        string[] all =
        [
            "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services",
            "lsass", "lsaiso", "svchost", "dwm", "fontdrvhost", "audiodg", "msmpeng", "nissrv",
            "mpdefendercoreservice", "securityhealthservice", "securityhealthsystray", "sgrmbroker", "memory compression", "memcompression", "secure system", "system interrupts",
            "interrupts", "explorer", "sihost", "ctfmon", "logonui", "wudfhost", "dllhost", "taskhostw",
            "conhost", "startmenuexperiencehost", "shellexperiencehost", "textinputhost", "searchhost", "searchindexer", "lockapp", "userinit",
            "spoolsv",
        ];
        Assert.All(all, exe => Assert.Equal("Windows protects this process", R.ProtectedWhy(exe, null, "ok", exe, Own)));
    }

    [Fact]
    public void A_stored_rules_path_and_name_have_a_limit()
    {
        static string Long(int n) => @"C:\" + new string('a', n - 3 - 9) + @"\some.exe";
        Assert.NotNull(R.Clean(Rule("some", Long(1024), "{\"eco\":true}")));
        Assert.Null(R.Clean(Rule("some", Long(1025), "{\"eco\":true}")));
        Assert.NotNull(R.Clean(Rule("some", @"\\server\apps\some.exe", "{\"eco\":true}")));
        var named = Rule("some", null, "{\"eco\":true}");
        named["label"] = "  " + new string('b', 100) + "  ";
        Assert.Equal(new string('b', 80), R.Clean(named)!.Label);
        named["label"] = "  ";
        Assert.Equal("some", R.Clean(named)!.Label);
    }

    [Theory]
    [InlineData("admin", 0, 2, "Windows didn’t let Mantle change Paint: it runs as administrator")]
    [InlineData("admin", 3, 1, "Windows didn’t let Mantle change one of Paint’s processes: it runs as administrator")]
    [InlineData("admin", 3, 2, "Windows didn’t let Mantle change 2 of Paint’s processes: they run as administrator")]
    [InlineData("protected", 0, 1, "Windows protects this process")]
    [InlineData("protected", 3, 1, "Windows protects one of Paint’s processes, so it was left alone")]
    [InlineData("system", 3, 2, "Windows protects 2 of Paint’s processes, so they were left alone")]
    [InlineData("error", 0, 1, "Windows didn’t let Mantle change Paint. Try again in a moment")]
    [InlineData("error", 3, 2, "Windows didn’t let Mantle change 2 of Paint’s processes")]
    [InlineData("game", 0, 1, "Mantle never changes games or anti-cheat")]
    [InlineData("game", 3, 1, null)]
    public void Each_kind_of_refusal_has_its_words(string access, long applied, long n, string? words) =>
        Assert.Equal(words, R.DenyWords("Paint", applied, [new AppPowerDenied(access, n)]));
}
