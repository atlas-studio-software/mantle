using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Mantle.Core.Tests;

/// <summary>Small made-up media files, byte by byte (player.test.js' builders). No real file, name or song.</summary>
static class PlayerBytes
{
    public static byte[] L(string s) => Encoding.Latin1.GetBytes(s);
    public static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    public static byte[] B32(uint n) => [(byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n];
    public static byte[] L32(uint n) => [(byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)(n >> 24)];
    public static byte[] L16(int n) => [(byte)n, (byte)(n >> 8)];
    public static byte[] Box(string type, params byte[][] kids) { var b = Cat(kids); return Cat(B32((uint)(8 + b.Length)), L(type), b); }
    public static byte[] Full(string type, params byte[][] kids) => Box(type, [new byte[4], .. kids]);
    static byte[] Entry(string fmt, byte[]? extra) => Box(fmt, new byte[6], [0, 1], new byte[20], extra ?? []);
    public static byte[] Esds(byte ot) => Full("esds", [0x03, 0x19, 0x00, 0x01, 0x00, 0x04, 0x11, ot, 0x15], new byte[16]);
    public static byte[] Trak(string handler, string fmt, byte[]? extra = null) =>
        Box("trak", Box("mdia", Full("hdlr", new byte[4], L(handler), new byte[12]), Box("minf", Box("stbl", Full("stsd", B32(1), Entry(fmt, extra))))));
    public static byte[] Mvhd(uint ts, uint du) => Full("mvhd", B32(0), B32(0), B32(ts), B32(du), new byte[80]);
    public static byte[] Mp4(string brand, bool last, params byte[][] traks) => Mp4(brand, last, 64, traks);
    public static byte[] Mp4(string brand, bool last, int data, byte[][] traks)
    {
        byte[] ftyp = Box("ftyp", L(brand), B32(0)), moov = Box("moov", [Mvhd(1000, 125000), .. traks]), mdat = Box("mdat", new byte[data]);
        return last ? Cat(ftyp, mdat, moov) : Cat(ftyp, moov, mdat);
    }
    public static byte[] Avc => Trak("vide", "avc1");
    public static byte[] Aac => Trak("soun", "mp4a", Esds(0x40));
    static byte[] Ebml(byte[] id, string s) => Cat(id, [(byte)(0x80 | s.Length)], L(s));
    public static byte[] Mkv(string doc, params string[] ids) =>
        Cat([0x1a, 0x45, 0xdf, 0xa3, 0x9f], Ebml([0x42, 0x82], doc), new byte[16], Cat(ids.Select(x => Cat([0xae, 0x90, 0x83, 0x81, (byte)(x[0] == 'V' ? 1 : x[0] == 'A' ? 2 : 17)], Ebml([0x86], x))).ToArray()));
    public static byte[] Riff(string form, params byte[][] chunks) { var b = Cat([L(form), .. chunks]); return Cat(L("RIFF"), L32((uint)b.Length), b); }
    public static byte[] Chunk(string id, byte[] d) => Cat(L(id), L32((uint)d.Length), d);
    public static byte[] Avi(string cc, int tag) => Riff("AVI ", Chunk("LIST", Cat(L("hdrl"),
        Chunk("LIST", Cat(L("strl"), Chunk("strh", Cat(L("vids"), L(cc), new byte[48])), Chunk("strf", Cat(new byte[16], L(cc), new byte[20])))),
        Chunk("LIST", Cat(L("strl"), Chunk("strh", Cat(L("auds"), new byte[52])), Chunk("strf", Cat(L16(tag), new byte[16])))))));
    public static byte[] Wav(int seconds) => Riff("WAVE", Chunk("fmt ", Cat(L16(1), L16(2), L32(48000), L32(192000), L16(4), L16(16))), Chunk("data", new byte[192000 * seconds]));
    public static byte[] OggPage(uint serial, uint seq, byte flags, byte[] packet)
    {
        var segs = Enumerable.Repeat((byte)255, packet.Length / 255).Append((byte)(packet.Length % 255)).ToArray();
        return Cat(L("OggS"), [0, flags], new byte[8], L32(serial), L32(seq), new byte[4], [(byte)segs.Length], segs, packet);
    }
    public static byte[] Comments(string prefix, params string[] pairs) => Cat(L(prefix), L32(6), L("mantle"), L32((uint)pairs.Length), Cat(pairs.Select(s => { var b = Encoding.UTF8.GetBytes(s); return Cat(L32((uint)b.Length), b); }).ToArray()));
    public static byte[] OggOpus(params string[] pairs) => Cat(OggPage(9, 0, 2, Cat(L("OpusHead"), new byte[11])), OggPage(9, 1, 0, Comments("OpusTags", pairs)));
    public static readonly byte[] Png = Cat([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a], Enumerable.Repeat((byte)7, 40).ToArray());
    public static readonly byte[] Jpg = Cat([0xff, 0xd8, 0xff, 0xe0], Enumerable.Repeat((byte)3, 60).ToArray());
    public static byte[] Safe(int n) => [(byte)(n >> 21 & 0x7f), (byte)(n >> 14 & 0x7f), (byte)(n >> 7 & 0x7f), (byte)(n & 0x7f)];
    public static byte[] Id3(byte ver, params (string Id, byte[] Data)[] frames)
    {
        var body = Cat(frames.Select(f => Cat(L(f.Id), ver == 4 ? Safe(f.Data.Length) : B32((uint)f.Data.Length), new byte[2], f.Data)).ToArray());
        return Cat(L("ID3"), [ver, 0, 0], Safe(body.Length), body);
    }
    public static byte[] Tx(string s, int enc = 0) => enc switch { 3 => Cat([3], Encoding.UTF8.GetBytes(s)), 1 => Cat([1, 0xff, 0xfe], Encoding.Unicode.GetBytes(s)), _ => Cat([0], L(s)) };
    public static byte[] Apic(byte[] img, string mime) => Cat([0], L(mime + "\0"), [3], [0], img);
    public static readonly byte[] Mp3Frames = Cat([0xff, 0xfb, 0x90, 0x64], new byte[400]);
    public static byte[] Mp3(string title, params (string, byte[])[] tags) => Cat(Id3(3, [("TIT2", Tx(title)), .. tags]), Mp3Frames);
    public static byte[] FlacPic(byte[] img, string mime) => Cat(B32(3), B32((uint)mime.Length), L(mime), B32(0), B32(1), B32(1), B32(24), B32(0), B32((uint)img.Length), img);
    public static byte[] Flac(byte[]? pic, params string[] pairs)
    {
        static byte[] Blk(int type, byte[] d, bool last) => Cat([(byte)((last ? 0x80 : 0) | type), (byte)(d.Length >> 16), (byte)(d.Length >> 8), (byte)d.Length], d);
        return Cat(L("fLaC"), Blk(0, new byte[34], false), Blk(4, Comments("", pairs), pic is null), pic is null ? [] : Blk(6, FlacPic(pic, "image/png"), true));
    }
    public static byte[] M4a()
    {
        static byte[] Item(string k, byte[] d, uint type = 1) => Box(k, Box("data", B32(type), B32(0), d));
        return Cat(Box("ftyp", L("M4A "), B32(0)), Box("moov", Mvhd(1000, 1000), Box("udta", Full("meta", Full("hdlr", new byte[4], L("mdir"), new byte[12]),
            Box("ilst", Item("\u00a9nam", L("M4A T")), Item("\u00a9ART", L("M4A A")), Item("\u00a9alb", L("M4A Al")), Item("trkn", [0, 0, 0, 4, 0, 10, 0, 0], 0), Item("covr", Png, 14))))));
    }

    /// <summary>One of every kind, for the broken-file tests.</summary>
    public static IEnumerable<byte[]> All() => [
        Mp4("isom", false, Avc, Aac), Mp4("qt  ", true, Trak("vide", "hvc1"), Trak("soun", "ac-3")), Mkv("matroska", "V_MPEG4/ISO/AVC", "A_DTS", "S_TEXT/UTF8"), Mkv("webm", "V_VP9", "A_OPUS"),
        Avi("XVID", 0x2000), Riff("WAVE", Chunk("fmt ", new byte[16]), Chunk("data", new byte[64])), OggOpus("TITLE=T", "METADATA_BLOCK_PICTURE=" + Convert.ToBase64String(FlacPic(Jpg, "image/jpeg"))),
        Mp3("T", ("APIC", Apic(Jpg, "image/jpeg"))), Cat(Id3(4, ("TIT2", Tx("T", 3)), ("TPE1", Tx("A", 1))), Mp3Frames), Flac(Png, "TITLE=T"), M4a(),
        Cat([0x30, 0x26, 0xb2, 0x75, 0x8e, 0x66, 0xcf, 0x11, 0xa6, 0xd9, 0x00, 0xaa, 0x00, 0x62, 0xce, 0x6c], new byte[40], [0x91, 0x07, 0xdc, 0xb7, 0xb7, 0xa9, 0xcf, 0x11, 0x8e, 0xe6, 0x00, 0xc0, 0x0c, 0x20, 0x53, 0x65], new byte[200])];
}
