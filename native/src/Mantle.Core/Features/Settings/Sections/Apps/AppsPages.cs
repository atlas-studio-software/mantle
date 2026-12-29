using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Player;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Apps > Advanced app settings (applist.js renderAdvanced).</summary>
[PageOf("applist")]
public static class AdvancedAppsPage
{
    const string P = "apps.advanced.", Lead = "The advanced app settings";

    public static PageDef Page => new("advanced", "Advanced app settings")
    {
        Order = 20, Icon = "gear", Help = "Where to get apps, share across devices, archive apps, aliases", Reads = [Read.Verb("advanced", "apps.advanced", 15000)],
        Groups =
        [
            new((string?)null,
                new StatusRow(P + "source", "Choose where to get apps")
                {
                    From = "advanced", ReadLead = Lead, Keywords = "microsoft store only anywhere install from", Uris = ["ms-settings:advanced-apps"],
                    Show = r => new Look { Value = r["advanced"].Some("source.words") ?? "Not reported", Info = r["advanced"].Some("source.readOnly") },
                },
                new ChoiceRow(P + "share", "Share across devices")
                {
                    From = "advanced", ReadLead = Lead, Style = ChoiceStyle.Dropdown, Help = "Continue app experiences on your other devices signed in with your account",
                    Options = [new("0", "Off"), new("1", "My devices only"), new("2", "Everyone nearby")], Keywords = "continue apps other devices cdp",
                    Show = r => new Look
                    {
                        Value = Step(r["advanced"].Num("share.value")), Disabled = r["advanced"].Some("share.locked") != null, Reason = r["advanced"].Some("share.locked"),
                        Info = r["advanced"].Yes("share.set") ? null : "Not set yet: Windows' default (My devices only) applies",
                    },
                    Write = Write.Verb("apps.advancedSet", v => new() { ["name"] = "share", ["value"] = int.TryParse(v.Text, out var n) ? n : 1 }, r => r.Num("now") is { } n ? Step(n) : default, 8000),
                },
                new StatusRow(P + "archive", "Archive apps")
                {
                    From = "advanced", ReadLead = Lead, Help = "Windows archives apps you rarely use to save space and internet; their files and data stay", Keywords = "offload unused apps save space",
                    Show = r => new Look { Value = Say.OnOff(r["advanced"].Yes("archive.on")), Tone = r["advanced"].Yes("archive.on") ? Tone.Ok : Tone.None, Info = r["advanced"].Some("archive.readOnly") },
                }),
            new("App execution aliases",
                new NoteRow(P + "aliases-note", "")
                {
                    From = "advanced", ReadLead = Lead,
                    Show = r => (r["advanced"].Some("aliasWhy") ?? r["advanced"].Some("aliasReadOnly")) is { } s
                        ? new Look { Text = s, Tone = r["advanced"].Some("aliasWhy") != null ? Tone.Warn : Tone.Info } : Look.Hide,
                },
                new ListRow(P + "aliases", "App execution aliases")
                {
                    From = "advanced", ReadLead = Lead, Empty = "No app execution aliases are on", Keywords = "alias python winget command line exe", Uris = ["ms-settings:appexecutionalias"],
                    Show = r => new Look { Items = [.. r["advanced"].List("aliases").Select(a => a.Text("") ?? "").Select(n => new ListItem(GroupDef.Key(n), n) { Value = "On", Mono = true })] },
                }),
        ],
    };

    static Val Step(double? n) => (n ?? 1).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Apps > Default apps (applist.js renderDefaults). Windows protects the choices, so they are shown, not set.</summary>
[PageOf("applist")]
public static class DefaultAppsPage
{
    const string P = "apps.defaults", Lead = "The default apps";
    static readonly int Entries = new PlayerDefaults("").Plan().Count;

