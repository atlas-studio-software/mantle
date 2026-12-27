using System;
using System.IO;
using System.Linq;
using System.Text;
using Mantle.Core.Features.Player;
using Xunit;
using static Mantle.Core.Tests.PlayerBytes;

namespace Mantle.Core.Tests;

public class PlayerTagsTests
{
    [Fact]
    public void Id3_2_3_text_track_number_and_cover()
    {
        var t = PlayerTags.Read(Mp3("Title A", ("TPE1", Tx("Artist A")), ("TALB", Tx("Album A")), ("TRCK", Tx("3/12")), ("TYER", Tx("2019")), ("TCON", Tx("(17)")), ("APIC", Apic(Jpg, "image/jpeg"))));
        Assert.Equal(("Title A", "Artist A", "Album A", 3, "2019", "Rock"), (t.Title, t.Artist, t.Album, t.Track, t.Year, t.Genre));
        Assert.Equal("image/jpeg", t.Cover!.Mime);
        Assert.Equal(Jpg, t.Cover.Data);
        Assert.Null(t.Why);
    }

    [Fact]
    public void Id3_2_4_encodings_and_id3v1()
    {
        var t = PlayerTags.Read(Cat(Id3(4, ("TIT2", Tx("Ünïcode ✓", 3)), ("TPE1", Tx("Ärtist", 1)), ("TDRC", Tx("2021-05-01", 3))), Mp3Frames));
        Assert.Equal(("Ünïcode ✓", "Ärtist", "2021"), (t.Title, t.Artist, t.Year));
        var v1 = new byte[128];
        L("TAG").CopyTo(v1, 0); L("Old Title").CopyTo(v1, 3); L("Old Artist").CopyTo(v1, 33); v1[126] = 7;
        t = PlayerTags.Read(Mp3Frames, default, Cat(Mp3Frames, v1));
        Assert.Equal(("Old Title", "Old Artist", 7), (t.Title, t.Artist, t.Track));
    }

    [Fact]
    public void Flac_ogg_and_mp4()
    {
        var t = PlayerTags.Read(Flac(Png, "TITLE=Flac T", "ARTIST=Flac A", "TRACKNUMBER=05", "ALBUMARTIST=Various"));
        Assert.Equal(("Flac T", 5, "Various", "png"), (t.Title, t.Track, t.AlbumArtist, t.Cover!.Extension));
        t = PlayerTags.Read(OggOpus("TITLE=Opus T", "ARTIST=Opus A", "METADATA_BLOCK_PICTURE=" + Convert.ToBase64String(FlacPic(Jpg, "image/jpeg"))));
        Assert.Equal(("Opus T", "Opus A"), (t.Title, t.Artist));
        Assert.Equal(Jpg, t.Cover!.Data);
        t = PlayerTags.Read(M4a());
        Assert.Equal(("M4A T", "M4A A", "M4A Al", 4, "image/png"), (t.Title, t.Artist, t.Album, t.Track, t.Cover!.Mime));
    }

    [Fact]
    public void A_broken_tag_says_why_and_a_picture_that_is_not_one_is_left_out()
    {
        var t = PlayerTags.Read([0x49, 0x44, 0x33, 3, 0, 0, 0x7f, 0x7f, 0x7f, 0x7f, 0x54, 0x49]);
        Assert.Equal((null, "the tag is longer than the part read"), (t.Title, t.Why));
        Assert.Equal("the comment header was not in the part read", PlayerTags.Read(OggPage(1, 0, 2, L("OpusHead"))).Why);
        Assert.Null(PlayerTags.Read(Mp3("T", ("APIC", Apic(new byte[80], "image/png")))).Cover);
        Assert.Equal(1024, PlayerTags.Read(Mp3(new string('a', 90000))).Title!.Length);
    }

    const string Srt = "\uFEFF1\r\n00:00:01,000 --> 00:00:02,500\r\nHello\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\n<i>World</i> {\\an8}&amp; more\r\n12\r\n";

    [Fact]
    public void Srt_and_vtt_become_timed_lines()
    {
        var c = PlayerSubtitles.Parse(Srt);
        Assert.Equal([new Cue(1, 2.5, "Hello"), new Cue(3, 4, "World & more\n12")], c);
        string vtt = PlayerSubtitles.ToVtt(Srt);
        Assert.StartsWith("WEBVTT\n\n00:00:01.000 --> 00:00:02.500\nHello\n", vtt);
        Assert.DoesNotContain('\r', vtt);
        Assert.Equal(c, PlayerSubtitles.Parse(vtt));
        const string own = "WEBVTT\n\nSTYLE\n::cue { color: red }\n\nNOTE x\n\n01:01.000 --> 01:02.000 line:0 align:start\n<v Someone>x\n";
        Assert.Equal(own, PlayerSubtitles.ToVtt(own));
        Assert.Equal([new Cue(61, 62, "x")], PlayerSubtitles.Parse(own));
        var s = new SubtitleText(c, null);
        Assert.Equal((null, "Hello", null, "World & more\n12"), (s.At(0.5), s.At(1), s.At(2.5), s.At(3.9)));
    }

    [Fact]
    public void Nonsense_times_are_left_out()
    {
        Assert.Empty(PlayerSubtitles.Parse("99999999999999999999:00:00,0 --> 1\nx\n\n--> \n\n00:05 --> 00:01\nback\n\n:: --> ::\nx\n\n1:2:3:4 --> 5:5\ny"));
        Assert.Empty(PlayerSubtitles.Parse(""));
        Assert.Empty(PlayerSubtitles.Parse(new string('<', 200_000) + "-->"));
    }

