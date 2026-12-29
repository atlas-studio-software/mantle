using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features;
using Mantle.Core.Features.Player;
using Mantle.Core.Features.Run;
using Mantle.Core.Platform;
using Xunit;
using FilesFeature = Mantle.Core.Features.Files.FilesFeature;
using static Mantle.Core.Tests.PlayerRig;

namespace Mantle.Core.Tests;

/// <summary>Mantle Player's feature: the ways in, the commands, the options, stopping. The media are made-up bytes in a test folder.</summary>
[Collection("files feature")]
public class PlayerFeatureTests
{
    static string S(JsonElement e, string k) => e.GetProperty(k).GetString()!;
    static string[] Items(JsonElement e) => e.EnumerateArray().Select(x => x.GetString()!).ToArray();

    // ---- the ways in

    [Fact]
    public void Without_a_window_it_says_so_and_nothing_is_queued() => Play(async k =>
    {
        using var d = new TestDir("play"); string f = d.Write("a.mp4", "x");
        Assert.False(k.R.Hub.Piece("player").Ok); Assert.Contains("window", k.R.Hub.Piece("player").Reason);
        Assert.False(k.F.Ready);
        Assert.Equal(PlayerFeature.NoWindow, await k.No("open")); Assert.Equal(PlayerFeature.NoWindow, await k.No("open", J(("path", f))));
        Assert.Equal(PlayerFeature.NoWindow, await k.No("window", J(("op", "min"))));
        Assert.Equal(WindowState.NotBuilt, new LaunchSeams().OpenWindow("player", "launcher").State);     // the launcher then opens Windows' player, as today
        var s = await k.Ok("boot"); Assert.Empty(s.GetProperty("pending").EnumerateArray());
        PlayerFeature.ResetModule(); Assert.Equal(WindowState.NotBuilt, new LaunchSeams().OpenWindow("player", "launcher").State);
    }, window: false);

    [Fact]
    public void The_launcher_opens_it_and_a_switched_off_one_is_off() => Play(async k =>
    {
        Assert.True(k.R.Hub.Piece("player").Ok);
        Assert.Equal(WindowState.Opened, new LaunchSeams().OpenWindow("player", "launcher").State); Assert.Equal("launcher", k.Shell!.Shown.Single());
        k.Shell.ShowFails = "no screen"; var w = new LaunchSeams().OpenWindow("player", "launcher");
        Assert.Equal(WindowState.Failed, w.State); Assert.Contains("no screen", w.Reason);
        k.R.Host.SetEnabled("player", false, "the test"); await Task.Yield();
        Assert.Equal("switched off", k.Shell.Closed.Single()); Assert.False(k.F.Ready);
        Assert.Equal(WindowState.Off, new LaunchSeams().OpenWindow("player", "launcher").State); Assert.Equal(PlayerFeature.OffWords, await k.No("open"));
    });

    [Fact]
    public void A_file_handed_to_a_window_that_closes_first_opens_in_the_next_one_in_order() => Play(async k =>
    {
        using var d = new TestDir("play"); string a = d.Write("a.mp3", "x"), b = d.Write("b.mkv", "x");
        await k.Ok("open", J(("path", a))); Assert.Single(k.Shell!.Shown);
        k.F.WindowClosed("the test", [new([b], 0, false, "Mantle Files")], again: true);                  // it had taken b and not played it
        await Files.FilesRig.Until(() => k.Shell.Shown.Count == 2, "the window did not come back");
        Assert.Empty(k.Shell.Loads);
        var p = (await k.Ok("boot")).GetProperty("pending");
        Assert.Equal([b, a], p.EnumerateArray().Select(x => Items(x.GetProperty("items"))[x.GetProperty("index").GetInt32()]).ToArray());
        k.F.WindowClosed("the test"); await Files.FilesRig.Until(() => !((PlayerBackend)k.F.Backend).WindowOpen, "it stayed open");
        Assert.Equal(2, k.Shell.Shown.Count);                                                             // nothing waits: closed is closed
        await k.Ok("open"); Assert.Empty((await k.Ok("boot")).GetProperty("pending").EnumerateArray());
        k.F.WindowClosed("the test", again: true);                                                        // asked for while it was closing
        await Files.FilesRig.Until(() => k.Shell.Shown.Count == 4, "it was asked for and did not come");
        Assert.True(k.R.Hub.Piece("player").Ok);
    });

