using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Personalization > Background (personalization.js renderBackground): Mantle's wallpaper, and Windows' own below it.</summary>
[PageOf("personalization")]
public static class BackgroundPage
{
    const string P = "personalization.background.";
    const string Lead = "Windows' background";

    public static PageDef Page => new("background", "Background")
    {
        Order = 10, Icon = "picture", Help = "Mantle's wallpaper, and Windows' picture, colour or slideshow below it",
        Reads = [Read.Command("wallpaper", "wallpaper.list"), Read.Verb("bg", "perso.background", 15000)],
        Groups =
        [
            new("What you see",
                new StatusRow(P + "mantle", "Mantle's wallpaper")
                {
                    From = "wallpaper", ReadLead = "Mantle's wallpaper", Help = "What your desktop shows: Mantle plays it above Windows' background",
                    Show = r => Mantles(r["wallpaper"]),
                    Keywords = "wallpaper desktop video live lively background", Uris = ["ms-settings:personalization"],
                },
                new ButtonRow(P + "wallpapers", "Wallpapers")
                {
                    Help = "Browse, set, add and customise Mantle's wallpapers (videos, pictures, web wallpapers)", Text = "Open Wallpapers", Write = Write.Command("wallpaper.open", _ => []),
                    Keywords = "wallpaper library video add change lively",
                },
                new StatusRow(P + "lively", "Lively")
                {
                    From = "bg", ReadLead = "Lively", Keywords = "lively wallpaper running",
                    Show = r => r["bg"].Yes("livelyRunning")
                        ? new Look { Value = "Running", Tone = Tone.Warn, Help = "Lively draws its own wallpaper window too; Mantle leaves it alone", Info = LivelyInfo }
                        : new Look { Value = "Not running", Help = "Mantle imported your Lively library and plays it itself", Info = LivelyInfo },
                }),
            new("Built-in wallpapers",
                new WallpaperGridRow(P + "builtin", "Built-in wallpapers")
                {
                    From = "wallpaper", ReadLead = "The built-in wallpapers", Show = r => Photos(r["wallpaper"]),
                    Write = Write.Command("wallpaper.set", v => new() { ["id"] = v.Text }, r => r.Value("id")),
                    Shuffle = Write.Command("wallpaper.shuffle", v => new() { ["category"] = v.Text }, r => r.Value("id")),
                    Credit = Write.Command("wallpaper.creditOpen", v => new() { ["id"] = v.Text }),
                    Keywords = "built in builtin photo photos picture gallery unsplash shuffle random preset wallpaper mantle",
                }),
            new("Windows' background",
                new NoteRow(P + "note", "Mantle's wallpaper covers this whenever one is chosen and Mantle is running. Windows' background shows when no Mantle wallpaper is chosen and whenever Mantle is not running; Windows also picks its automatic accent colour from it."),
                new StatusRow(P + "follows", "Windows' picture follows Mantle's")
                {
                    From = "wallpaper", ReadLead = "Mantle's wallpaper", Help = "Mantle sets Windows' own background and the lock screen to the same picture",
                    Show = r => Follows(r["wallpaper"]), Keywords = "lock screen same picture match",
                },
                new ChoiceRow(P + "kind", "Personalize your background")
                {
                    From = "bg", ReadLead = Lead, Style = ChoiceStyle.Segmented, Options = [new("picture", "Picture"), new("solid", "Solid colour"), new("slideshow", "Slideshow")],
                    Show = r => Locked(r["bg"]) is { } lk ? Look.Off(lk) with { Value = r["bg"].Value("kind") }
                        : new Look { Value = r["bg"].Value("kind"), Reason = r["bg"].Text("kind") == "spotlight" ? "Windows spotlight is on for the background: pick another kind here to replace it" : null },
                    Write = Perso.Again((p, v) => Kind(p, v.Text)),
                    Keywords = "background picture solid colour color slideshow wallpaper", Uris = ["ms-settings:personalization-background"],
                },
                new StatusRow(P + "picture", "Picture")
                {
                    From = "bg", ReadLead = Lead,
                    Show = r => r["bg"].Text("kind") != "picture" ? Look.Hide : new Look
                    {
                        Value = r["bg"].Text("picture") is { Length: > 0 } f ? Perso.Base(f) : "None", Help = r["bg"].Text("picture"),
                        Reason = r["bg"].Text("picture") is { Length: > 0 } && !r["bg"].Yes("pictureExists") ? "That picture file is gone, so Windows shows its last copy of it" : null,
                    },
                },
                new PictureRow(P + "preview", "Windows' background picture")
                {
                    Wide = true, From = "bg", ReadLead = Lead,
                    Show = r => r["bg"].Text("kind") == "picture" && r["bg"].Yes("pictureExists") ? new Look { Data = new PictureData(r["bg"].Text("picture")) } : Look.Hide,
                },
                new ChoiceRow(P + "fit", "Choose a fit for your desktop image")
                {
                    From = "bg", ReadLead = Lead, Style = ChoiceStyle.Dropdown,
                    Options = [new("fill", "Fill"), new("fit", "Fit"), new("stretch", "Stretch"), new("tile", "Tile"), new("center", "Centre"), new("span", "Span")],
                    Show = r => Row(r, r["bg"].Text("fit") ?? "fill") is { Disabled: true } off ? off
                        : new Look { Value = r["bg"].Text("fit") ?? "fill", Reason = r["bg"].Has("fit") ? null : "Windows stores a fit Mantle does not know, so Fill is shown" },
                    Write = Perso.Set("fit"), Keywords = "fill fit stretch tile center centre span",
                }),
            new("Recent pictures",
                new ListRow(P + "recent", "Recent pictures")
                {
                    From = "bg", ReadLead = Lead, Empty = "Windows remembers no recent pictures",
                    Show = r => new Look { Items = [.. r["bg"].List("recent").Select(x => Recent(r["bg"], x))] },
                    Act = (item, _) => Perso.Set("picture", _ => item.Help ?? ""),
                    Keywords = "recent images history background picture",
                },
                new TextRow(P + "path", "Use a picture from its path")
                {
                    From = "bg", ReadLead = Lead, Help = "The full path to a .jpg, .png, .bmp, .gif, .tif, .heic or .webp file", Placeholder = @"C:\Users\you\Pictures\picture.jpg",
                    Show = r => Row(r, null), Write = Perso.Typed("perso.set", s => Perso.Pair("picture", s), 15000), Keywords = "browse picture file background",
                }),
            new("Solid colour and slideshow",
                new TextRow(P + "color", "Solid colour")
                {
                    From = "bg", ReadLead = Lead, Help = "A colour like #1F1F1F: Windows shows it instead of a picture", Placeholder = "#1F1F1F",
                    Show = r => Row(r, r["bg"].Text("color") ?? "") with { Info = r["bg"].Text("kind") == "solid" ? "Windows shows this colour now" : null },
                    Write = Perso.Typed("perso.set", s => Perso.Pair("solid", s.ToUpperInvariant()), 15000), Keywords = "solid color colour background plain",
                },
                new FolderRow(P + "slideshow", "Picture album for a slideshow")
                {
                    From = "bg", ReadLead = Lead,
                    Show = r => Row(r, r["bg"].Text("slideshow.folder") ?? "") with { Info = r["bg"].Yes("remoteOff") ? "Windows pauses slideshows in a remote session" : null },
                    Write = Perso.Set("slideshow"), Keywords = "slideshow album folder rotate",
                },
                new ChoiceRow(P + "interval", "Change picture every")
                {
                    From = "bg", ReadLead = Lead, Style = ChoiceStyle.Dropdown, Options = Every,
                    Show = r => Row(r, Ms(r) ?? 1800000) with { Options = Ms(r) is { } ms && !Every.Any(o => o.Value.Number == ms) ? [.. Every, new(ms, Math.Round(ms / 60000) + " minutes")] : Every },
                    Write = Perso.Set("interval"), Keywords = "slideshow interval minutes",
                },
                new ToggleRow(P + "shuffle", "Shuffle the picture order")
                {
                    From = "bg", ReadLead = Lead, Show = r => Row(r, r["bg"].Yes("slideshow.shuffle")), Write = Perso.Set("shuffle"), Keywords = "slideshow shuffle random",
                }),
        ],
    };

