using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Mantle.Core.Features.Player;

/// <summary>What a file is. Note: why something could not be told, in words.</summary>
public sealed record MediaProbe(string Container, IReadOnlyList<MediaTrack> Tracks, double? Duration, string? Note)
{
    public string Label => Container == Unreadable ? "an unreadable file" : PlayerFormats.ContainerLabel(Container);
    public bool HasVideo => Tracks.Any(t => t.Type == TrackType.Video);
    public const string Unknown = "unknown", Unreadable = "unreadable";
    public static MediaProbe CouldNotRead(string why) => new(Unreadable, [], null, "it could not be read (" + why + ")");
}

/// <summary>
/// Bytes in, answer out (lib/features/_player-probe.js#probe). The bytes are a stranger's: every read past the end is 0, every length is
/// clamped to what is there, nesting and track counts have a ceiling, and no length in the file ever decides how much is allocated.
/// </summary>
public static class PlayerProbe
{
    const int MaxTracks = 64, MaxDepth = 8;

    /* ---- bytes: past the end is 0 ---- */
    internal static byte U8(ReadOnlySpan<byte> b, long i) => i >= 0 && i < b.Length ? b[(int)i] : (byte)0;
    internal static uint Be32(ReadOnlySpan<byte> b, long i) => (uint)U8(b, i) << 24 | (uint)U8(b, i + 1) << 16 | (uint)U8(b, i + 2) << 8 | U8(b, i + 3);
    internal static uint Le32(ReadOnlySpan<byte> b, long i) => (uint)U8(b, i + 3) << 24 | (uint)U8(b, i + 2) << 16 | (uint)U8(b, i + 1) << 8 | U8(b, i);
    internal static int Be16(ReadOnlySpan<byte> b, long i) => U8(b, i) << 8 | U8(b, i + 1);
    internal static int Le16(ReadOnlySpan<byte> b, long i) => U8(b, i + 1) << 8 | U8(b, i);
    internal static ReadOnlySpan<byte> Cut(ReadOnlySpan<byte> b, long from, long to)
    {
        int s = (int)Math.Clamp(from, 0, b.Length), e = (int)Math.Clamp(to, s, b.Length);
        return b[s..e];
    }
    internal static bool Is(ReadOnlySpan<byte> b, long i, ReadOnlySpan<byte> what) => i >= 0 && i <= b.Length - what.Length && b.Slice((int)i, what.Length).SequenceEqual(what);
    internal static string Str(ReadOnlySpan<byte> b, long i, int n) => Encoding.Latin1.GetString(Cut(b, i, i + n));
    internal static long Find(ReadOnlySpan<byte> b, ReadOnlySpan<byte> what, long from, long to)
    {
        int at = Cut(b, from, to).IndexOf(what);
        return at < 0 ? -1 : Math.Max(0, from) + at;
    }
    static bool Printable(string s) { foreach (char c in s) if (c is < ' ' or > '~') return false; return true; }
    static string Shown(string s) => Printable(s) ? s : "?";

    sealed class Found
    {
        public string Container = MediaProbe.Unknown;
        public readonly List<MediaTrack> Tracks = [];
        public double? Duration;
        public string? Note;
        public void Add(TrackType t, string? codec, string raw) { if (Tracks.Count < MaxTracks) Tracks.Add(new(t, codec, Shown(raw))); }
    }

    /* ---- MP4 / MOV ---- */
    internal readonly record struct Box(string Type, long Start, long End);
    /// <summary>The next box at <paramref name="at"/> (moved past it), or null when what is there is not one.</summary>
    internal static Box? NextBox(ReadOnlySpan<byte> b, ref long at, long end)
    {
        if (at < 0 || at + 8 > end || end > b.Length) return null;
        long i = at, hdr = 8;
        ulong size = Be32(b, i);
        if (size == 1) { if (i + 16 > end) return null; size = (ulong)Be32(b, i + 8) << 32 | Be32(b, i + 12); hdr = 16; }
        else if (size == 0) size = (ulong)(end - i);
        if (size < (ulong)hdr) return null;
        long stop = size > (ulong)(end - i) ? end : i + (long)size;
        at = stop;
        return new(Str(b, i + 4, 4), i + hdr, stop);
    }