    [Fact]
    public void Two_windows_that_die_before_they_start_let_the_file_go_and_say_so() => Play(async k =>
    {
        using var d = new TestDir("play"); string a = d.Write("a.mp3", "x");
        await k.Ok("open", J(("path", a)));
        k.F.WindowClosed("the test"); await Files.FilesRig.Until(() => k.Shell!.Shown.Count == 2, "no second try");
        k.F.WindowClosed("the test"); await Files.FilesRig.Until(() => !k.R.Hub.Piece("player").Ok, "nothing was said");
        Assert.Equal(PlayerFeature.NotStarted, k.R.Hub.Piece("player").Reason); Assert.Equal(2, k.Shell!.Shown.Count);
        await k.Ok("open"); Assert.Empty((await k.Ok("boot")).GetProperty("pending").EnumerateArray());   // not kept for a window opened for something else
        Assert.True(k.R.Hub.Piece("player").Ok);
    });

    [Fact]
    public void The_windows_place_is_kept_and_nonsense_is_refused() => Play(async k =>
    {
        Assert.Null(k.F.WindowPlace);
        await k.Ok("place", J(("x", -40), ("y", 60), ("w", 900), ("h", 640)));
        Assert.Equal(new PlayerRect(-40, 60, 900, 640), k.F.WindowPlace); Assert.True(k.Store.TryGet("bounds", out _));
        Assert.Contains("not readable", await k.No("place", J(("x", 1), ("y", 2), ("w", "wide"), ("h", 3))));
        Assert.Contains("could not be saved", await k.No("place", J(("x", 1), ("y", 2), ("w", 0), ("h", 3))));
        Assert.Equal(new PlayerRect(-40, 60, 900, 640), k.F.WindowPlace);
    });

    [Fact]
    public void One_file_brings_its_folder_along_and_several_are_the_queue_as_given() => Play(async k =>
    {
        using var d = new TestDir("play");
        string e10 = d.Write("Show 10.mkv", "x"), e2 = d.Write("Show 2.mkv", "x"), e1 = d.Write("Show 1.mkv", "x"); d.Write("song.mp3", "x"); d.Write("notes.txt", "x");
        Assert.Equal(3, (await k.Ok("open", J(("path", e2), ("via", "Mantle Files")))).GetProperty("count").GetInt32());
        var boot = await k.Ok("boot"); var load = boot.GetProperty("pending")[0];
        Assert.Equal([e1, e2, e10], Items(load.GetProperty("items"))); Assert.Equal(1, load.GetProperty("index").GetInt32()); Assert.Equal("Mantle Files", S(load, "via"));
        await k.Ok("open", J(("paths", new[] { e10, e1 }), ("via", "<b>"))); Assert.Equal([e10, e1], k.Shell!.Loads[^1].Items); Assert.Equal("Mantle", k.Shell.Shown[^1]);
        await k.Ok("open", J(("path", e1), ("add", true))); Assert.True(k.Shell.Loads[^1].Add); Assert.Single(k.Shell.Loads[^1].Items);
        await k.R.Host.SetOptionAsync("player", "folderQueue", FeatureOptions.Parse("false"), "the test");
        await k.Ok("open", J(("path", e2))); Assert.Equal([e2], k.Shell.Loads[^1].Items);
        Assert.Equal(PlayerBackend.OneGone, await k.No("open", J(("path", d.File("gone.mp4"))))); Assert.Equal(PlayerBackend.AllGone, await k.No("open", J(("paths", new[] { d.File("x"), d.File("y") }))));
        Assert.Equal(PlayerBackend.OneGone, await k.No("open", J(("path", d.Path)))); Assert.Equal(PlayerBackend.OneGone, await k.No("open", J(("path", "Show 1.mkv"))));
        Assert.DoesNotContain(k.R.Lines, l => l.Contains("Show") || l.Contains(d.Path));
    });