    const string LivelyInfo = "Mantle never closes or restarts Lively";
    static readonly Option[] Every = [new(60000, "1 minute"), new(600000, "10 minutes"), new(1800000, "30 minutes"), new(3600000, "1 hour"), new(21600000, "6 hours"), new(86400000, "1 day")];

    static double? Ms(Readings r) => r["bg"].Num("slideshow.intervalMs") is > 0 and var ms ? ms : null;
    static string? Locked(Reading b) => b.Text("locked") is { Length: > 0 } why ? Perso.ReadOnly(why) : null;
    /// Why nothing but the kind can change now, or null.
    static string? Shut(Reading b) => Locked(b) ?? (b.Text("serviceWhy") is { Length: > 0 } why ? "Windows' desktop wallpaper service did not answer (" + why + "), so this cannot be changed now" : null);
    static Look Row(Readings r, Val? value) => new() { Value = value, Disabled = Shut(r["bg"]) != null, Reason = Shut(r["bg"]) };

    static ListItem Recent(Reading b, Reading x)
    {
        string path = x.Text("path") ?? "", why = Shut(b) ?? "the file is gone";
        bool here = x.Yes("exists"), can = here && Shut(b) == null;
        return new(Perso.KeyOf(path), Perso.Base(path))
        {
            Help = path, Mono = true, Icon = "picture", Reason = here ? null : "This picture file is gone",
            Value = string.Equals(path, b.Text("picture"), StringComparison.OrdinalIgnoreCase) ? "In use" : null,
            Actions = [new("use", "Use") { Disabled = !can, Reason = can ? null : why }],
        };
    }

