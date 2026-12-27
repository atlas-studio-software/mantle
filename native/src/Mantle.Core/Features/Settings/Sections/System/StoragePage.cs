using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Storage (ui/settings/sections/system.js renderStorage); everything is sidecar/SysStorage.cs. Files are
/// only ever removed in three steps: tick, review (the sidecar measures and makes a plan), confirm that one plan. The plan is
/// dropped as soon as a tick changes, so what is confirmed is always what is on screen.</summary>
[PageOf("system")]
public static class StoragePage
{
    const string NoSize = "—";
    const string Temp = "system.storage.temp", Scan = "system.storage.scan", Sense = "system.storage.sense", Files = "system.storage.recommend.files";
    // values the page keeps that are no row's
    const string Plan = Temp + "#plan", Cleaning = Temp + "#cleaning", Last = Scan + "#last", Stopping = Scan + "#stopping";
    const string Does = "delete the Windows system files you chose to clean up";
    const string TheTemp = "The temporary files", TheSense = "Storage Sense", Advanced = "Advanced storage settings", NotSaid = "Windows did not report this setting";
    const string NoneYet = "Nothing is deleted until you review a plan and confirm it here", Changed = "The ticks changed: review the cleanup again";

    static readonly (string Key, string Label)[] Categories =
    [
        ("apps", "Installed apps"), ("documents", "Documents"), ("pictures", "Pictures"), ("videos", "Videos"), ("music", "Music"),
        ("temp", "Temporary files"), ("system", "System & reserved"), ("otherUsers", "Other people"), ("other", "Other"),
    ];
    static readonly (string Key, string Label, string? Words, string? Search)[] Kinds =
    [
        ("temp", "Temporary files", null, null),
        ("thumbnails", "Thumbnails", "thumbnail cache thumbcache previews", null),
        ("systemTemp", "Windows temporary files", null, null),
        ("deliveryOptimization", "Delivery Optimization files", "delivery optimization cache update sharing", null),
        ("windowsUpdate", "Windows Update cleanup", "windows update cleanup old updates softwaredistribution", null),
        ("recycleBin", "Recycle Bin", "recycle bin empty trash deleted files", "Empty the Recycle Bin"),
        ("downloads", "Downloads", "downloads folder delete old downloads", "Clean up Downloads"),
    ];