    [Fact]
    public void A_folder_of_more_than_500_keeps_the_opened_one()
    {
        using var d = new TestDir("play");
        for (int i = 1; i <= 640; i++) d.Write($"e{i}.mp4", "");
        var (items, at) = PlayerBackend.Siblings(d.File("e600.mp4"));
        Assert.Equal(PlayerBackend.MaxFolder, items.Count); Assert.EndsWith("e600.mp4", items[at]);
        (items, at) = PlayerBackend.Siblings(d.File("e3.mp4")); Assert.Equal((2, 500), (at, items.Count));
    }

    // ---- the commands

    [Fact]
    public void Prepare_says_what_a_file_is_and_a_video_goes_on_where_it_was_left() => Play(async k =>
    {
        using var d = new TestDir("play");
        string film = d.File("Film.mp4"), song = d.File("Song.mp3");
        File.WriteAllBytes(film, PlayerBytes.Mp4("isom", false, PlayerBytes.Avc, PlayerBytes.Aac)); File.WriteAllBytes(song, PlayerBytes.Mp3("One", ("TPE1", PlayerBytes.Tx("Band"))));
        d.Write("Film.en.srt", "1\n00:00:01,000 --> 00:00:02,000\nHello\n");
        var f = await k.Ok("prepare", J(("path", film)));
        Assert.Equal(("video", "play", "Film.mp4"), (S(f, "kind"), S(f.GetProperty("verdict"), "state"), S(f, "name"))); Assert.Equal(1, f.GetProperty("subs").GetArrayLength()); Assert.Equal(JsonValueKind.Null, f.GetProperty("resume").ValueKind);
        var a = await k.Ok("prepare", J(("path", song))); Assert.Equal(("audio", "One", "Band"), (S(a, "kind"), S(a.GetProperty("tags"), "title"), S(a.GetProperty("tags"), "artist")));
        Assert.Equal(PlayerBackend.FileGone, await k.No("prepare", J(("path", d.File("no.mp4"))))); Assert.Equal(PlayerBackend.FileGone, await k.No("prepare"));

        await k.Ok("resume", J(("path", film), ("t", 100), ("d", 900))); Assert.Equal(0, k.Store.Writes);
        k.R.Time.Advance(PlayerBackend.PlaceWait); await Task.Yield(); Assert.Equal(1, k.Store.Writes);       // one write for many places
        Assert.Equal(100, (await k.Ok("prepare", J(("path", film)))).GetProperty("resume").GetProperty("t").GetDouble());
        Assert.Contains("no position", await k.No("resume", J(("path", film)))); Assert.Equal(PlayerBackend.FileGone, await k.No("resume", J(("path", d.File("no.mp4")), ("t", 50), ("d", 90))));
        await k.R.Host.SetOptionAsync("player", "resume", FeatureOptions.Parse("false"), "the test");
        Assert.Equal(JsonValueKind.Null, (await k.Ok("prepare", J(("path", film)))).GetProperty("resume").ValueKind);
        await k.Ok("resume", J(("path", film), ("t", 200), ("d", 900), ("now", true)));                        // still kept, and the switch stays off
        await k.R.Host.SetOptionAsync("player", "resume", FeatureOptions.Parse("true"), "the test");
        Assert.Equal(200, (await k.Ok("prepare", J(("path", film)))).GetProperty("resume").GetProperty("t").GetDouble());
        k.Store.FailWrites = "disk full"; Assert.Equal(PlayerBackend.PlaceNotSaved, await k.No("resume", J(("path", film), ("t", 300), ("d", 900), ("now", true))));
    });

