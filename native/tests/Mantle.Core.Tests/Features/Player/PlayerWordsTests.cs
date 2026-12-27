using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Args;
using Mantle.Core.Features.Player;
using Mantle.Core.Tests.Features;
using Xunit;
using static Mantle.Core.Tests.PlayerKit;

namespace Mantle.Core.Tests;

/// <summary>The lists and the exact words a parity row names, where no other player test reads them.</summary>
public class PlayerWordsTests
{
    [Theory]
    [InlineData("video", "mp4 m4v mov mkv webm avi wmv asf flv mpg mpeg m2ts mts ts 3gp ogv vob divx rm rmvb")]
    [InlineData("audio", "mp3 m4a aac flac wav ogg oga opus wma aiff aif ape mka ac3 dts amr mid midi weba")]
    [InlineData("subtitle", "srt vtt")]
    public void Every_ending_has_its_kind(string kind, string endings)
    {
        foreach (string e in endings.Split(' ')) Assert.Equal((e, kind), (e, PlayerFormats.KindOf(@"C:\Made up\a." + e.ToUpperInvariant())));
    }

    [Theory]
    [InlineData("English", "en eng")] [InlineData("French", "fr fre fra")] [InlineData("Spanish", "es spa")] [InlineData("German", "de ger deu")] [InlineData("Italian", "it ita")]
    [InlineData("Portuguese", "pt por")] [InlineData("Japanese", "ja jpn")] [InlineData("Korean", "ko kor")] [InlineData("Chinese", "zh chi zho")] [InlineData("Russian", "ru rus")]
    [InlineData("Dutch", "nl")] [InlineData("Swedish", "sv")] [InlineData("Polish", "pl")] [InlineData("Arabic", "ar")] [InlineData("Hindi", "hi")]
    public void A_subtitle_language_has_its_name(string name, string codes)
    {
        foreach (string c in codes.Split(' ')) Assert.Equal((c, name), PlayerSubtitles.LabelOf("Movie", "Movie." + c + ".srt"));
    }

    [Fact]
    public void Only_whole_short_paths_come_in_from_the_command_line()
    {
        string longest = @"C:\" + new string('a', 1021);
        Assert.Equal([longest, @"\\pc\share\b.mp4"], OpenRequest.PlayFiles(["--play=" + longest, "--play=" + longest + "a", "--play=\\\\pc\\share\\b.mp4", "--play=C:\\a\nb.mp4", "--play=C:\\a\rb.mp4", "--play=C:\\a\0.mp4", "--play=", "--play=C:a.mp4"]));
    }

    [Fact]
    public void What_the_window_says_when_there_is_nothing_to_show()
    {
        Assert.Equal("Nothing playing", PlayerModel.NothingPlaying); Assert.Equal("This playlist is empty", PlayerModel.PlaylistEmpty); Assert.Equal("All playlists", PlayerModel.PlaylistsBack);
        Assert.Equal(new EmptyState("Nothing is playing", "Drop video or music here, or open files", true), PlayerModel.Nothing);
        Assert.Equal(new EmptyState("The play queue is empty", "Play something from Music or Videos, or drop files here", false), PlayerModel.QueueEmpty);
        Assert.Equal(new EmptyState("No playlists yet", "Play some songs or videos, then save the play queue as a playlist", false), PlayerModel.NoPlaylists);
        Assert.Equal(("Save as playlist", "Playlist name"), (PlayerModel.SaveDialogHead, PlayerModel.SaveDialogHint));
        Assert.Equal("Read the Music and Videos folders again", PlayerModel.RescanTitle);
    }

    [Fact]
    public async Task An_empty_videos_view_says_why()
    {
        var k = await new PlayerKit().Start(); k.M.Go(PlayerView.Videos); await k.M.RefreshLibraryAsync();
        Assert.Equal(new EmptyState("No videos yet", "Mantle Player shows the videos in your Videos folder, Game Bar and Mantle clips included. Open files to play others.", true), k.M.VideosEmpty);
        k.Lib = k.Lib with { Scanning = true }; await k.M.RefreshLibraryAsync(); Assert.Equal("Reading your videos…", k.M.VideosEmpty!.Title);
    }

    [Fact]
    public async Task Added_files_start_only_when_nothing_plays()
    {
        var k = await new PlayerKit().Start(); Assert.False(k.M.CanPrevious);
        k.M.Load(new([A("a"), A("b")], 0, true)); Assert.Equal((2, 0, "load a"), (k.M.Items.Count, k.M.Index, k.Last("load"))); k.Open(); Assert.True(k.M.Playing);
        k.M.Load(new([A("c")], 0, true)); Assert.Equal((3, 0, "load a"), (k.M.Items.Count, k.M.Index, k.Last("load")));
    }

    [Fact]
    public async Task The_buttons_say_what_they_do()
    {
        var k = await new PlayerKit().Start(A("a"), A("b")); k.Open();
        Assert.Equal("Mute (M)", k.M.MuteTitle); k.M.ToggleMute(); Assert.Equal("Unmute (M)", k.M.MuteTitle);
        k.M.ToggleShuffle(true); Assert.Equal(("Shuffle on", "Shuffle: on (S)"), (k.M.Toast!.Text, k.M.ShuffleTitle));
        k.M.ToggleShuffle(true); Assert.Equal(("Shuffle off", "Shuffle: off (S)"), (k.M.Toast!.Text, k.M.ShuffleTitle));
        k.M.ClearQueue(); Assert.Equal(("Cleared the play queue", "Undo"), (k.M.Toast!.Text, k.M.Toast.Action));
    }

