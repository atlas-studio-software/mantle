using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Personalization > Themes (personalization.js renderThemes). Windows gives no way to apply one, so it only shows.</summary>
[PageOf("personalization")]
public static class ThemesPage
{
    public static PageDef Page => new("themes", "Themes")
    {
        Order = 30, Icon = "brush", Help = "Your themes and Windows' own", Reads = [Perso.More],
        Groups =
        [
            new("Themes",
                new StatusRow("personalization.themes.current", "Current theme")
                {
                    From = "more", ReadLead = Perso.MoreLead, Keywords = "theme current", Uris = ["ms-settings:themes"],
                    Show = r =>
                    {
                        var t = r["more"].At("themes");
                        var file = t.Text("current");
                        return new Look
                        {
                            Value = t.List("list").FirstOrDefault(x => x.Yes("current"))?.Text("name") ?? (file is { Length: > 0 } ? Perso.Base(file) : "Not reported"),
                            Help = file, Reason = t.Text("why"),
                        };
                    },
                }),
            new("Installed themes",
                new ListRow("personalization.themes.list", "Installed themes")
                {
                    From = "more", ReadLead = Perso.MoreLead, Empty = "No theme files were found", Keywords = "themes installed apply",
                    Show = r => new Look
                    {
                        Info = Perso.ReadOnly(r["more"].Text("themes.applyWhy")),
                        Items = [.. r["more"].List("themes.list").Select(x => new ListItem(Perso.KeyOf(x.Text("file") ?? ""), x.Text("name") ?? "")
                        {
                            Help = (x.Text("scope") == "user" ? "Yours · " : "Windows · ") + Perso.Base(x.Text("file") ?? ""), Icon = "brush", Value = x.Yes("current") ? "In use" : null,
                        })],
                    },
                }),
        ],
    };
}

/// <summary>Personalization > Lock screen (personalization.js renderLock).</summary>
[PageOf("personalization")]
public static class LockScreenPage
{
    const string P = "personalization.lock.";
    const string Lead = "The lock screen picture";

    public static PageDef Page => new("lock-screen", "Lock screen")
    {
        Order = 40, Icon = "lock", Help = "Lock screen picture, spotlight, status, sign-in",
        Reads = [Read.Verb("lock", "perso.lock", 10000), Perso.More],
        Groups =
        [
            new("Lock screen",
                new StatusRow(P + "picture", "Lock screen picture")
                {
                    From = "lock", ReadLead = Lead, Keywords = "lock screen picture image", Uris = ["ms-settings:lockscreen"],
                    Show = r => new Look { Value = r["lock"].Text("picture") is { Length: > 0 } f ? Perso.Base(f) : "Not reported", Help = r["lock"].Text("picture"), Reason = r["lock"].Text("pictureWhy") },
                },
                new PictureRow(P + "preview", "Lock screen picture now")
                {
                    Wide = true, From = "lock", ReadLead = Lead,
                    Show = r => r["lock"].Has("picture") && r["lock"].Yes("pictureExists") ? new Look { Data = new PictureData(r["lock"].Text("picture")) } : Look.Hide,
                },
                new TextRow(P + "path", "Use a picture from its path")
                {
                    From = "lock", ReadLead = Lead, Help = "The full path to a .jpg, .png or .bmp file", Placeholder = @"C:\Users\you\Pictures\lock.jpg",
                    Show = r => r["lock"].Yes("canSet") ? new Look { Info = "Picking a picture turns Windows spotlight off, as it does in Windows' Settings" } : Look.Off(Perso.ReadOnly(r["lock"].Text("pictureWhy"))),
                    Write = Perso.Typed("perso.lockPicture", s => new() { ["path"] = s }) with { Reads = ["more"] },
                    Keywords = "lock screen browse picture", SearchLabel = "Lock screen picture from its path",
                },
                new ToggleRow(P + "spotlight", "Windows spotlight")
                {
                    From = "more", ReadLead = Perso.MoreLead, Help = "A new picture from Bing on the lock screen every day", Keywords = "spotlight bing lock screen daily picture",
                    Show = r => Look.Of(r["more"].Yes("lock.spotlight.on")) with { Info = r["more"].Has("lock.spotlight") && !r["more"].Yes("lock.spotlight.set") ? "Not set yet: Windows' default applies" : null },
                    Write = Perso.Set("spotlight") with { Reads = ["lock"] },
                },
                new ToggleRow(P + "facts", "Get fun facts, tips, tricks and more on your lock screen")
                {
                    From = "more", ReadLead = Perso.MoreLead, Show = r => Look.Of(r["more"].Yes("lock.facts.on")), Write = Perso.Set("lockFacts"),
                    Keywords = "fun facts tips lock screen", SearchLabel = "Fun facts, tips and tricks on the lock screen",
                }),
            new("Status and sign-in",
                Perso.Told(P + "status", "Lock screen status", _ => "Windows' choice", m => m.Text("lock.statusWhy"), "lock screen status app weather"),
                Perso.Told(P + "signin", "Show the lock screen background picture on the sign-in screen", m => m.Yes("lock.signin.policyOff") ? "Off (policy)" : "Windows' choice",
                    m => m.Text("lock.signin.why"), "sign in login background", "Lock screen picture on the sign-in screen")),
        ],
    };
}