    [Fact]
    public void Switching_resume_does_not_lose_the_places_Electron_saved() => Play(async k =>
    {
        Assert.Equal(0, k.Store.Writes);                                                                       // starting alone writes nothing
        await k.R.Host.SetOptionAsync("player", "resume", FeatureOptions.Parse("false"), "the test"); await Task.Yield();
        Assert.True(k.Store.TryGet("places", out var p) && p.EnumerateObject().Count() == 1); Assert.True(k.Store.TryGet("resume", out var r) && r.ValueKind == JsonValueKind.False);
    }, before: k => k.Store.Put("resume", JsonNode.Parse("""{"0123456789abcdef":{"t":60,"d":900,"size":5,"at":1}}""")));

    [Fact]
    public void State_queue_and_playlists_are_saved_by_their_commands() => Play(async k =>
    {
        string a = @"C:\Made up\a.mp3", b = @"C:\Made up\b.mp3";
        var s = (await k.Ok("state", J(("volume", 0.25)))).GetProperty("state"); Assert.Equal(0.25, s.GetProperty("volume").GetDouble());
        await k.Ok("state", J(("speed", 1.5))); await k.Ok("queue", J(("items", new[] { a, b }), ("index", 1)));
        var pl = await k.Ok("plsave", J(("name", "Mix"), ("items", new[] { a }))); string id = S(pl, "id"); Assert.Equal(1, pl.GetProperty("count").GetInt32());
        Assert.Equal("Mix two", S(await k.Ok("plsave", J(("name", "Mix two"), ("items", new[] { a, b }), ("id", id))), "name"));
        var boot = await k.Ok("boot");
        Assert.Equal((0.25, 1.5), (boot.GetProperty("state").GetProperty("volume").GetDouble(), boot.GetProperty("state").GetProperty("speed").GetDouble()));
        Assert.Equal([a, b], Items(boot.GetProperty("queue").GetProperty("items"))); Assert.Equal(1, boot.GetProperty("queue").GetProperty("index").GetInt32());
        Assert.Equal("Mix two", S(boot.GetProperty("playlists")[0], "name")); Assert.Equal([a, b], Items((await k.Ok("playlist", J(("id", id)))).GetProperty("playlist").GetProperty("items")));
        var undo = (await k.Ok("pldelete", J(("id", id)))).GetProperty("undo"); Assert.Equal(0, (await k.Ok("playlists")).GetProperty("playlists").GetArrayLength()); Assert.Equal(PlayerFeature.ListGone, await k.No("playlist", J(("id", id))));
        await k.Ok("plrestore", "{\"playlist\":" + undo.GetRawText() + "}"); Assert.Equal(id, S((await k.Ok("playlists")).GetProperty("playlists")[0], "id"));
        Assert.Contains("name", await k.No("plsave", J(("items", new[] { a })))); Assert.Equal("nothing to put back", await k.No("plrestore")); Assert.Equal(PlayerFeature.BadList, await k.No("plrestore", """{"playlist":{"id":"x"}}""")); Assert.NotNull(await k.No("pldelete", J(("id", "zz"))));
        k.Store.FailWrites = "disk full"; Assert.Equal(PlayerBackend.StateNotSaved, await k.No("state", J(("speed", 1)))); Assert.Equal(PlayerBackend.QueueNotSaved, await k.No("queue", J(("items", Array.Empty<string>()))));
    });

    static Func<PlayerFeature.Host, PlayerFeature.Host> On(TestDir d) => h => h with {
        DataRoot = d.File("data"), Files = new SafeFile(WriteGate.Scratch(d.Path)), Roots = PlayerFeature.RootsFor(true, $"music={d.File("Music")};videos={d.File("Videos")}", @"C:\Never", @"C:\Never") };