    public static PageDef Page => new("defaults", "Default apps")
    {
        Order = 30, Icon = "check", Help = "Which app opens each file and link type", Reads = [Read.Verb("defaults", "apps.defaults", 30000), Read.Command("player", "player.defaults", _ => new() { ["op"] = "status" })],
        Groups =
        [
            new((string?)null,
                new StatusRow(P + ".player", "Mantle Player") 
                {
                    From = "player", ReadLead = "Mantle Player's setup", Help = "Mantle's video and music player",
                    Show = r => new Look
                    {
                        Value = r["player"].Yes("registered") ? "In Windows' list" : "Not set up", Tone = r["player"].Yes("registered") ? Tone.Ok : null,
                        Info = r["player"].Yes("dryRun") ? "Test run: Set up and Undo change nothing" : r["player"].Text("note"),
                    },
                },
                new ListRow(P + ".player.adds", "What Set up would add")
                {
                    Keywords = "mantle player video music file types registry",
                    Show = _ => new Look
                    {
                        Items =
                        [
                            new("video", "Video") { Help = string.Join(" ", PlayerDefaults.Video) },
                            new("music", "Music") { Help = string.Join(" ", PlayerDefaults.Audio) },
                            new("entries", $"{Entries} entries in Windows' registry") { Help = "For your account only. No file opens in Mantle Player until you pick it in Default apps" },
                        ],
                    },
                },
                new ToggleRow(P + ".player.all", "Show every entry") { Help = "The exact lines Set up writes", Write = Write.Keep(), Keywords = "registry hkcu" },
                new ListRow(P + ".player.lines", "Every entry")
                {
                    From = "player", ReadLead = "The entries",
                    Show = r => !r.ValueOf(P + ".player.all").On ? Look.Hide : new Look { Items = [.. r["player"].List("lines").Select(l => l.Text("") ?? "").Select((l, i) => new ListItem("e" + i, l) { Mono = true })] },
                },
                // one button for both, so what it said stays under it when the words change
                new ButtonRow(P + ".player.use", "Use Mantle Player for video and music")
                {
                    From = "player", ReadLead = "Mantle Player's setup",
                    Text = "Set up", Tone = Tone.Info, Help = "Adds Mantle Player to Windows' list of apps, then opens Default apps so you can pick it",
                    Show = r => r["player"].Yes("current") ? new Look { Text = "Open Default apps", Help = "Mantle Player is in Windows' list. Pick it there for the files it should open" }
                        : new Look { Info = $"Writes the {Entries} entries listed above, for your account only. Undo takes them out again" },
                    Write = Write.Command("player.defaults", _ => new JsonObject { ["op"] = "use" }),
                },
                new ButtonRow(P + ".player.undo", "Take Mantle Player out of Windows' list")
                {
                    From = "player", ReadLead = "Mantle Player's setup",
                    Text = "Undo", Help = "Removes exactly what Set up added. Files you set to open in it go back to Windows' choice",
                    Show = r => r["player"].Yes("undo") ? new Look() : Look.Off("Mantle Player is not in Windows' list, so there is nothing to take out"),
                    Write = Write.Command("player.defaults", _ => new JsonObject { ["op"] = "undo" }),
                }),
            new((string?)null,
                new StatusRow(P, "Default apps")
                {
                    From = "defaults", ReadLead = Lead, Keywords = "default browser file associations open with file type", Uris = ["ms-settings:defaultapps"],
                    Show = r => new Look { Value = "Read only", Tone = Tone.Info, Info = Ro(r) },
                },
                One("browser", "Web browser", "Default web browser", "browser http https chrome edge firefox"),
                One("mail", "Email", "Default email app", "mail mailto outlook"),
                One("pdf", "PDF files", "Default PDF reader", "pdf reader acrobat")),
            new((string?)null, new TextRow(P + ".search", "Search file and link types") { Placeholder = ".pdf, http, Photos…", Write = Write.Keep(), Keywords = "extension protocol" }),
            Types("File types", "files", "No file type matches", "Default apps by file type", "extension .jpg .mp4 .txt"),
            Types("Link types", "links", "No link type matches", "Default apps by link type", "protocol mailto tel http"),
        ],
    };

    static string? Ro(Readings r) => r["defaults"].Some("ucpd.readOnly");

    static StatusRow One(string key, string label, string search, string words) => new(P + "." + key, label)
    {
        From = "defaults", ReadLead = Lead, SearchLabel = search, Keywords = words,
        Show = r => new Look { Value = r["defaults"].Some(key) ?? "Not set", Info = Ro(r) != null ? "Read only: see Default apps above" : null },
    };

