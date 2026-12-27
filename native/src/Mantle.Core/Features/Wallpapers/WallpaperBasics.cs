using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.Core.Data;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>A yes, or a no with the reason in plain words ("" when Ok).</summary>
public readonly record struct WallpaperHealth(bool Ok, string Reason)
{
    public static readonly WallpaperHealth Fine = new(true, "");
    public static WallpaperHealth No(string reason) => new(false, reason);
}

/// <summary>What a wallpaper is, from its file name; and what to call it.</summary>
public static class WallpaperKinds
{
    public const string Video = "video", Gif = "gif", Picture = "picture", Web = "web";

    /// The type for a file name, or null when Mantle cannot play it.
    public static string? FromFile(string file) => Ext(file) switch {
        ".mp4" or ".m4v" or ".webm" or ".ogv" or ".mov" or ".mkv" => Video,
        ".gif" => Gif,
        ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp" or ".avif" => Picture,
        _ => null,
    };

    public static string Ext(string file)
    {
        try { return Path.GetExtension(file).ToLowerInvariant(); } catch (ArgumentException) { return ""; }
    }

    public static string Label(string? type) => type switch { Video => "Video", Gif => "GIF", Picture => "Picture", Web => "Web", _ => "Unknown" };
}

/// <summary>Ids are folder names, so only plain ones are accepted.</summary>
public static class WallpaperIds
{
    public static bool Safe(string? id)
    {
        // A dot first is Mantle's own (.removed, .adding-…); Windows drops one at the end, which would name another folder.
        if (string.IsNullOrEmpty(id) || id.Length > 64 || id[0] == '.' || id[^1] == '.') return false;
        bool other = false;
        foreach (char c in id) {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')) return false;
            if (c != '.') other = true;
        }
        return other;
    }

    /// <summary><c>m</c> + base 36 milliseconds + 6 hex digits (lib/wallpaper-lively.js#newId).</summary>
    public static string New(long unixMs, string hex6) => "m" + Base36(unixMs) + hex6;

    public static string RandomHex6() => Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();

    /// <summary>A Lively folder name as an id: itself in lower case when safe, else a short hash of it, so the same folder always gets the same id.</summary>
    public static string ForLively(string name)
    {
        string low = name.ToLowerInvariant();
        return Safe(low) ? low : "l" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(name))).ToLowerInvariant()[..12];
    }

    static string Base36(long n)
    {
        if (n <= 0) return "0";
        var sb = new StringBuilder();
        for (; n > 0; n /= 36) sb.Insert(0, "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(n % 36)]);
        return sb.ToString();
    }
}

/// <summary>Paths and plain words shared by the wallpaper library.</summary>
public static partial class WallpaperPaths
{
    /// <summary>Is <paramref name="child"/> the folder itself or inside it? By name only: neither path is opened.</summary>
    public static bool Inside(string parent, string child)
    {
        try {
            string p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)), c = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child));
            return c.Equals(p, StringComparison.OrdinalIgnoreCase)
                || c.StartsWith(p.EndsWith('\\') ? p : p + "\\", StringComparison.OrdinalIgnoreCase);
        } catch (Exception) { return false; }
    }

    /// <summary>The full path of a file named in a record, or null when it is empty, unusable or outside <paramref name="dir"/>.</summary>
    public static string? Resolve(string dir, string? rel)
    {
        if (string.IsNullOrEmpty(rel) || rel.Contains('\0')) return null;
        try {
            string full = Path.GetFullPath(Path.Combine(dir, rel));
            return full.AsSpan(2).Contains(':') || !Inside(dir, full) ? null : full;
        } catch (Exception) { return null; }
    }

    /// <summary>A junction or symbolic link. A OneDrive placeholder is a reparse point too, but it is a real file, so it is not one of these.</summary>
    public static bool IsLink(FileSystemInfo f) => (f.Attributes & FileAttributes.ReparsePoint) != 0 && f.LinkTarget != null;

    /// <summary>An error in plain words for him. The code itself never reaches him: who has a log writes it there (<see cref="WallpaperFiles.Why(string, string)"/>).</summary>
    public static string Why(Exception e) => Why(SafeFile.Code(e));

    /// <summary>A code in plain words. What is a sentence already (the gate's refusal, "it was stopped") stays as it is.</summary>
    public static string Why(string code) => Bare(code) switch {
        "EBUSY" => "another app is using it",
        "EPERM" or "EACCES" => "Windows did not allow it",
        "ENOENT" => "it is gone",
        "ENOSPC" => "the disk is full",
        "EIO" => "the disk could not read or write it",
        "EEXIST" => "there is already something by that name",
        "ENAMETOOLONG" => "its name is too long for Windows",
        _ => IsCode(code) ? "Windows could not do it" : code,
    };

    /// A code or an error's type name, so not a sentence. "EPERM (after 5 tries)" is one too: that is how <see cref="SafeFile"/> says it tried again.
    internal static bool IsCode(string s) => !Bare(s).Contains(' ');

    static string Bare(string code) => code.IndexOf(" (after ", StringComparison.Ordinal) is > 0 and var at && code.EndsWith(" tries)", StringComparison.Ordinal) ? code[..at] : code;

    [GeneratedRegex(@"(?:[A-Za-z]:|\\\\[^\\/\s]+)[\\/][^'""\n)]*")] private static partial Regex PathRe();
    [GeneratedRegex(@"file:///?[^\s'"")]*", RegexOptions.IgnoreCase)] private static partial Regex UrlRe();

    /// <summary>A sentence with every path and file address taken out, for the log.</summary>
    public static string Scrub(string? text) => PathRe().Replace(UrlRe().Replace(text ?? "", "<file url>"), "<path>");
}

