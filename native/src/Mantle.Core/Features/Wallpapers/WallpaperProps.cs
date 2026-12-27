using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>One thing he can change on a wallpaper. Types are Lively's: slider, checkbox, dropdown, scalerDropdown, color, folderDropdown, textbox, button, label.</summary>
public sealed record WallpaperProp(string Name, string Type, string Text, JsonNode? Default, double Min, double Max, double Step,
    IReadOnlyList<string> Items, string Folder, string Filter, string Help);

/// <summary>How the desktop draws a picture or video: <paramref name="Fit"/> is none, fill, contain or cover; colour changes are 0 when there are none.</summary>
/// <param name="Saturate">1 = as it is</param>
/// <param name="HueDegrees">0 = as it is</param>
/// <param name="Brightness">1 = as it is</param>
/// <param name="Contrast">1 = as it is</param>
/// <param name="Rate">1 = normal speed</param>
public sealed record WallpaperLook(string Fit, double Saturate, int HueDegrees, double Brightness, double Contrast, double Rate)
{
    public static readonly WallpaperLook Plain = new("cover", 1, 0, 1, 1, 1);
    public bool HasFilter => Saturate != 1 || HueDegrees != 0 || Brightness != 1 || Contrast != 1;
}

/// <summary>An item's properties, its values (his, over the defaults), and why there are none ("" when that is simply so).</summary>
public sealed record WallpaperPropSet(IReadOnlyList<WallpaperProp> Props, JsonObject Values, string Reason);

public static partial class WallpaperProps
{
    static readonly string[] FitNames = { "None", "Stretch", "Fit", "Fill" };
    static readonly WallpaperProp Scaler = new("scaler", "scalerDropdown", "Fit", JsonValue.Create(3), 0, 0, 1, FitNames, "", "",
        "None: actual size. Stretch: fill the screen, ignoring shape. Fit: whole picture, bars if needed. Fill: cover the screen, cropping the edges.");

    static WallpaperProp Slide(string name, string text, double min, double max, double step, double def)
        => new(name, "slider", text, JsonValue.Create(def), min, max, step, Array.Empty<string>(), "", "", "");

    static readonly WallpaperProp[] ForVideo = {
        Slide("speed", "Speed", 0.25, 5, 0.01, 1), Scaler,
        Slide("saturation", "Saturation", -100, 100, 1, 0), Slide("hue", "Hue", -100, 100, 1, 0),
        Slide("brightness", "Brightness", -100, 100, 1, 0), Slide("contrast", "Contrast", -100, 100, 1, 0),
    };
    static readonly WallpaperProp[] ForPicture = { Scaler };

    /// <summary>An item's properties. Only a web wallpaper reads its folder for them.</summary>
    public static WallpaperPropSet For(WallpaperItem item, string itemDir)
    {
        IReadOnlyList<WallpaperProp> props = Array.Empty<WallpaperProp>();
        string why = "";
        if (item.Type == WallpaperKinds.Video) props = ForVideo;
        else if (item.Type is WallpaperKinds.Picture or WallpaperKinds.Gif) props = ForPicture;
        else if (item.Type == WallpaperKinds.Web) {
            var (node, error) = JsonWithComments.Read(Path.Combine(itemDir, "LivelyProperties.json"));
            if (error != null) why = "its LivelyProperties.json could not be read: " + error;
            else if (node is JsonObject o) props = o.Where(k => k.Value is JsonObject).Select(k => Read(k.Key, (JsonObject)k.Value!)).ToArray();
        }
        var values = new JsonObject();
        var saved = item.Values;
        foreach (var p in props) {
            if (saved.TryGetPropertyValue(p.Name, out var v) && v != null) values[p.Name] = v.DeepClone();
            else if (p.Default != null) values[p.Name] = p.Default.DeepClone();
        }
        return new WallpaperPropSet(props, values, why);
    }

    static WallpaperProp Read(string name, JsonObject d) => new(name, d.Str("type"), d.Str("text"), d["value"]?.DeepClone(),
        d.Num("min") ?? 0, d.Num("max") ?? 100, d.Num("step") ?? 1,
        d.Arr("items")?.Select(Loose.Text).ToArray() ?? Array.Empty<string>(), d.Str("folder"), d.Str("filter"), d.Str("help"));