    static GroupDef Types(string title, string key, string empty, string search, string words) => new(title,
        new NoteRow(P + "." + key + "-note", "") { From = "defaults", ReadLead = Lead, Show = r => Ro(r) is { } s ? new Look { Text = s } : Look.Hide },
        new ListRow(P + "." + key, title)
        {
            From = "defaults", ReadLead = Lead, Empty = empty, SearchLabel = search, Keywords = words,
            Show = r =>
            {
                var q = r.ValueOf(P + ".search").Text?.Trim() ?? "";
                return new Look
                {
                    Items = [.. r["defaults"].List(key)
                        .Where(x => q.Length == 0 || (x.Text("name") + " " + x.Text("app") + " " + x.Text("type")).Contains(q, StringComparison.OrdinalIgnoreCase))
                        .Select(x => new ListItem(GroupDef.Key(x.Text("name") ?? ""), x.Text("name") ?? "")
                        {
                            Help = AppsText.Dots(x.Text("type"), x.Yes("chosen") ? "Chosen by you" : "Windows' default"), Value = x.Some("app") ?? "No default app",
                        })],
                };
            },
        });
}

/// <summary>Apps > Optional features (applist.js renderFeatures). Adding one needs an administrator, so they are shown.</summary>
[PageOf("applist")]
public static class OptionalFeaturesPage
{
    const string P = "apps.features", Lead = "The optional features";

    public static PageDef Page => new("features", "Optional features")
    {
        Order = 40, Icon = "puzzle", Help = "Installed features and Windows features", Reads = [Read.Verb("features", "apps.features", 60000)],
        Groups =
        [
            new((string?)null,
                new StatusRow(P, "Optional features")
                {
                    From = "features", ReadLead = Lead, Keywords = "features on demand fod capabilities add feature", Uris = ["ms-settings:optionalfeatures"],
                    Show = r => new Look { Value = Caps(r).Count(c => c.Yes("installed")) + " installed", Info = Ro(r), Reason = r["features"].Some("capabilitiesWhy") },
                },
                new StatusRow(P + ".available", "Not installed")
                {
                    From = "features", ReadLead = Lead, SearchLabel = "Optional features not installed", Keywords = "available more features",
                    Show = r => new Look
                    {
                        Value = Caps(r).Count(c => !c.Yes("installed")), Info = Ro(r),
                        Help = Caps(r).Count(c => c.Yes("pending")) is > 0 and var n ? n + " waiting to finish installing" : "In Windows' own feature index",
                    },
                }),
            new("Installed features",
                new NoteRow(P + ".installed-note", "") { From = "features", ReadLead = Lead, Show = r => Ro(r) is { } s ? new Look { Text = s } : Look.Hide },
                new ListRow(P + ".installed", "Installed features")
                {
                    From = "features", ReadLead = Lead, Empty = "No optional features are installed", SearchLabel = "Installed optional features", Keywords = "installed features openssh notepad wmic",
                    Show = r => new Look
                    {
                        Empty = r["features"].Some("capabilitiesWhy"),
                        Items = [.. Caps(r).Where(c => c.Yes("installed") || c.Yes("pending")).Select(c => Item(c, c.Yes("installed") ? "Installed" : "Installing…")).OrderBy(i => i.Label, StringComparer.CurrentCultureIgnoreCase)],
                    },
                }),
            new("More Windows features",
                new StatusRow(P + ".windows-count", "More Windows features")
                {
                    From = "features", ReadLead = Lead, Keywords = "turn windows features on or off hyper-v wsl sandbox .net",
                    Show = r => new Look { Value = On(r).Length + " of " + r["features"].List("features").Count + " on", Reason = r["features"].Some("featuresWhy"), Info = Ro(r) },
                },
                new ListRow(P + ".windows", "More Windows features")
                {
                    From = "features", ReadLead = Lead, Empty = "No Windows features are on", SearchLabel = "Windows features that are on", Keywords = "hyper-v wsl virtual machine platform",
                    Show = r => new Look { Empty = r["features"].Some("featuresWhy"), Items = [.. On(r).Select(f => Item(f, "On")).OrderBy(i => i.Label, StringComparer.CurrentCultureIgnoreCase)] },
                }),
        ],
    };