    static readonly Dictionary<string, string> Mp4Video = new(StringComparer.Ordinal) {
        ["avc1"] = "h264", ["avc3"] = "h264", ["hvc1"] = "hevc", ["hev1"] = "hevc", ["av01"] = "av1", ["vp09"] = "vp9", ["vp08"] = "vp8", ["mp4v"] = "mpeg4", ["mjpa"] = "mjpeg", ["jpeg"] = "mjpeg",
        ["apch"] = "prores", ["apcn"] = "prores", ["apcs"] = "prores", ["apco"] = "prores", ["ap4h"] = "prores", ["mp2v"] = "mpeg2" };
    static readonly Dictionary<string, string> Mp4Audio = new(StringComparer.Ordinal) {
        ["ac-3"] = "ac3", ["ec-3"] = "eac3", ["opus"] = "opus", ["Opus"] = "opus", ["fLaC"] = "flac", ["alac"] = "alac", [".mp3"] = "mp3", ["lpcm"] = "pcm", ["sowt"] = "pcm", ["twos"] = "pcm",
        ["dtsc"] = "dts", ["dtsh"] = "dts", ["dtsl"] = "dts", ["samr"] = "amr", ["ulaw"] = "pcm", ["alaw"] = "pcm" };

    static int EsdsObject(ReadOnlySpan<byte> b, long s, long e)
    {
        long i = s + 4;                                      // version + flags
        int tag = Desc(b, ref i);
        if (tag == 0x03) {
            i += 2;
            int fl = U8(b, i++);
            if ((fl & 0x80) != 0) i += 2;
            if ((fl & 0x40) != 0) i += 1 + U8(b, i);
            if ((fl & 0x20) != 0) i += 2;
            tag = Desc(b, ref i);
        }
        return tag == 0x04 && i < e ? U8(b, i) : -1;

        static int Desc(ReadOnlySpan<byte> b, ref long i)
        {
            int tag = U8(b, i++);
            for (int k = 0; k < 4; k++) if ((U8(b, i++) & 0x80) == 0) break;
            return tag;
        }
    }

    struct Trak { public string Handler, Format; public long From, To; }
    static void WalkTrak(ReadOnlySpan<byte> b, long s, long e, int depth, ref Trak t)
    {
        if (depth > MaxDepth) return;
        long at = s;
        while (NextBox(b, ref at, e) is { } x) {
            if (x.Type is "mdia" or "minf" or "stbl") WalkTrak(b, x.Start, x.End, depth + 1, ref t);
            else if (x.Type == "hdlr") t.Handler = Str(b, x.Start + 8, 4);
            else if (x.Type == "stsd" && x.End - x.Start >= 16) { t.Format = Str(b, x.Start + 12, 4); t.From = x.Start + 8; t.To = Math.Min(x.End, x.Start + 8 + Be32(b, x.Start + 8)); }
        }
    }

    static void Moov(ReadOnlySpan<byte> b, long s, long e, Found o)
    {
        long at = s;
        while (NextBox(b, ref at, e) is { } x) {
            if (x.Type == "mvhd") {
                bool v1 = U8(b, x.Start) == 1;
                uint ts = v1 ? Be32(b, x.Start + 20) : Be32(b, x.Start + 12);
                double du = v1 ? Be32(b, x.Start + 24) * 4294967296d + Be32(b, x.Start + 28) : Be32(b, x.Start + 16);
                // All ones is the format's own word for "not known".
                if (ts != 0 && (v1 ? du < 18446744073709549568d : du < uint.MaxValue)) o.Duration = du / ts;
            }
            if (x.Type != "trak") continue;
            var t = new Trak { Handler = "", Format = "" };
            WalkTrak(b, x.Start, x.End, 0, ref t);
            if (t.Format.Length == 0) continue;
            if (t.Handler == "vide") o.Add(TrackType.Video, Mp4Video.GetValueOrDefault(t.Format), t.Format);
            else if (t.Handler == "soun") {
                string? codec = Mp4Audio.GetValueOrDefault(t.Format);
                if (t.Format == "mp4a") {
                    long es = Find(b, "esds"u8, t.From, t.To);
                    codec = (es > 0 ? EsdsObject(b, es + 4, t.To) : -1) switch { 0x6b or 0x69 => "mp3", 0xa5 => "ac3", 0xa6 => "eac3", 0xa9 => "dts", _ => "aac" };
                }
                o.Add(TrackType.Audio, codec, t.Format);
            } else if (t.Handler is "sbtl" or "text" or "subt") o.Add(TrackType.Text, t.Format switch { "tx3g" => "movtext", "wvtt" => "webvtt", _ => null }, t.Format);
        }
    }