/// <summary>Personalization > Text input (personalization.js renderTextInput): the touch keyboard, only shown.</summary>
[PageOf("personalization")]
public static class TextInputPage
{
    const string P = "personalization.text-input.", V = "touchKeyboard.values.";
    static string? Why(Reading m) => m.Text("touchKeyboard.why");

    public static PageDef Page => new("text-input", "Text input")
    {
        Order = 50, Icon = "keyboard", Help = "Touch keyboard theme and size", Reads = [Perso.More],
        Groups =
        [
            new("Touch keyboard",
                Perso.Told(P + "theme", "Touch keyboard theme", m => m.Text(V + "SelectedThemeName") is { Length: > 0 } n ? n : m.Has(V + "SelectedThemeIndex") ? "Theme " + m.Value(V + "SelectedThemeIndex") : "Windows' default",
                    Why, "touch keyboard theme text input", null, "ms-settings:personalization-textinput"),
                Perso.Told(P + "size", "Keyboard size", m => m.Has(V + "KeyboardSizeSetting") ? m.Value(V + "KeyboardSizeSetting").ToString() : "Windows' default", Why, "touch keyboard size"),
                Perso.Told(P + "key-background", "Key background", m => !m.Has(V + "IsKeyBackgroundEnabled") ? "Windows' default" : Switch.On(m, V + "IsKeyBackgroundEnabled") ? "On" : "Off",
                    Why, "touch keyboard key background")),
        ],
    };
}

/// <summary>A registry switch may come as a number or as true and false.</summary>
static class Switch
{
    public static bool On(Reading r, string path) => r.Yes(path) || r.Num(path) is { } n && n != 0;
}

/// <summary>Personalization > Dynamic Lighting (personalization.js renderLighting), only shown.</summary>
[PageOf("personalization")]
public static class LightingPage
{
    const string P = "personalization.lighting.", V = "lighting.values.";
    static string? Why(Reading m) => m.Text("lighting.why");
    static string Word(Reading m, string key) => !m.Has(V + key) ? "Not set" : Switch.On(m, V + key) ? "On" : "Off";

    public static PageDef Page => new("dynamic-lighting", "Dynamic Lighting")
    {
        Order = 60, Icon = "light", Help = "RGB lighting on your devices", Reads = [Perso.More],
        Groups =
        [
            new("Dynamic Lighting",
                Perso.Told(P + "state", "Use Dynamic Lighting on my devices", m => m.Yes("lighting.present") ? Word(m, "AmbientLightingEnabled") : "Never set up", Why,
                    "rgb lighting leds dynamic lighting", null, "ms-settings:personalization-lighting"),
                Perso.Told(P + "apps", "Compatible apps in the foreground always control lighting", m => Word(m, "ControlledByForegroundApp"), Why, "lighting foreground apps", "Apps control lighting"),
                Perso.Told(P + "brightness", "Brightness", m => m.Num(V + "Brightness") is { } n ? n + "%" : "Not set", Why, "lighting brightness rgb", "Lighting brightness"),
                Perso.Told(P + "accent", "Match my Windows accent colour", m => Word(m, "UseSystemAccentColor"), Why, "lighting accent colour")),
        ],
    };
}

/// <summary>Personalization > Device usage (personalization.js renderUsage), only shown.</summary>
[PageOf("personalization")]
public static class DeviceUsagePage
{
    static readonly (string Key, string Label)[] Uses = [("gaming", "Gaming"), ("family", "Family"), ("creative", "Creativity"), ("schoolwork", "School"), ("entertainment", "Entertainment"), ("business", "Business"), ("developer", "Development")];

