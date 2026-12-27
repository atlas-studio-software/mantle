using System;
using System.Collections.Generic;
using System.Globalization;

namespace Mantle.Core.Features.Player;

public enum TrackType { Video, Audio, Text }

/// <summary>One track in a file. Codec is one of <see cref="PlayerFormats.Codecs"/>'s ids, or null when it is not known; Raw is what the file called it.</summary>
public sealed record MediaTrack(TrackType Type, string? Codec, string Raw)
{
    public string Label => PlayerFormats.CodecLabel(Codec, Raw);
}

/// <summary>Label: what to call it. How: what would make it play, when there is something.</summary>
public sealed record CodecInfo(string Label, string? How = null);

/// <summary>
/// The names of things (lib/features/_player-probe.js): kinds by extension, codecs, containers, natural order, the clock.
/// Nothing here says what can play: that is Windows' answer (IPlayerWindows).
/// </summary>
public static class PlayerFormats
{
    public const string Video = "video", Audio = "audio", Subtitle = "subtitle";

    static readonly HashSet<string> VideoExt = new(StringComparer.Ordinal) { "mp4", "m4v", "mov", "mkv", "webm", "avi", "wmv", "asf", "flv", "mpg", "mpeg", "m2ts", "mts", "ts", "3gp", "ogv", "vob", "divx", "rm", "rmvb" };
    static readonly HashSet<string> AudioExt = new(StringComparer.Ordinal) { "mp3", "m4a", "aac", "flac", "wav", "ogg", "oga", "opus", "wma", "aiff", "aif", "ape", "mka", "ac3", "dts", "amr", "mid", "midi", "weba" };
    static readonly HashSet<string> SubExt = new(StringComparer.Ordinal) { "srt", "vtt" };

    public static IReadOnlyCollection<string> VideoExtensions => VideoExt;
    public static IReadOnlyCollection<string> AudioExtensions => AudioExt;

    /// <summary>Never listed by a library scan: TypeScript sources share the extension.</summary>
    public static bool LibrarySkips(string path) => ExtOf(path) == "ts";

    /// <summary>"mp4" for C:\a\b.MP4; "" when there is none (or more than five letters).</summary>
    public static string ExtOf(string? path)
    {
        if (path is null) return "";
        int dot = path.LastIndexOf('.');
        int n = path.Length - dot - 1;
        if (dot < 0 || n is < 1 or > 5) return "";
        for (int i = dot + 1; i < path.Length; i++) if (!char.IsAsciiLetterOrDigit(path[i])) return "";
        return path[(dot + 1)..].ToLowerInvariant();
    }

    public static string? KindOf(string? path)
    {
        string e = ExtOf(path);
        return VideoExt.Contains(e) ? Video : AudioExt.Contains(e) ? Audio : SubExt.Contains(e) ? Subtitle : null;
    }

    const string WebMedia = "Install \"Web Media Extensions\" from the Microsoft Store";
    public static readonly IReadOnlyDictionary<string, CodecInfo> Codecs = new Dictionary<string, CodecInfo>(StringComparer.Ordinal) {
        ["h264"] = new("H.264"),
        ["hevc"] = new("HEVC (H.265)", "HEVC plays only where Windows can decode it: install \"HEVC Video Extensions\" from the Microsoft Store"),
        ["av1"] = new("AV1", "Install \"AV1 Video Extension\" from the Microsoft Store"),
        ["vp9"] = new("VP9", "Install \"VP9 Video Extensions\" from the Microsoft Store"), ["vp8"] = new("VP8", "Install \"VP9 Video Extensions\" from the Microsoft Store"),
        ["theora"] = new("Theora", WebMedia), ["mpeg4"] = new("MPEG-4 Part 2 (DivX/Xvid)"),
        ["mpeg2"] = new("MPEG-2 video", "Install \"MPEG-2 Video Extension\" from the Microsoft Store"), ["mpeg1"] = new("MPEG-1 video"),
        ["mjpeg"] = new("Motion JPEG"), ["wmv"] = new("Windows Media Video"), ["vc1"] = new("VC-1"), ["prores"] = new("Apple ProRes"), ["realvideo"] = new("RealVideo"),
        ["aac"] = new("AAC"), ["mp3"] = new("MP3"), ["mp2"] = new("MPEG audio layer 2"), ["opus"] = new("Opus"), ["vorbis"] = new("Vorbis", WebMedia),
        ["flac"] = new("FLAC"), ["pcm"] = new("PCM"), ["alac"] = new("Apple Lossless (ALAC)"), ["ac3"] = new("Dolby Digital (AC-3)"), ["eac3"] = new("Dolby Digital Plus (E-AC-3)"),
        ["dts"] = new("DTS"), ["truehd"] = new("Dolby TrueHD"), ["wma"] = new("Windows Media Audio"), ["adpcm"] = new("ADPCM"), ["amr"] = new("AMR"),
        ["ape"] = new("Monkey's Audio (APE)"), ["midi"] = new("MIDI"), ["realaudio"] = new("RealAudio"),
        ["srt"] = new("SRT text"), ["ass"] = new("SSA/ASS text"), ["webvtt"] = new("WebVTT"), ["pgs"] = new("Blu-ray picture subtitles (PGS)"),
        ["vobsub"] = new("DVD picture subtitles (VobSub)"), ["movtext"] = new("MP4 text"),
    };

