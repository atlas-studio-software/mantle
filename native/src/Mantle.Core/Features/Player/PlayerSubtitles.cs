using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Player;

/// <summary>A subtitle file beside a video. Lang is its code ("en") or null.</summary>
public sealed record SubtitleFile(string Path, string? Lang, string Label);
/// <summary>One line on screen from Start to End, in seconds. Text has no markup and may hold line breaks.</summary>
public readonly record struct Cue(double Start, double End, string Text);
/// <summary>Reason: why there are no cues, in words.</summary>
public sealed record SubtitleText(IReadOnlyList<Cue> Cues, string? Reason)
{
    /// <summary>The words on screen at a moment (two that overlap are both shown), or null.</summary>
    public string? At(double seconds)
    {
        string? s = null;
        foreach (var c in Cues) {
            if (c.Start > seconds) break;
            if (seconds < c.End) s = s is null ? c.Text : s + "\n" + c.Text;
        }
        return s;
    }

    /// <summary>When the words on screen change next, or null after the last one.</summary>
    public double? NextChange(double seconds)
    {
        double? next = null;
        foreach (var c in Cues) {
            if (c.Start > seconds) { if (next is null || c.Start < next) next = c.Start; break; }
            if (c.End > seconds && (next is null || c.End < next)) next = c.End;
        }
        return next;
    }
}

/// <summary>.srt and .vtt files with the video's name (lib/features/_player-probe.js, player.js#subs).</summary>
public static partial class PlayerSubtitles
{
    public const int MaxBytes = 2 * 1024 * 1024;
    const int MaxFiles = 50;

    static readonly Dictionary<string, string> Langs = new(StringComparer.Ordinal) {
        ["en"] = "English", ["eng"] = "English", ["fr"] = "French", ["fre"] = "French", ["fra"] = "French", ["es"] = "Spanish", ["spa"] = "Spanish", ["de"] = "German", ["ger"] = "German", ["deu"] = "German",
        ["it"] = "Italian", ["ita"] = "Italian", ["pt"] = "Portuguese", ["por"] = "Portuguese", ["ja"] = "Japanese", ["jpn"] = "Japanese", ["ko"] = "Korean", ["kor"] = "Korean", ["zh"] = "Chinese", ["chi"] = "Chinese",
        ["zho"] = "Chinese", ["ru"] = "Russian", ["rus"] = "Russian", ["nl"] = "Dutch", ["sv"] = "Swedish", ["pl"] = "Polish", ["ar"] = "Arabic", ["hi"] = "Hindi" };

    /// <summary>What to call a subtitle file, or null when it is not this video's. <paramref name="video"/> is the video's name without its ending.</summary>
    public static (string? Lang, string Label)? LabelOf(string video, string file)
    {
        string b = video.ToLowerInvariant(), f = file.ToLowerInvariant();
        if (!f.EndsWith(".srt", StringComparison.Ordinal) && !f.EndsWith(".vtt", StringComparison.Ordinal)) return null;
        f = f[..^4];
        if (f == b) return (null, "Subtitles");
        if (!f.StartsWith(b + ".", StringComparison.Ordinal)) return null;
        var parts = f[(b.Length + 1)..].Split('.');
        string? code = parts.FirstOrDefault(Langs.ContainsKey);
        string extra = string.Join(' ', parts.Where(x => x != code).Select(x => x is "sdh" or "cc" ? "SDH" : x));
        return (code, (code is null ? "Subtitles" : Langs[code]) + (extra.Length > 0 ? " (" + extra + ")" : ""));
    }

