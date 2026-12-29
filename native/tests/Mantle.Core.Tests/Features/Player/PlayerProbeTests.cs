using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mantle.Core.Features.Player;
using Xunit;
using static Mantle.Core.Tests.PlayerBytes;

namespace Mantle.Core.Tests;

public class PlayerProbeTests
{
    static MediaProbe P(byte[] b, byte[]? tail = null) => PlayerProbe.Read(b, tail ?? []);
    static string Codecs(MediaProbe p) => string.Join(',', p.Tracks.Select(t => t.Codec ?? "?"));

    sealed class Fake(string? opensNot = null, params string[] decodes) : IPlayerWindows
    {
        public bool? Opens(string c) => opensNot is null || !opensNot.Split(',').Contains(c);
        public bool? Decodes(string c) => decodes.Contains(c);
    }
    sealed class Silent : IPlayerWindows { public bool? Opens(string c) => null; public bool? Decodes(string c) => null; }
    static readonly Fake Usual = new("rm,ape,dts,midi,flv,aiff", "h264", "aac", "mp3", "opus", "vorbis", "vp9", "vp8", "av1", "flac", "pcm", "ac3");
    static Verdict V(byte[] b) => PlayerVerdict.Of(P(b), Usual);

    [Fact]
    public void Mp4_and_mov_name_their_tracks_and_length()
    {
        var p = P(Mp4("isom", false, Avc, Aac));
        Assert.Equal(("mp4", "h264,aac", 125.0), (p.Container, Codecs(p), p.Duration));
        Assert.Equal("h264,mp3", Codecs(P(Mp4("isom", false, Avc, Trak("soun", "mp4a", Esds(0x6b))))));
        p = P(Mp4("qt  ", false, Trak("vide", "hvc1"), Trak("soun", "ac-3")));
        Assert.Equal(("mov", "QuickTime (MOV)", "hevc,ac3"), (p.Container, p.Label, Codecs(p)));
    }

    [Fact]
    public void An_index_at_the_end_is_found_and_a_missing_one_is_said()
    {
        var f = Mp4("isom", true, Avc, Aac);
        Assert.Equal(2, P(f[..40], f).Tracks.Count);
        var p = P(f[..40]);
        Assert.Empty(p.Tracks);
        Assert.Equal("its index (moov) was not in the parts read", p.Note);
        Assert.Equal(2, P(f).Tracks.Count);
    }

    [Fact]
    public void Matroska_and_webm()
    {
        var p = P(Mkv("matroska", "V_MPEG4/ISO/AVC", "A_DTS", "S_TEXT/UTF8", "A_AAC"));
        Assert.Equal(("mkv", "Video:h264,Audio:dts,Text:srt,Audio:aac"), (p.Container, string.Join(',', p.Tracks.Select(t => t.Type + ":" + t.Codec))));
        p = P(Mkv("webm", "V_VP9", "A_OPUS"));
        Assert.Equal(("webm", "WebM", "vp9,opus"), (p.Container, p.Label, Codecs(p)));
        Assert.Equal("hevc,eac3,pgs", Codecs(P(Mkv("matroska", "V_MPEGH/ISO/HEVC", "A_EAC3", "S_HDMV/PGS"))));
        Assert.Equal("its track list was not in the part read", P(Mkv("matroska")).Note);
    }