    [Fact]
    public void The_library_is_read_when_its_window_is_up_and_the_rows_are_announced()
    {
        using var d = new TestDir("play"); Directory.CreateDirectory(d.File("Music")); Directory.CreateDirectory(d.File("Videos")); Directory.CreateDirectory(d.File("data"));
        File.WriteAllBytes(d.File(@"Music\one.mp3"), PlayerBytes.Mp3("One", ("TPE1", PlayerBytes.Tx("Band")), ("TALB", PlayerBytes.Tx("First")))); File.WriteAllBytes(d.File(@"Videos\Film.mp4"), PlayerBytes.Mp4("isom", false, PlayerBytes.Avc));
        Play(async k => {
            Assert.Equal(["Music", "Videos"], Items((await k.Ok("library")).GetProperty("roots"))); Assert.False((await k.Ok("library")).GetProperty("scanning").GetBoolean());       // no window, no reading
            await k.Ok("open"); Assert.True((await k.Ok("library")).GetProperty("scanning").GetBoolean());
            await Files.FilesRig.Until(() => k.Shell!.Changed == 1, "the folders were not read");
            Assert.Equal("One", S(JsonSerializer.SerializeToElement(k.R.Events.Published.Single(e => e.Name == "player.library").Payload).GetProperty("songs")[0], "title"));
            var v = await k.Ok("library", J(("q", "band"))); Assert.Equal((1, 0), (v.GetProperty("songs").GetArrayLength(), v.GetProperty("videos").GetArrayLength()));
            v = await k.Ok("library"); Assert.False(v.GetProperty("scanning").GetBoolean()); Assert.Equal("Film", S(v.GetProperty("videos")[0], "title"));    // read a moment ago: not again
            k.R.Time.Advance(PlayerBackend.ScanEvery + TimeSpan.FromSeconds(1)); Assert.True((await k.Ok("library")).GetProperty("scanning").GetBoolean()); await Files.FilesRig.Until(() => k.Shell!.Changed == 2, "the second reading");
            Assert.True((await k.Ok("rescan")).GetProperty("scanning").GetBoolean()); await Files.FilesRig.Until(() => k.Shell!.Changed == 3, "the full reading");
            Assert.True(k.R.Logged("library rescan: ")); Assert.DoesNotContain(k.R.Lines, l => l.Contains("Film") || l.Contains("Band") || l.Contains(d.Path));
        }, host: On(d));
        Play(async k => { Assert.Equal(PlayerBackend.NoLibrary, S(await k.Ok("library"), "reason")); Assert.Equal(PlayerBackend.NoLibrary, await k.No("rescan")); });
    }

    [Fact]
    public void Thumbnails_come_from_Windows_once_and_are_kept()
    {
        using var d = new TestDir("play"); Directory.CreateDirectory(d.File("data")); string a = d.Write("a.mp4", "x"), b = d.Write("b.mp4", "x"), gone = d.File("gone.mp4");
        Play(async k => {
            int asked = 0;
            k.R.Platform.Handle("files.thumbs", _ => { asked++; return PlatformReply.Success(FeatureOptions.Parse($$"""{"results":[{"kind":"thumb","png":"{{Convert.ToBase64String(PlayerBytes.Png)}}"},{"kind":"icon","png":"AAAA"}]}""")); });
            var t = (await k.Ok("thumbs", J(("paths", new[] { a, b, gone })))).GetProperty("thumbs");
            Assert.Equal(PlayerBytes.Png, File.ReadAllBytes(S(t, a))); Assert.Equal(JsonValueKind.Null, t.GetProperty(b).ValueKind); Assert.Equal(JsonValueKind.Null, t.GetProperty(gone).ValueKind);
            Assert.StartsWith(d.File("data"), S(t, a)); Assert.DoesNotContain("a.mp4", S(t, a));
            await k.Ok("thumbs", J(("paths", new[] { a }))); Assert.Equal(1, asked);
            k.R.Platform.Handle("files.thumbs", _ => PlatformReply.Fail(PlatformOutcome.Failed, "busy"));
            Assert.Contains("busy", S(await k.Ok("thumbs", J(("paths", new[] { b }))), "reason"));
        }, host: On(d));
    }