    sealed class Only(params string[] codecs) : IPlayerWindows
    {
        public bool? Opens(string container) => container == "mp4" || container == "matroska";
        public bool? Decodes(string codec) => codecs.Contains(codec);
    }
    static Verdict Judge(string container, params (TrackType Type, string Codec, string Label)[] tracks) =>
        PlayerVerdict.Of(new(container, tracks.Select(t => new MediaTrack(t.Type, t.Codec, t.Label)).ToList(), null, null), new Only("h264", "aac"));

    [Fact]
    public void A_verdict_names_what_is_missing()
    {
        (TrackType, string, string) video = (TrackType.Video, "h264", "H.264"), sound = (TrackType.Audio, "aac", "AAC"), dts = (TrackType.Audio, "dts", "DTS");
        Assert.Equal((PlayState.Play, null), At(Judge("mp4", video, sound)));
        Assert.Equal((PlayState.No, "Mantle Player can't decode its sound: DTS"), At(Judge("matroska", dts)));
        Assert.Equal((PlayState.No, "This PC can't decode its video: HEVC (H.265). HEVC plays only where Windows can decode it: install \"HEVC Video Extensions\" from the Microsoft Store"), At(Judge("mp4", (TrackType.Video, "hevc", "HEVC (H.265)"), sound)));
        Assert.Equal((PlayState.Partial, "No sound: its audio is DTS, which Mantle Player can't decode"), At(Judge("matroska", video, dts)));
        Assert.Equal((PlayState.Play, "1 of its sound tracks (DTS) can't play"), At(Judge("matroska", video, sound, dts)));
        Assert.Equal((PlayState.Play, "Its built-in subtitles (SRT text) can't be shown yet; a .srt or .vtt file with the same name can"), At(Judge("matroska", video, sound, (TrackType.Text, "srt", "SRT text"))));
        Assert.Null(Judge("matroska", video, sound, (TrackType.Text, "webvtt", "WebVTT")).Reason);
        Assert.StartsWith("Mantle Player can't open ", Judge("flv", video, sound).Reason); Assert.EndsWith(" files (inside: H.264 and AAC)", Judge("flv", video, sound).Reason);
        static (PlayState, string?) At(Verdict v) => (v.State, v.Reason);
    }

    [Fact]
    public async Task Words_for_what_did_not_happen()
    {
        var k = await new PlayerKit().Start(V("a")); k.Open();
        Assert.Equal("No subtitles for this file: put a .srt or .vtt with the same name next to it", k.M.SubtitlesTitle);
        await k.M.OpenAsync([V("b")], false); Assert.Equal(("They did not open", true), (k.M.Toast!.Text, k.M.Toast.Warn));
        Assert.Equal("Mini player (Ctrl+M)", k.M.MiniTitle); k.M.SetMini(true); Assert.Equal("Back to the full window (Esc)", k.M.MiniTitle);
        Assert.Equal(("that file is not there any more (or it is a folder)", "none of those files are there any more"), (PlayerBackend.OneGone, PlayerBackend.AllGone));
        Assert.Equal(("the queue could not be saved", "the player settings could not be saved"), (PlayerBackend.QueueNotSaved, PlayerBackend.StateNotSaved));
        Assert.Equal(("Test run: would show it in Mantle Files", "Test run: would show Windows' Open with"), (PlayerBackend.TestReveal, PlayerBackend.TestOpenWith));
        Assert.Equal("Mantle Player is not open", PlayerFeature.NotOpen);
    }

    [Fact]
    public async Task A_playlist_that_could_not_be_taken_out_or_put_back_is_said()
    {
        var store = new MemoryStore("features\\player.json"); var s = new PlayerSaved(store, new ManualTime());
        var (list, _) = await s.SavePlaylistAsync("Mix", [A("a")]); Assert.Matches("^[0-9a-f]{12}$", list!.Id);
        store.FailWrites = "disk full"; Assert.Equal((null, "the playlist could not be removed"), await s.DeletePlaylistAsync(list.Id)); Assert.Single(s.Playlists);
        store.FailWrites = null; await s.DeletePlaylistAsync(list.Id); store.FailWrites = "disk full"; Assert.Equal("the playlist could not be put back", await s.RestorePlaylistAsync(list));
    }

    [Fact]
    public async Task A_scan_goes_twelve_folders_down_and_leaves_programs_and_typescript_alone()
    {
        using var d = new TestDir();
        string at = d.File("m"); void Song(string dir, string name) { Directory.CreateDirectory(dir); System.IO.File.WriteAllBytes(Path.Combine(dir, name), PlayerBytes.Wav(1)); }
        for (int i = 1; i <= 13; i++) { at = Path.Combine(at, "d" + i); Song(at, "s" + i + ".wav"); }
        Song(d.File("m/node_modules"), "no.wav"); Song(d.File("v"), "code.ts"); Song(d.File("v"), "clip.mp4");
        var lib = new PlayerLibrary([new("audio", d.File("m"), "Music"), new("video", d.File("v"), "Videos")], d.File("data/player-library.json"), d.File("data/player-covers"), new Mantle.Core.Data.SafeFile(Mantle.Core.Data.WriteGate.Scratch(d.Path)));
        await lib.ScanAsync(); var v = lib.View();
        Assert.Equal(Enumerable.Range(1, 12).Select(i => "s" + i).Order(), v.Songs.Select(x => x.Title).Order()); Assert.Equal(["clip"], v.Videos.Select(x => x.Title));
        Assert.Equal((12, 50000), (PlayerLibrary.MaxDepth, PlayerLibrary.MaxFiles));
    }
}
