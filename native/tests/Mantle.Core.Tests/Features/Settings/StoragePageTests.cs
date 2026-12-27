using System;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>System > Storage on a made-up PC: a nearly full C:, a USB drive and a locked one, seven kinds of temporary files
/// (as system-storage.test.js has it). No test reaches a real file: the "files" are numbers the PC below makes up.</summary>
public class StoragePageTests
{
    const string S = "system.storage.", Temp = S + "temp", Review = Temp + ".review", Confirm = Temp + ".confirm", Plan = Temp + ".plan", Sense = S + "sense", Files = S + "recommend.files";
    const string Admin = "Windows will ask for administrator permission to delete the Windows system files you chose to clean up.";
    const string NoneYet = "Nothing is deleted until you review a plan and confirm it here";
    const string PlanId = "plan-1-abcdef12", At = "2026-12-20T09:30:00.0000000Z";
    const double GB = 1024d * 1024 * 1024;

    static JsonObject Kind(string kind, string label, string rule, double bytes, int files, bool measured = true, bool admin = false, bool yours = false) => new()
    {
        ["kind"] = kind, ["label"] = label, ["rule"] = rule, ["bytes"] = measured ? bytes : null, ["files"] = measured ? files : null, ["allBytes"] = measured ? bytes : null,
        ["entries"] = files, ["admin"] = admin, ["yours"] = yours, ["measured"] = measured, ["reason"] = measured ? null : "only an administrator can see how much is there",
    };
    static JsonObject Set(JsonNode? value, bool writable = true, string? why = null, string? note = null) => new() { ["value"] = value, ["writable"] = writable, ["why"] = why, ["set"] = true, ["note"] = note };

    const string Result = """{"what":"done","scan":"s1","drive":"C:","total":274877906944,"free":21474836480,"used":253403070464,"categories":[{"key":"apps","label":"Installed apps","bytes":85899345920,"reason":null,"note":"Program Files and your apps"},{"key":"system","label":"System & reserved","bytes":42949672960,"reason":null,"note":null},{"key":"otherUsers","label":"Other people","bytes":0,"reason":"2 folders could not be opened","note":null}]}""";

    sealed class Pc
    {
        public readonly FakeRoad Road = new();
        public readonly JsonObject Storage, Temporary, Advanced;
        public string Files = """{"ok":true,"reason":null,"files":[{"name":"made-up-film.mkv","folder":"D:\\Films","bytes":5368709120,"modified":"2024-02-03T12:00:00.0000000Z","why":"large"},{"name":"old.zip","folder":"D:\\Old","bytes":1048576,"modified":null,"why":"unused"}]}""";
        public string Cleanup = """{"ok":true,"kinds":[{"kind":"temp","removed":5990,"freed":2500000000,"skipped":6,"changed":0,"refused":0,"refusedWhy":null,"reason":"6 files in use or refused by Windows were left where they are"},{"kind":"thumbnails","removed":15,"freed":20000000,"skipped":0,"changed":2,"refused":0,"refusedWhy":null,"reason":null}],"removed":6005,"freed":2520000000,"skipped":6,"changed":2,"refused":0,"admin":{"elevate":"sysstorage.cleanSystem","does":"x","args":{"kinds":["windowsUpdate"]}}}""";