/// <summary>JSON with comments and trailing commas, as Lively writes it.</summary>
public static class JsonWithComments
{
    /// <summary>The text with comments and trailing commas gone. Strings are left exactly as they are.</summary>
    public static string Strip(string text)
    {
        var sb = new StringBuilder(text.Length);
        int i = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
        int comma = -1;   // where in sb an undecided comma sits
        while (i < text.Length) {
            char c = text[i];
            if (c == '"') {
                comma = -1;
                int from = i++;
                while (i < text.Length && text[i] != '"') i += text[i] == '\\' ? 2 : 1;
                i = Math.Min(i + 1, text.Length);
                sb.Append(text, from, i - from);
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/') {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*') {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? text.Length : end + 2;
                continue;
            }
            if (c == ',') comma = sb.Length;
            else if (c is '}' or ']') { if (comma >= 0) sb.Remove(comma, 1); comma = -1; }
            else if (!char.IsWhiteSpace(c)) comma = -1;
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>The object in a file, or the reason there is none. A missing file is a null node and a null reason.</summary>
    public static (JsonNode? Node, string? Error) Read(string file, long maxBytes = DataFileSpec.SafetyMaxBytes)
    {
        try {
            var fi = new FileInfo(file);
            if (!fi.Exists) return (null, null);
            if (fi.Length > maxBytes) return (null, "it is too big to be a settings file");
            byte[] bytes;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                bytes = new byte[fs.Length];
                fs.ReadExactly(bytes);
            }
            return (JsJson.Parse(Strip(JsJson.DecodeUtf8(bytes))), null);
        } catch (JsonException e) { return (null, JsonWhy(e)); }
        catch (Exception e) { return (null, WallpaperPaths.Why(e)); }
    }

    /// Where the damage is, never what the file says.
    public static string JsonWhy(JsonException e)
        => e.LineNumber is long l ? string.Create(CultureInfo.InvariantCulture, $"it is not valid JSON at line {l + 1}") : "it is not valid JSON";
}

/// <summary>Loose reading of JSON that other programs or a person may have edited: a wrong type is "not there".</summary>
static class Loose
{
    public static string Str(this JsonObject? o, string key) => o != null && o.TryGetPropertyValue(key, out var n) ? Text(n) : "";

    public static string Text(JsonNode? n)
        => n is JsonValue v ? v.TryGetValue(out string? s) ? s ?? "" : Num(n) is double d ? JsJson.Number(d) : "" : "";

    public static bool Bool(this JsonObject? o, string key) => o != null && o.TryGetPropertyValue(key, out var n) && n is JsonValue v && v.TryGetValue(out bool b) && b;

    /// Any number, also one made in code from a whole number (that one does not answer to "double").
    public static double? Num(JsonNode? n)
        => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : null;

    public static double? Num(this JsonObject? o, string key) => o != null && o.TryGetPropertyValue(key, out var n) ? Num(n) : null;

    public static JsonObject? Obj(this JsonObject? o, string key) => o != null && o.TryGetPropertyValue(key, out var n) ? n as JsonObject : null;

    public static JsonArray? Arr(this JsonObject? o, string key) => o != null && o.TryGetPropertyValue(key, out var n) ? n as JsonArray : null;

    public static JsonNode? OrNull(string? s) => string.IsNullOrEmpty(s) ? null : JsonValue.Create(s);
}
