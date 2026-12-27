using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.Core.Data;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>One built-in photo. <paramref name="Gone"/> is "" or why a saved pick cannot be used any more.</summary>
public sealed record WallpaperPreset(string Id, string Title, string Category, string Credit, string CreditUrl, string File, string Thumb, string Gone = "");

/// <summary>Mantle's own photos: <c>assets/backgrounds/catalog.json</c> with small ones in <c>thumbs</c>. Read once; never copied into his library.</summary>
public sealed partial class WallpaperPresets
{
    public const string Prefix = "builtin:", Other = "Other", All = "All";

    public bool Ok { get; private init; }
    /// "" or why there are none.
    public string Reason { get; private init; } = "";
    /// The error's code, for the log only.
    string _code = "";
    /// "" or what was left out of the list.
    public string Note { get; private init; } = "";
    public IReadOnlyList<WallpaperPreset> Items { get; private init; } = Array.Empty<WallpaperPreset>();
    public IReadOnlyList<string> Categories { get; private init; } = Array.Empty<string>();

    public static bool IsId(string? id) => id != null && id.StartsWith(Prefix, StringComparison.Ordinal) && SlugRe().IsMatch(id.AsSpan(Prefix.Length));

    static string IdOf(string file) => Prefix + Path.GetFileNameWithoutExtension(file).ToLowerInvariant();

    public static WallpaperPresets Load(string dir)
    {
        static WallpaperPresets None(string why, string code = "") => new() { Reason = why, _code = code };
        string list = Path.Combine(dir, "catalog.json");
        JsonNode? node;
        try {
            if (!System.IO.File.Exists(list)) return None("the list of built-in wallpapers (catalog.json) is missing from this copy of Mantle");
            node = JsJson.Parse(JsJson.DecodeUtf8(System.IO.File.ReadAllBytes(list)));
        } catch (JsonException e) { return None($"the list of built-in wallpapers could not be read ({JsonWithComments.JsonWhy(e)})"); }
        catch (Exception e) { return None($"the list of built-in wallpapers could not be read ({WallpaperPaths.Why(e)})", SafeFile.Code(e)); }
        if (node is not JsonArray a) return None("the list of built-in wallpapers is damaged: it is not a list");
        var items = new List<WallpaperPreset>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int damaged = 0, twice = 0;
        foreach (var n in a) {
            var o = n as JsonObject;
            string file = o.Str("file");
            if (!FileRe().IsMatch(file) || !IsId(IdOf(file))) { damaged++; continue; }
            if (!ids.Add(IdOf(file))) { twice++; continue; }
            string Or(string key, string otherwise, int max) => WallpaperProps.Cut(o.Str(key) is { Length: > 0 } s ? s : otherwise, max);
            string url = o.Str("url");
            items.Add(new WallpaperPreset(IdOf(file), Or("title", Path.GetFileNameWithoutExtension(file), 120), Or("category", Other, 40), Or("credit", "", 120),
                HttpsRe().IsMatch(url) ? url : "", Path.Combine(dir, file), Path.Combine(dir, "thumbs", file)));
        }
        var notes = new List<string>();
        if (damaged > 0) notes.Add($"{damaged} line{(damaged == 1 ? " was" : "s were")} damaged and left out");
        if (twice > 0) notes.Add($"{twice} photo{(twice == 1 ? " was" : "s were")} listed twice and shown once");
        return new WallpaperPresets {
            Ok = items.Count > 0, Reason = items.Count > 0 ? "" : "the list of built-in wallpapers has no usable photos in it",
            Note = notes.Count == 0 ? "" : $"In the list of built-in wallpapers, {string.Join(" and ", notes)}.",
            Items = items, Categories = items.Select(i => i.Category).Distinct(StringComparer.Ordinal).ToArray(),
        };
    }

    /// <summary>The photo with this id; a stand-in that says why when it is no longer there; null when it is not a built-in's id.</summary>
    public WallpaperPreset? Find(string? id)
    {
        if (!IsId(id)) return null;
        if (Items.FirstOrDefault(i => i.Id == id) is { } it) return it;
        string slug = SepRe().Replace(id![Prefix.Length..], " ").Trim();
        string title = slug == "" ? id[Prefix.Length..] : char.ToUpperInvariant(slug[0]) + slug[1..];
        return new WallpaperPreset(id, title, "", "", "", "", "",
            Ok ? "it is no longer one of Mantle's built-in wallpapers. Pick another one" : "Mantle's built-in wallpapers cannot be read: " + Reason);
    }

    public static WallpaperHealth Health(WallpaperPreset p)
    {
        if (p.Gone != "") return WallpaperHealth.No(p.Gone);
        string n = Path.GetFileName(p.File);
        try {
            if (Directory.Exists(p.File)) return WallpaperHealth.No($"its photo \"{n}\" is not a file");
            var f = new FileInfo(p.File);
            if (!f.Exists) return WallpaperHealth.No($"its photo \"{n}\" is missing from Mantle's built-in wallpapers folder");
            return f.Length == 0 ? WallpaperHealth.No($"its photo \"{n}\" is empty") : WallpaperHealth.Fine;
        } catch (Exception e) { return WallpaperHealth.No($"its photo \"{n}\" could not be read ({WallpaperPaths.Why(e)})"); }
    }

    /// <summary>The small picture for a card, and a note when the full photo stands in for it. Null when neither is there.</summary>
    public static (string? File, string Note) Thumb(WallpaperPreset p)
    {
        static bool Usable(string f) { try { return f != "" && new FileInfo(f) is { Exists: true, Length: > 0 }; } catch (Exception) { return false; } }
        if (Usable(p.Thumb)) return (p.Thumb, "");
        return Usable(p.File) ? (p.File, "Its small preview is missing, so the full photo is shown instead.") : (null, "");
    }

    /// <summary>A random usable photo of a category (null, "" or All = any), not <paramref name="notId"/> unless it is the only one; or why there is none.</summary>
    public (WallpaperPreset? Pick, string Reason) Shuffle(string? category, string? notId, double random)
    {
        if (!Ok) return (null, "the built-in wallpapers cannot be read: " + Reason);
        bool any = string.IsNullOrEmpty(category) || category == All;
        if (!any && !Categories.Contains(category)) return (null, $"there is no built-in category \"{WallpaperProps.Cut(category!, 40)}\"");
        var pool = Items.Where(i => (any || i.Category == category) && Health(i).Ok).ToArray();
        if (pool.Length > 1) pool = pool.Where(i => i.Id != notId).ToArray();
        if (pool.Length == 0) return (null, any ? "none of the built-in photos can be used right now" : $"none of the {category} photos can be used right now");
        return (pool[Math.Clamp((int)(random * pool.Length), 0, pool.Length - 1)], "");
    }

    /// For the log at start.
    public string StartLine() => Ok ? $"built-in wallpapers: {Items.Count}{(Items.Count(i => !Health(i).Ok) is > 0 and int bad ? $" ({bad} unusable)" : "")}" : "built-in wallpapers unavailable: " + Reason + (_code == "" ? "" : $" [{_code}]");

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]*\.(?:jpe?g|png|webp)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex FileRe();
    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,63}\z")] private static partial Regex SlugRe();
    [GeneratedRegex(@"^https://[^\s""'<>]+\z")] private static partial Regex HttpsRe();
    [GeneratedRegex("[-_.]+")] private static partial Regex SepRe();
}