        public Pc()
        {
            Storage = new()
            {
                ["ok"] = true, ["systemDrive"] = "C:",
                ["drives"] = new JsonArray(
                    new JsonObject { ["drive"] = "C:", ["label"] = "", ["type"] = "fixed", ["format"] = "NTFS", ["total"] = 256 * GB, ["free"] = 20 * GB, ["used"] = 236 * GB, ["system"] = true, ["ready"] = true },
                    new JsonObject { ["drive"] = "E:", ["label"] = "Made-up USB", ["type"] = "removable", ["format"] = "exFAT", ["total"] = 64 * GB, ["free"] = 48 * GB, ["used"] = 16 * GB, ["system"] = false, ["ready"] = true },
                    new JsonObject { ["drive"] = "F:", ["type"] = "removable", ["ready"] = false, ["system"] = false, ["reason"] = "the drive is not ready (no media in it, or it is locked)" }),
                ["sense"] = new JsonObject
                {
                    ["on"] = Set(true, note: "It also runs by itself when the drive is nearly full"), ["temp"] = Set(true), ["cadence"] = Set(30), ["recycleDays"] = Set(30), ["downloadsDays"] = Set(0),
                    ["cloud"] = new JsonArray(new JsonObject { ["account"] = "Personal", ["label"] = "OneDrive (made-up)", ["value"] = 45, ["writable"] = true, ["why"] = null }),
                    ["cloudNote"] = "Files marked always keep stay on this PC", ["cloudWhy"] = "OneDrive is not signed in",
                },
                ["scan"] = new JsonObject { ["state"] = "none" },
            };
            var temp = Kind("temp", "Temporary files", "Older than a day in your temp folder", 2.6e9, 5996);
            temp["allBytes"] = 9.1e9;
            var service = Kind("deliveryOptimization", "Delivery Optimization files", "Updates kept to share", 412e6, 0, admin: true);
            service["via"] = "service";
            var downloads = Kind("downloads", "Downloads", "Everything in Downloads", 6.4e9, 900, yours: true);
            downloads["entries"] = 212;
            Temporary = new()
            {
                ["ok"] = true,
                ["kinds"] = new JsonArray(temp, Kind("thumbnails", "Thumbnails", "Windows makes them again", 20e6, 15), Kind("systemTemp", "Windows temporary files", "Older than a day in the Windows temp folder", 0, 0, measured: false, admin: true),
                    service, Kind("windowsUpdate", "Windows Update cleanup", "Downloaded updates", 33e6, 5, admin: true), Kind("recycleBin", "Recycle Bin", "Everything in it", 202e6, 13, yours: true), downloads),
            };
            Advanced = JsonNode.Parse("""
                {"ok":true,"disks":[{"number":0,"name":"Made-up NVMe","bytes":274877906944,"bus":"NVMe","media":"SSD","style":"GPT","health":"Healthy","boot":true,"partitions":[
                  {"number":1,"letter":null,"kind":"EFI system","bytes":104857600,"label":null,"fs":null,"free":null,"health":null},
                  {"number":2,"letter":"C:","kind":"Basic","bytes":268435456000,"label":"","fs":"NTFS","free":21474836480,"health":"Healthy"},
                  {"number":3,"letter":null,"kind":null,"bytes":1048576,"label":null,"fs":null,"free":null,"health":null}]},
                 {"number":1,"name":"","bytes":68719476736,"bus":"USB","media":null,"style":"MBR","health":"Warning","boot":false,"partitions":[]}],
                 "disksReason":null,"disksWhy":"Changing partitions can lose files","pools":[],"poolsReason":null,"poolsWhy":"Pools are made in Windows",
                 "saveLocations":[{"kind":"documents","label":"Documents","drive":"C:","why":"Windows keeps this one"},{"kind":"music","label":"Music","drive":null,"why":"It could not be found"}],
                 "backup":{"fileHistory":false,"oneDrive":true,"why":"File History is set up in Windows"}}
                """)!.AsObject();

            Road.Answer("sysstorage.get", _ => Storage.ToJsonString()).Answer("sysstorage.temp", _ => Temporary.ToJsonString()).Answer("sysstorage.advanced", _ => Advanced.ToJsonString())
                .Answer("sysstorage.recommend", _ => Files)
                .Answer("sysstorage.scan", _ => { Storage["scan"] = JsonNode.Parse("""{"state":"running","scan":"s1","drive":"C:","done":0,"total":9,"bytes":0,"files":0,"category":"apps"}"""); return """{"ok":true,"started":true,"scan":"s1","drive":"C:","total":9}"""; })
                .Answer("sysstorage.scanStop", _ => { Storage["scan"]!["state"] = "cancelled"; return """{"ok":true,"stopping":true,"scan":"s1"}"""; })
                .Answer("sysstorage.plan", q => MakePlan(q!["kinds"]!.AsArray().Select(k => (string)k!).ToArray()))
                .Answer("sysstorage.cleanup", _ => Cleanup)
                .Answer("sysstorage.cleanSystem", """{"ok":true,"note":"Removed 5 files (31 MB)","kinds":[{"kind":"windowsUpdate","removed":5,"freed":33000000,"changed":0,"refused":2,"refusedWhy":"in use by Windows Update","reason":null}]}""")
                .Answer("sysstorage.senseSet", q =>
                {
                    var at = (string)q!["key"]! == "cloudDays" ? Storage["sense"]!["cloud"]![0]! : Storage["sense"]![(string)q["key"]!]!;
                    at["value"] = q["value"]!.DeepClone();
                    return new JsonObject { ["ok"] = true, ["value"] = q["value"]!.DeepClone(), ["changed"] = true }.ToJsonString();
                });
        }

        public string MakePlan(string[] kinds)
        {
            var items = Temporary["kinds"]!.AsArray().Where(k => kinds.Contains((string)k!["kind"]!)).Select(k => k!.DeepClone()).ToArray();
            double Sum(string key) => items.Sum(i => i![key]?.GetValueKind() == System.Text.Json.JsonValueKind.Number ? double.Parse(i[key]!.ToJsonString(), CultureInfo.InvariantCulture) : 0);
            return new JsonObject
            {
                ["ok"] = true, ["plan"] = PlanId, ["totalBytes"] = Sum("bytes"), ["totalFiles"] = Sum("files"), ["uncounted"] = kinds.Contains("deliveryOptimization"),
                ["needsAdmin"] = items.Any(i => (bool)i!["admin"]!), ["expiresInSec"] = 900, ["items"] = new JsonArray(items),
            }.ToJsonString();
        }

        public void Scanned() => Storage["scan"] = new JsonObject { ["state"] = "done", ["scan"] = "s1", ["at"] = At, ["result"] = JsonNode.Parse(Result) };
        public PageTest Open() => PageTest.Open("system", StoragePage.Page, Road);
    }