    public static PageDef Page => new("device-usage", "Device usage")
    {
        Order = 100, Icon = "usage", Help = "What you use this PC for", Reads = [Perso.More],
        Groups =
        [
            new("Device usage",
                new ListRow("personalization.usage.list", "Device usage")
                {
                    From = "more", ReadLead = Perso.MoreLead, Keywords = "device usage gaming family school business development", Uris = ["ms-settings:deviceusage"],
                    Show = r => new Look
                    {
                        Info = Perso.ReadOnly(r["more"].Text("usageWhy")),
                        Items = [.. Uses.Select(u => new ListItem(u.Key, u.Label)
                        {
                            Icon = "usage", Value = !r["more"].Has("usage." + u.Key) ? "Not reported" : r["more"].Yes("usage." + u.Key + ".on") ? "On" : "Off",
                            Help = r["more"].Has("usage." + u.Key) && !r["more"].Yes("usage." + u.Key + ".set") ? "Not set" : null,
                        })],
                    },
                }),
        ],
    };
}

/// <summary>Personalization > Start and > Taskbar (personalization.js mantlePage): Mantle draws both, so these list its parts.</summary>
static class MantleParts
{
    public static Read[] Reads => [Read.Command("mantle", "settings.mantle") with { On = ["settings.changed"] }];

    public static GroupDef[] Groups(string id, string title, string says, string[] features, StatusRow head, string listLabel, string listWords)
    {
        var p = "personalization." + id + ".";
        return
        [
            new(title, head with
            {
                From = "mantle", ReadLead = "Mantle's features", Help = says,
                Show = r => Parts(r["mantle"], features) is var fs ? new Look { Value = "In use · " + fs.Count(f => f.Yes("enabled")) + " of " + fs.Length + " on", Tone = Tone.Ok } : null,
            }),
            new("Mantle features that make up the " + id,
                new ListRow(p + "features", listLabel)
                {
                    From = "mantle", ReadLead = "Mantle's features", Empty = "None of these features is in this Mantle build", Keywords = listWords,
                    Show = r => new Look { Items = [.. Parts(r["mantle"], features).Select(Item)] },
                    Act = (item, _) => Write.Command("settings.open", _ => new() { ["section"] = "mantle", ["row"] = SettingsSearch.FeatureRow(item.Key) }),
                },
                new ButtonRow(p + "open", "Every Mantle option")
                {
                    Help = "Switches, shortcuts and each feature's options", Text = "Open Mantle settings", Go = new Place("mantle"), Keywords = "mantle settings options",
                }),
        ];
    }

    static Reading[] Parts(Reading m, string[] names) => [.. names.Select(n => m.List("features").FirstOrDefault(f => f.Text("name") == n)).OfType<Reading>()];

    static ListItem Item(Reading f)
    {
        bool on = f.Yes("enabled"), stopped = on && f.No("running");
        var n = f.List("options").Count;
        return new(f.Text("name") ?? "", f.Text("label") ?? f.Text("name") ?? "")
        {
            Icon = "mantle", Value = stopped ? "On, not running" : on ? "On" : "Off", Reason = stopped ? f.Text("reason") : null,
            Help = n > 0 ? Say.Plural(n, "option") + " in Mantle settings" : "Switch it in Mantle settings", Actions = [new("open", "Open in Mantle")],
        };
    }
}

[PageOf("personalization")]
public static class StartPage
{
    public static PageDef Page => new("start", "Start")
    {
        Order = 70, Icon = "start", Help = "Mantle replaces Start: its launcher and search", Reads = MantleParts.Reads,
        Groups = MantleParts.Groups("start", "Start",
            "Mantle replaces Start: the Windows key opens Mantle's launcher and Win+S its search. Windows' Start options (layout, recommended, pinned folders) do nothing while Mantle runs, so its own are listed here.",
            ["search", "jumplist", "layouts", "notes"],
            new("personalization.start.mantle", "Mantle's start") { Keywords = "start menu launcher recommended layout pins", SearchLabel = "Start (Mantle's launcher)", Uris = ["ms-settings:personalization-start"] },
            "Start: Mantle features", "start launcher search jump lists"),
    };
}

[PageOf("personalization")]
public static class TaskbarPage
{
    public static PageDef Page => new("taskbar", "Taskbar")
    {
        Order = 80, Icon = "bar", Help = "Mantle replaces the taskbar: its bar and top bar", Reads = MantleParts.Reads,
        Groups = MantleParts.Groups("taskbar", "Taskbar",
            "Mantle replaces the taskbar: its bar and top bar are what you see, and Windows' taskbar is hidden. Windows' taskbar options (alignment, widgets, search box) do nothing while Mantle runs, so Mantle's own are listed here.",
            ["topbar", "jumplist", "downloads", "timer", "taskview", "corners", "osd"],
            new("personalization.taskbar.mantle", "Mantle's taskbar") { Keywords = "taskbar alignment system tray icons bar", SearchLabel = "Taskbar (Mantle's bar)", Uris = ["ms-settings:taskbar"] },
            "Taskbar: Mantle features", "taskbar top bar jump lists downloads timer hot corners"),
    };
}