    [Fact]
    public void The_other_containers()
    {
        Assert.Equal(("avi", "mjpeg,pcm"), (P(Avi("MJPG", 1)).Container, Codecs(P(Avi("MJPG", 1)))));
        Assert.Equal("mpeg4,ac3", Codecs(P(Avi("XVID", 0x2000))));
        Assert.Equal("Windows Media (ASF)", P(All().Last()).Label);
        Assert.Equal(("ogg", "opus"), (P(OggOpus("TITLE=T")).Container, Codecs(P(OggOpus("TITLE=T")))));
        var w = P(Wav(2)[..4096]);
        Assert.Equal(("wav", "pcm", 2.0), (w.Container, Codecs(w), w.Duration));
        Assert.Equal("flac", P(Flac(null, "TITLE=x")).Container);
        Assert.Equal(("mp3", "mp3"), (P(Mp3("T")).Container, Codecs(P(Mp3("T")))));
        Assert.Equal(("adts", "aac"), (P([0xff, 0xf1, 0x50, 0x80, 0, 0]).Container, Codecs(P([0xff, 0xf1, 0x50, 0x80, 0, 0]))));
        Assert.Equal("mpegps", P([0, 0, 1, 0xba, 0, 0, 0, 0]).Container);
        foreach (var (first, step) in new[] { (0, 188), (4, 192) }) {
            var ts = new byte[600];
            ts[first] = ts[first + step] = ts[first + 2 * step] = 0x47;
            Assert.Equal("mpegts", P(ts).Container);
        }
        Assert.Equal("unknown", P(L(string.Concat(Enumerable.Repeat("import x from \"y\";\n", 40)))).Container);
        Assert.Equal("the file is empty or too short to be media", P([]).Note);
    }

    [Fact]
    public void Kinds_come_from_the_ending()
    {
        Assert.Equal(("video", "audio", "subtitle", null), (PlayerFormats.KindOf(@"C:\a\b.MKV"), PlayerFormats.KindOf("x.flac"), PlayerFormats.KindOf("x.srt"), PlayerFormats.KindOf("x.txt")));
        Assert.True(PlayerFormats.LibrarySkips("a.TS"));
        Assert.Null(PlayerFormats.KindOf(null));
    }

    [Fact]
    public void The_verdict_says_what_plays_and_why_not()
    {
        Assert.Equal(new Verdict(PlayState.Play, null, null), V(Mp4("isom", false, Avc, Aac)));
        Assert.Equal(new Verdict(PlayState.Partial, "No sound: its audio is DTS, which Mantle Player can't decode", null), V(Mkv("matroska", "V_MPEG4/ISO/AVC", "A_DTS")));
        Assert.Equal(new Verdict(PlayState.Play, "1 of its sound tracks (DTS) can't play", null), V(Mkv("matroska", "V_MPEG4/ISO/AVC", "A_DTS", "A_AAC")));
        var r = V(Mp4("qt  ", false, Trak("vide", "hvc1"), Aac));
        Assert.Equal((PlayState.No, PlayerVerdict.Way), (r.State, r.Way));
        Assert.StartsWith("This PC can't decode its video: HEVC (H.265). HEVC plays only where", r.Reason);
        Assert.Equal(PlayState.Play, PlayerVerdict.Of(P(Mp4("qt  ", false, Trak("vide", "hvc1"))), new Fake(null, "hevc")).State);
        var srt = P(Mkv("matroska", "V_VP9", "A_OPUS", "S_TEXT/UTF8"));
        Assert.Contains("built-in subtitles (SRT text) can't be shown yet", PlayerVerdict.Of(srt, Usual).Reason);
        Assert.Null(PlayerVerdict.Of(srt, Usual, builtInText: true).Reason);
        r = V(L("MAC and then some"));
        Assert.Equal("Mantle Player can't open Monkey's Audio files (inside: Monkey's Audio (APE))", r.Reason);
        Assert.Equal(PlayState.Try, V(L("hello world, not media at all")).State);
        r = PlayerVerdict.Of(MediaProbe.CouldNotRead("another program is using it"), Usual);
        Assert.Equal("The file can't be opened: it could not be read (another program is using it)", r.Reason);
    }

    /// <summary>Electron refuses these whatever the PC can do, because Chromium has no reader for them. Here Windows is asked.</summary>
    [Fact]
    public void What_windows_opens_plays_even_where_chromium_could_not()
    {
        Assert.Equal(PlayState.Play, PlayerVerdict.Of(P(Avi("XVID", 0x55)), new Fake(null, "mpeg4", "mp3")).State);
        Assert.Equal(PlayState.No, PlayerVerdict.Of(P(Avi("XVID", 0x55)), new Fake("avi", "mpeg4", "mp3")).State);
        Assert.Equal(PlayState.Play, V([0x0b, 0x77, 0, 0, 0, 0]).State);
        Assert.Equal(PlayState.Play, PlayerVerdict.Of(P(All().Last()), new Fake(null, "wma", "wmv")).State);
        // A question Windows did not answer never blocks a file.
        foreach (var f in All()) Assert.NotEqual(PlayState.No, PlayerVerdict.Of(P(f), new Silent()).State);
    }