    [Fact]
    public void Show_in_folder_falls_back_to_File_Explorer_and_a_test_run_does_neither()
    {
        using var d = new TestDir("play"); string a = d.Write("a.mp4", "x"), files = FilesFeature.OffWords; string? explorer = null; int shown = 0;
        PlayerFeature.Host H(PlayerFeature.Host h) => h with { ShowInFiles = _ => { shown++; return new(files.Length > 0 ? files : null); }, Explorer = _ => { shown++; return new(explorer); }, Owner = () => "77" };
        Play(async k => {
            Assert.Equal(PlayerBackend.FilesOff, S(await k.Ok("reveal", J(("path", a))), "note")); explorer = "refused"; Assert.Contains("refused", await k.No("reveal", J(("path", a))));
            files = FilesFeature.FullWords; explorer = null; Assert.Equal("opened in File Explorer: Mantle Files did not open (" + FilesFeature.FullWords + ")", S(await k.Ok("reveal", J(("path", a))), "note"));   // on, but it would not: never "off"
            files = ""; Assert.Equal(JsonValueKind.Null, (await k.Ok("reveal", J(("path", a)))).GetProperty("note").ValueKind); Assert.Equal(PlayerBackend.FileGone, await k.No("reveal", J(("path", d.File("no")))));
            k.R.Platform.Answer("files.openwithdialog", "{}"); await k.Ok("openwith", J(("path", a))); Assert.Contains("77", k.R.Platform.Calls.Single(c => c.Verb == "files.openwithdialog").ArgsJson);
            k.R.Platform.Handle("files.openwithdialog", _ => PlatformReply.Fail(PlatformOutcome.Failed, "refused")); Assert.Contains("refused", await k.No("openwith", J(("path", a))));
        }, host: H);
        shown = 0;
        Play(async k => {
            Assert.Equal(PlayerBackend.TestReveal, S(await k.Ok("reveal", J(("path", a))), "note")); Assert.Equal(PlayerBackend.TestOpenWith, S(await k.Ok("openwith", J(("path", a))), "note"));
            Assert.Equal(0, shown); Assert.DoesNotContain(k.R.Platform.Calls, c => c.Verb.StartsWith("files."));
            await k.Ok("open"); Assert.True(k.R.Logged("test mode: hidden, muted")); var s = await k.Ok("teststate"); Assert.True(s.GetProperty("open").GetBoolean()); Assert.Equal(1, s.GetProperty("opens").GetInt32());
            await k.Ok("testclose"); Assert.False((await k.Ok("teststate")).GetProperty("open").GetBoolean()); Assert.Equal(PlayerFeature.NotOpen, await k.No("testclose"));
        }, test: true, host: H);
        Play(async k => { Assert.Equal(PlayerFeature.TestOnly, await k.No("teststate")); Assert.Equal(PlayerFeature.TestOnly, await k.No("testclose")); });
    }

    [Fact]
    public void Window_actions_and_the_default_apps_preview() => Play(async k =>
    {
        Assert.Equal(PlayerModel.NoOp("dance"), await k.No("window", J(("op", "dance")))); Assert.Equal(PlayerFeature.NotOpen, await k.No("window", J(("op", "min"))));
        await k.Ok("open"); await k.Ok("window", J(("op", "min"))); Assert.Equal("it would not", await k.No("window", J(("op", "full")))); Assert.Equal(["min", "full"], k.Shell!.Ops);
        var u = await k.Ok("defaults", J(("op", "use"))); Assert.True(u.GetProperty("dryRun").GetBoolean()); Assert.Contains("nothing was written", S(u, "note")); Assert.NotEmpty(Items(u.GetProperty("lines")));
        Assert.Equal(PlayerDefaults.Nothing, S(await k.Ok("defaults", J(("op", "undo"))), "note")); Assert.False((await k.Ok("defaults")).GetProperty("registered").GetBoolean()); Assert.Contains("\"wipe\"", await k.No("defaults", J(("op", "wipe"))));
    }, host: h => h with { Defaults = new(@"C:\m\Mantle.exe") });