/// <summary>Personalization > Fonts (personalization.js renderFonts): install one for this account, and remove yours.</summary>
[PageOf("personalization")]
public static class FontsPage
{
    const string P = "personalization.fonts.", Lead = "The installed fonts", Sample = "The quick brown fox jumps over the lazy dog";
    const int Limit = 60;

    public static PageDef Page => new("fonts", "Fonts")
    {
        Order = 90, Icon = "font", Help = "Installed fonts with a preview; add and remove yours", Reads = [Read.Verb("fonts", "perso.fonts", 20000)],
        Groups =
        [
            new("Add fonts",
                new TextRow(P + "install", "Install a font for you")
                {
                    Help = "The full path to a .ttf, .otf or .ttc file: it is added for you only, no administrator needed", Placeholder = @"C:\Users\you\Downloads\font.ttf",
                    Write = Perso.Typed("perso.fontInstall", s => new() { ["path"] = s }) with { Reads = ["fonts"] }, Keywords = "add install font ttf otf", SearchLabel = "Install a font",
                }),
            new("Available fonts",
                new StatusRow(P + "count", "Available fonts")
                {
                    From = "fonts", ReadLead = Lead, Keywords = "how many fonts", SearchLabel = "Font count",
                    Show = r => new Look
                    {
                        Value = r["fonts"].List("families").Count + " families · " + r["fonts"].Value("faces") + " faces", Reason = r["fonts"].Text("why"),
                        Help = r["fonts"].Num("userFaces") is > 0 and var mine ? mine + " installed by you" : "All installed for everyone",
                    },
                },
                new TextRow(P + "filter", "Search fonts") { Placeholder = "Type a font name", Write = Write.Keep(), Keywords = "find font" },
                new TextRow(P + "sample", "Preview text") { Start = Sample, Write = Write.Keep(), Keywords = "preview sample font", SearchLabel = "Font preview text" },
                new ListRow(P + "list", "Fonts")
                {
                    From = "fonts", ReadLead = Lead, Empty = "No fonts were found", Show = List, Act = (item, _) => Perso.Again((p, _) => RemoveAsync(p, item.Key)),
                    Keywords = "font typeface installed", SearchLabel = "Available fonts", Uris = ["ms-settings:fonts"],
                }),
        ],
    };

    static string Asked(Readings r) => r.ValueOf(P + "filter").Text?.Trim() ?? "";
    static string[] Mine(Reading f) => [.. f.List("faces").Where(x => x.Text("scope") == "user").Select(x => x.Text("face")).OfType<string>()];

    static Look List(Readings r)
    {
        var q = Asked(r);
        var hit = r["fonts"].List("families").Where(f => (f.Text("name") ?? "").Contains(q, System.StringComparison.OrdinalIgnoreCase)).ToArray();
        var shown = hit.Take(Limit).ToArray();
        var sample = r.ValueOf(P + "sample").Text is { Length: > 0 } s ? s : Sample;
        return new Look
        {
            Info = Perso.ReadOnly(r["fonts"].Text("systemWhy")) + ". Fonts you installed yourself can be removed."
                + (hit.Length > Limit ? " Showing " + Limit + " of " + hit.Length + ": type in Search fonts to find the rest" : ""),
            Empty = q.Length > 0 ? "No font matches \"" + q + "\"" : null,
            // each family's sample is drawn in its own face: the drawing takes the names from here, in the items' order
            Data = new FontListData([.. shown.Select(f => new FontFamily(f.Text("name") ?? "", f.List("faces").Count))]),
            Items = [.. shown.Select(f => new ListItem(Perso.KeyOf(f.Text("name") ?? ""), f.Text("name") ?? "")
            {
                Help = sample, Icon = "font", Value = Say.Plural(f.List("faces").Count, "face") + (f.Text("scope") switch { "system" => "", "user" => " · yours", _ => " · some yours" }),
                Actions = Mine(f).Length > 0 ? [new("remove", "Remove")] : [],
            })],
        };
    }

    /// Every face of the family you installed, one after another; the first that is refused ends it.
    static async System.Threading.Tasks.Task<Answer> RemoveAsync(PageRun p, string key)
    {
        var last = Answer.Done;
        foreach (var face in p.Readings["fonts"].List("families").Where(f => Perso.KeyOf(f.Text("name") ?? "") == key).SelectMany(Mine))
        {
            last = Steps.Take(await p.Road.ChangeAsync("perso.fontRemove", new() { ["face"] = face }, 15000).ConfigureAwait(true));
            if (!Steps.Took(last)) return last;
        }
        return last;
    }
}