    static void Mp4(ReadOnlySpan<byte> h, ReadOnlySpan<byte> tail, Found o)
    {
        bool moov = false;
        long at = 0;
        while (NextBox(h, ref at, h.Length) is { } x) {
            if (x.Type == "ftyp" && Is(h, x.Start, "qt  "u8)) o.Container = "mov";
            if (x.Type != "moov") continue;
            moov = true;
            // An index that starts in the first part and runs past it is read again, whole, as the second part.
            if (!Is(tail, 4, "moov"u8)) Moov(h, x.Start, x.End, o);
            break;
        }
        if (Is(tail, 4, "moov"u8)) { moov = true; long z = 0; if (NextBox(tail, ref z, tail.Length) is { } m) Moov(tail, m.Start, m.End, o); }
        else if (!moov) {
            for (int to = tail.Length; to >= 8;) {
                int i = tail[..to].LastIndexOf("moov"u8);
                if (i < 4) break;
                uint size = Be32(tail, i - 4);
                if (size >= 8 && i - 4 + (long)size <= tail.Length + 8L) { moov = true; Moov(tail, i + 4, Math.Min(tail.Length, i - 4 + (long)size), o); break; }
                to = i + 3;
            }
        }
        if (!moov) o.Note = "its index (moov) was not in the parts read";
    }

    /* ---- Matroska / WebM: the CodecID strings name every track ---- */
    static readonly (string Starts, string? Codec)[] Mkv = [
        ("V_MPEG4/ISO/AVC", "h264"), ("V_MPEGH/ISO/HEVC", "hevc"), ("V_AV1", "av1"), ("V_VP9", "vp9"), ("V_VP8", "vp8"), ("V_THEORA", "theora"), ("V_MPEG4/ISO/", "mpeg4"), ("V_MPEG2", "mpeg2"), ("V_MPEG1", "mpeg1"),
        ("V_REAL", "realvideo"), ("V_MJPEG", "mjpeg"), ("V_PRORES", "prores"), ("A_AAC", "aac"), ("A_MPEG/L3", "mp3"), ("A_MPEG/L2", "mp2"), ("A_OPUS", "opus"), ("A_VORBIS", "vorbis"), ("A_FLAC", "flac"),
        ("A_PCM", "pcm"), ("A_EAC3", "eac3"), ("A_AC3", "ac3"), ("A_DTS", "dts"), ("A_TRUEHD", "truehd"), ("A_ALAC", "alac"), ("A_REAL", "realaudio"), ("S_TEXT/UTF8", "srt"), ("S_TEXT/ASS", "ass"), ("S_TEXT/SSA", "ass"),
        ("S_ASS", "ass"), ("S_SSA", "ass"), ("S_TEXT/WEBVTT", "webvtt"), ("D_WEBVTT", "webvtt"), ("S_HDMV/PGS", "pgs"), ("S_VOBSUB", "vobsub") ];
    static void Matroska(ReadOnlySpan<byte> h, Found o)
    {
        long dt = Find(h, [0x42, 0x82], 0, 64);
        if (dt >= 0 && Str(h, dt + 3, U8(h, dt + 2) & 0x7f) == "webm") o.Container = "webm";
        for (int i = 0; i < h.Length - 4; i++) {
            if (h[i] != 0x86) continue;
            int sz = h[i + 1], n = sz & 0x7f;
            if ((sz & 0x80) == 0 || n is < 3 or > 40) continue;            // one-byte size: every CodecID is short
            string id = Str(h, i + 2, n).TrimEnd('\0');
            if (!CodecId(id)) continue;
            string? codec = null;
            foreach (var (starts, c) in Mkv) if (id.StartsWith(starts, StringComparison.Ordinal)) { codec = c; break; }
            o.Add(id[0] == 'V' ? TrackType.Video : id[0] == 'A' ? TrackType.Audio : TrackType.Text, codec, id);
            i += n + 1;
        }
        if (o.Tracks.Count == 0) o.Note = "its track list was not in the part read";
    }
    static bool CodecId(string id)
    {
        if (id.Length < 3 || id[0] is not ('V' or 'A' or 'S' or 'D') || id[1] != '_') return false;
        for (int i = 2; i < id.Length; i++) if (!(char.IsAsciiLetterUpper(id[i]) || char.IsAsciiDigit(id[i]) || id[i] is '.' or '_' or '/' or '-')) return false;
        return true;
    }

