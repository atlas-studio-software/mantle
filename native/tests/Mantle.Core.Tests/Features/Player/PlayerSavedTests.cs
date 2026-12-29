using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.Player;
using Mantle.Core.Tests.Features;
using Xunit;
using static Mantle.Core.Tests.PlayerKit;

namespace Mantle.Core.Tests;

public class PlayerSavedTests
{
    readonly MemoryStore _store = new("features\\player.json");
    readonly ManualTime _time = new();
    PlayerSaved Saved() => new(_store, _time);

    [Fact]
    public async Task Settings_queue_and_playlists_come_back_after_a_restart()
    {
        var s = Saved();
        Assert.Equal(new PlayerState(), s.State);
        var st = new PlayerState(0.3, true, 1.5, true, RepeatMode.One, false, "videos");
        Assert.True((await s.SetStateAsync(st)).Ok); Assert.True((await s.SetQueueAsync([V("a"), V("b")], 9)).Ok);
        var (pl, _) = await s.SavePlaylistAsync("  Mix ", [A("x")]);
        s = Saved();
        Assert.Equal(st, s.State); Assert.Equal([V("a"), V("b")], s.Queue!.Items); Assert.Equal(1, s.Queue.Index);
        Assert.Equal(("Mix", 1, pl!.Id), (s.Playlists.Single().Name, s.Playlists.Single().Count, s.Playlists.Single().Id));
        await s.SavePlaylistAsync("Mix 2", [A("x"), A("y")], pl.Id); Assert.Equal(("Mix 2", 2), (s.Playlists.Single().Name, s.Playlists.Single().Count));
        var (gone, _) = await s.DeletePlaylistAsync(pl.Id); Assert.Empty(s.Playlists);
        Assert.Equal("that playlist is already gone", (await s.DeletePlaylistAsync(pl.Id)).Reason);
        Assert.Null(await s.RestorePlaylistAsync(gone)); Assert.Equal("Mix 2", s.Playlists.Single().Name);
        Assert.Equal("give the playlist a name", (await s.SavePlaylistAsync(" ", [])).Reason);
        await s.SetQueueAsync(Enumerable.Range(0, 5003).Select(i => A("n" + i)).ToArray(), 0); Assert.Equal(5000, Saved().Queue!.Items.Count);
        _store.FailWrites = "disk full"; Assert.Equal("the playlist could not be saved", (await s.SavePlaylistAsync("n", [])).Reason);
    }

    [Fact]
    public async Task At_200_playlists_a_new_one_is_refused_and_a_long_one_is_cut()
    {
        var s = Saved(); Playlist? first = null;
        for (int i = 0; i < 200; i++) { var (p, why) = await s.SavePlaylistAsync("L" + i, [A("x")]); Assert.Null(why); first ??= p; }
        var over = await s.SavePlaylistAsync("more", [A("x")]); Assert.Null(over.Saved); Assert.Equal("there are already 200 playlists: delete one first", over.Reason);
        Assert.Equal(200, Saved().Playlists.Count); Assert.Matches("^[0-9a-f]{12}$", first!.Id);
        await s.SavePlaylistAsync("L0", Enumerable.Range(0, 5003).Select(i => A("n" + i)).ToArray(), first.Id); Assert.Equal(5000, Saved().Playlists.Single(p => p.Id == first.Id).Count);
    }

    [Fact]
    public async Task Damaged_settings_become_the_usual_ones()
    {
        _store.Put("state", JsonNode.Parse("""{"volume":"loud","speed":9,"repeat":"some","view":7}""")); _store.Put("queue", 5); _store.Put("playlists", JsonNode.Parse("""[1,{"id":"a"}]""")); _store.Put("resume", "x"); _store.Put("places", "x");
        var s = Saved();
        Assert.Equal((1.0, 4.0, RepeatMode.Off), (s.State.Volume, s.State.Speed, s.State.Repeat)); Assert.True(s.Queue is null || s.Queue.Items.Count == 0); Assert.Empty(s.Playlists);
        Assert.Null(s.PlaceOf(V("a"), 1)); Assert.True((await s.FlushAsync()).Ok);
    }