    public static PageDef Page => new("storage", "Storage")
    {
        Order = 50, Icon = "apps", Help = "Drives, what uses space, temporary files, Storage Sense",
        Reads =
        [
            Read.Verb("storage", "sysstorage.get", 10000) with { Every = TimeSpan.FromSeconds(15) },
            Read.Verb("temp", "sysstorage.temp", 90000),
            Read.Verb("advanced", "sysstorage.advanced", 20000),
            Read.Verb("recommend", "sysstorage.recommend", 5000) with { When = r => !Running(r) && Finished(r).Result != null },
            Read.Push("scan", "sysstorage", Scanned),
            Read.Push("clean", "sysstorage", (old, now) => now.Text("what") == "cleanProgress" ? now : old),
            // for the cards whose words depend on what was done on the page, not on an answer
            new("page", _ => Task.FromResult(Reading.Good(JsonDocument.Parse("{}").RootElement))),
        ],
        Groups =
        [
            new("Drives",
                new StatusRow("system.storage.drives", "Drives")
                {
                    // no From: when it cannot be read, the place under it says why
                    Help = "Used and free space", Show = r => Counted(r["storage"], "drives", "drive"),
                    Keywords = "disk space free space used drive capacity c: full storage used on other drives",
                }),
            GroupDef.Live("system.storage.drives.list", "storage", Drives, "The drives"),
            new("Storage use",
                [
                    new ButtonRow(Scan, "Storage use")
                    {
                        Help = "Sorts what is on the Windows drive into categories. It only reads: nothing is moved or deleted", Text = "Scan",
                        Show = r => Running(r) ? new Look { Text = "Stop", Info = r.ValueOf(Stopping).On ? "Stopping the scan…" : null }
                            : new Look { Text = State(r) is null or "none" && Finished(r).Result == null ? "Scan" : "Scan again" },
                        Write = new(StartOrStop) { Clears = ["scan"], Reads = ["storage"] },
                        Keywords = "what is using space categories apps documents pictures videos music system reserved scan analyse",
                    },
                    new StatusRow(Scan + ".progress", "Scan") { Show = Progress },
                    .. Categories.Select(Category),
                ]),
            new("Temporary files",
                [
                    new StatusRow(Temp, "Temporary files")
                    {
                        Help = "Tick, review the plan, then confirm", SearchLabel = "Temporary files", Keywords = "temp files delete cleanup disk cleanup free up space now",
                        Show = r => new Look { Value = r["temp"].IsWaiting ? "Measuring…" : r["temp"].Ok ? "Measured" : "Not known", Tone = Tone.Info },
                    },
                    .. Kinds.Select(Kind),
                    new ButtonRow(Temp + ".review", "Review cleanup")
                    {
                        // no From: a review must not measure everything a second time
                        Help = "Measures exactly what would be removed. Nothing is deleted yet", Text = "Review",
                        Show = r => r["temp"] is { Ok: false } t ? t.IsWaiting ? new Look { Disabled = true } : Look.Off(Unread(TheTemp, t))
                            : r.ValueOf(Cleaning).On ? Look.Off("Wait until the cleanup is finished") : new Look(),
                        Write = new(Review), Keywords = "clean up now remove files plan confirm",
                    },
                ]),
            GroupDef.Live(Temp + ".plan", "page", r => [Planned(r)], "The plan"),
            new("Storage Sense",
                new ToggleRow(Sense, "Storage Sense")
                {
                    From = "storage", ReadLead = TheSense, Help = "Frees up space on its own: temporary files, and old Recycle Bin and Downloads files if you choose",
                    Show = r => Setting(r, "on", s => new Look { Info = s.Text("note") }), Write = Set("on"),
                    Keywords = "cleanup free space temp files automatic", Uris = ["ms-settings:storagesense"],
                },
                new ToggleRow(Sense + ".temp", "Clean up temporary system and app files")
                {
                    From = "storage", ReadLead = TheSense, Help = "Keeps Windows running smoothly", Show = r => Setting(r, "temp", _ => new Look { Info = Off(r) }), Write = Set("temp"),
                    Keywords = "storage sense temporary files automatic",
                },
                new ChoiceRow(Sense + ".cadence", "Run Storage Sense")
                {
                    From = "storage", ReadLead = TheSense, Style = ChoiceStyle.Dropdown, Write = Set("cadence"),
                    Show = r => Setting(r, "cadence", s => new Look
                    {
                        Info = Off(r),
                        Options = Known(s, "Custom: every {0} days", new(1, "Every day"), new(7, "Every week"), new(30, "Every month"), new(0, "When free disk space is low")),
                    }),
                    Keywords = "storage sense schedule every day week month low disk space configure", Uris = ["ms-settings:storagepolicies"],
                },
                new ChoiceRow(Sense + ".recycle", "Delete files in my Recycle Bin if they have been there for over")
                {
                    From = "storage", ReadLead = TheSense, Style = ChoiceStyle.Dropdown, Write = Set("recycleDays"),
                    Show = r => Setting(r, "recycleDays", s => new Look { Info = s.Text("note") ?? Off(r), Options = Ages(s, "Never") }),
                    Keywords = "recycle bin delete after days storage sense", SearchLabel = "Recycle Bin cleanup schedule",
                },
                new ChoiceRow(Sense + ".downloads", "Delete files in my Downloads folder if they have not been opened for more than")
                {
                    From = "storage", ReadLead = TheSense, Style = ChoiceStyle.Dropdown, Write = Set("downloadsDays"),
                    Show = r => Setting(r, "downloadsDays", s => new Look { Info = Off(r), Options = Ages(s, "Never (default)") }),
                    Keywords = "downloads delete after days not opened storage sense", SearchLabel = "Downloads cleanup schedule",
                }),
            new("Locally available cloud content",
                new StatusRow(Sense + ".cloud", "Locally available cloud content")
                {
                    Help = "OneDrive files that go back online-only", Show = r => Counted(r["storage"], "sense.cloud", "account"),
                    Keywords = "onedrive online only files on demand free up space cloud",
                }),
            GroupDef.Live(Sense + ".cloud.accounts", "storage", Cloud, TheSense),
            new("Cleanup recommendations",
                new StatusRow("system.storage.recommend", "Large or unused files")
                {
                    Show = _ => new Look
                    {
                        Value = "Read only", Tone = Tone.Info,
                        Reason = "Read only here: Mantle lists your large and unused files so you can decide; it never deletes your own files from this list",
                    },
                    Keywords = "large files unused files big files recommendations", SearchLabel = "Cleanup recommendations", Uris = ["ms-settings:storagerecommendations"],
                }),
            GroupDef.Live(Files, "page", r => [new(null, Recommended(r))], "The recommendations"),
            new("Where new content is saved",
                new StatusRow("system.storage.saveLocations", "Where new content is saved")
                {
                    Show = r => Counted(r["advanced"], "saveLocations", "kind"),
                    Keywords = "save location new apps documents music photos videos default drive", Uris = ["ms-settings:savelocations"],
                }),
            GroupDef.Live("system.storage.saveLocations.list", "advanced",
                r => r["advanced"].List("saveLocations") is { Count: > 0 } l ? [new(null, l.Select(Saved).ToArray())] : [], Advanced),
            new("Advanced storage settings",
                new StatusRow("system.storage.disks", "Disks & volumes")
                {
                    From = "advanced", ReadLead = Advanced,
                    Show = r => new Look { Value = "Read only", Tone = Tone.Info, Reason = r["advanced"].Text("disksWhy"), Info = r["advanced"].Text("disksReason") },
                    Keywords = "disk management partitions volumes format drive letter ssd nvme health", Uris = ["ms-settings:disksandvolumes"],
                },
                new ListRow("system.storage.disks.list", "Disks")
                {
                    From = "advanced", ReadLead = Advanced, Empty = "Windows reported no disks",
                    Show = r => new Look { Items = r["advanced"].List("disks").SelectMany(Disk).ToArray() },
                },
                new StatusRow("system.storage.spaces", "Storage Spaces")
                {
                    From = "advanced", ReadLead = Advanced,
                    Show = r => r["advanced"] is var a && a.List("pools").Count is var n && a.Text("poolsReason") is var bad
                        ? new Look { Value = n > 0 ? Say.Plural(n, "pool") : bad != null ? "Not known" : "No storage pools", Reason = bad ?? a.Text("poolsWhy") } : null,
                    Keywords = "storage spaces pool mirror parity raid",
                },
                new StatusRow("system.storage.backup", "Backup options")
                {
                    From = "advanced", ReadLead = Advanced,
                    Show = r => r["advanced"].At("backup") is var b ? new Look
                    {
                        Value = $"File History {(b.Yes("fileHistory") ? "is set up" : "is not set up")} · OneDrive {(b.Yes("oneDrive") ? "signed in" : "not signed in")}", Reason = b.Text("why"),
                    } : null,
                    Keywords = "backup file history onedrive backup",
                }),
        ],
    };