    /// <summary>The subtitle files beside a video, and why its folder could not be looked in.</summary>
    public static (IReadOnlyList<SubtitleFile> Files, string? Reason) Beside(string video)
    {
        string? dir = Path.GetDirectoryName(video);
        string name = Path.GetFileNameWithoutExtension(video);
        if (string.IsNullOrEmpty(dir) || name.Length == 0) return ([], null);
        var found = new List<SubtitleFile>();
        try {
            foreach (string f in Directory.EnumerateFiles(dir)) {
                if (LabelOf(name, Path.GetFileName(f)) is { } l) found.Add(new(f, l.Lang, l.Label));
                if (found.Count >= MaxFiles) break;
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) {
            return ([], "its folder could not be read for subtitles");
        }
        found.Sort((a, b) => PlayerFormats.Natural(Path.GetFileName(a.Path), Path.GetFileName(b.Path)));
        return (found, null);
    }

    public static SubtitleText Load(string path)
    {
        try {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (s.Length > MaxBytes) return new([], "the subtitle file is over 2 MB");
            var b = new byte[(int)s.Length];
            int n = s.ReadAtLeast(b, b.Length, false);
            var cues = Parse(Decode(b.AsSpan(0, n)));
            return new(cues, cues.Count == 0 ? "there are no timed lines in the subtitle file" : null);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) {
            return new([], "it could not be read (" + PlayerReader.Words(e) + ")");
        }
    }

    public static string Decode(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 2 && b[0] == 0xff && b[1] == 0xfe) return Encoding.Unicode.GetString(b[2..]);
        if (b.Length >= 2 && b[0] == 0xfe && b[1] == 0xff) return Encoding.BigEndianUnicode.GetString(b[2..]);
        if (b.StartsWith("\ufeff"u8)) b = b[3..];
        return System.Text.Unicode.Utf8.IsValid(b) ? Encoding.UTF8.GetString(b) : Encoding.Latin1.GetString(b);
    }

    static string Lines(string text) => text.TrimStart('\ufeff').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    /// <summary>SRT as WebVTT: a header, points for commas, no cue numbers. A VTT passes through.</summary>
    public static string ToVtt(string text)
    {
        string t = Lines(text);
        if (t.StartsWith("WEBVTT", StringComparison.Ordinal)) return t;
        var sb = new StringBuilder("WEBVTT\n");
        foreach (var c in Parse(t)) sb.Append('\n').Append(Stamp(c.Start)).Append(" --> ").Append(Stamp(c.End)).Append('\n').Append(c.Text.Replace("&", "&amp;").Replace("<", "&lt;")).Append('\n');
        return sb.ToString();
        static string Stamp(double s) => TimeSpan.FromMilliseconds(Math.Round(s * 1000)) is var x ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(int)x.TotalHours:00}:{x.Minutes:00}:{x.Seconds:00}.{x.Milliseconds:000}") : "";
    }

    /// <summary>The timed lines of an SRT or a VTT, in order. A block that makes no sense is left out.</summary>
    public static IReadOnlyList<Cue> Parse(string text)
    {
        var cues = new List<Cue>();
        var lines = Lines(text).Split('\n');
        for (int i = 0; i < lines.Length; i++) {
            int arrow = lines[i].IndexOf("-->", StringComparison.Ordinal);
            if (arrow < 0 || Time(lines[i].AsSpan(0, arrow)) is not { } from || Time(lines[i].AsSpan(arrow + 3)) is not { } to) continue;
            var body = new StringBuilder();
            while (i + 1 < lines.Length && lines[i + 1].Trim().Length > 0 && !lines[i + 1].Contains("-->", StringComparison.Ordinal)) body.Append(body.Length > 0 ? "\n" : "").Append(lines[++i].Trim());
            string s = WebUtility.HtmlDecode(Markup().Replace(body.ToString(), "")).Trim();
            if (to > from && s.Length > 0) cues.Add(new(from, to, s));
        }
        return cues.OrderBy(c => c.Start).ToList();
    }

    /// <summary>"01:02:03,500", "02:03.500 line:0": seconds, or null.</summary>
    static double? Time(ReadOnlySpan<char> s)
    {
        s = s.Trim();
        int sp = s.IndexOfAny(' ', '\t');
        if (sp > 0) s = s[..sp];
        double total = 0, part = 0, unit = 0;
        int colons = 0, digits = 0;
        foreach (char c in s) {
            if (char.IsAsciiDigit(c)) { if (unit > 0) { part += (c - '0') * unit; unit /= 10; } else { part = part * 10 + (c - '0'); if (++digits > 4) return null; } }
            else if (c == ':' && unit == 0 && digits > 0 && ++colons <= 2) { total = (total + part) * 60; part = 0; digits = 0; }
            else if (c is '.' or ',' && unit == 0 && digits > 0) unit = 0.1;
            else return null;
        }
        return colons > 0 && digits > 0 ? total + part : null;
    }

    [GeneratedRegex(@"</?[a-zA-Z][^<>\n]{0,200}>|<\d[\d:.]{0,20}>|\{\\[^}\n]{0,200}\}")] private static partial Regex Markup();
}