    [Fact]
    public async Task The_resume_switch_and_the_places_no_longer_write_over_each_other()
    {
        string old = new JsonObject { [PlayerSaved.KeyOf(V("a"))] = new JsonObject { ["t"] = 61.3, ["d"] = 900, ["size"] = 5, ["at"] = 1 } }.ToJsonString();
        _store.Put("resume", JsonNode.Parse(old));                                    // as Electron left it
        var s = Saved();
        Assert.Equal(61.3, s.PlaceOf(V("a"), 5)!.Value.At); Assert.True(s.HoldOld()); Assert.False(s.Unsaved);
        await _store.SetAsync("resume", false); s.KeepOld(); Assert.True((await s.FlushAsync()).Ok);      // the switch
        s = Saved(); Assert.Equal(61.3, s.PlaceOf(V("a"), 5)!.Value.At); Assert.False(s.HoldOld());
        s.SetPlace(V("b"), 5, 100, 900); await s.FlushAsync();
        Assert.True(_store.TryGet("resume", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.False); Assert.Equal(2, Saved().PlaceCount);
        _store.Put("resume", JsonNode.Parse(old)); s.SetPlace(V("c"), 5, 100, 900); await s.FlushAsync(); Assert.False(_store.TryGet("resume", out _));
    }

    [Fact]
    public async Task A_place_is_kept_per_file_and_version_and_names_no_file()
    {
        var s = Saved();
        Assert.False(s.SetPlace(V("a"), 5, double.NaN, 9).Ok);
        s.SetPlace(V("a"), 5, 61.26, 900.4); s.SetPlace(A("song"), 5, 60, 900); s.SetPlace(V("early"), 5, 9, 900); s.SetPlace(V("done"), 5, 890, 900);
        Assert.Equal((1, true, 0), (s.PlaceCount, s.Unsaved, _store.Writes));
        Assert.Equal(new ResumePlace(61.3, 900), s.PlaceOf(V("a").ToUpperInvariant(), 5)); Assert.Null(s.PlaceOf(V("a"), 6));
        _store.FailWrites = "disk full"; Assert.False((await s.FlushAsync()).Ok); Assert.True(s.Unsaved);
        _store.FailWrites = null; await s.FlushAsync(); Assert.False(s.Unsaved);
        Assert.DoesNotContain("Made", _store.Snapshot().ToString()); Assert.Equal(61.3, Saved().PlaceOf(V("a"), 5)!.Value.At);
        s.SetPlace(V("a"), 5, 0, 900); Assert.Equal(0, s.PlaceCount);
        for (int i = 0; i < 405; i++) { _time.AdvanceMs(1); s.SetPlace(V("n" + i), 5, 100, 900); }
        await s.FlushAsync(); Assert.Equal(400, s.PlaceCount); Assert.Null(s.PlaceOf(V("n0"), 5)); Assert.NotNull(s.PlaceOf(V("n404"), 5));
    }
}

public class PlayerLibraryTests
{
    static PlayerLibrary Of(TestDir d, int max = PlayerLibrary.MaxFiles) => new([new("audio", d.File("m"), "Music"), new("video", d.File("v"), "Videos")], d.File("data/player-library.json"), d.File("data/player-covers"), new SafeFile(WriteGate.Scratch(d.Path)), null, max);
    static void Put(TestDir d, string rel, byte[] data) { Directory.CreateDirectory(Path.GetDirectoryName(d.File(rel))!); System.IO.File.WriteAllBytes(d.File(rel), data); }

    [Fact]
    public async Task A_scan_finds_songs_and_videos_and_the_next_one_reads_only_what_changed()
    {
        using var d = new TestDir();
        Put(d, "m/x/one.mp3", PlayerBytes.Mp3("First", ("TPE1", PlayerBytes.Tx("Nobody")), ("TALB", PlayerBytes.Tx("Nowhere")), ("TRCK", PlayerBytes.Tx("2"))));
        Put(d, "m/x/two.mp3", PlayerBytes.Mp3("Second", ("TPE1", PlayerBytes.Tx("Nobody")), ("TALB", PlayerBytes.Tx("Nowhere")), ("TRCK", PlayerBytes.Tx("1"))));
        Put(d, "m/bare.wav", PlayerBytes.Wav(1)); Put(d, "m/.hidden/no.wav", PlayerBytes.Wav(1)); d.Write("m/notes.txt", "x"); d.Write("v/Trip/film.mp4", "x");
        var lib = Of(d); Assert.Empty(lib.Load().Songs); Assert.Null(lib.View().Reason);
        var s = await lib.ScanAsync(); Assert.Equal((true, 4, 0, 0, null), (s.Ok, s.Added, s.Changed, s.Removed, s.Reason));
        var v = lib.View(); Assert.Equal(["Second", "First", "bare"], v.Songs.Select(x => x.Title));
        Assert.Equal(("film", "Trip"), (v.Videos.Single().Title, v.Videos.Single().Folder)); Assert.Equal(2, v.Albums[0].Songs.Count); Assert.Equal("Nobody", v.Artists[0].Artist);
        Assert.Equal(2, v.Search("nowh").Songs.Count); Assert.Single(v.Search("trip").Videos); Assert.Empty(v.Search("zzz").Songs);
        var again = Of(d); Assert.Equal(3, again.Load().Songs.Count);
        System.IO.File.Delete(d.File("m/bare.wav")); s = await again.ScanAsync(); Assert.Equal((0, 0, 1, 3), (s.Added, s.Changed, s.Removed, s.Kept));
        s = await again.ScanAsync(true); Assert.Equal((3, 0), (s.Changed, s.Kept)); Assert.False(again.Scanning);
    }