    static string Local(string iso, string format) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture).ToLocalTime().ToString(format, CultureInfo.InvariantCulture);
    static JsonObject Args(FakeRoad road, string verb) => JsonNode.Parse(road.Last(verb)![(verb.Length + 1)..])!.AsObject();
    static string[] Kinds(FakeRoad road) => Args(road, "sysstorage.plan")["kinds"]!.AsArray().Select(k => (string)k!).ToArray();

    // ---- drives ----

    [Fact]
    public void Each_drive_shows_what_is_used_and_free_and_a_full_one_warns()
    {
        using var t = new Pc().Open();
        var c = t[S + "drive.c"];
        Assert.Equal("Local Disk (C:)", c.Label);
        Assert.Equal("236 GB used of 256 GB · NTFS · Windows is on this drive", c.Help);
        Assert.Equal("20.0 GB free", c.Value.Text);
        Assert.Equal(Tone.Warn, c.Tone);
        Assert.Equal("Less than 10% is free: Windows may slow down. Temporary files below can free some", c.Reason);
        Assert.Equal(new UsedBar(236.0 / 256, true), c.Data);

        var e = t[S + "drive.e"];
        Assert.Equal(("Made-up USB (E:)", "16.0 GB used of 64.0 GB · exFAT", "48.0 GB free", Tone.Ok, null), (e.Label, e.Help, e.Value.Text, e.Tone, e.Reason));
        Assert.Equal(new UsedBar(0.25), e.Data);

        var f = t[S + "drive.f"];
        Assert.Equal(("USB drive (F:)", "Not ready", Tone.Warn), (f.Label, f.Help, f.Tone));
        Assert.Contains("not ready (no media in it, or it is locked)", f.Reason);
        Assert.Null(f.Data);
        Assert.Equal("3 drives", t[S + "drives"].Value.Text);
    }

    [Fact]
    public void Drives_are_read_again_every_15_seconds_and_none_is_said()
    {
        var pc = new Pc();
        using var t = pc.Open();
        pc.Storage["drives"]!.AsArray().RemoveAt(2);
        t.AdvanceMs(15000);
        Assert.False(t.Has(S + "drive.f"));
        pc.Storage["drives"] = new JsonArray();
        t.AdvanceMs(15000);
        Assert.Equal("Windows reported no local drives", t[S + "drives.none"].Label);
        // what is slow to measure is read once
        Assert.Equal((1, 1), (pc.Road.Count("sysstorage.temp"), pc.Road.Count("sysstorage.advanced")));
    }

    // ---- the scan ----

    [Fact]
    public void A_scan_starts_counts_and_fills_the_categories()
    {
        var pc = new Pc();
        using var t = pc.Open();
        Assert.Equal(("Scan", "Not scanned yet"), (t[S + "scan"].Text, t[S + "scan.progress"].Value.Text));
        Assert.Equal("—", t[S + "category.apps"].Value.Text);

        t.Page.Press(S + "scan");
        Assert.Equal("sysstorage.scan {}", pc.Road.Last("sysstorage.scan"));
        Assert.Equal(("Stop", "Scanning installed apps… step 1 of 9, 0 B counted"), (t[S + "scan"].Text, t[S + "scan.progress"].Value.Text));

        pc.Road.Push("sysstorage", """{"what":"progress","scan":"s1","done":6,"total":9,"bytes":42949672960,"category":"system"}""");
        Assert.Equal("Scanning system & reserved… step 7 of 9, 40.0 GB counted", t[S + "scan.progress"].Value.Text);
        pc.Road.Push("sysstorage", """{"what":"progress","scan":"s1","done":9,"total":9,"bytes":1,"category":"other"}""");
        Assert.StartsWith("Scanning other… step 9 of 9", t[S + "scan.progress"].Value.Text);

        pc.Scanned();
        pc.Road.Push("sysstorage", Result);
        Assert.Equal("Scan again", t[S + "scan"].Text);
        Assert.Equal(("C: scanned: 236 GB used of 256 GB", Tone.Ok), (t[S + "scan.progress"].Value.Text, t[S + "scan.progress"].Tone));
        t.AdvanceMs(15000);   // the sidecar's record says when
        Assert.Equal($"C: scanned {Local(At, "d MMM yyyy, HH:mm")}: 236 GB used of 256 GB", t[S + "scan.progress"].Value.Text);

        var apps = t[S + "category.apps"];
        Assert.Equal(("80.0 GB", "Program Files and your apps"), (apps.Value.Text, apps.Help));
        Assert.Equal(new UsedBar(80.0 / 236), apps.Data);
        Assert.Equal("2 folders could not be opened", t[S + "category.otherUsers"].Reason, ignoreCase: true);
        Assert.Equal("—", t[S + "category.music"].Value.Text);
    }

    [Fact]
    public void A_scan_from_before_the_page_opened_is_shown_with_its_time()
    {
        var pc = new Pc();
        pc.Scanned();
        using var t = pc.Open();
        Assert.Equal($"C: scanned {Local(At, "d MMM yyyy, HH:mm")}: 236 GB used of 256 GB", t[S + "scan.progress"].Value.Text);
        Assert.Equal(("Scan again", "40.0 GB"), (t[S + "scan"].Text, t[S + "category.system"].Value.Text));
    }

    [Fact]
    public void A_scan_already_running_can_be_stopped_and_the_last_result_stays()
    {
        var pc = new Pc();
        pc.Scanned();
        using var t = pc.Open();
        t.Page.Press(S + "scan");
        Assert.Equal(("Stop", "80.0 GB"), (t[S + "scan"].Text, t[S + "category.apps"].Value.Text));

        var stop = pc.Road.Hold("sysstorage.scanStop");
        t.Page.Press(S + "scan");
        pc.Road.Push("sysstorage", """{"what":"progress","scan":"s1","done":2,"total":9,"bytes":1,"category":"apps"}""");   // it is still ending
        Assert.Equal("Stopping the scan…", t[S + "scan"].Info);
        pc.Storage["scan"] = JsonNode.Parse("""{"state":"cancelled","scan":"s1"}""");
        stop.Reply("""{"ok":true,"stopping":true,"scan":"s1"}""");
        pc.Road.Push("sysstorage", """{"what":"cancelled","scan":"s1"}""");
        Assert.Equal("Scan stopped: the categories show the last finished scan, if any", t[S + "scan.progress"].Value.Text);
        Assert.Equal(("Scan again", null, "80.0 GB"), (t[S + "scan"].Text, t[S + "scan"].Info, t[S + "category.apps"].Value.Text));
    }

    [Fact]
    public void A_failed_scan_says_why()
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Press(S + "scan");
        pc.Road.Push("sysstorage", """{"what":"failed","scan":"s1","reason":"the drive went away"}""");
        Assert.Equal(("Scan failed", Tone.Warn), (t[S + "scan.progress"].Value.Text, t[S + "scan.progress"].Tone));
        Assert.Equal("the drive went away", t[S + "scan.progress"].Reason, ignoreCase: true);
        pc.Road.Push("sysstorage", """{"what":"failed","scan":"s1"}""");
        Assert.Equal("the scan stopped without a reason", t[S + "scan.progress"].Reason, ignoreCase: true);
    }

    [Fact]
    public void A_scan_that_cannot_start_says_why_and_a_lost_one_does_not_look_running_for_ever()
    {
        var pc = new Pc();
        using var t = pc.Open();
        pc.Road.Answer("sysstorage.scan", """{"ok":false,"reason":"another scan is running"}""");
        t.Page.Press(S + "scan");
        Assert.Equal("another scan is running", t[S + "scan"].Reason, ignoreCase: true);

        pc.Road.Push("sysstorage", """{"what":"progress","scan":"s9","done":1,"total":9,"bytes":1,"category":"apps"}""");
        Assert.Equal("Stop", t[S + "scan"].Text);
        pc.Road.Answer("sysstorage.scanStop", """{"ok":true,"stopping":false,"scan":null}""");   // the sidecar was started again
        t.Page.Press(S + "scan");
        Assert.Equal(("Scan", "Not scanned yet"), (t[S + "scan"].Text, t[S + "scan.progress"].Value.Text));
    }

    // ---- temporary files: ticks ----

    [Fact]
    public void Only_your_own_leftovers_start_ticked_never_downloads_or_the_recycle_bin()
    {
        using var t = new Pc().Open();
        Assert.Equal(new[] { "temp", "thumbnails" }, new[] { "temp", "thumbnails", "systemTemp", "deliveryOptimization", "windowsUpdate", "recycleBin", "downloads" }.Where(k => t[$"{Temp}.{k}"].Value.On));
        Assert.Equal("Your own files: never ticked for you", t[Temp + ".downloads"].Info);
        Assert.Equal("Your own files: never ticked for you", t[Temp + ".recycleBin"].Info);
    }

    [Fact]
    public void Each_kind_says_its_rule_and_how_much_there_is()
    {
        using var t = new Pc().Open();
        Assert.Equal("Older than a day in your temp folder. 2.4 GB in 5,996 files (8.5 GB is there; the rest is newer)", t[Temp + ".temp"].Help);
        Assert.Equal("Windows makes them again. 19.1 MB in 15 files", t[Temp + ".thumbnails"].Help);
        Assert.Equal("Updates kept to share. 393 MB, as the Delivery Optimization service reports it", t[Temp + ".deliveryOptimization"].Help);
        Assert.Equal("Everything in it. 193 MB in 13 items", t[Temp + ".recycleBin"].Help);
        Assert.Equal("Everything in Downloads. 6.0 GB in 212 items", t[Temp + ".downloads"].Help);

        var sys = t[Temp + ".systemTemp"];   // not measured, but an administrator can still clean it
        Assert.Equal((false, true, "Older than a day in the Windows temp folder. size not known yet"), (sys.Disabled, sys.Shield, sys.Help));
        Assert.StartsWith(Admin, sys.Info);
        Assert.Contains("only an administrator can see how much is there", sys.Info, StringComparison.OrdinalIgnoreCase);
        Assert.False(t[Temp + ".temp"].Shield);
    }

    [Fact]
    public void A_kind_that_cannot_be_measured_or_is_missing_cannot_be_ticked()
    {
        var pc = new Pc();
        pc.Temporary["kinds"]![0] = Kind("temp", "Temporary files", "Old", 0, 0, measured: false);
        pc.Temporary["kinds"]!.AsArray().RemoveAt(5);
        using var t = pc.Open();
        Assert.True(t[Temp + ".temp"].Disabled);
        Assert.NotNull(t[Temp + ".temp"].Reason);
        Assert.Equal((true, "Windows did not report this kind"), (t[Temp + ".recycleBin"].Disabled, t[Temp + ".recycleBin"].Reason));
        t.Page.Press(Review);   // it started ticked, but nothing that cannot be used is asked for
        Assert.Equal(new[] { "thumbnails" }, Kinds(pc.Road));
    }

    [Fact]
    public void While_it_measures_nothing_can_be_ticked_or_reviewed()
    {
        var pc = new Pc();
        var late = pc.Road.Hold("sysstorage.temp");
        using var t = pc.Open();
        Assert.Equal((true, "Measuring…"), (t[Temp + ".temp"].Disabled, t[Temp + ".temp"].Help));
        Assert.True(t[Review].Disabled);
        late.Reply(pc.Temporary.ToJsonString());
        Assert.False(t[Temp + ".temp"].Disabled);
        Assert.False(t[Review].Disabled);
    }

    [Fact]
    public void Ticking_changes_nothing_and_measures_nothing_again()
    {
        var pc = new Pc();
        using var t = pc.Open();
        int before = pc.Road.Calls.Count;
        t.Page.Change(Temp + ".windowsUpdate", true);
        Assert.True(t[Temp + ".windowsUpdate"].Value.On);
        Assert.Equal(before, pc.Road.Calls.Count);
    }

    // ---- the plan ----

    [Fact]
    public void Review_makes_a_plan_of_exactly_what_is_ticked_and_deletes_nothing()
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Change(Temp + ".windowsUpdate", true);
        t.Page.Press(Review);
        Assert.Equal(new[] { "temp", "thumbnails", "windowsUpdate" }, Kinds(pc.Road));
        Assert.Equal(new[] { "temp", "thumbnails", "windowsUpdate" }, t[Plan].Items.Select(i => i.Item.Key));
        Assert.Equal(("Temporary files", "2.4 GB", "Older than a day in your temp folder · 5,996 files"), (t.ItemOf(Plan, "temp").Item.Label, t.ItemOf(Plan, "temp").Item.Value, t.ItemOf(Plan, "temp").Item.Help));
        Assert.Equal("Downloaded updates · 5 files · needs administrator permission", t.ItemOf(Plan, "windowsUpdate").Item.Help);

        var go = t[Confirm];
        Assert.Equal((false, "Remove 6,016 files (2.5 GB)", "Confirm cleanup"), (go.Disabled, go.Label, go.Text));
        Assert.StartsWith(Admin + "\nPlan ready: 6,016 files, 2.5 GB.", go.Info);
        Assert.Contains("only if they have not changed since it was made", go.Info);
        Assert.Equal(0, pc.Road.Count("sysstorage.cleanup"));
    }

    [Fact]
    public void A_plan_warns_about_your_own_files_and_about_what_was_not_measured()
    {
        var pc = new Pc();
        using var t = pc.Open();
        foreach (var k in new[] { "temp", "thumbnails" }) t.Page.Change($"{Temp}.{k}", false);
        foreach (var k in new[] { "systemTemp", "deliveryOptimization", "recycleBin", "downloads" }) t.Page.Change($"{Temp}.{k}", true);
        t.Page.Press(Review);
        Assert.Equal("Your own files: everything in Downloads moves to the Recycle Bin", t.ItemOf(Plan, "downloads").Reason);
        Assert.Equal("Your own files: the Recycle Bin is emptied for good", t.ItemOf(Plan, "recycleBin").Reason);
        Assert.Equal("Everything in Downloads · 212 items", t.ItemOf(Plan, "downloads").Item.Help);
        Assert.Equal("Size unknown", t.ItemOf(Plan, "systemTemp").Item.Value);
        Assert.NotNull(t.ItemOf(Plan, "systemTemp").Reason);
        Assert.Equal("Updates kept to share · size from the Delivery Optimization service · needs administrator permission", t.ItemOf(Plan, "deliveryOptimization").Item.Help);
        Assert.Contains("files and the Delivery Optimization files (", t[Confirm].Label);
    }

    [Fact]
    public void With_nothing_ticked_there_is_nothing_to_review()
    {
        var pc = new Pc();
        using var t = pc.Open();
        Assert.Equal((true, "Remove the files in the plan", NoneYet), (t[Confirm].Disabled, t[Confirm].Label, t[Confirm].Info));
        Assert.Equal("No plan yet: tick what to clean up, then Review", t[Plan].Empty);
        foreach (var k in new[] { "temp", "thumbnails" }) t.Page.Change($"{Temp}.{k}", false);
        t.Page.Press(Review);
        Assert.Equal("Tick at least one kind of file to clean up", t[Review].Reason);
        Assert.Equal(0, pc.Road.Count("sysstorage.plan"));
    }

    [Fact]
    public void A_changed_tick_drops_the_plan()
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Press(Review);
        Assert.False(t[Confirm].Disabled);
        t.Page.Change(Temp + ".downloads", true);
        Assert.Equal((true, NoneYet), (t[Confirm].Disabled, t[Confirm].Info));
        Assert.Empty(t[Plan].Items);
        Assert.Equal("The ticks changed: review the cleanup again", t[Plan].Empty);
        t.Page.Press(Confirm);
        Assert.Equal(0, pc.Road.Count("sysstorage.cleanup"));
        t.Page.Press(Review);
        Assert.False(t[Confirm].Disabled);
        Assert.Equal(new[] { "temp", "thumbnails", "downloads" }, Kinds(pc.Road));
    }

    [Fact]
    public void A_tick_changed_while_the_plan_is_made_drops_it_too()
    {
        var pc = new Pc();
        using var t = pc.Open();
        var late = pc.Road.Hold("sysstorage.plan");
        t.Page.Press(Review);
        Assert.True(t[Review].Busy);
        t.Page.Change(Temp + ".thumbnails", false);
        late.Reply(pc.MakePlan(["temp", "thumbnails"]));
        Assert.True(t[Confirm].Disabled);
        Assert.Empty(t[Plan].Items);
        Assert.Equal("The ticks changed: review the cleanup again", t[Review].Reason);
    }

    [Fact]
    public void A_new_review_that_fails_leaves_no_old_plan_to_confirm()
    {
        var pc = new Pc();
        using var t = pc.Open();
        t.Page.Press(Review);
        pc.Road.Answer("sysstorage.plan", """{"ok":false,"reason":"the temp folder could not be opened"}""");
        t.Page.Press(Review);
        Assert.Equal("the temp folder could not be opened", t[Review].Reason, ignoreCase: true);
        Assert.True(t[Confirm].Disabled);
        Assert.Empty(t[Plan].Items);
    }

    // ---- the cleanup ----

    static PageTest Planned(Pc pc)
    {
        var t = pc.Open();
        t.Page.Change(Temp + ".windowsUpdate", true);
        t.Page.Press(Review);
        return t;
    }

    [Fact]
    public void Confirm_removes_the_reviewed_plan_then_asks_for_the_administrator_part()
    {
        var pc = new Pc();
        using var t = Planned(pc);
        int temps = pc.Road.Count("sysstorage.temp"), drives = pc.Road.Count("sysstorage.get");
        t.Page.Press(Confirm);
        Assert.Equal($$"""sysstorage.cleanup {"plan":"{{PlanId}}","confirm":true}""", pc.Road.Last("sysstorage.cleanup"));
        Assert.Equal("""sysstorage.cleanSystem {"kinds":["windowsUpdate"]}""", pc.Road.Last("sysstorage.cleanSystem"));
        Assert.StartsWith("Removed 6,005 files and freed 2.3 GB; 6 in use were left; 2 changed since the plan were left; Removed 5 files (31 MB)", t[Confirm].Info);

        Assert.Equal(new[] { "temp", "thumbnails", "windowsUpdate" }, t[Plan].Items.Select(i => i.Item.Key));
        Assert.Equal(("Temporary files", "2.3 GB freed", "5,990 removed"), (t.ItemOf(Plan, "temp").Item.Label, t.ItemOf(Plan, "temp").Item.Value, t.ItemOf(Plan, "temp").Item.Help));
        Assert.Equal("6 files in use or refused by Windows were left where they are", t.ItemOf(Plan, "temp").Reason);
        Assert.Equal("15 removed · 2 changed since the plan, left", t.ItemOf(Plan, "thumbnails").Item.Help);
        Assert.Equal("2 refused: in use by Windows Update", t.ItemOf(Plan, "windowsUpdate").Reason);
        Assert.Equal((temps + 1, drives + 1), (pc.Road.Count("sysstorage.temp"), pc.Road.Count("sysstorage.get")));
    }

    [Fact]
    public void A_plan_is_used_once()
    {
        var pc = new Pc();
        using var t = Planned(pc);
        t.Page.Press(Confirm);
        Assert.Equal((true, "Remove the files in the plan"), (t[Confirm].Disabled, t[Confirm].Label));
        t.Page.Press(Confirm);
        Assert.Equal((1, 1), (pc.Road.Count("sysstorage.cleanup"), pc.Road.Count("sysstorage.cleanSystem")));
        t.Page.Change(Temp + ".thumbnails", false);
        Assert.Equal("No plan yet: tick what to clean up, then Review", t[Plan].Empty);
    }

    [Fact]
    public void While_it_removes_the_count_is_shown_and_no_new_review_starts()
    {
        var pc = new Pc();
        using var t = Planned(pc);
        var late = pc.Road.Hold("sysstorage.cleanup");
        t.Page.Press(Confirm);
        Assert.True(t[Confirm].Busy);
        pc.Road.Push("sysstorage", """{"what":"cleanProgress","removed":1200,"freed":524288000}""");
        Assert.Equal("Removing… 1,200 files, 500 MB so far", t[Confirm].Info);
        Assert.Equal((true, "Wait until the cleanup is finished"), (t[Review].Disabled, t[Review].Reason));
        late.Reply(pc.Cleanup);
        Assert.DoesNotContain("Removing", t[Confirm].Info);
        Assert.False(t[Review].Disabled);
        pc.Road.Push("sysstorage", """{"what":"cleanProgress","removed":1,"freed":1}""");   // a late one
        Assert.DoesNotContain("Removing", t[Confirm].Info);
    }

    [Fact]
    public void Saying_no_to_the_administrator_prompt_keeps_what_was_done()
    {
        var pc = new Pc();
        pc.Road.Answer("sysstorage.cleanSystem", """{"ok":false,"cancelled":true,"reason":"You said no"}""");
        using var t = Planned(pc);
        t.Page.Press(Confirm);
        Assert.Contains("; you said no to the administrator prompt, so Windows' own files were left", t[Confirm].Info);
        Assert.Equal(new[] { "temp", "thumbnails" }, t[Plan].Items.Select(i => i.Item.Key));
        Assert.True(t[Confirm].Disabled);
    }

    [Theory]
    [InlineData("""{"ok":false,"reason":"the helper did not start"}""", "the helper did not start")]
    [InlineData("""{"ok":true,"dryRun":true,"reason":"Test run"}""", "Test run")]
    public void A_failed_administrator_part_is_said(string answer, string why)
    {
        var pc = new Pc();
        pc.Road.Answer("sysstorage.cleanSystem", answer);
        using var t = Planned(pc);
        t.Page.Press(Confirm);
        Assert.Contains("; the Windows system files were not cleaned up: " + why, t[Confirm].Info, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Only_the_one_known_administrator_step_is_asked_for()
    {
        var pc = new Pc { Cleanup = """{"ok":true,"kinds":[],"removed":1,"freed":1024,"admin":{"elevate":"something.else","args":{}}}""" };
        using var t = Planned(pc);
        t.Page.Press(Confirm);
        Assert.Equal((0, 0), (pc.Road.Count("something.else"), pc.Road.Count("sysstorage.cleanSystem")));
        Assert.Contains("Removed 1 file and freed 1.0 KB; the Windows system files were not cleaned up", t[Confirm].Info);
        Assert.Equal("Done", t[Plan].Empty);
    }

    [Fact]
    public void A_refused_cleanup_says_why_and_keeps_the_plan()
    {
        var pc = new Pc();
        string good = pc.Cleanup;
        pc.Cleanup = """{"ok":false,"reason":"the plan is older than 15 minutes"}""";
        using var t = Planned(pc);
        t.Page.Press(Confirm);
        Assert.Contains("the plan is older than 15 minutes", t[Confirm].Reason, StringComparison.OrdinalIgnoreCase);
        Assert.False(t[Confirm].Disabled);
        Assert.Equal(3, t[Plan].Items.Count);
        Assert.Equal(0, pc.Road.Count("sysstorage.cleanSystem"));
        pc.Cleanup = good;
        t.Page.Press(Confirm);
        Assert.True(t[Confirm].Disabled);
    }

    [Fact]
    public void A_test_run_removes_nothing_asks_nobody_and_keeps_the_plan()
    {
        var pc = new Pc { Cleanup = """{"ok":true,"dryRun":true,"reason":"Test run: nothing was deleted"}""" };
        pc.Road.Test = true;
        using var t = Planned(pc);
        t.Page.Press(Confirm);
        Assert.StartsWith("Test run: nothing was deleted", t[Confirm].Info);
        Assert.False(t[Confirm].Disabled);
        Assert.Equal(3, t[Plan].Items.Count);
        Assert.Equal(0, pc.Road.Count("sysstorage.cleanSystem"));
    }

    // ---- Storage Sense ----

    [Fact]
    public void Storage_sense_shows_and_changes_each_setting()
    {
        var pc = new Pc();
        using var t = pc.Open();
        Assert.Equal((true, "It also runs by itself when the drive is nearly full"), (t[Sense].Value.On, t[Sense].Info));
        Assert.Equal(new Val[] { 1, 7, 30, 0 }, t[Sense + ".cadence"].Options.Select(o => o.Value));
        Assert.Equal(new[] { "Every day", "Every week", "Every month", "When free disk space is low" }, t[Sense + ".cadence"].Options.Select(o => o.Label));
        Assert.Equal(new[] { "Never", "1 day", "14 days", "30 days", "60 days" }, t[Sense + ".recycle"].Options.Select(o => o.Label));
        Assert.Equal("Never (default)", t[Sense + ".downloads"].Options[0].Label);

        foreach (var (row, key, to, json) in new (string, string, Val, string)[]
            { ("", "on", false, "false"), (".temp", "temp", false, "false"), (".cadence", "cadence", 7, "7"), (".recycle", "recycleDays", 14, "14"), (".downloads", "downloadsDays", 60, "60") })
        {
            t.Page.Change(Sense + row, to);
            Assert.Equal($$"""sysstorage.senseSet {"key":"{{key}}","value":{{json}}}""", pc.Road.Last("sysstorage.senseSet"));
            Assert.Equal(to, t[Sense + row].Value);
        }
    }

    [Fact]
    public void While_storage_sense_is_off_the_rest_waits_but_can_still_be_set()
    {
        var pc = new Pc();
        pc.Storage["sense"]!["on"] = Set(false);
        using var t = pc.Open();
        foreach (var row in new[] { ".temp", ".cadence", ".recycle", ".downloads" })
            Assert.Equal((false, "Storage Sense is off, so this waits until it is turned on"), (t[Sense + row].Disabled, t[Sense + row].Info));
        t.Page.Change(Sense, true);
        Assert.Null(t[Sense + ".cadence"].Info);
    }

    [Fact]
    public void A_value_windows_settings_does_not_offer_is_kept_as_custom()
    {
        var pc = new Pc();
        pc.Storage["sense"]!["cadence"] = Set(10);
        pc.Storage["sense"]!["recycleDays"] = Set(21, note: "Set by a script");
        using var t = pc.Open();
        Assert.Equal(("Custom: every 10 days", (Val)10), (t[Sense + ".cadence"].Options[0].Label, t[Sense + ".cadence"].Value));
        Assert.Equal(("Custom: 21 days", 6, "Set by a script"), (t[Sense + ".recycle"].Options[0].Label, t[Sense + ".recycle"].Options.Count, t[Sense + ".recycle"].Info));
        Assert.Equal("Custom: 45 days", t[Sense + ".cloud.0"].Options[0].Label);
    }

    [Fact]
    public void A_locked_or_refused_setting_says_why()
    {
        var pc = new Pc();
        pc.Storage["sense"]!["cadence"] = Set(30, writable: false, why: "a policy on this PC sets it");
        using var t = pc.Open();
        Assert.True(t[Sense + ".cadence"].Disabled);
        Assert.Equal("a policy on this PC sets it", t[Sense + ".cadence"].Reason, ignoreCase: true);
        pc.Road.Answer("sysstorage.senseSet", """{"ok":false,"reason":"Windows put it back"}""");
        t.Page.Change(Sense, false);
        Assert.Equal((true, "Windows put it back"), (t[Sense].Value.On, t[Sense].Reason));
    }

    [Fact]
    public void Each_onedrive_account_has_its_own_age_and_none_is_said()
    {
        var pc = new Pc();
        using var t = pc.Open();
        var one = t[Sense + ".cloud.0"];
        Assert.Equal(("OneDrive (made-up)", "Files marked always keep stay on this PC"), (one.Label, one.Info));
        t.Page.Change(one.Id, 30);
        Assert.Equal("""sysstorage.senseSet {"key":"cloudDays","account":"Personal","value":30}""", pc.Road.Last("sysstorage.senseSet"));
        Assert.Equal(30, t[one.Id].Value);

        pc.Storage["sense"]!["cloud"] = new JsonArray();
        t.AdvanceMs(15000);
        Assert.Equal(("Nothing to free", "OneDrive is not signed in"), (t[Sense + ".cloud.none"].Value.Text, t[Sense + ".cloud.none"].Reason));
    }

    // ---- recommendations ----

    [Fact]
    public void Large_and_unused_files_are_listed_after_a_scan_and_only_listed()
    {
        var pc = new Pc();
        using var t = pc.Open();
        Assert.Equal("Scan the drive to find large or unused files", t[Files].Empty);
        Assert.Equal(0, pc.Road.Count("sysstorage.recommend"));
        t.Page.Press(S + "scan");
        Assert.Equal("The list is made when the scan ends", t[Files].Empty);
        pc.Scanned();
        pc.Road.Push("sysstorage", Result);

        var film = t.ItemOf(Files, "f0");
        Assert.Equal(("made-up-film.mkv", "5.0 GB", true), (film.Item.Label, film.Item.Value, film.Item.Mono));
        Assert.Equal($"Large · D:\\Films · changed {Local("2024-02-03T12:00:00Z", "d MMM yyyy")}", film.Item.Help);
        Assert.Equal("Not changed for over a year · D:\\Old", t.ItemOf(Files, "f1").Item.Help);
        Assert.All(t[Files].Items, i => Assert.Empty(i.Actions));
        Assert.StartsWith("Read only here: Mantle lists your large and unused files", t[S + "recommend"].Reason);

        // the next scan makes the list again
        pc.Files = """{"ok":true,"reason":null,"files":[]}""";
        t.Page.Press(S + "scan");
        pc.Scanned();
        pc.Road.Push("sysstorage", Result);
        Assert.Equal((2, "Nothing to recommend"), (pc.Road.Count("sysstorage.recommend"), t[Files].Empty));
    }

    [Fact]
    public void Recommendations_that_cannot_be_read_say_why()
    {
        var pc = new Pc { Files = """{"ok":false,"reason":"the scan is gone"}""" };
        pc.Scanned();
        using var t = pc.Open();
        Assert.Equal("The recommendations could not be read: the scan is gone", t[Files].Reason);
        pc = new Pc { Files = """{"ok":true,"reason":"No file is that large or that old","files":[]}""" };
        pc.Scanned();
        using var u = pc.Open();
        Assert.Equal("No file is that large or that old", u[Files].Empty);
    }

    // ---- where content is saved, disks, pools, backup ----

    [Fact]
    public void The_advanced_part_is_read_only_and_says_why()
    {
        using var t = new Pc().Open();
        Assert.Equal(("Documents", "C:", "Windows keeps this one"), (t[S + "saveLocations.documents"].Label, t[S + "saveLocations.documents"].Value.Text, t[S + "saveLocations.documents"].Reason));
        Assert.Equal("—", t[S + "saveLocations.music"].Value.Text);
        Assert.Equal(("Read only", "Changing partitions can lose files"), (t[S + "disks"].Value.Text, t[S + "disks"].Reason));
        Assert.Equal(("No storage pools", "Pools are made in Windows"), (t[S + "spaces"].Value.Text, t[S + "spaces"].Reason));
        Assert.Equal(("File History is not set up · OneDrive signed in", "File History is set up in Windows"), (t[S + "backup"].Value.Text, t[S + "backup"].Reason));
    }

    [Fact]
    public void Disks_are_listed_with_their_volumes()
    {
        using var t = new Pc().Open();
        const string list = S + "disks.list";
        Assert.Equal(new[] { "disk0", "disk0p1", "disk0p2", "disk0p3", "disk1" }, t[list].Items.Select(i => i.Item.Key));
        Assert.Equal(("Made-up NVMe", "256 GB", "Disk 0 · NVMe · SSD · GPT · Healthy · Windows starts from it", null),
            (t.ItemOf(list, "disk0").Item.Label, t.ItemOf(list, "disk0").Item.Value, t.ItemOf(list, "disk0").Item.Help, t.ItemOf(list, "disk0").Reason));
        Assert.Equal(("EFI system", "100 MB", "No file system"), (t.ItemOf(list, "disk0p1").Item.Label, t.ItemOf(list, "disk0p1").Item.Value, t.ItemOf(list, "disk0p1").Item.Help));
        Assert.Equal(("Local Disk (C:)", "Basic · NTFS · 20.0 GB free · Healthy"), (t.ItemOf(list, "disk0p2").Item.Label, t.ItemOf(list, "disk0p2").Item.Help));
        Assert.Equal(("Disk 1", "Windows reports this disk as: Warning"), (t.ItemOf(list, "disk1").Item.Label, t.ItemOf(list, "disk1").Reason));
    }

    [Fact]
    public void Disks_or_pools_that_cannot_be_read_say_why()
    {
        var pc = new Pc();
        pc.Advanced["disks"] = new JsonArray();
        pc.Advanced["disksReason"] = "the disk service is stopped";
        pc.Advanced["poolsReason"] = "the pool service is stopped";
        using var t = pc.Open();
        Assert.Equal("Windows reported no disks", t[S + "disks.list"].Empty);
        Assert.Equal("the disk service is stopped", t[S + "disks"].Info, ignoreCase: true);
        Assert.Equal(("Not known", "the pool service is stopped"), (t[S + "spaces"].Value.Text, t[S + "spaces"].Reason!.ToLowerInvariant()));
        pc = new Pc();
        pc.Advanced["pools"] = new JsonArray(new JsonObject { ["name"] = "Made-up pool" });
        using var u = pc.Open();
        Assert.Equal("1 pool", u[S + "spaces"].Value.Text);
    }

    // ---- the whole page ----

    [Fact]
    public void Every_read_that_fails_says_why_where_it_is_missed()
    {
        var pc = new Pc();
        foreach (var v in new[] { "sysstorage.get", "sysstorage.temp", "sysstorage.advanced" }) pc.Road.Answer(v, """{"ok":false,"reason":"the made-up service is off"}""");
        using var t = pc.Open();
        Assert.Equal("The drives could not be read: the made-up service is off", t[S + "drives.list"].Label);
        Assert.Equal("Not known", t[S + "scan.progress"].Value.Text);
        foreach (var k in new[] { "temp", "downloads" }) Assert.Equal((true, "The temporary files could not be read: the made-up service is off"), (t[$"{Temp}.{k}"].Disabled, t[$"{Temp}.{k}"].Reason));
        Assert.Equal((true, "The temporary files could not be read: the made-up service is off"), (t[Review].Disabled, t[Review].Reason));
        Assert.Equal((true, "Storage Sense could not be read: the made-up service is off"), (t[Sense].Disabled, t[Sense].Reason));
        foreach (var id in new[] { "disks", "disks.list", "spaces", "backup" }) Assert.Equal("Advanced storage settings could not be read: the made-up service is off", t[S + id].Reason);
        Assert.Equal(("Not known", "Advanced storage settings could not be read: the made-up service is off"), (t[S + "saveLocations"].Value.Text, t[S + "saveLocations.list"].Label));
        Assert.True(t[Confirm].Disabled);
        Assert.Empty(t.Logged);
    }

    [Fact]
    public void Search_finds_every_place_of_the_page()
    {
        var p = StoragePage.Page;
        Assert.Equal(("storage", "Storage", 50d), (p.Id, p.Title, p.Order));
        Assert.Equal(new[]
        {
            "backup", "category.apps", "category.system", "disks", "drives", "recommend", "saveLocations", "scan", "sense", "sense.cadence", "sense.cloud", "sense.downloads", "sense.recycle", "sense.temp",
            "spaces", "temp", "temp.deliveryOptimization", "temp.downloads", "temp.recycleBin", "temp.review", "temp.thumbnails", "temp.windowsUpdate",
        }, p.Rows.Where(r => r.Keywords != null).Select(r => r.Id[S.Length..]).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "ms-settings:disksandvolumes", "ms-settings:savelocations", "ms-settings:storagepolicies", "ms-settings:storagerecommendations", "ms-settings:storagesense" },
            p.Rows.SelectMany(r => r.Uris).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_cards_are_in_order()
    {
        using var t = new Pc().Open();
        Assert.Equal(new[] { "Drives", "Storage use", "Temporary files", "Storage Sense", "Locally available cloud content", "Cleanup recommendations", "Where new content is saved", "Advanced storage settings" },
            t.Page.View.Cards.Select(c => c.Title).OfType<string>());
        Assert.Equal(("Storage", "apps", "Drives, what uses space, temporary files, Storage Sense"), (StoragePage.Page.Title, StoragePage.Page.Icon, StoragePage.Page.Help));
    }

    [Fact]
    public void A_test_run_names_the_storage_sense_value_and_springs_back()
    {
        var pc = new Pc();
        pc.Road.Test = true;
        pc.Road.Answer("sysstorage.senseSet", """{"ok":true,"dryRun":true,"reason":"test run: nothing was changed (would write: HKCU\\...\\2048 = 7)"}""");
        using var t = pc.Open();
        var was = t[Sense + ".cadence"].Value;
        t.Page.Change(Sense + ".cadence", 7);
        Assert.Equal(was, t[Sense + ".cadence"].Value);
        Assert.Contains("(would write: HKCU\\...\\2048 = 7)", t[Sense + ".cadence"].Info);
    }
}