    /* ---- AVI, ASF, WAV: the same format numbers ---- */
    static string? WaveTag(int tag) => tag switch {
        0x1 or 0x3 or 0xfffe => "pcm", 0x2 or 0x11 => "adpcm", 0x50 => "mp2", 0x55 => "mp3", 0xff or 0x1610 => "aac", 0x2000 => "ac3", 0x2001 => "dts", 0x161 or 0x162 or 0x163 => "wma", 0x674f => "vorbis", 0xf1ac => "flac", _ => null };
    static string? FourCc(string cc) => cc.Trim().ToUpperInvariant() switch {
        "XVID" or "DIVX" or "DX50" or "FMP4" or "MP4V" => "mpeg4", "H264" or "X264" or "AVC1" => "h264", "HEVC" or "H265" => "hevc", "MJPG" => "mjpeg", "WMV1" or "WMV2" or "WMV3" => "wmv", "WVC1" => "vc1",
        "MPG2" => "mpeg2", "VP80" => "vp8", "VP90" => "vp9", "AV01" => "av1", _ => null };
    static string Hex(int tag) => "0x" + tag.ToString("x");

    static void Avi(ReadOnlySpan<byte> h, Found o)
    {
        for (long i = 0; (i = Find(h, "strh"u8, i, h.Length)) >= 0 && o.Tracks.Count < MaxTracks; i += 4) {
            long f = Find(h, "strf"u8, i + 8, i + 404);
            if (Is(h, i + 8, "vids"u8)) {
                string cc = f >= 0 ? Str(h, f + 24, 4).Trim('\0', ' ') : "";
                if (cc.Length == 0) cc = Str(h, i + 12, 4).Trim('\0', ' ');
                o.Add(TrackType.Video, FourCc(cc), cc.Length == 0 ? "?" : cc.ToUpperInvariant());
            } else if (Is(h, i + 8, "auds"u8)) {
                int tag = f >= 0 ? Le16(h, f + 8) : -1;
                o.Add(TrackType.Audio, WaveTag(tag), tag < 0 ? "?" : Hex(tag));
            }
        }
    }

    static ReadOnlySpan<byte> AsfHead => [0x30, 0x26, 0xb2, 0x75, 0x8e, 0x66, 0xcf, 0x11, 0xa6, 0xd9, 0x00, 0xaa, 0x00, 0x62, 0xce, 0x6c];
    static ReadOnlySpan<byte> AsfStream => [0x91, 0x07, 0xdc, 0xb7, 0xb7, 0xa9, 0xcf, 0x11, 0x8e, 0xe6, 0x00, 0xc0, 0x0c, 0x20, 0x53, 0x65];
    static void Asf(ReadOnlySpan<byte> h, Found o)
    {
        for (long i = 16; (i = Find(h, AsfStream, i, h.Length)) >= 0 && i < h.Length - 110; i += 16) {
            uint st = Le32(h, i + 24);
            if (st == 0xf8699e40) { int tag = Le16(h, i + 78); o.Add(TrackType.Audio, WaveTag(tag) ?? "wma", Hex(tag)); }
            else if (st == 0xbc19efc0) { string cc = Str(h, i + 105, 4).ToUpperInvariant(); o.Add(TrackType.Video, FourCc(cc) ?? "wmv", cc); }
        }
    }

    static void Wav(ReadOnlySpan<byte> h, Found o)
    {
        long f = Find(h, "fmt "u8, 12, 4100);
        int tag = f >= 0 ? Le16(h, f + 8) : -1;
        o.Add(TrackType.Audio, WaveTag(tag), tag < 0 ? "?" : Hex(tag));
        if (f < 0) return;
        uint bps = Le32(h, f + 16);
        long d = Find(h, "data"u8, f, 8196);
        if (d >= 0 && bps != 0 && Le32(h, d + 4) is var n && n != uint.MaxValue) o.Duration = n / (double)bps;
    }

    /* ---- Ogg: every stream's first packet says its codec ---- */
    static void Ogg(ReadOnlySpan<byte> h, Found o)
    {
        long i = 0;
        while (i + 27 < h.Length && Is(h, i, "OggS"u8)) {
            int segs = U8(h, i + 26);
            long len = 0;
            for (int k = 0; k < segs; k++) len += U8(h, i + 27 + k);
            long p = i + 27 + segs;
            if ((U8(h, i + 5) & 0x02) != 0) {                              // the beginning of a stream
                if (Is(h, p, "\u0001vorbis"u8)) o.Add(TrackType.Audio, "vorbis", "vorbis");
                else if (Is(h, p, "OpusHead"u8)) o.Add(TrackType.Audio, "opus", "OpusHead");
                else if (Is(h, p, "\u007fFLAC"u8)) o.Add(TrackType.Audio, "flac", "FLAC");
                else if (U8(h, p) == 0x80 && Is(h, p + 1, "theora"u8)) o.Add(TrackType.Video, "theora", "theora");
                else if (Is(h, p, "Speex"u8)) o.Add(TrackType.Audio, null, "Speex");
            }
            i = p + len;
        }
    }