    [Fact]
    public void This_windows_answers_without_failing()
    {
        var w = new WindowsCodecs();
        Assert.True(w.Decodes("pcm"));
        Assert.False(w.Decodes("truehd"));
        Assert.Null(w.Opens("something else"));
        foreach (string c in PlayerFormats.Codecs.Keys) Assert.Equal(w.Decodes(c), w.Decodes(c));
        // Media Foundation ships H.264 and AAC together; where its MP4 reader is there, so are they.
        if (w.Opens("mp4") == true) Assert.Equal((true, true), (w.Decodes("h264"), w.Decodes("aac")));
    }

    [Fact]
    public void Error_words_carry_no_codes()
    {
        var mp4 = P(Mp4("isom", false, Avc));
        Assert.Equal("Part of this MP4 file is damaged or uses a variant this PC can't decode (H.264)", PlayerVerdict.ErrorWords(3, "MF_E_DECODE 0xC00D36C4", mp4));
        Assert.StartsWith("This isn't a video or music format", PlayerVerdict.ErrorWords(4, null, P(L("garbage bytes"))));
        Assert.Equal("Mantle Player can't play this MP4 file (H.264)", PlayerVerdict.ErrorWords(4, null, mp4));
        Assert.Equal("It stopped with an error: something", PlayerVerdict.ErrorWords(0, "PIPELINE_ERROR_X: something (HRESULT: 0x80004005)", null));
        Assert.Equal("It stopped with an error", PlayerVerdict.ErrorWords(0, "The text associated with this error code could not be found. 0xC00D36C4", null));
        Assert.Contains("went away", PlayerVerdict.ErrorWords(2, null, null));
        Assert.Equal("No speakers or headphones are connected", PlayerVerdict.ErrorWords(PlayerVerdict.NoSoundDevice, null, mp4));   // the file is not blamed
        Assert.Contains("Sound settings", PlayerVerdict.WayOut(PlayerVerdict.NoSoundDevice));
        Assert.All(new[] { 0, 1, 2, 3, 4 }, c => Assert.Equal(PlayerVerdict.Way, PlayerVerdict.WayOut(c)));
    }

    [Fact]
    public void Order_and_clock()
    {
        var names = new[] { "Ep 10.mp4", "Ep 2.mp4", "ep 1.mp4", "Ep 2b.mp4" };
        Array.Sort(names, PlayerFormats.Natural);
        Assert.Equal("ep 1.mp4|Ep 2.mp4|Ep 2b.mp4|Ep 10.mp4", string.Join('|', names));
        Assert.True(PlayerFormats.Natural("a" + new string('9', 400), "a" + new string('9', 401)) < 0);
        Assert.Equal("0:00 1:05 1:02:05 --:-- --:--", string.Join(' ', new[] { 0, 65.9, 3725, double.NaN, -1 }.Select(PlayerFormats.Clock)));
    }

    [Fact]
    public void A_file_cut_off_anywhere_is_never_a_crash()
    {
        foreach (var f in All())
            for (int n = 0; n <= f.Length; n++) { P(f[..n]); P(f[..n], f[n..]); PlayerTags.Read(f.AsSpan(0, n), f.AsSpan(n), f.AsSpan(n)); }
    }

