using System;
using System.Collections.Generic;
using System.Text;
using static Mantle.Core.Features.Player.PlayerProbe;

namespace Mantle.Core.Features.Player;

/// <summary>A picture out of a tag: "image/png" or "image/jpeg" by its own first bytes, never by what the tag calls it.</summary>
public sealed record CoverArt(string Mime, byte[] Data)
{
    public string Extension => Mime == "image/png" ? "png" : "jpg";
}

/// <summary>A song's tags. What is not known is null; Why says what stopped the reading, in words.</summary>
public sealed class MediaTags
{
    public string? Title { get; internal set; }
    public string? Artist { get; internal set; }
    public string? Album { get; internal set; }
    public string? AlbumArtist { get; internal set; }
    public int? Track { get; internal set; }
    public int? Disc { get; internal set; }
    public string? Year { get; internal set; }
    public string? Genre { get; internal set; }
    public CoverArt? Cover { get; internal set; }
    public string? Why { get; internal set; }
}

/// <summary>
/// ID3v2.2 to 2.4 and ID3v1, FLAC and Ogg comments, MP4 ilst (lib/features/_player-tags.js). Never throws: a broken tag gives what was read
/// before the break. Every length is clamped to the bytes in hand.
/// </summary>
public static class PlayerTags
{
    const int MaxText = 1024, MaxComments = 4096;
    static readonly string[] Genres = ["Blues", "Classic Rock", "Country", "Dance", "Disco", "Funk", "Grunge", "Hip-Hop", "Jazz", "Metal", "New Age", "Oldies", "Other", "Pop", "R&B", "Rap", "Reggae", "Rock", "Techno", "Industrial"];

    enum F { Title, Artist, Album, AlbumArtist, Track, Disc, Year, Genre }

    sealed class Raw
    {
        public readonly string?[] V = new string?[8];
        public CoverArt? Cover;
        public string? Why;
        public void Set(F f, string? v) { if (!string.IsNullOrWhiteSpace(v) && V[(int)f] is null) V[(int)f] = v.Length > MaxText ? v[..MaxText] : v; }
    }

    /// <param name="head">The file's first bytes.</param>
    /// <param name="index">An MP4's index when it sits further in, else empty.</param>
    /// <param name="tail">Its last 128 bytes or more (ID3v1), else empty.</param>
    public static MediaTags Read(ReadOnlySpan<byte> head, ReadOnlySpan<byte> index = default, ReadOnlySpan<byte> tail = default)
    {
        var o = new Raw();
        if (Is(head, 0, "ID3"u8)) Id3v2(head, o);
        else if (Is(head, 0, "fLaC"u8)) Flac(head, o);
        else if (Is(head, 0, "OggS"u8)) Ogg(head, o);
        else if (Is(head, 4, "ftyp"u8) || Is(head, 4, "moov"u8)) {
            Mp4(head, 0, head.Length, 0, o);
            if (o.V[(int)F.Title] is null) Mp4(index, 0, index.Length, 0, o);
        }
        Id3v1(tail, o);
        string? genre = o.V[(int)F.Genre];
        if (genre is not null && GenreNumber(genre) is { } n) genre = n < Genres.Length ? Genres[n] : null;
        return new MediaTags {
            Title = o.V[0], Artist = o.V[1], Album = o.V[2], AlbumArtist = o.V[3], Track = Leading(o.V[4]), Disc = Leading(o.V[5]), Year = Year(o.V[6]), Genre = genre, Cover = o.Cover, Why = o.Why,
        };
    }

    static int? Leading(string? v)
    {
        var s = (v ?? "").AsSpan().TrimStart();
        int n = 0;
        while (n < s.Length && n < 6 && char.IsAsciiDigit(s[n])) n++;
        return n > 0 ? int.Parse(s[..n]) : null;
    }
    static string? Year(string? v)
    {
        for (int i = 0, run = 0; v is not null && i < v.Length; i++) { run = char.IsAsciiDigit(v[i]) ? run + 1 : 0; if (run == 4) return v.Substring(i - 3, 4); }
        return null;
    }
    static int? GenreNumber(string g)
    {
        var s = g.AsSpan().TrimStart('(').TrimEnd(')');
        if (s.Length is 0 or > 4) return null;
        foreach (char c in s) if (!char.IsAsciiDigit(c)) return null;
        return int.Parse(s);
    }