    static bool Ts(ReadOnlySpan<byte> h, int first, int packet) =>
        h.Length > first + packet && h[first] == 0x47 && h[first + packet] == 0x47 && (h.Length <= first + 2 * packet || h[first + 2 * packet] == 0x47);

    /// <param name="head">The file's first bytes.</param>
    /// <param name="tail">Its MP4 index when that sits further in (PlayerReader finds it), or its last bytes; may be empty.</param>
    public static MediaProbe Read(ReadOnlySpan<byte> head, ReadOnlySpan<byte> tail)
    {
        var h = head;
        var o = new Found();
        string s8 = Str(h, 4, 4);
        if (h.Length < 4) o.Note = "the file is empty or too short to be media";
        else if (s8 is "ftyp" or "moov" or "mdat" or "free" or "wide" or "skip") { o.Container = "mp4"; Mp4(h, tail, o); }
        else if (Is(h, 0, [0x1a, 0x45, 0xdf, 0xa3])) { o.Container = "mkv"; Matroska(h, o); }
        else if (Is(h, 0, "RIFF"u8) && Is(h, 8, "AVI "u8)) { o.Container = "avi"; Avi(h, o); }
        else if (Is(h, 0, "RIFF"u8) && Is(h, 8, "WAVE"u8)) { o.Container = "wav"; Wav(h, o); }
        else if (Is(h, 0, AsfHead)) { o.Container = "asf"; Asf(h, o); }
        else if (Is(h, 0, "OggS"u8)) { o.Container = "ogg"; Ogg(h, o); }
        else if (Is(h, 0, "fLaC"u8)) { o.Container = "flac"; o.Add(TrackType.Audio, "flac", "fLaC"); }
        else if (Is(h, 0, "ID3"u8) || h[0] == 0xff && (h[1] & 0xe6) == 0xe2) {
            // ID3 and then the sound; a tag in front of AAC or FLAC is rare but real
            long at = Is(h, 0, "ID3"u8) ? 10 + Syncsafe(h, 6) : 0;
            if (Is(h, at, "fLaC"u8)) { o.Container = "flac"; o.Add(TrackType.Audio, "flac", "fLaC"); }
            else {
                bool adts = U8(h, at) == 0xff && (U8(h, at + 1) & 0xf6) == 0xf0;
                o.Container = adts ? "adts" : "mp3";
                o.Add(TrackType.Audio, adts ? "aac" : "mp3", adts ? "ADTS" : "MPEG audio");
            }
        }
        else if (h[0] == 0xff && (h[1] & 0xf6) == 0xf0) { o.Container = "adts"; o.Add(TrackType.Audio, "aac", "ADTS"); }
        else if (Ts(h, 0, 188) || Ts(h, 4, 192)) o.Container = "mpegts";   // 192: a camera's or a disc's .m2ts
        else if (h[0] == 0 && h[1] == 0 && h[2] == 1 && (h[3] is 0xba or 0xb3)) { o.Container = "mpegps"; o.Add(TrackType.Video, "mpeg2", "MPEG-PS"); }
        else if (Is(h, 0, "FLV"u8)) o.Container = "flv";
        else if (Is(h, 0, ".RMF"u8)) o.Container = "rm";
        else if (Is(h, 0, "FORM"u8) && (Is(h, 8, "AIFF"u8) || Is(h, 8, "AIFC"u8))) { o.Container = "aiff"; o.Add(TrackType.Audio, "pcm", "AIFF"); }
        else if (h[0] == 0x0b && h[1] == 0x77) { o.Container = "ac3"; o.Add(TrackType.Audio, "ac3", "AC-3"); }
        else if (Is(h, 0, [0x7f, 0xfe, 0x80, 0x01])) { o.Container = "dts"; o.Add(TrackType.Audio, "dts", "DTS"); }
        else if (Is(h, 0, "MAC "u8)) { o.Container = "ape"; o.Add(TrackType.Audio, "ape", "APE"); }
        else if (Is(h, 0, "MThd"u8)) { o.Container = "midi"; o.Add(TrackType.Audio, "midi", "MIDI"); }
        else if (Is(h, 0, "#!AMR"u8)) { o.Container = "amr"; o.Add(TrackType.Audio, "amr", "AMR"); }
        return new(o.Container, o.Tracks, o.Duration, o.Note);
    }

    internal static int Syncsafe(ReadOnlySpan<byte> b, long i) => (U8(b, i) & 0x7f) << 21 | (U8(b, i + 1) & 0x7f) << 14 | (U8(b, i + 2) & 0x7f) << 7 | U8(b, i + 3) & 0x7f;
}