    [Fact]
    public void Lying_lengths_are_never_a_crash_and_never_a_big_allocation()
    {
        var rnd = new Random(7);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int runs = 0;
        foreach (var f in All()) {
            for (int i = 0; i < f.Length; i++)
                foreach (byte lie in new byte[] { 0, 0x7f, 0x80, 0xff }) { var b = (byte[])f.Clone(); b[i] = lie; P(b, b); PlayerTags.Read(b, b, b); runs++; }
            for (int k = 0; k < 300; k++) {
                var b = (byte[])f.Clone();
                for (int j = 0; j < 8; j++) b[rnd.Next(4, b.Length)] = (byte)rnd.Next(256);
                int at = rnd.Next(0, b.Length - 4);
                b.AsSpan(at, 4).Fill(0xff);
                P(b, b); PlayerTags.Read(b, b, b); runs++;
            }
        }
        Assert.True((GC.GetAllocatedBytesForCurrentThread() - before) / runs < 200_000);
    }

    [Fact]
    public void Boxes_inside_boxes_have_a_floor()
    {
        byte[] deep = Trak("vide", "avc1");
        for (int i = 0; i < 2000; i++) deep = Box("stbl", deep);
        Assert.Empty(P(Cat(Box("ftyp", L("isom"), B32(0)), Box("moov", Box("trak", deep)))).Tracks);
        Assert.Equal(64, P(Mp4("isom", false, Enumerable.Repeat(Avc, 500).ToArray())).Tracks.Count);
    }

    [Fact]
    public void Only_the_ends_of_a_file_are_read()
    {
        using var d = new TestDir();
        string f = Path.Combine(d.Path, "a.mp4");
        // The index is past the first part: found by stepping over the 3 MB of picture, not by reading them.
        File.WriteAllBytes(f, Mp4("isom", true, 3 * 1024 * 1024, [Avc, Aac]));
        var r = PlayerReader.Read(f);
        Assert.Equal((PlayerReader.HeadBytes, PlayerReader.TailBytes), (r.Head.Length, r.Tail.Length));
        Assert.InRange(r.Index.Length, 100, 2000);
        Assert.Equal(("mp4", "h264,aac", 125.0), (r.Probe().Container, Codecs(r.Probe()), r.Probe().Duration));
        // An index that begins in the first part and runs past it is read whole, once.
        File.WriteAllBytes(f, Cat(Box("ftyp", L("isom"), B32(0)), Box("moov", Mvhd(1000, 9000), Box("free", new byte[PlayerReader.HeadBytes]), Avc, Aac)));
        Assert.Equal("h264,aac", Codecs(PlayerReader.Read(f).Probe()));
        Assert.Equal("it is not there any more", PlayerReader.Read(f + "x").Reason);
        Assert.Equal("an unreadable file", PlayerReader.Read(f + "x").Probe().Label);
        using var hold = new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal("it could not be read (another program is using it)", PlayerReader.Read(f).Probe().Note);
    }