    /// <summary>What a web page is told: every value that is a setting, a folder choice as its path inside the wallpaper.</summary>
    public static IReadOnlyList<KeyValuePair<string, JsonNode?>> Sendable(WallpaperPropSet set)
    {
        var list = new List<KeyValuePair<string, JsonNode?>>();
        foreach (var p in set.Props) {
            if (p.Type is "label" or "button" || !set.Values.TryGetPropertyValue(p.Name, out var v)) continue;
            if (p.Type == "folderDropdown") {
                string file = Loose.Text(v);
                if (file == "") continue;
                v = JsonValue.Create($"{p.Folder.Replace('\\', '/').TrimEnd('/')}/{file}");
            }
            list.Add(new(p.Name, v?.DeepClone()));
        }
        return list;
    }

    /// <summary>The files a folder choice offers, by name. Empty when the folder is outside the wallpaper or cannot be read.</summary>
    public static IReadOnlyList<string> FolderOptions(string itemDir, WallpaperProp p)
    {
        if (WallpaperPaths.Resolve(itemDir, p.Folder == "" ? "." : p.Folder) is not string dir) return Array.Empty<string>();
        var ends = (p.Filter == "" ? "*.*" : p.Filter).Split('|').Select(f => f.Trim().ToLowerInvariant()).Select(f => f.StartsWith('*') ? f[1..] : f).Where(f => f != "").ToArray();
        try {
            return Directory.EnumerateFileSystemEntries(dir).Select(f => Path.GetFileName(f)!)
                .Where(f => ends.Contains(".*") || ends.Any(e => f.ToLowerInvariant().EndsWith(e, StringComparison.Ordinal)))
                .OrderBy(f => f, StringComparer.Ordinal).ToArray();
        } catch (Exception) { return Array.Empty<string>(); }
    }

    /// <summary>A value as it may be saved, or why it is refused.</summary>
    public static (JsonNode? Value, string? Refusal) Coerce(WallpaperProp p, JsonNode? v, string itemDir)
    {
        string Named(string other) => p.Text != "" ? p.Text : other;
        switch (p.Type) {
            case "slider":
                return AsNumber(v) is double n ? (JsonValue.Create(Math.Min(p.Max, Math.Max(p.Min, n))), null) : (null, $"\"{Named("that slider")}\" needs a number");
            case "checkbox": return (JsonValue.Create(Truthy(v)), null);
            case "dropdown" or "scalerDropdown":
                return AsNumber(v) is double at && Math.Floor(at + 0.5) is var i && i >= 0 && i < p.Items.Count
                    ? (JsonValue.Create(i), null) : (null, $"\"{Named("that list")}\" has no choice number {Loose.Text(v)}");
            case "color":
                string c = Loose.Text(v);
                return ColorRe().IsMatch(c) ? (JsonValue.Create(c), null) : (null, $"\"{Cut(c, 40)}\" is not a colour like #1a2b3c");
            case "folderDropdown":
                string f = Loose.Text(v);
                return FolderOptions(itemDir, p).Contains(f) ? (JsonValue.Create(f), null) : (null, $"\"{Cut(f, 120)}\" is not in the wallpaper's {p.Folder} folder");
            case "textbox": return (JsonValue.Create(Cut(Loose.Text(v), 2000)), null);
            case "button": return (JsonValue.Create(true), null);
            default: return (null, $"Mantle does not know how to set a \"{p.Type}\" property");
        }
    }

    /// <summary>What the values mean for a picture, GIF or video. A value that makes no sense counts as its default.</summary>
    public static WallpaperLook LookFor(string type, JsonObject values)
    {
        string fit = (values.Num("scaler") ?? 3) switch { 0 => "none", 1 => "fill", 2 => "contain", _ => "cover" };
        if (type != WallpaperKinds.Video) return WallpaperLook.Plain with { Fit = fit };
        double At(string k) => Math.Round(Math.Max(0, 1 + (values.Num(k) ?? 0) / 100), 2);
        double speed = values.Num("speed") is double s && s != 0 ? s : 1;
        return new WallpaperLook(fit, At("saturation"), (int)Math.Floor((values.Num("hue") ?? 0) * 1.8 + 0.5), At("brightness"), At("contrast"), Math.Clamp(speed, 0.25, 5));
    }

    internal static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    static double? AsNumber(JsonNode? v)
        => Loose.Num(v) ?? (double.TryParse(Loose.Text(v), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : null);

    static bool Truthy(JsonNode? v) => v is JsonValue j && (j.TryGetValue(out bool b) ? b : Loose.Num(v) is double d ? d != 0 : Loose.Text(v) != "");

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?\z")] private static partial Regex ColorRe();
}