    [Fact]
    public void Set_up_and_undo_for_the_default_apps_change_the_registry_they_are_given_and_keep_the_record()
    {
        var reg = new PlayerDefaultsTests.FakeRegistry(); string before = reg.Dump(); string? page = null, refuse = null;
        PlayerFeature.Host With(PlayerFeature.Host h) => h with { Defaults = new(@"C:\m\Mantle.exe"), Registry = reg, OpenPage = u => { page = u; return refuse; } };
        Play(async k =>
        {
            var s = await k.Ok("defaults"); Assert.False(s.GetProperty("registered").GetBoolean()); Assert.False(s.GetProperty("undo").GetBoolean()); Assert.NotEmpty(Items(s.GetProperty("lines"))); Assert.Equal(0, reg.Changes);
            Assert.Equal("Pick Mantle Player in the Default apps window that just opened", S(await k.Ok("defaults", J(("op", "use"))), "note")); Assert.Equal(PlayerDefaults.SettingsUri, page);
            Assert.True(k.Store.TryGet("assoc", out var rec) && rec.GetProperty("done").GetBoolean() && rec.GetProperty("at").GetInt64() > 0);
            s = await k.Ok("defaults"); Assert.True(s.GetProperty("current").GetBoolean() && s.GetProperty("undo").GetBoolean());
            int changes = reg.Changes; refuse = "Access is denied."; Assert.Contains("did not open (Access is denied): open Settings", S(await k.Ok("defaults", J(("op", "use"))), "note")); Assert.Equal(changes, reg.Changes);
            reg.Blind = true; Assert.Equal("Windows would not say what is in its list of apps (access is denied)", await k.No("defaults")); reg.Blind = false;
            await k.Ok("defaults", J(("op", "undo"))); Assert.Equal(before, reg.Dump()); Assert.False(k.Store.TryGet("assoc", out _));
        }, host: With);
        // a test run given the same registry only says what it would do
        int was = reg.Changes; page = null;
        Play(async k => { foreach (string op in new[] { "status", "use", "undo" }) Assert.True((await k.Ok("defaults", J(("op", op)))).GetProperty("dryRun").GetBoolean()); }, test: true, host: With);
        Assert.Equal(was, reg.Changes); Assert.Null(page);
    }

    // ---- closing

    [Fact]
    public void The_window_closing_or_Mantle_stopping_saves_the_last_place() => Play(async k =>
    {
        using var d = new TestDir("play"); string a = d.Write("a.mp4", "x"), b = d.Write("b.mp4", "x");
        await k.Ok("open"); await k.Ok("boot"); await k.Ok("resume", J(("path", a), ("t", 100), ("d", 900)));
        PlayerFeature f = k.F; f.WindowClosed("the test"); await Files.FilesRig.Until(() => k.Store.Writes == 1, "the place was not written");
        await k.Ok("open", J(("path", a))); Assert.Empty(k.Shell!.Loads);                      // the new window has not asked for its start yet
        await k.Ok("boot"); k.Shell.OnClose = async () => await f.Backend.SavePlaceAsync(b, 50, 900, false);
        await k.R.Host.StopAllAsync("the test"); Assert.Null(PlayerFeature.Current);
        Assert.True(k.Store.TryGet("places", out var p)); Assert.Equal(2, p.EnumerateObject().Count());
        Assert.Equal(PlayerFeature.StoppedWords, f.Open("x").Error); await Assert.ThrowsAsync<SaidException>(() => f.Backend.PlaylistsAsync());
    });

    [Fact]
    public void A_window_that_hangs_does_not_hold_Mantle_up() => Play(async k =>
    {
        await k.Ok("open"); k.Shell!.OnClose = () => new TaskCompletionSource().Task;
        Task stop = k.R.Host.StopAllAsync("the test"); await Task.Yield(); k.R.Time.Advance(PlayerFeature.CloseWait);
        await stop; Assert.True(k.R.Logged("did not close in time"));
    });

    [Fact]
    public void The_users_folders_are_never_used_in_a_test_run()
    {
        Assert.Empty(PlayerFeature.RootsFor(true, null, @"C:\Songs", @"C:\Films")); Assert.Empty(PlayerFeature.RootsFor(true, "music=here;junk", @"C:\Songs", null));
        Assert.Equal([new LibraryRoot(PlayerFormats.Audio, @"C:\Songs", "Music")], PlayerFeature.RootsFor(false, @"music=D:\x", @"C:\Songs", ""));
    }
}