    [Fact]
    public void Every_codec_name_a_container_can_carry_is_told()
    {
        foreach (var (ot, codec) in new[] { (0x40, "aac"), (0x6b, "mp3"), (0x69, "mp3"), (0xa5, "ac3"), (0xa6, "eac3"), (0xa9, "dts") })
            Assert.Equal(codec, Codecs(P(Mp4("isom", false, Trak("soun", "mp4a", Esds((byte)ot))))));
        foreach (string handler in new[] { "sbtl", "text", "subt" }) Assert.Equal(TrackType.Text, Assert.Single(P(Mp4("isom", false, Trak(handler, "tx3g"))).Tracks).Type);
        foreach (string first in new[] { "free", "wide", "skip", "mdat" }) Assert.Equal(("mp4", "h264"), (P(Cat(Box(first, new byte[8]), Box("moov", Mvhd(1000, 9000), Avc))).Container, Codecs(P(Cat(Box(first, new byte[8]), Box("moov", Mvhd(1000, 9000), Avc))))));
        foreach (var (id, codec) in new[] {
            ("V_MPEG4/ISO/AVC", "h264"), ("V_MPEGH/ISO/HEVC", "hevc"), ("V_AV1", "av1"), ("V_VP9", "vp9"), ("V_VP8", "vp8"), ("V_THEORA", "theora"), ("A_AAC", "aac"), ("A_MPEG/L3", "mp3"), ("A_OPUS", "opus"), ("A_VORBIS", "vorbis"),
            ("A_FLAC", "flac"), ("A_PCM/INT/LIT", "pcm"), ("A_EAC3", "eac3"), ("A_AC3", "ac3"), ("A_DTS", "dts"), ("A_TRUEHD", "truehd"), ("A_ALAC", "alac"), ("S_TEXT/UTF8", "srt"), ("S_TEXT/ASS", "ass"), ("S_TEXT/WEBVTT", "webvtt"),
            ("S_HDMV/PGS", "pgs"), ("S_VOBSUB", "vobsub") }) Assert.Equal((id, codec), (id, Codecs(P(Mkv("matroska", id)))));
        foreach (var (cc, codec) in new[] {
            ("XVID", "mpeg4"), ("DIVX", "mpeg4"), ("DX50", "mpeg4"), ("FMP4", "mpeg4"), ("MP4V", "mpeg4"), ("H264", "h264"), ("X264", "h264"), ("AVC1", "h264"), ("HEVC", "hevc"), ("H265", "hevc"), ("MJPG", "mjpeg"), ("WMV1", "wmv"), ("WMV2", "wmv"),
            ("WMV3", "wmv"), ("WVC1", "vc1"), ("MPG2", "mpeg2"), ("VP80", "vp8"), ("VP90", "vp9"), ("AV01", "av1") }) Assert.Equal((cc, codec + ",mp3"), (cc, Codecs(P(Avi(cc, 0x55)))));
        foreach (var (tag, codec) in new[] { (0x1, "pcm"), (0x2, "adpcm"), (0x50, "mp2"), (0x55, "mp3"), (0xff, "aac"), (0x2000, "ac3"), (0x2001, "dts"), (0x161, "wma"), (0x674f, "vorbis"), (0xf1ac, "flac") })
            Assert.Equal((tag, "h264," + codec), (tag, Codecs(P(Avi("H264", tag)))));
    }

    [Fact]
    public void Sound_files_streams_and_old_containers_are_told_by_their_first_bytes()
    {
        static byte[] Asf(uint kind, int at, byte[] value) {
            var s = new byte[240];
            byte[] stream = [0x91, 0x07, 0xdc, 0xb7, 0xb7, 0xa9, 0xcf, 0x11, 0x8e, 0xe6, 0x00, 0xc0, 0x0c, 0x20, 0x53, 0x65];
            stream.CopyTo(s, 0); BitConverter.GetBytes(kind).CopyTo(s, 24); value.CopyTo(s, at);
            return Cat([0x30, 0x26, 0xb2, 0x75, 0x8e, 0x66, 0xcf, 0x11, 0xa6, 0xd9, 0x00, 0xaa, 0x00, 0x62, 0xce, 0x6c], new byte[40], s);
        }
        Assert.Equal(("asf", "wma"), Told(Asf(0xf8699e40, 78, [0x61, 0x01]))); Assert.Equal(("asf", "vc1"), Told(Asf(0xbc19efc0, 105, L("WVC1"))));
        foreach (var (first, codec) in new[] { ("\u0001vorbis", "vorbis"), ("OpusHead", "opus"), ("\u007fFLAC", "flac"), ("\u0080theora", "theora"), ("Speex   ", "?") })
            Assert.Equal(("ogg", codec), Told(OggPage(3, 0, 2, Cat(L(first), new byte[20]))));
        foreach (var (first, container, codec) in new[] { ("FORM\0\0\0\0AIFF", "aiff", "pcm"), ("\u000b\u0077\0\0\0", "ac3", "ac3"), ("\u007f\u00fe\u0080\u0001\0", "dts", "dts"), ("MAC \0\0", "ape", "ape"), ("MThd\0\0", "midi", "midi"),
            ("#!AMR\n\0", "amr", "amr"), ("FLV\u0001\u0005", "flv", ""), (".RMF\0\0", "rm", "") }) Assert.Equal((container, codec), Told(L(first)));
        Assert.Equal(("mp3", "mp3"), Told(Mp3Frames));
        static (string, string) Told(byte[] b) => (P(b).Container, Codecs(P(b)));
    }
}