    public static string CodecLabel(string? codec, string? raw) =>
        codec is not null && Codecs.TryGetValue(codec, out var c) ? c.Label : string.IsNullOrEmpty(raw) ? "an unknown codec" : "an unknown codec (" + raw + ")";

    static readonly Dictionary<string, string> ContainerNames = new(StringComparer.Ordinal) {
        ["mp4"] = "MP4", ["mov"] = "QuickTime (MOV)", ["webm"] = "WebM", ["mkv"] = "Matroska (MKV)", ["ogg"] = "Ogg", ["mp3"] = "MP3", ["flac"] = "FLAC", ["wav"] = "WAV", ["adts"] = "AAC",
        ["avi"] = "AVI", ["asf"] = "Windows Media (ASF)", ["mpegts"] = "MPEG transport stream", ["mpegps"] = "MPEG program stream (DVD/MPG)", ["flv"] = "Flash video (FLV)", ["rm"] = "RealMedia",
        ["aiff"] = "AIFF", ["ac3"] = "raw Dolby Digital", ["dts"] = "raw DTS", ["ape"] = "Monkey's Audio", ["midi"] = "MIDI", ["amr"] = "AMR",
    };
    public static string ContainerLabel(string container) => ContainerNames.TryGetValue(container, out var n) ? n : "an unknown format";

    /// <summary>"Ep 2" before "Ep 10", case-blind.</summary>
    public static int Natural(string? a, string? b)
    {
        string x = (a ?? "").ToLowerInvariant(), y = (b ?? "").ToLowerInvariant();
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length) {
            var p = Run(x, ref i, out bool pn);
            var q = Run(y, ref j, out bool qn);
            int d;
            if (pn && qn) {
                p = p.TrimStart('0'); q = q.TrimStart('0');
                d = p.Length != q.Length ? p.Length - q.Length : p.CompareTo(q, StringComparison.Ordinal);
            } else d = p.CompareTo(q, StringComparison.Ordinal);
            if (d != 0) return d < 0 ? -1 : 1;
        }
        return (x.Length - i).CompareTo(y.Length - j);

        static ReadOnlySpan<char> Run(string s, ref int at, out bool digits)
        {
            int from = at;
            digits = char.IsAsciiDigit(s[at]);
            while (at < s.Length && char.IsAsciiDigit(s[at]) == digits) at++;
            return s.AsSpan(from, at - from);
        }
    }

    /// <summary>0:00, 1:05, 1:02:05; "--:--" when there is no time.</summary>
    public static string Clock(double seconds)
    {
        if (!(seconds >= 0) || double.IsInfinity(seconds) || seconds > 1e9) return "--:--";
        long t = (long)seconds;
        var c = CultureInfo.InvariantCulture;
        return t >= 3600 ? string.Create(c, $"{t / 3600}:{t / 60 % 60:00}:{t % 60:00}") : string.Create(c, $"{t / 60}:{t % 60:00}");
    }
}