    static string? Ro(Readings r) => r["features"].Some("readOnly");
    static IReadOnlyList<Reading> Caps(Readings r) => r["features"].List("capabilities");
    static Reading[] On(Readings r) => [.. r["features"].List("features").Where(f => f.Text("state") == "enabled")];
    static ListItem Item(Reading f, string value)
        => new(GroupDef.Key(f.Text("name") ?? ""), f.Some("label") ?? f.Text("name") ?? "") { Help = f.Text("name"), Mono = true, Value = value };
}

/// <summary>Apps > Apps for websites (applist.js renderWebsites).</summary>
[PageOf("applist")]
public static class AppWebsitesPage
{
    const string P = "apps.websites", Lead = "The apps for websites";

    public static PageDef Page => new("websites", "Apps for websites")
    {
        Order = 50, Icon = "globe", Help = "Apps that open links for websites", Reads = [Read.Verb("websites", "apps.websites", 30000)],
        Groups =
        [
            new((string?)null, new StatusRow(P, "Apps for websites")
            {
                From = "websites", ReadLead = Lead, Help = "Links to these sites open in the app instead of the browser", Keywords = "open links in app instead of browser", Uris = ["ms-settings:appsforwebsites"],
                Show = r => new Look { Value = Say.Plural(r["websites"].List("items").Count, "app"), Info = r["websites"].Some("readOnly") },
            }),
            new("Apps", new ListRow(P + ".list", "Apps")
            {
                From = "websites", ReadLead = Lead, Empty = "No app opens links for websites", SearchLabel = "Websites each app opens", Keywords = "sites links app handlers",
                Show = r => new Look
                {
                    Items = [.. r["websites"].List("items").Select(a => new ListItem(a.Text("key") ?? "", a.Text("name") ?? "")
                    {
                        Help = string.Join(", ", a.List("hosts").Select(h => h.Text("host"))),
                        Value = a.Num("validated") is > 0 and var n ? n + " of " + a.List("hosts").Count + " verified" : "Not verified",
                    })],
                },
            }),
        ],
    };
}

/// <summary>Apps > Video playback (applist.js renderVideo).</summary>
[PageOf("applist")]
public static class VideoPlaybackPage
{
    const string P = "apps.video.", Lead = "Video playback";

    public static PageDef Page => new("video", "Video playback")
    {
        Order = 60, Icon = "video", Help = "HDR streaming, video processing, battery", Reads = [Read.Verb("video", "apps.video")],
        Groups =
        [
            new((string?)null,
                Switch("hdr", "Stream HDR video", "Plays HDR video in HDR when the display supports it", "hdr video streaming") with { Uris = ["ms-settings:videoplayback"] },
                Switch("enhance", "Automatically process video to enhance it", "Depends on your graphics hardware", "enhance video processing")),
            new("Battery options",
                new ChoiceRow(P + "battery", "Battery options")
                {
                    From = "video", ReadLead = Lead, Help = "When watching video on battery power", Style = ChoiceStyle.Dropdown, SearchLabel = "Video battery options", Keywords = "battery life video quality",
                    Options = [new("battery", "Optimize for battery life"), new("quality", "Optimize for video quality")],
                    Show = r => Look.Of(Kind(r["video"].Yes("values.quality.on"))) with { Info = Default(r, "quality") },
                    Write = Write.Verb("apps.videoSet", v => new() { ["name"] = "quality", ["on"] = v.Text == "quality" }, r => r.Has("now") ? Kind(r.Yes("now")) : default, 8000),
                },
                Switch("lowres", "Play video at a lower resolution when on battery", null, "low resolution battery") with { SearchLabel = "Play video at a lower resolution on battery" }),
            new((string?)null, new NoteRow(P + "note", "") { From = "video", ReadLead = Lead, Show = r => r["video"].Some("note") is { } s ? new Look { Text = s } : Look.Hide }),
        ],
    };

    static Val Kind(bool quality) => quality ? "quality" : "battery";
    static string? Default(Readings r, string name) => r["video"].Yes($"values.{name}.set") ? null : "Not set yet: Windows' default applies";

    static ToggleRow Switch(string name, string label, string? help, string words) => new(P + name, label)
    {
        From = "video", ReadLead = Lead, Help = help, Keywords = words,
        Show = r => Look.Of(r["video"].Yes($"values.{name}.on")) with { Info = Default(r, name) },
        Write = Write.Verb("apps.videoSet", v => new() { ["name"] = name, ["on"] = v.On }, r => r.Value("now"), 8000),
    };
}

/// <summary>Apps > Startup (applist.js renderStartup). An entry is turned off the way Windows does it, never deleted.</summary>
[PageOf("applist")]
public static class StartupPage
{
    const string P = "apps.startup", Lead = "Startup apps";