    static async System.Threading.Tasks.Task<Answer> Kind(PageRun p, string? kind)
    {
        var b = p.Readings["bg"];
        if (kind == "solid") return await Perso.SetAsync(p, "solid", b.Text("color") is { Length: > 0 } c ? c : "#000000").ConfigureAwait(true);
        if (kind == "picture")
        {
            var file = b.Yes("pictureExists") ? b.Text("picture") : b.List("recent").FirstOrDefault(x => x.Yes("exists"))?.Text("path");
            return file is { Length: > 0 } ? await Perso.SetAsync(p, "picture", file).ConfigureAwait(true) : Answer.No("Pick a picture first: use one of your recent pictures or type a path below");
        }
        return b.Text("slideshow.folder") is { Length: > 0 } f ? await Perso.SetAsync(p, "slideshow", f).ConfigureAwait(true) : Answer.No("Pick a picture album first (below), then the slideshow starts");
    }

    /// WALL-315: what WindowsMatch.cs said of Windows' background and the lock screen the last time Mantle's wallpaper changed.
    static Look Follows(Reading w)
    {
        Reading[] all = [.. new[] { "windows.wallpaper", "windows.lock" }.Where(w.Has).Select(k => w.At(k))];
        if (all.Length == 0) return new Look { Value = "Nothing to match yet" };
        string[] bad = [.. all.Where(x => x.No("ok")).Select(x => x.Text("text") + ": " + (x.Text("reason") is { Length: > 0 } why ? why : Perso.NoReason))];
        return new Look
        {
            Value = bad.Length > 0 ? "Not everywhere" : all.All(x => x.Yes("ok")) ? "Yes" : "No", Tone = bad.Length > 0 ? Tone.Warn : all.All(x => x.Yes("ok")) ? Tone.Ok : Tone.None,
            Help = string.Join("; ", all.Where(x => !x.No("ok")).Select(x => x.Text("text"))) is { Length: > 0 } said ? said : null,
            Reason = bad.Length > 0 ? string.Join("; ", bad) : null,
        };
    }

    /// The built-in photos as tiles. They are never a second list: the library's own, with the pick of either kind marked.
    static Look Photos(Reading w)
    {
        if (!w.Has("presets")) return Look.Off("The built-in wallpapers could not be read: this Mantle sends no list of them");
        if (w.No("presets.ok")) return Look.Off("The built-in wallpapers could not be read: " + (w.Text("presets.reason") is { Length: > 0 } why ? why : Perso.NoReason));
        var tiles = w.List("presets.items").Select(p => new Tile(p.Text("id") ?? "", p.Text("title") ?? "")
        {
            Category = p.Text("category"), Picture = p.Text("thumb"),
            Credit = p.Text("credit") is not { Length: > 0 } by ? null : (p.Text("creditUrl") ?? "").Contains("unsplash.com", StringComparison.OrdinalIgnoreCase) ? by + " on Unsplash" : by,
            Reason = p.No("health.ok") ? "it cannot be used: " + (p.Text("health.reason") is { Length: > 0 } ill ? ill : Perso.NoReason) : null,
        }).ToArray();
        return new Look
        {
            Value = w.Has("current.id") ? w.Value("current.id") : "", Data = new TilesData(tiles), Info = w.Text("presets.note") is { Length: > 0 } note ? note : null,
            Reason = tiles.Length == 0 ? "The built-in wallpapers list came back empty" : tiles.All(t => t.Reason != null) ? "No built-in photo can be used right now" : null,
        };
    }

    static Look Mantles(Reading w)
    {
        var all = w.List("items");
        // the pick of either kind: "current" (a built-in photo or his own); his own library is the items alone
        var pick = w.Body.TryGetProperty("current", out _) ? (w.Has("current") ? w.At("current") : null)
            : all.Concat(w.List("presets.items")).FirstOrDefault(x => x.Yes("selected"));
        var paused = w.Yes("playback.paused") ? "Paused now: " + (w.Text("playback.reason") ?? Perso.NoReason) : null;
        if (pick == null) return new Look { Value = "None chosen", Tone = Tone.Warn, Help = "No Mantle wallpaper is chosen, so the desktop shows Windows' background below", Info = paused };
        bool photo = pick.Yes("preset"), ill = pick.No("health.ok");
        return new Look
        {
            Value = pick.Text("title") + " (" + (photo ? "Built-in photo" : pick.Text("typeLabel") ?? pick.Text("type")) + ")", Tone = ill ? Tone.Warn : Tone.Ok,
            Help = (!photo ? "Mantle plays it above Windows' background" : pick.Text("credit") is { Length: > 0 } by ? "Photo by " + by + " on Unsplash" : "A built-in photo")
                + "; " + all.Count(x => !x.Yes("preset")) + " in its library",
            Reason = ill ? "It cannot " + (photo ? "show" : "play") + ": " + (pick.Text("health.reason") ?? Perso.NoReason) : null,
            Info = paused ?? "Windows' background below shows only while Mantle is not running",
        };
    }
}