    // ---- words ----

    static string N(double? n) => (n ?? 0).ToString("N0", CultureInfo.InvariantCulture);
    static string Some(double? n, string one) => N(n) + " " + (n == 1 ? one : one + "s");
    static string Unread(string lead, Reading r) => $"{lead} could not be read: {r.Reason}";
    static string? When(string? iso, string format)
        => DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at) ? at.ToLocalTime().ToString(format, CultureInfo.InvariantCulture) : null;
    static string Joined(params string?[] parts) => string.Join(" · ", parts.Where(x => !string.IsNullOrEmpty(x)));
    static Look Counted(Reading r, string path, string one)
        => new() { Value = r.IsWaiting ? "Reading…" : r.Ok ? Say.Plural(r.List(path).Count, one) : "Not known", Tone = Tone.Info };

    // ---- drives ----

    static IEnumerable<GroupDef> Drives(Readings r)
    {
        var all = r["storage"].List("drives").Where(d => d.Text("drive") is { Length: > 0 }).ToArray();
        yield return new(null, all.Length == 0 ? [new NoteRow("system.storage.drives.none", "Windows reported no local drives")] : all.Select(Drive).ToArray());
    }

    static RowDef Drive(Reading d)
    {
        string at = d.Text("drive")!, name = d.Text("label") is { Length: > 0 } l ? l : d.Text("type") == "removable" ? "USB drive" : "Local Disk";
        bool ready = d.Yes("ready"), low = ready && d.Num("total") is > 0 and { } total && d.Num("free") / total < 0.1;
        return new StatusRow("system.storage.drive." + char.ToLowerInvariant(at[0]), $"{name} ({at})")
        {
            Icon = "apps",
            Help = !ready ? "Not ready" : Joined($"{Say.Bytes(d.Num("used"))} used of {Say.Bytes(d.Num("total"))}", d.Text("format"), d.Yes("system") ? "Windows is on this drive" : null),
            Show = _ => new Look
            {
                Value = ready ? Say.Bytes(d.Num("free")) + " free" : NoSize, Tone = !ready || low ? Tone.Warn : Tone.Ok,
                Reason = low ? "Less than 10% is free: Windows may slow down. Temporary files below can free some" : d.Text("reason"),
                Data = ready ? UsedBar.Of(d.Num("used"), d.Num("total"), low) : null,
            },
        };
    }

    // ---- the category scan: the sidecar counts on its own and tells how far it is ----
    // What was pushed is newer than what was read. A press empties the pushes and reads again, so a scan whose end was
    // never told (the sidecar was started again) cannot look as if it still runs.

    static Reading Scanned(Reading old, Reading now)
    {
        if (now.Text("what") is not ("progress" or "done" or "cancelled" or "failed")) return old;
        var o = JsonNode.Parse(now.Body.GetRawText())!.AsObject();
        if (now.Text("what") == "done") o["result"] = JsonNode.Parse(now.Body.GetRawText());
        else if (old.Has("result")) o["result"] = JsonNode.Parse(old.At("result").Body.GetRawText());
        return Made(o);
    }

    static Reading Made(JsonObject o)
    {
        using var doc = JsonDocument.Parse(o.ToJsonString());
        return Reading.Good(doc.RootElement);
    }

    static string? State(Readings r) => r["scan"].Text("what") is { } w ? w == "progress" ? "running" : w : r["storage"].Text("scan.state");
    static bool Running(Readings r) => State(r) == "running";
    static Reading ScanOf(Readings r) => r["scan"].IsWaiting ? r["storage"].At("scan") : r["scan"];

    /// The last scan that got to its end, and when. A new one makes the sidecar forget it, so the page keeps it.
    static (Reading? Result, string? At) Finished(Readings r)
    {
        var read = r["storage"].At("scan");
        if (r["scan"].Has("result")) return (r["scan"].At("result"), read.Has("scan") && read.Text("scan") == r["scan"].Text("result.scan") ? read.Text("at") : null);
        if (read.Has("result")) return (read.At("result"), read.Text("at"));
        return Kept(r, Last) is { } k ? (k.At("result"), k.Text("at")) : (null, null);
    }

    static Reading? Kept(Readings r, string key)
    {
        if (r.ValueOf(key).Text is not { } json) return null;
        using var doc = JsonDocument.Parse(json);
        return Reading.Good(doc.RootElement);
    }

    static async Task<Answer> StartOrStop(PageRun p, Val _)
    {
        var r = p.Readings;
        if (Running(r))
        {
            r.SetValue(Stopping, true);
            var x = await p.Road.VerbAsync("sysstorage.scanStop", null, 3000).ConfigureAwait(true);
            if (!x.Ok) r.SetValue(Stopping, default);
            return AskedStep.Took(x);
        }
        r.SetValue(Stopping, default);
        if (Finished(r) is { Result: { } done } last) r.SetValue(Last, new JsonObject { ["result"] = JsonNode.Parse(done.Body.GetRawText()), ["at"] = last.At }.ToJsonString());
        return AskedStep.Took(await p.Road.VerbAsync("sysstorage.scan", new JsonObject(), 10000).ConfigureAwait(true));
    }

    static Look Progress(Readings r)
    {
        var s = ScanOf(r);
        switch (State(r))
        {
            case "running":
                double of = s.Num("total") ?? 0, step = Math.Min((s.Num("done") ?? 0) + 1, Math.Max(1, of));
                string key = s.Text("category") ?? "apps", what = Categories.FirstOrDefault(c => c.Key == key).Label ?? key;
                return new() { Value = $"Scanning {what.ToLowerInvariant()}… step {N(step)} of {(of > 0 ? N(of) : "?")}, {Say.Bytes(s.Num("bytes") ?? 0)} counted", Tone = Tone.Info };
            case "cancelled": return new() { Value = "Scan stopped: the categories show the last finished scan, if any", Tone = Tone.Info };
            case "failed": return new() { Value = "Scan failed", Tone = Tone.Warn, Reason = s.Text("reason") ?? "the scan stopped without a reason" };
        }
        if (Finished(r) is { Result: { } x } last)
            return new()
            {
                Value = $"{x.Text("drive")} scanned{(When(last.At, "d MMM yyyy, HH:mm") is { } at ? " " + at : "")}: {Say.Bytes(x.Num("used"))} used of {Say.Bytes(x.Num("total"))}", Tone = Tone.Ok,
            };
        return new() { Value = r["storage"].IsWaiting ? "Reading…" : r["storage"].Ok ? "Not scanned yet" : "Not known", Tone = Tone.Info };
    }

    static RowDef Category((string Key, string Label) c) => new StatusRow("system.storage.category." + c.Key, c.Label)
    {
        Show = r =>
        {
            var x = Finished(r).Result;
            return x?.List("categories").FirstOrDefault(y => y.Text("key") == c.Key) is { } y
                ? new Look { Value = Say.Bytes(y.Num("bytes")), Help = y.Text("note"), Reason = y.Text("reason"), Data = UsedBar.Of(y.Num("bytes"), x.Num("used")) }
                : new Look { Value = NoSize };
        },
        Keywords = c.Key switch { "system" => "system files page file hibernation reserved storage windows folder", "apps" => "apps size program files space used by apps", _ => null },
        SearchLabel = c.Key == "apps" ? "Installed apps (storage)" : null,
    };

    // ---- temporary files: tick, review, confirm ----

    static bool Items(string kind) => kind is "downloads" or "recycleBin";
    static string Amount(Reading x) => x.Text("kind") is var k && Items(k!) ? Some(x.Num(k == "downloads" ? "entries" : "files"), "item") : Some(x.Num("files"), "file");
    static string Label(Reading x) => Kinds.FirstOrDefault(k => k.Key == x.Text("kind")).Label ?? x.Text("label") ?? x.Text("kind") ?? "";
    static Reading? Found(Readings r, string kind) => r["temp"].List("kinds").FirstOrDefault(x => x.Text("kind") == kind);
    /// What cannot be measured cannot be reviewed, except Windows' own files: only an administrator can see those.
    static bool Usable(Reading x) => x.Yes("measured") || x.Yes("admin");
    static string[] Ticked(Readings r)
        => Kinds.Where(k => r.ValueOf($"{Temp}.{k.Key}").On && Found(r, k.Key) is { } x && Usable(x)).Select(k => k.Key).ToArray();

    static RowDef Kind((string Key, string Label, string? Words, string? Search) k) => new ToggleRow($"{Temp}.{k.Key}", k.Label)
    {
        Start = k.Key is "temp" or "thumbnails", Keywords = k.Words, SearchLabel = k.Search,
        // no From: a tick changes nothing in Windows, so nothing is measured again after it
        Show = r =>
        {
            var t = r["temp"];
            if (t.IsWaiting) return new Look { Disabled = true, Help = "Measuring…" };
            if (!t.Ok) return Look.Off(Unread(TheTemp, t));
            if (Found(r, k.Key) is not { } x) return Look.Off("Windows did not report this kind");
            bool seen = x.Yes("measured");
            string size = !seen ? "size not known yet" : x.Text("via") == "service" ? Say.Bytes(x.Num("bytes")) + ", as the Delivery Optimization service reports it" : $"{Say.Bytes(x.Num("bytes"))} in {Amount(x)}";
            if (seen && x.Num("allBytes") > x.Num("bytes")) size += $" ({Say.Bytes(x.Num("allBytes"))} is there; the rest is newer)";
            return new Look
            {
                Help = $"{x.Text("rule")}. {size}", Disabled = !Usable(x), Reason = Usable(x) ? null : x.Text("reason") ?? "Windows did not say how much there is",
                Info = x.Yes("yours") ? "Your own files: never ticked for you" : Usable(x) ? x.Text("reason") : null,
            };
        },
        Write = new((p, v) => { Drop(p.Readings); return Task.FromResult(Answer.Now(v)); }) { Admin = k.Key is "systemTemp" or "deliveryOptimization" or "windowsUpdate" ? Does : null },
    };

    /// A plan is about the ticks it was made from.
    static void Drop(Readings r)
    {
        var state = Kept(r, Plan)?.Text("state");
        r.SetValue(Plan, state is "plan" or "changed" ? """{"state":"changed"}""" : default(Val));
    }

    static async Task<Answer> Review(PageRun p, Val _)
    {
        var r = p.Readings;
        var asked = Ticked(r);
        if (asked.Length == 0) return Answer.No("Tick at least one kind of file to clean up");
        r.SetValue(Plan, default);
        var x = await p.Road.VerbAsync("sysstorage.plan", new JsonObject { ["kinds"] = new JsonArray(asked.Select(k => (JsonNode)k).ToArray()) }, 90000).ConfigureAwait(true);
        if (!x.Ok) return AskedStep.Took(x);
        if (x.Text("plan") is not { Length: > 0 }) return Answer.No("No plan came back, so there is nothing to confirm");
        if (!asked.SequenceEqual(Ticked(r)))
        {
            r.SetValue(Plan, """{"state":"changed"}""");
            return Answer.No(Changed);
        }
        r.SetValue(Plan, new JsonObject { ["state"] = "plan", ["plan"] = JsonNode.Parse(x.Body.GetRawText()) }.ToJsonString());
        return Answer.Done;
    }

    static string Total(Reading plan) => Some(plan.Num("totalFiles"), "file") + (plan.Yes("uncounted") ? " and the Delivery Optimization files" : "");

    static GroupDef Planned(Readings r)
    {
        var kept = Kept(r, Plan);
        var plan = kept?.Text("state") == "plan" ? kept.At("plan") : null;
        var rows = plan?.List("items").Select(Item).ToArray()
            ?? kept?.List("done").Select(Removed).ToArray() ?? [];
        bool cleaning = r.ValueOf(Cleaning).On;
        var far = r["clean"];
        string? info = cleaning ? far.Ok ? $"Removing… {Some(far.Num("removed"), "file")}, {Say.Bytes(far.Num("freed") ?? 0)} so far" : "Removing…"
            : plan == null ? NoneYet
            : (plan.Yes("needsAdmin") ? Words.AskAdmin + Does + ".\n" : "")
                + $"Plan ready: {Total(plan)}, {Say.Bytes(plan.Num("totalBytes"))}. Only the files in this plan are removed, and only if they have not changed since it was made";
        return new(null,
            new ListRow(Temp + ".plan", "What will be removed")
            {
                Empty = kept?.Text("state") switch { "changed" => Changed, "done" => "Done", "plan" => "There is nothing to remove", _ => "No plan yet: tick what to clean up, then Review" },
                Show = _ => new Look { Label = kept?.Text("state") == "done" ? "What was removed" : "What will be removed", Items = rows },
            },
            new ButtonRow(Temp + ".confirm", "Remove the files in the plan")
            {
                Text = "Confirm cleanup", Tone = Tone.Info,
                Show = _ => new Look { Disabled = plan == null, Info = info, Label = plan == null ? null : $"Remove {Total(plan)} ({Say.Bytes(plan.Num("totalBytes"))})" },
                Write = new(Clean) { Reads = ["temp", "storage"], Clears = ["clean"] },
            });
    }

    static ListItem Item(Reading x)
    {
        string kind = x.Text("kind") ?? "";
        bool seen = x.Yes("measured");
        return new(kind, Label(x))
        {
            Value = seen ? Say.Bytes(x.Num("bytes")) : "Size unknown",
            Help = Joined(x.Text("rule"), !seen ? null : x.Text("via") == "service" ? "size from the Delivery Optimization service" : Amount(x), x.Yes("admin") ? "needs administrator permission" : null),
            Reason = kind == "downloads" ? "Your own files: everything in Downloads moves to the Recycle Bin"
                : kind == "recycleBin" ? "Your own files: the Recycle Bin is emptied for good" : seen ? null : x.Text("reason"),
        };
    }

    static ListItem Removed(Reading x) => new(x.Text("kind") ?? "", Label(x))
    {
        Value = Say.Bytes(x.Num("freed") ?? 0) + " freed",
        Help = Joined(N(x.Num("removed")) + " removed", x.Num("changed") > 0 ? N(x.Num("changed")) + " changed since the plan, left" : null),
        Reason = x.Text("reason") ?? (x.Num("refused") > 0 ? $"{N(x.Num("refused"))} refused: {x.Text("refusedWhy") ?? "Windows gave no reason"}" : null),
    };

    static async Task<Answer> Clean(PageRun p, Val v)
    {
        var r = p.Readings;
        if (Kept(r, Plan) is not { } kept || kept.Text("state") != "plan" || kept.Text("plan.plan") is not { } token) return Answer.No("Review the cleanup first: there is no plan to confirm");
        r.SetValue(Cleaning, true);
        try
        {
            var x = await p.Road.ChangeAsync("sysstorage.cleanup", new JsonObject { ["plan"] = token, ["confirm"] = true }, 600000).ConfigureAwait(true);
            // refused or a test run: nothing was removed, and the plan can still be confirmed
            if (AskedStep.Took(x) is { } a && (!a.Ok || a.DryRun)) return a;
            // from here the plan is used up, whatever Windows says next
            var done = x.List("kinds").ToList();
            Keep(r, done);
            string note = $"Removed {Some(x.Num("removed"), "file")} and freed {Say.Bytes(x.Num("freed") ?? 0)}"
                + (x.Num("skipped") > 0 ? $"; {N(x.Num("skipped"))} in use were left" : "") + (x.Num("changed") > 0 ? $"; {N(x.Num("changed"))} changed since the plan were left" : "");
            if (x.Has("admin"))
            {
                var (words, more) = await AsAdmin(p, v, x.At("admin")).ConfigureAwait(true);
                note += "; " + words;
                done.AddRange(more);
                Keep(r, done);
            }
            return new Answer(true) { Note = note };
        }
        finally { r.SetValue(Cleaning, default); }
    }

    static void Keep(Readings r, IEnumerable<Reading> done)
        => r.SetValue(Plan, new JsonObject { ["state"] = "done", ["done"] = new JsonArray(done.Select(x => JsonNode.Parse(x.Body.GetRawText())).ToArray()) }.ToJsonString());

    /// Windows' own files: the one named action, with what the sidecar made of the plan. Any other name is not asked for.
    static async Task<(string Words, IReadOnlyList<Reading> Kinds)> AsAdmin(PageRun p, Val v, Reading admin)
    {
        const string not = "the Windows system files were not cleaned up: ";
        if (admin.Text("elevate") != "sysstorage.cleanSystem" || JsonNode.Parse(admin.At("args").Has("") ? admin.At("args").Body.GetRawText() : "{}") is not JsonObject args) return (not + "Mantle does not know the step that was asked for", []);
        Reading? said = null;
        var a = await Write.Elevated("sysstorage.cleanSystem", Does, _ => args, x => { said = x; return default; }).Run(p, v).ConfigureAwait(true);
        return a.Cancelled ? ("you said no to the administrator prompt, so Windows' own files were left", [])
            : a.Ok && !a.DryRun ? (a.Note ?? "the Windows system files were cleaned up", said?.List("kinds") ?? [])
            : (not + (a.Reason ?? "no answer"), []);
    }

    // ---- Storage Sense ----

    static Look Setting(Readings r, string key, Func<Reading, Look> more)
    {
        if (!r["storage"].Has("sense." + key)) return Look.Off(NotSaid);
        var s = r["storage"].At("sense." + key);
        bool may = s.Yes("writable");
        return more(s) with { Value = s.Value("value"), Disabled = !may, Reason = may ? null : s.Text("why") ?? "Windows does not let this be changed" };
    }
    static string? Off(Readings r) => r["storage"].No("sense.on.value") ? "Storage Sense is off, so this waits until it is turned on" : null;
    static Write Set(string key) => Write.Verb("sysstorage.senseSet", v => new JsonObject { ["key"] = key, ["value"] = v.Node }, x => x.Value("value"));

    /// The choices Windows offers, with the value it has now first when that is none of them.
    static Option[] Known(Reading s, string custom, params Option[] all)
        => s.Num("value") is { } now && all.All(o => o.Value != now) ? [new(now, string.Format(CultureInfo.InvariantCulture, custom, now)), .. all] : all;
    static Option[] Ages(Reading s, string never) => Known(s, "Custom: {0} days", new(0, never), new(1, "1 day"), new(14, "14 days"), new(30, "30 days"), new(60, "60 days"));

    static IEnumerable<GroupDef> Cloud(Readings r)
    {
        var s = r["storage"].At("sense");
        var all = s.List("cloud");
        yield return new(null, all.Count == 0
            ? [new StatusRow(Sense + ".cloud.none", "Cloud content") { Show = _ => new Look { Value = "Nothing to free", Tone = Tone.Info, Reason = s.Text("cloudWhy") } }]
            : all.Select((a, i) => (RowDef)new ChoiceRow($"{Sense}.cloud.{i}", a.Text("label") ?? "OneDrive")
            {
                From = "storage", ReadLead = TheSense, Style = ChoiceStyle.Dropdown, Help = "Content you have not opened for this long becomes online-only (it stays in OneDrive)",
                Show = _ => new Look
                {
                    Value = a.Value("value"), Options = Ages(a, "Never"), Info = s.Text("cloudNote"),
                    Disabled = !a.Yes("writable"), Reason = a.Yes("writable") ? null : a.Text("why") ?? "Windows does not let this be changed",
                },
                Write = Write.Verb("sysstorage.senseSet", v => new JsonObject { ["key"] = "cloudDays", ["account"] = a.Text("account"), ["value"] = v.Node }, x => x.Value("value")),
            }).ToArray());
    }

    // ---- recommendations and the advanced settings: read only ----

    static ListRow Recommended(Readings r)
    {
        var list = new ListRow(Files, "Files") { Empty = Running(r) ? "The list is made when the scan ends" : "Scan the drive to find large or unused files" };
        if (Running(r) || Finished(r).Result == null) return list with { Show = _ => new Look { Items = [] } };
        var found = r["recommend"];
        return list with
        {
            From = "recommend", ReadLead = "The recommendations", Empty = found.Text("reason") ?? "Nothing to recommend",
            Show = _ => new Look
            {
                Items = found.List("files").Select((f, i) => new ListItem("f" + i, f.Text("name") ?? "")
                {
                    Mono = true, Value = Say.Bytes(f.Num("bytes")),
                    Help = Joined(f.Text("why") == "large" ? "Large" : "Not changed for over a year", f.Text("folder"), When(f.Text("modified"), "d MMM yyyy") is { } at ? "changed " + at : null),
                }).ToArray(),
            },
        };
    }

    static RowDef Saved(Reading x) => new StatusRow("system.storage.saveLocations." + x.Text("kind"), x.Text("label") ?? "")
        { Show = _ => new Look { Value = x.Text("drive") ?? NoSize, Reason = x.Text("why") } };

    static IEnumerable<ListItem> Disk(Reading d)
    {
        string n = N(d.Num("number")), health = d.Text("health") ?? "";
        yield return new("disk" + n, d.Text("name") is { Length: > 0 } name ? name : "Disk " + n)
        {
            Value = Say.Bytes(d.Num("bytes")), Reason = health is "" or "Healthy" ? null : "Windows reports this disk as: " + health,
            Help = Joined("Disk " + n, d.Text("bus"), d.Text("media"), d.Text("style"), health, d.Yes("boot") ? "Windows starts from it" : null),
        };
        foreach (var p in d.List("partitions"))
        {
            string? letter = p.Text("letter") is { Length: > 0 } l ? l : null, kind = p.Text("kind");
            yield return new($"disk{n}p{N(p.Num("number"))}", letter == null ? kind ?? "Partition" : $"{(p.Text("label") is { Length: > 0 } own ? own : "Local Disk")} ({letter})")
            {
                Value = Say.Bytes(p.Num("bytes")),
                Help = Joined(letter == null ? null : kind, p.Text("fs"), p.Num("free") is { } free ? Say.Bytes(free) + " free" : null, p.Text("health")) is { Length: > 0 } h ? h : "No file system",
            };
        }
    }
}