    [Fact]
    public void A_subtitle_file_is_named_by_its_language()
    {
        Assert.Equal((null, "Subtitles"), PlayerSubtitles.LabelOf("Movie", "movie.srt"));
        Assert.Equal(("en", "English"), PlayerSubtitles.LabelOf("Movie", "Movie.en.srt"));
        Assert.Equal(("fre", "French (forced)"), PlayerSubtitles.LabelOf("Movie", "Movie.fre.forced.vtt"));
        Assert.Equal((null, "Subtitles (SDH)"), PlayerSubtitles.LabelOf("Movie", "Movie.cc.srt"));
        Assert.Null(PlayerSubtitles.LabelOf("Movie", "Movie 2.srt"));
        Assert.Null(PlayerSubtitles.LabelOf("Movie", "Movie.txt"));
    }

    [Fact]
    public void Subtitles_beside_the_video_in_any_encoding()
    {
        using var d = new TestDir();
        string At(string n) => Path.Combine(d.Path, n);
        File.WriteAllBytes(At("Film.srt"), Encoding.Latin1.GetBytes("1\n00:00:01,000 --> 00:00:02,000\ncafé\n"));
        File.WriteAllBytes(At("Film.fr.srt"), [0xff, 0xfe, .. Encoding.Unicode.GetBytes("1\n00:00:01,000 --> 00:00:02,000\ncafé\n")]);
        File.WriteAllText(At("Film.en.vtt"), "WEBVTT\n\n00:01.000 --> 00:02.000\ncafé\n");
        File.WriteAllText(At("Film 2.srt"), "");
        var (files, why) = PlayerSubtitles.Beside(At("Film.mkv"));
        Assert.Null(why);
        Assert.Equal("English|French|Subtitles", string.Join('|', files.Select(f => f.Label)));
        foreach (var f in files) Assert.Equal("café", PlayerSubtitles.Load(f.Path).Cues.Single().Text);
        File.WriteAllBytes(At("Big.srt"), [0xfe, 0xff, .. Encoding.BigEndianUnicode.GetBytes("1\n00:00:01,000 --> 00:00:02,000\ncafé\n")]); Assert.Equal("café", PlayerSubtitles.Load(At("Big.srt")).Cues.Single().Text);
        Assert.Equal("there are no timed lines in the subtitle file", PlayerSubtitles.Load(At("Film 2.srt")).Reason);
        File.WriteAllBytes(At("Film.srt"), new byte[PlayerSubtitles.MaxBytes + 1]);
        Assert.Equal("the subtitle file is over 2 MB", PlayerSubtitles.Load(At("Film.srt")).Reason);
        Assert.Equal("it could not be read (it is not there any more)", PlayerSubtitles.Load(At("no.srt")).Reason);
        Assert.Equal("its folder could not be read for subtitles", PlayerSubtitles.Beside(Path.Combine(d.Path, "gone", "a.mkv")).Reason);
    }

    [Fact]
    public void Id3_2_2_big_endian_text_and_unsynchronised_tags()
    {
        static byte[] Old(string id, byte[] d) => Cat(L(id), [(byte)(d.Length >> 16), (byte)(d.Length >> 8), (byte)d.Length], d);
        static byte[] Head(byte ver, byte flags, byte[] body) => Cat(L("ID3"), [ver, 0, flags], Safe(body.Length), body);
        static byte[] Big(string s) => Cat([2], Encoding.BigEndianUnicode.GetBytes(s));
        static byte[] Stuffed(byte[] d) => d.SelectMany(x => x == 0xff ? new byte[] { 0xff, 0 } : [x]).ToArray();
        var t = PlayerTags.Read(Cat(Head(2, 0, Cat(Old("TT2", Tx("Made title")), Old("TP1", Tx("Made artist")), Old("TAL", Tx("Made album")), Old("TP2", Tx("Made band")), Old("TRK", Tx("4/9")), Old("TPA", Tx("2/2")), Old("TYE", Tx("1998")),
            Old("TCO", Tx("(8)")), Old("PIC", Cat([0], L("JPG"), [3], [0], Jpg)))), Mp3Frames));
        Assert.Equal(("Made title", "Made artist", "Made album", "Made band", 4, 2, "1998", "Jazz"), (t.Title, t.Artist, t.Album, t.AlbumArtist, t.Track, t.Disc, t.Year, t.Genre)); Assert.Equal(Jpg, t.Cover!.Data);
        t = PlayerTags.Read(Cat(Id3(4, ("TIT2", Big("Ünï ✓"))), Mp3Frames)); Assert.Equal("Ünï ✓", t.Title);
        // The whole 2.3 tag, and one 2.4 frame that says so itself
        t = PlayerTags.Read(Cat(Head(3, 0x80, Stuffed(Id3(3, ("TIT2", Tx("Made ÿ title", 1)), ("APIC", Apic(Jpg, "image/jpeg")))[10..])), Mp3Frames)); Assert.Equal("Made ÿ title", t.Title); Assert.Equal(Jpg, t.Cover!.Data);
        var f = Stuffed(Tx("Made ÿ name", 1));
        t = PlayerTags.Read(Cat(Head(4, 0, Cat(L("TPE1"), Safe(f.Length), [0, 2], f)), Mp3Frames)); Assert.Equal("Made ÿ name", t.Artist);
    }
}