    [Fact]
    public async Task What_could_not_be_read_or_saved_is_said()
    {
        using var d = new TestDir();
        Put(d, "m/a.wav", PlayerBytes.Wav(1)); Put(d, "m/b.wav", PlayerBytes.Wav(1)); d.Write("data/player-library.json", "{nope");
        var lib = Of(d, 1); Assert.Contains("it is damaged", lib.Load().Reason);
        var s = await lib.ScanAsync(); Assert.Equal("not found: Videos; stopped at 1 files", s.Reason); Assert.Equal(s.Reason, lib.View().Reason);
        var (file, why) = lib.SaveCover(new("image/png", PlayerBytes.Png)); Assert.Null(why); Assert.EndsWith(".png", file); Assert.Equal(file, lib.SaveCover(new("image/png", PlayerBytes.Png)).File);
    }

    [Fact]
    public async Task A_picture_in_the_folder_is_the_cover_of_songs_without_one()
    {
        using var d = new TestDir(); Directory.CreateDirectory(d.File("v"));
        Put(d, "m/x/one.mp3", PlayerBytes.Mp3("One")); Put(d, "m/x/two.mp3", PlayerBytes.Mp3("Two", ("APIC", PlayerBytes.Apic(PlayerBytes.Png, "image/png"))));
        Put(d, "m/x/folder.jpg", PlayerBytes.Jpg); Put(d, "m/x/front.jpg", PlayerBytes.Jpg); Put(d, "m/bare.wav", PlayerBytes.Wav(1));
        var lib = Of(d); Assert.Null((await lib.ScanAsync()).Reason);
        string? Cover(string title) => lib.View().Songs.Single(x => x.Title == title).Cover;
        Assert.Equal(Path.GetFullPath(d.File("m/x/folder.jpg")), Path.GetFullPath(Cover("One")!));        // its order, not the first by name
        Assert.StartsWith(Path.GetFullPath(d.File("data/player-covers")), Path.GetFullPath(Cover("Two")!)); Assert.Null(Cover("bare"));
    }

    [Fact]
    public async Task A_cover_that_cannot_be_saved_is_said_and_the_song_is_still_listed()
    {
        using var d = new TestDir(); Directory.CreateDirectory(d.File("v")); d.Write("data/player-covers", "a file where the folder belongs");
        Put(d, "m/one.mp3", PlayerBytes.Mp3("One", ("APIC", PlayerBytes.Apic(PlayerBytes.Png, "image/png"))));
        var lib = Of(d); var s = await lib.ScanAsync();
        Assert.StartsWith("a cover could not be saved (", s.Reason); Assert.Equal(("One", null), (lib.View().Songs.Single().Title, lib.View().Songs.Single().Cover));
    }

    [Fact, System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task A_folder_that_cannot_be_read_and_a_list_that_cannot_be_saved_are_said()
    {
        using var d = new TestDir(); Directory.CreateDirectory(d.File("v")); Put(d, "m/a.wav", PlayerBytes.Wav(1)); Put(d, "m/shut/b.wav", PlayerBytes.Wav(1));
        d.Write("data/player-library.json", "{\"version\":1}"); Assert.Equal("the library list was from an older Mantle Player, so it is read again", Of(d).Load().Reason);
        System.IO.File.Delete(d.File("data/player-library.json")); Directory.CreateDirectory(d.File("data/player-library.json"));      // a folder stands where the list goes
        // The test's own folder is held open and shared with no one, so listing it is refused for a moment, whatever rights the
        // test runs with (a rule on the folder does not hold for an administrator who may back files up).
        using (var held = CreateFileW(d.File("m/shut"), ListDirectory, 0, 0, OpenExisting, BackupSemantics, 0))
        {
            Assert.False(held.IsInvalid, "the test could not hold its own folder open");
            var lib = Of(d); var s = await lib.ScanAsync();
            Assert.StartsWith("1 folder could not be read; the library list could not be saved (", s.Reason); Assert.Equal("a", Assert.Single(lib.View().Songs).Title);
        }
        Assert.Single(Directory.GetFiles(d.File("m/shut")));
    }

    const uint ListDirectory = 1, OpenExisting = 3, BackupSemantics = 0x02000000;   // the last: a folder may be opened
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [Fact]
    public async Task Search_needs_every_word_in_any_of_a_songs_fields()
    {
        using var d = new TestDir(); Directory.CreateDirectory(d.File("v"));
        Put(d, "m/a.mp3", PlayerBytes.Mp3("Blue", ("TPE1", PlayerBytes.Tx("Nobody")), ("TALB", PlayerBytes.Tx("Nowhere")), ("TPE2", PlayerBytes.Tx("Everyone")), ("TCON", PlayerBytes.Tx("(17)")))); Put(d, "m/b.mp3", PlayerBytes.Mp3("Green"));
        var lib = Of(d); await lib.ScanAsync(); var v = lib.View();
        foreach (string q in new[] { "blue", "NOBODY", "nowhere", "everyone", "rock", "rock blue every" }) Assert.Equal("Blue", Assert.Single(v.Search(q).Songs).Title);
        Assert.Empty(v.Search("blue green").Songs);
    }
}