    static string Text(int enc, ReadOnlySpan<byte> b)
    {
        string s;
        if (enc is 1 or 2) {
            bool le = enc == 1;
            if (b.Length >= 2 && b[0] == 0xff && b[1] == 0xfe) { le = true; b = b[2..]; } else if (b.Length >= 2 && b[0] == 0xfe && b[1] == 0xff) { le = false; b = b[2..]; }
            s = (le ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(b[..(b.Length & ~1)]);
        } else s = (enc == 3 ? Encoding.UTF8 : Encoding.Latin1).GetString(b);
        int z = s.IndexOf('\0');
        return (z < 0 ? s : s[..z]).Trim();
    }

    static CoverArt? Art(ReadOnlySpan<byte> d)
    {
        if (d.Length <= 16) return null;
        if (Is(d, 0, [0x89, 0x50, 0x4e, 0x47])) return new("image/png", d.ToArray());
        return Is(d, 0, [0xff, 0xd8]) ? new("image/jpeg", d.ToArray()) : null;
    }

    /* ---- ID3 ---- */
    static byte[] Unsync(ReadOnlySpan<byte> b)
    {
        var o = new byte[b.Length];
        int n = 0;
        for (int i = 0; i < b.Length; i++) { o[n++] = b[i]; if (b[i] == 0xff && i + 1 < b.Length && b[i + 1] == 0) i++; }
        return o[..n];
    }
    static F? Id3Field(string id) => id switch {
        "TIT2" or "TT2" => F.Title, "TPE1" or "TP1" => F.Artist, "TALB" or "TAL" => F.Album, "TPE2" or "TP2" => F.AlbumArtist, "TRCK" or "TRK" => F.Track, "TPOS" or "TPA" => F.Disc,
        "TYER" or "TYE" or "TDRC" => F.Year, "TCON" or "TCO" => F.Genre, _ => null };

    static void Id3v2(ReadOnlySpan<byte> b, Raw o)
    {
        int ver = U8(b, 3), flags = U8(b, 5), size = Syncsafe(b, 6);
        if (10L + size > b.Length) o.Why = "the tag is longer than the part read";
        var body = Cut(b, 10, 10L + size);
        if ((flags & 0x80) != 0 && ver < 4) body = Unsync(body);
        long i = 0;
        if ((flags & 0x40) != 0) i = ver >= 4 ? Syncsafe(body, 0) : Be32(body, 0) + 4L;
        int idLen = ver == 2 ? 3 : 4, hdr = ver == 2 ? 6 : 10;
        while (i + hdr <= body.Length) {
            string id = Str(body, i, idLen);
            bool frame = true;
            foreach (char c in id) if (!char.IsAsciiLetterUpper(c) && !char.IsAsciiDigit(c)) frame = false;
            if (!frame) break;
            long len = ver == 2 ? U8(body, i + 3) << 16 | Be16(body, i + 4) : ver >= 4 ? Syncsafe(body, i + 4) : Be32(body, i + 4);
            int ff = ver == 2 ? 0 : U8(body, i + 9);
            if (len == 0) break;
            var f = Cut(body, i + hdr, i + hdr + len);
            i += hdr + len;
            if (Id3Field(id) is { } key) {
                if (ver >= 4 && (ff & 2) != 0) f = Unsync(f);
                if (ver >= 4 && (ff & 1) != 0) f = Cut(f, 4, f.Length);          // data length indicator
                if (f.Length > 1) o.Set(key, Text(f[0], f[1..]));
            } else if (id is "APIC" or "PIC" && o.Cover is null) {
                if (ver >= 4 && (ff & 2) != 0) f = Unsync(f);
                if (ver >= 4 && (ff & 1) != 0) f = Cut(f, 4, f.Length);
                if (f.Length < 5) continue;
                int j = 4;                                                       // PIC: a three letter format
                if (id == "APIC") { int z = f[1..].IndexOf((byte)0); if (z < 0) continue; j = z + 2; }
                j++;                                                             // picture type, then its description
                if (f[0] is 1 or 2) { while (j + 1 < f.Length && (f[j] != 0 || f[j + 1] != 0)) j += 2; j += 2; }
                else { while (j < f.Length && f[j] != 0) j++; j++; }
                o.Cover = Art(Cut(f, j, f.Length));
            }
        }
    }

    static void Id3v1(ReadOnlySpan<byte> t, Raw o)
    {
        if (t.Length < 128) return;
        var b = t[^128..];
        if (!Is(b, 0, "TAG"u8)) return;
        o.Set(F.Title, Text(0, b.Slice(3, 30))); o.Set(F.Artist, Text(0, b.Slice(33, 30))); o.Set(F.Album, Text(0, b.Slice(63, 30))); o.Set(F.Year, Text(0, b.Slice(93, 4)));
        if (b[125] == 0 && b[126] != 0) o.Set(F.Track, b[126].ToString());
        if (b[127] < Genres.Length) o.Set(F.Genre, Genres[b[127]]);
    }

    /* ---- FLAC and Ogg comments ---- */
    static F? CommentField(string key) => key switch {
        "TITLE" => F.Title, "ARTIST" => F.Artist, "ALBUM" => F.Album, "ALBUMARTIST" or "ALBUM ARTIST" => F.AlbumArtist, "TRACKNUMBER" => F.Track, "DISCNUMBER" => F.Disc, "DATE" or "YEAR" => F.Year, "GENRE" => F.Genre, _ => null };

    static CoverArt? FlacPicture(ReadOnlySpan<byte> b)
    {
        long i = 4;                                                              // picture type
        i += 4 + (long)Be32(b, i);                                               // mime
        i += 4 + (long)Be32(b, i) + 16;                                          // description, width, height, depth, colours
        uint len = Be32(b, i);
        return Art(Cut(b, i + 4, i + 4 + len));
    }

    static void Comments(ReadOnlySpan<byte> b, Raw o)
    {
        long i = 4 + (long)Le32(b, 0);
        uint n = Le32(b, i);
        i += 4;
        for (int k = 0; k < n && k < MaxComments && i + 4 <= b.Length; k++) {
            uint l = Le32(b, i);
            i += 4;
            var s = Cut(b, i, i + l);
            i += l;
            int eq = s.IndexOf((byte)'=');
            if (eq is < 1 or > 40) continue;
            string key = Encoding.Latin1.GetString(s[..eq]).ToUpperInvariant();
            var v = s[(eq + 1)..];
            if (CommentField(key) is { } f) o.Set(f, Encoding.UTF8.GetString(v.Length > 4 * MaxText ? v[..(4 * MaxText)] : v).Trim());
            else if (key == "METADATA_BLOCK_PICTURE" && o.Cover is null) {
                var raw = new byte[v.Length / 4 * 3 + 3];
                if (System.Buffers.Text.Base64.DecodeFromUtf8(v, raw, out _, out int got) == System.Buffers.OperationStatus.Done) o.Cover = FlacPicture(raw.AsSpan(0, got));
            }
        }
        if (i > b.Length) o.Why ??= "the tag is longer than the part read";
    }

    static void Flac(ReadOnlySpan<byte> b, Raw o)
    {
        for (long i = 4; i + 4 <= b.Length;) {
            int type = U8(b, i) & 0x7f, len = U8(b, i + 1) << 16 | Be16(b, i + 2);
            bool last = (U8(b, i) & 0x80) != 0;
            var blk = Cut(b, i + 4, i + 4 + len);
            if (type == 4) Comments(blk, o);
            else if (type == 6 && blk.Length == len) o.Cover ??= FlacPicture(blk);
            i += 4 + len;
            if (last) break;
            if (i > b.Length) o.Why ??= "the tag is longer than the part read";
        }
    }

    static void Ogg(ReadOnlySpan<byte> b, Raw o)
    {
        // The first stream's packets, put back together: the second one is the comments.
        uint? serial = null;
        var cur = new List<byte>();
        int packet = 0;
        for (long i = 0; i + 27 <= b.Length && Is(b, i, "OggS"u8);) {
            uint sn = Le32(b, i + 14);
            int segs = U8(b, i + 26);
            long p = i + 27 + segs;
            serial ??= sn;
            for (int k = 0; k < segs; k++) {
                int l = U8(b, i + 27 + k);
                if (sn == serial) {
                    if (packet == 1) cur.AddRange(Cut(b, p, p + l));
                    if (l < 255 && packet++ == 1) {
                        var c = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(cur);
                        if (Is(c, 0, "\u0003vorbis"u8)) Comments(c[7..], o);
                        else if (Is(c, 0, "OpusTags"u8)) Comments(c[8..], o);
                        return;
                    }
                }
                p += l;
            }
            i = p;
        }
        o.Why = "the comment header was not in the part read";
    }

    /* ---- MP4 ---- */
    static void Mp4(ReadOnlySpan<byte> b, long s, long e, int depth, Raw o)
    {
        if (depth > 6) return;
        long at = s;
        while (NextBox(b, ref at, e) is { } x) {
            if (x.Type is "moov" or "udta") Mp4(b, x.Start, x.End, depth + 1, o);
            else if (x.Type == "meta") Mp4(b, Is(b, x.Start + 4, "hdlr"u8) ? x.Start : x.Start + 4, x.End, depth + 1, o);
            else if (x.Type == "ilst") Ilst(b, x.Start, x.End, o);
        }
    }

    static void Ilst(ReadOnlySpan<byte> b, long s, long e, Raw o)
    {
        long at = s;
        while (NextBox(b, ref at, e) is { } x) {
            long inner = x.Start;
            while (NextBox(b, ref inner, x.End) is { } d) {
                if (d.Type != "data") continue;
                var v = Cut(b, d.Start + 8, d.End);
                F? f = x.Type switch { "\u00a9nam" => F.Title, "\u00a9ART" => F.Artist, "\u00a9alb" => F.Album, "aART" => F.AlbumArtist, "\u00a9day" => F.Year, "\u00a9gen" => F.Genre, _ => null };
                if (f is { } key) o.Set(key, Encoding.UTF8.GetString(v.Length > 4 * MaxText ? v[..(4 * MaxText)] : v).Trim());
                else if (x.Type == "trkn" && v.Length >= 4 && Be16(v, 2) > 0) o.Set(F.Track, Be16(v, 2).ToString());
                else if (x.Type == "disk" && v.Length >= 4 && Be16(v, 2) > 0) o.Set(F.Disc, Be16(v, 2).ToString());
                else if (x.Type == "covr") o.Cover ??= Art(v);
                break;
            }
        }
    }
}