    public static PageDef Page => new("apps", "Startup")
    {
        Order = 70, Icon = "rocket", Help = "Apps that start when you sign in, Task manager", Reads = [Read.Verb("startup", "startup.list", 6000), FeatureList with { On = ["settings.changed"] }],
        Groups =
        [
            new("Startup apps",
                // no From: when the list cannot be read, its own place just below says why, once
                new StatusRow(P + ".count", "Startup apps")
                {
                    Help = "Apps that start when you sign in", SearchLabel = "How many startup apps are on", Keywords = "startup count",
                    Show = r => r["startup"] switch
                    {
                        { IsWaiting: true } => Look.Of("Reading…"),
                        { Ok: false } => Look.Of("—"),
                        var s => Look.Of(s.List("items").Count(i => i.Yes("enabled")) + " of " + s.List("items").Count + " on")
                            with { Reason = string.Join("; ", s.List("problems").Select(x => x.Text(""))) is { Length: > 0 } why ? why : null },
                    },
                },
                new NoteRow(P, "Mantle turns an entry off the way Windows does (StartupApproved); it never deletes one")
                {
                    SearchLabel = "Startup apps", Keywords = "startup autostart launch at login run at startup boot", Uris = ["ms-settings:startupapps"],
                }),
            GroupDef.Live(P + ".list", "startup", r => [new((string?)null, r["startup"].List("items") is { Count: > 0 } all
                ? [.. all.Select(Entry)] : [new NoteRow(P + ".none", "Nothing is set to start when you sign in")])], Lead),
            new((string?)null, new NoteRow(P + ".store",
                "Store apps that start themselves use their own startup tasks, which Windows keeps per app; Mantle does not list or switch those yet.")),
            new("More", new ButtonRow("apps.taskmgr", "Task manager")
            {
                From = "features", ReadLead = "Mantle's features", Text = "Open", Keywords = "task manager processes running apps end task cpu memory",
                Show = r => Say.NoTaskManager(r["features"]) is { } why ? Look.Off(why) : new Look { Help = "Mantle's own view of what is running" },
                Write = new(async (p, _) => p.Road.Test
                    ? new Answer(true, "Test run, nothing opened: Mantle would open its task manager") { DryRun = true }
                    : Steps.Take(await p.Road.CommandAsync("taskmgr.open", new() { ["view"] = "apps" }).ConfigureAwait(true))),
            }),
        ],
    };

    /// Every feature with the commands it has, which settings.mantle leaves out. The answer is a bare list; the kit reads a named one.
    static Read FeatureList => new("features", async p =>
    {
        var r = await p.Road.CommandAsync("features.list", null).ConfigureAwait(false);
        return r.Ok && JsonNode.Parse(r.Body.GetRawText()) is JsonArray all ? Reading.Of(SettingsModel.Parse(new JsonObject { ["features"] = all }.ToJsonString())) : r;
    });

    static RowDef Entry(Reading it)
    {
        string item = it.Text("item") ?? "";
        bool can = !it.No("canToggle");
        return new ToggleRow(P + "." + Perso.KeyOf(item), it.Some("name") ?? item)
        {
            From = "startup", ReadLead = Lead,
            Help = AppsText.Dots(it.Some("sourceLabel") ?? it.Text("source"), it.Text("command") is { Length: > 60 } c ? c[..59] + "…" : it.Text("command")),
            Show = r => r["startup"].List("items").FirstOrDefault(x => x.Text("item") == item) is not { } now ? Look.Hide
                : Look.Of(now.Yes("enabled")) with { Disabled = !can, Reason = can ? null : now.Some("reason") ?? "Mantle cannot switch this entry, and gave no reason" },
            Write = new(async (p, v) =>
            {
                var r = await p.Road.ChangeAsync("startup.set", new() { ["item"] = item, ["on"] = v.On }, 6000).ConfigureAwait(true);
                return r.Ok && r.Some("wouldRefuse") is { } no ? Answer.No(no) : Steps.Take(r, x => x.Value("item.enabled"));
            }) { AgainMs = [250] },
        };
    }
}
