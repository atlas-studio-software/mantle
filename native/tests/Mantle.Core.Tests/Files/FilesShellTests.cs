using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Files;
using Mantle.Core.Platform;
using Mantle.Sidecar.Tests.Files;
using Mantle.Core.Tests.Features;
using Xunit;
using static Mantle.Core.Tests.Files.FilesRig;

namespace Mantle.Core.Tests.Files;

/// <summary>Search, ZIP files, thumbnails, previews, other apps, the clipboard, terminal and checksums through the feature.
/// Where a disk is needed it is a real one, in a folder the test made.</summary>
[Collection("files feature")]
public class FilesShellTests
{
    static string S(JsonElement e, string k) => e.GetProperty(k).GetString()!;
    static bool Yes(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    static JsonObject One(string key, string value, string more = "{}") { var o = O(more); o[key] = value; return o; }
    static JsonObject Many(string key, params string[] paths) { var a = new JsonArray(); foreach (string p in paths) a.Add((JsonNode?)JsonValue.Create(p)); return new JsonObject { [key] = a }; }
    /// The feature on a real disk, with a window open.
    static void Real(Func<FilesRig, FilesBox, string, Task> body, bool test = false)
    {
        using var b = new FilesBox();
        Play(async k => await body(k, b, await k.Window()), test: test, disk: new FilesDisk());
    }
    static async Task<JsonElement> End(FilesRig k, CommandResult r)
    {
        Assert.True(r.Ok, r.Error);
        string job = S(r.Result, "job");
        await Until(() => k.Events("files.opdone").Any(e => S(e, "job") == job), "the job ended");
        return k.Events("files.opdone").Single(e => S(e, "job") == job);
    }

    // ---- search

    [Fact]
    public void A_search_by_name_goes_to_the_helper_and_comes_back_to_its_tab() => Play(async k =>
    {
        string w = await k.Window();
        k.R.Platform.Answer("files.search", "{}");
        var r = await k.From(w, "search", O("""{"tab":7,"path":"C:\\Work","query":"  rep*  "}"""));
        Assert.True(r.Ok, r.Error);
        var sent = k.LastSent("files.search");
        Assert.Equal((@"C:\Work", "rep*", 5000), (S(sent, "path"), S(sent, "query"), sent.GetProperty("max").GetInt32()));
        k.R.Platform.Raise("files.found", $"{{\"job\":\"{S(r.Result, "job")}\",\"items\":[{{\"n\":\"report.txt\",\"p\":\"C:\\\\Work\\\\report.txt\"}}],\"done\":true,\"count\":1}}");
        var f = k.Last("files.found");
        Assert.Equal((w, 7, "report.txt"), (S(f, "win"), f.GetProperty("tab").GetInt32(), S(f.GetProperty("items")[0], "n")));
        Assert.Equal("search works inside a real folder", (await k.From(w, "search", O("""{"path":"mantle:pc","query":"x"}"""))).Error);
        Assert.Equal("type something to search for", (await k.From(w, "search", O("""{"path":"C:\\Work","query":"  "}"""))).Error);
        Assert.Contains("260", (await k.From(w, "search", One("query", new string('x', 261), """{"path":"C:\\Work"}"""))).Error);
        Assert.Contains("260", (await k.From(w, "search", O("""{"path":"C:\\Work","query":"a\u0007b"}"""))).Error);
        k.R.Platform.Handle("files.search", _ => PlatformReply.Fail(PlatformOutcome.Failed, "access denied (0x80070005)"));
        Assert.StartsWith("the search did not start: ", (await k.From(w, "search", O("""{"path":"C:\\Work","query":"x"}"""))).Error);
    });

    [Fact]
    public void A_search_in_the_contents_streams_to_the_window_and_says_when_it_is_done() => Real(async (k, b, w) =>
    {
        b.File_(b.P(@"in\a.txt"), "here is the needle");
        b.File_(b.P(@"in\needle.png"), "x");
        var r = await k.From(w, "search", One("path", b.P("in"), """{"tab":3,"query":"needle","contents":true}"""));
        Assert.True(r.Ok, r.Error);
        await Until(() => k.Events("files.found").Any(e => Yes(e, "done")), "the search ended");
        var all = k.Events("files.found");
        var rows = all.SelectMany(e => e.GetProperty("items").EnumerateArray()).ToDictionary(x => S(x, "n"));
        Assert.Equal(("content", "here is the needle", b.P(@"in\a.txt")), (S(rows["a.txt"], "hit"), S(rows["a.txt"], "snip"), S(rows["a.txt"], "p")));
        Assert.Equal("name", S(rows["needle.png"], "hit"));
        Assert.All(all, e => Assert.Equal((w, 3, S(r.Result, "job"), true), (S(e, "win"), e.GetProperty("tab").GetInt32(), S(e, "job"), Yes(e, "contents"))));
        Assert.Equal((2, 1), (all[^1].GetProperty("count").GetInt32(), all[^1].GetProperty("read").GetInt32()));
        Assert.Equal(0, k.Sent("files.search"));
        Assert.True((await k.From(w, "search", One("path", b.P("nowhere"), """{"tab":4,"query":"x","contents":true}"""))).Ok);
        await Until(() => k.Events("files.found").Any(e => e.TryGetProperty("error", out _)), "the bad search ended");
        Assert.StartsWith("the search stopped: ", S(k.Last("files.found"), "error"));
    });

    [Fact]
    public void A_stopped_search_says_nothing_more() => Real(async (k, b, w) =>
    {
        for (int i = 0; i < 40; i++) b.File_(b.P($@"in\d{i}\n{i}.txt"), "needle");
        var r = await k.From(w, "search", One("path", b.P("in"), """{"tab":1,"query":"needle","contents":true}"""));
        Assert.True((await k.From(w, "cancel", One("job", S(r.Result, "job")))).Ok);
        int n = k.Events("files.found").Length;
        await Task.Delay(300);
        Assert.Equal(n, k.Events("files.found").Length);
    });

    // ---- ZIP files

    [Fact]
    public void Compressing_and_extracting_make_new_things_and_can_be_undone() => Real(async (k, b, w) =>
    {
        b.File_(b.P(@"in\a.txt"), "alpha");
        b.File_(b.P("in.zip"), "an older file");
        var d = await End(k, await k.From(w, "zip", Many("items", b.P("in"))));
        Assert.True(Yes(d, "ok") && Yes(d, "undoable"), d.GetRawText());
        Assert.Equal(b.P("in (2).zip"), S(d.GetProperty("results")[0], "dst"));
        Assert.Equal("an older file", b.Text(b.P("in.zip")));
        d = await End(k, await k.From(w, "unzip", One("path", b.P("in (2).zip"))));
        Assert.True(Yes(d, "ok"), d.GetRawText());
        Assert.Equal("alpha", b.Text(b.P(@"in (2)\in\a.txt")));
        Assert.Contains(k.Last("files.changed").GetProperty("dirs").EnumerateArray(), x => x.GetString() == b.Sandbox);
        // undo puts what was made in the Bin; it asks the helper, and touches nothing else
        k.R.Platform.Handle("files.op", a => PlatformReply.Success(a));
        Assert.True((await k.From(w, "undo")).Ok);
        var sent = k.LastSent("files.op");
        Assert.Equal(("recycle", b.P("in (2)")), (S(sent, "op"), sent.GetProperty("items")[0].GetString()));
        Assert.Equal(1, sent.GetProperty("items").GetArrayLength());
    });

    [Fact]
    public void A_zip_or_an_extraction_that_cannot_be_done_leaves_everything_as_it_was() => Real(async (k, b, w) =>
    {
        b.File_(b.P(@"in\a.txt"), "alpha");
        b.File_(b.P("taken.zip"), "mine");
        b.Dir(b.P("taken"));
        b.File_(b.P("not.zip"), "only words");
        var before = b.Tree(b.Sandbox);
        var to = Many("items", b.P("in"));
        to["dest"] = b.P("taken.zip");
        Assert.Equal("a file with that name is already there", (await k.From(w, "zip", to)).Error);
        Assert.Contains("already exists", (await k.From(w, "unzip", One("path", b.P("not.zip"), new JsonObject { ["dest"] = b.P("taken") }.ToJsonString()))).Error);
        Assert.Contains("whole drive", (await k.From(w, "zip", Many("items", @"C:\"))).Error);
        Assert.Equal("nothing selected to compress", (await k.From(w, "zip", new JsonObject())).Error);
        var d = await End(k, await k.From(w, "unzip", One("path", b.P("not.zip"))));
        Assert.False(Yes(d, "ok"));
        Assert.Contains(FilesZip.NotZip, S(d, "reason"));
        Assert.False(Yes(d, "undoable"));
        using (b.Hold(b.P(@"in\a.txt"), FileShare.None)) d = await End(k, await k.From(w, "zip", Many("items", b.P("in"))));
        Assert.Contains("a.txt: " + FilesWords.Busy, S(d, "reason"));
        Assert.Equal(before, b.Tree(b.Sandbox));
    });

    [Fact]
    public void Entries_left_out_and_links_left_out_are_said() => Real(async (k, b, w) =>
    {
        using (var m = new MemoryStream())
        {
            using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
                foreach (string n in new[] { "../out.txt", "good.txt" }) using (var s = z.CreateEntry(n).Open()) s.Write(Encoding.ASCII.GetBytes("x"));
            b.Bytes(b.P("evil.zip"), m.ToArray());
        }
        var d = await End(k, await k.From(w, "unzip", One("path", b.P("evil.zip"))));
        Assert.Equal((false, "1 of 2 entries could not be extracted", true), (Yes(d, "ok"), S(d, "reason"), Yes(d, "undoable")));
        Assert.StartsWith("../out.txt: ", S(d.GetProperty("results")[1], "why"));
        Assert.False(b.There(b.P("out.txt")));
        b.File_(b.P(@"in\a.txt"), "a");
        b.Junction(b.P(@"in\way"), b.P("evil"));
        d = await End(k, await k.From(w, "zip", Many("items", b.P("in"))));
        Assert.True(Yes(d, "ok"));
        Assert.StartsWith("1 link was left out", S(d, "note"));
    });

    [Fact]
    public void A_stopped_zip_leaves_nothing_behind() => Real(async (k, b, w) =>
    {
        for (int i = 0; i < 4; i++) b.Big(b.P($@"in\{i}.bin"), 16, i);
        var r = await k.From(w, "zip", Many("items", b.P("in")));
        Assert.True((await k.From(w, "cancel", One("job", S(r.Result, "job")))).Ok);
        var d = await End(k, r);
        Assert.Equal((false, true, "cancelled", false), (Yes(d, "ok"), Yes(d, "aborted"), S(d, "reason"), Yes(d, "undoable")));
        Assert.False(b.There(b.P("in.zip")));
        Assert.Equal(4, b.Tree(b.P("in")).Count);
    });

    [Fact]
    public void A_test_run_writes_no_zip_outside_its_sandbox() => Real(async (k, b, w) =>
    {
        b.File_(b.P(@"in\a.txt"), "a");
        var r = await k.From(w, "zip", Many("items", b.P("in")));
        Assert.False(r.Ok);
        Assert.False(b.There(b.P("in.zip")));
    }, test: true);

    // ---- thumbnails

    static JsonObject Ask(int from, int n, int px = 96)
    {
        var a = new JsonArray();
        for (int i = from; i < from + n; i++) a.Add((JsonNode?)new JsonObject { ["path"] = $@"C:\Work\{i}.png", ["m"] = 5, ["s"] = i });
        return new JsonObject { ["items"] = a, ["px"] = px };
    }
    static readonly string Png = Convert.ToBase64String(new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 });

    [Fact]
    public void A_thumbnail_is_made_once_and_then_comes_from_the_disk()
    {
        using var b = new FilesBox();
        Play(async k =>
        {
            string w = await k.Window();
            k.R.Platform.Handle("files.thumbs", a => PlatformReply.Success(FeatureJson(
                $"{{\"results\":[{{\"png\":\"{Png}\",\"w\":96,\"h\":50,\"kind\":\"thumb\"}},{{\"png\":\"{Png}\",\"w\":96,\"h\":96,\"kind\":\"icon\"}},{{\"png\":null,\"why\":\"the image could not be read\"}},{{\"png\":null,\"why\":\"cancelled\"}}]}}")));
            var first = (await k.From(w, "thumbs", Ask(0, 4))).Result.GetProperty("results").EnumerateArray().ToArray();
            Assert.Equal(("thumb", 50, "icon"), (S(first[0], "kind"), first[0].GetProperty("h").GetInt32(), S(first[1], "kind")));
            Assert.Equal("the image could not be read", S(first[2], "why"));
            string file = new Uri(S(first[0], "url")).LocalPath;
            Assert.StartsWith(b.P(FilesFeature.ThumbsFolder), file);
            Assert.Equal(Convert.FromBase64String(Png), b.BytesOf(file));
            var again = (await k.From(w, "thumbs", Ask(0, 3))).Result.GetProperty("results").EnumerateArray().ToArray();
            Assert.Equal(1, k.Sent("files.thumbs"));             // the two from the disk, the bad one remembered
            Assert.Equal((S(first[0], "url"), S(first[1], "url"), "icon", "the image could not be read"), (S(again[0], "url"), S(again[1], "url"), S(again[1], "kind"), S(again[2], "why")));
            await k.From(w, "thumbs", Ask(3, 1));                 // a passing reason is asked again
            Assert.Equal(2, k.Sent("files.thumbs"));
            await k.From(w, "thumbs", Ask(0, 1, 256));            // another size is another picture
            Assert.Equal(3, k.Sent("files.thumbs"));
        }, data: b.Sandbox);
    }

    [Fact]
    public void A_picture_that_was_not_made_for_a_passing_reason_is_marked_to_ask_again() => Play(async k =>
    {
        string w = await k.Window();
        k.R.Platform.Handle("files.thumbs", _ => PlatformReply.Success(FeatureJson(
            "{\"results\":[{\"png\":null,\"why\":\"the thumbnail provider did not answer in 8 s\"},{\"png\":null,\"why\":\"over the 3 MB reply budget: ask for this one again\"},{\"png\":null,\"why\":\"the image could not be read\"}]}")));
        bool Again(JsonElement x) => x.TryGetProperty("again", out var v) && v.GetBoolean();
        var r = (await k.From(w, "thumbs", Ask(0, 4))).Result.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal(new[] { true, true, false, true }, r.Select(Again));                      // the last had no answer at all
        k.R.Platform.Handle("files.thumbs", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the helper is busy"));
        r = (await k.From(w, "thumbs", Ask(5, 1))).Result.GetProperty("results").EnumerateArray().ToArray();
        Assert.Equal((true, "the helper is busy"), (Again(r[0]), S(r[0], "why")));
    });

    [Fact]
    public void A_picture_is_asked_for_a_few_times_and_then_left_until_a_refresh()
    {
        var t = new Mantle.Core.Features.Files.Model.FilesTries();
        Assert.Equal(new[] { true, true, true, false, false }, Enumerable.Range(0, 5).Select(_ => t.Again("a")));
        Assert.True(t.Again("b"));
        t.Done("a");
        Assert.True(t.Again("a"));
        for (int i = 0; i < 3; i++) t.Again("b");
        Assert.False(t.Again("b"));
        t.Clear();
        Assert.True(t.Again("b"));
    }

    static JsonElement FeatureJson(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Without_a_folder_to_keep_them_thumbnails_come_whole() => Play(async k =>
    {
        string w = await k.Window();
        k.R.Platform.Answer("files.thumbs", $"{{\"results\":[{{\"png\":\"{Png}\",\"w\":1,\"h\":1,\"kind\":\"thumb\"}}]}}");
        var r = (await k.From(w, "thumbs", O("""{"items":[{"path":"C:\\Work\\a.png"},{"path":"nonsense"}],"px":9999}"""))).Result.GetProperty("results");
        Assert.Equal("data:image/png;base64," + Png, S(r[0], "url"));
        Assert.Equal(("nonsense", "not a file"), (S(r[1], "path"), S(r[1], "why")));
        Assert.Equal(512, k.LastSent("files.thumbs").GetProperty("px").GetInt32());
        k.R.Platform.Handle("files.thumbs", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the helper is busy"));
        r = (await k.From(w, "thumbs", Ask(1, 1))).Result.GetProperty("results");
        Assert.Contains("busy", S(r[0], "why"));
    });

    [Fact]
    public void Scrolling_fast_draws_the_newest_thumbnails_first_and_drops_the_oldest() => Play(async k =>
    {
        string w = await k.Window();
        string rows = string.Join(",", Enumerable.Repeat("{\"png\":null,\"why\":\"no picture\"}", 24));
        var asked = new System.Collections.Generic.List<string>();
        k.R.Platform.Handle("files.thumbs", a =>
        {
            asked.Add(S(a.GetProperty("items")[0], "path"));
            return PlatformReply.Success(FeatureJson($"{{\"results\":[{rows}]}}"));
        });
        // Nothing is answered before both were asked: an answer in between would rightly draw one more old call.
        var answer = k.R.Platform.Hold("files.thumbs");
        var old = k.From(w, "thumbs", Ask(0, 240));               // ten calls each; two run, at most twelve wait
        var now = k.From(w, "thumbs", Ask(1000, 240));
        Assert.Equal(new[] { @"C:\Work\216.png", @"C:\Work\192.png" }, asked);
        answer();
        var o = (await old).Result.GetProperty("results").EnumerateArray().Select(r => S(r, "why")).ToArray();
        var n = (await now).Result.GetProperty("results").EnumerateArray().Select(r => S(r, "why")).ToArray();
        Assert.Equal((240, 240), (o.Length, n.Length));
        Assert.All(n, why => Assert.Equal("no picture", why));
        Assert.All(o[..144], why => Assert.Equal(FilesFeature.ScrolledAway, why));
        Assert.All(o[144..], why => Assert.Equal("no picture", why));
        Assert.Equal(@"C:\Work\1216.png", asked[2]);
    });

    [Fact]
    public void Only_a_few_old_thumbnails_are_removed_when_there_are_too_many()
    {
        using var b = new FilesBox();
        string dir = b.Dir(b.P(FilesFeature.ThumbsFolder));
        for (int i = 0; i < 12; i++) File.SetLastWriteTimeUtc(b.File_($@"{dir}\{i:00}.t.png", "x"), new DateTime(2026, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc));
        b.File_(dir + @"\notes.txt", "not a thumbnail");
        Play(async k =>
        {
            await FilesFeature.Current!.PruneThumbsAsync(20, 5);
            Assert.Equal(13, b.Tree(dir).Count);
            await FilesFeature.Current!.PruneThumbsAsync(10, 5);
            Assert.Equal(new[] { "07.t.png", "08.t.png", "09.t.png", "10.t.png", "11.t.png", "notes.txt" }, b.Tree(dir).Keys);
        }, data: b.Sandbox);
    }

    // ---- previews, other apps, the clipboard

    [Fact]
    public void A_preview_comes_through_and_never_fails() => Real(async (k, b, w) =>
    {
        var r = await k.From(w, "preview", One("path", b.File_(b.P("a.txt"), "hello")));
        Assert.Equal(("text", "hello"), (S(r.Result, "kind"), S(r.Result, "text")));
        r = await k.From(w, "preview", One("path", "mantle:home"));
        Assert.True(r.Ok);
        Assert.Equal(("none", FilesPreview.Nothing), (S(r.Result, "kind"), S(r.Result, "why")));
    });

    [Fact]
    public void Open_with_lists_the_apps_and_opens_with_the_one_picked() => Play(async k =>
    {
        string w = await k.Window();
        k.R.Platform.Answer("files.handlers", """{"handlers":[{"name":"Editor","handler":"ed","icon":"AAEC"}]}""").Answer("files.openwith", "{}").Answer("files.openwithdialog", "{}");
        var ed = (await k.From(w, "handlers", O("""{"path":"C:\\Work\\a.txt"}"""))).Result.GetProperty("handlers")[0];
        Assert.Equal(("Editor", "data:image/png;base64,AAEC"), (S(ed, "name"), S(ed, "icon")));   // the app's own picture, ready to draw
        Assert.True((await k.From(w, "openwith", O("""{"path":"C:\\Work\\a.txt","handler":"ed"}"""))).Ok);
        Assert.Equal((@"C:\Work\a.txt", "ed"), (S(k.LastSent("files.openwith"), "path"), S(k.LastSent("files.openwith"), "handler")));
        Assert.True((await k.From(w, "openwithdialog", O("""{"path":"C:\\Work\\a.txt"}"""))).Ok);
        Assert.Equal("pick an app from the list", (await k.From(w, "openwith", O("""{"path":"C:\\Work\\a.txt"}"""))).Error);
        Assert.Equal(FilesFeature.NoPlayer, (await k.From(w, "openwith", O("""{"path":"C:\\Work\\a.mp3","handler":"mantle:player"}"""))).Error);
        k.R.Platform.Handle("files.openwith", _ => PlatformReply.Fail(PlatformOutcome.Failed, "that app no longer opens this type"));
        Assert.Contains("no longer opens", (await k.From(w, "openwith", O("""{"path":"C:\\Work\\a.txt","handler":"ed"}"""))).Error);
    });

    [Fact]
    public void Mantle_Player_heads_the_list_for_a_song_or_a_video_only_while_it_can_open_one() => Play(async k =>
    {
        string w = await k.Window();
        const string song = """{"path":"C:\\Work\\a.mp3"}""", text = """{"path":"C:\\Work\\a.txt"}""", with = """{"path":"C:\\Work\\a.mp3","handler":"mantle:player"}""";
        k.R.Platform.Answer("files.handlers", """{"handlers":[{"name":"Other","handler":"ot","icon":null},{"name":"Old copy","handler":"mantle:player"}]}""");
        async Task<string> Names(string of) => string.Join("|", (await k.From(w, "handlers", O(of))).Result.GetProperty("handlers").EnumerateArray().Select(i => S(i, "name")));
        Assert.Equal("Other", await Names(song));                                              // no player at all: as before
        await using (var none = await PlayerRig.Beside(k.R.Time, null)) {
            Assert.Equal("Other", await Names(song)); Assert.Equal(FilesFeature.NoPlayer, (await k.From(w, "openwith", O(with))).Error);
        }
        await using var p = await PlayerRig.Beside(k.R.Time, new FakeShell());
        Assert.Equal("Mantle Player|Other", await Names(song)); Assert.Equal("Other", await Names(text));
        Assert.StartsWith("data:image/png;base64,", S((await k.From(w, "handlers", O(song))).Result.GetProperty("handlers")[0], "icon"));
        k.R.Platform.Handle("files.handlers", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no answer"));
        var r = await k.From(w, "handlers", O(song));
        Assert.Equal("Mantle Player", S(r.Result.GetProperty("handlers")[0], "name")); Assert.Contains("could not be read", S(r.Result, "reason"));
        Assert.Contains("not there any more", (await k.From(w, "openwith", O(with))).Error);     // the player's own reason
        using var dir = new TestDir("play"); string real = dir.Write("b.mp3", "x");
        Assert.True((await k.From(w, "openwith", O(new JsonObject { ["path"] = real, ["handler"] = "mantle:player" }.ToJsonString()))).Ok);
        Assert.Equal("Mantle Files", p.Shell!.Shown.Single());
    });

    [Fact]
    public void Copy_path_writes_each_path_in_quotes() => Play(async k =>
    {
        string w = await k.Window();
        var r = await k.From(w, "copypath", O("""{"paths":["C:\\Work\\a.txt","C:\\Work\\b c.txt"]}"""));
        Assert.True(r.Ok, r.Error);
        Assert.Equal("\"C:\\Work\\a.txt\"\r\n\"C:\\Work\\b c.txt\"", Assert.Single(k.Copied));
        k.CopyFails = "another app holds it";
        Assert.Equal("the clipboard could not be written (another app holds it)", (await k.From(w, "copypath", O("""{"paths":["C:\\Work"]}"""))).Error);
    });

    [Fact]
    public void Several_things_are_compressed_into_one_Archive_that_never_takes_the_place_of_another() => Real(async (k, b, w) =>
    {
        string a = b.File_(b.P("a.txt"), "alpha"), c = b.File_(b.P(@"in\c.txt"), "gamma");
        var d = await End(k, await k.From(w, "zip", Many("items", a, b.P("in"))));
        Assert.Equal((true, b.P("Archive.zip")), (Yes(d, "ok"), S(d.GetProperty("results")[0], "dst")));
        d = await End(k, await k.From(w, "zip", Many("items", a, c)));
        Assert.Equal(b.P("Archive (2).zip"), S(d.GetProperty("results")[0], "dst"));
        d = await End(k, await k.From(w, "unzip", One("path", b.P("Archive.zip"))));
        Assert.True(Yes(d, "ok"), d.GetRawText());
        Assert.Equal(("alpha", "gamma"), (b.Text(b.P(@"Archive\a.txt")), b.Text(b.P(@"Archive\in\c.txt"))));
        d = await End(k, await k.From(w, "zip", Many("items", a)));     // one file gives its own name, without its ending
        Assert.Equal(b.P("a.zip"), S(d.GetProperty("results")[0], "dst"));
    });

    [Fact]
    public void A_drag_carries_only_what_is_there() => Play(async k =>
    {
        string w = await k.Window();
        k.Disk.File(@"C:\Work\a.txt");
        var r = await k.From(w, "drag", O("""{"paths":["C:\\Work\\a.txt"]}"""));
        Assert.Equal((1, @"C:\Work\a.txt"), (r.Result.GetProperty("count").GetInt32(), r.Result.GetProperty("paths")[0].GetString()));
        Assert.Contains("no longer there", (await k.From(w, "drag", O("""{"paths":["C:\\Work\\a.txt","C:\\Work\\gone.txt"]}"""))).Error);
        Assert.Equal("nothing to drag", (await k.From(w, "drag", O("""{"paths":[]}"""))).Error);
    });

    [Fact]
    public void A_terminal_opens_in_the_folder_and_never_reads_its_name() => Real(async (k, b, w) =>
    {
        string dir = b.Dir(b.P("a & calc"));
        var r = await k.From(w, "terminal", One("path", dir));
        Assert.True(r.Ok, r.Error);
        var s = Assert.Single(k.Started);
        Assert.Equal(dir, s.Dir);
        Assert.DoesNotContain("calc", s.Args);
        bool wt = s.Exe.EndsWith(@"\wt.exe", System.StringComparison.OrdinalIgnoreCase);        // Windows Terminal where there is one, else PowerShell, which stays open
        Assert.True(wt || s.Exe.EndsWith(@"\powershell.exe", System.StringComparison.OrdinalIgnoreCase), s.Exe);
        Assert.Equal(wt ? "-d ." : "-NoExit -NoLogo", string.Join(" ", s.Args));
        Assert.Equal("that is not a folder", (await k.From(w, "terminal", One("path", b.File_(b.P("a.txt"), "x")))).Error);
        Assert.Contains(FilesWords.Gone, (await k.From(w, "terminal", One("path", b.P("never")))).Error);
        Assert.Equal("a terminal opens in a real folder", (await k.From(w, "terminal", One("path", "mantle:pc"))).Error);
        k.StartFails = FilesWords.Denied;
        Assert.EndsWith("did not start: " + FilesWords.Denied, (await k.From(w, "terminal", One("path", dir))).Error);
    });

    [Fact]
    public void A_checksum_is_right_and_a_new_one_stops_the_old() => Real(async (k, b, w) =>
    {
        string p = b.File_(b.P("abc.txt"), "abc");
        foreach (var (algo, hex) in new[] { ("sha256", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"), ("sha1", "a9993e364706816aba3e25717850c26c9cd0d89d"), ("md5", "900150983cd24fb0d6963f7d28e17f72") })
        {
            var r = await k.From(w, "hash", One("path", p, $"{{\"algo\":\"{algo}\"}}"));
            Assert.Equal((hex, 3), (S(r.Result, "hex"), r.Result.GetProperty("bytes").GetInt32()));
        }
        Assert.Contains("SHA-256", (await k.From(w, "hash", One("path", p, """{"algo":"crc"}"""))).Error);
        Assert.Contains("folder", (await k.From(w, "hash", One("path", b.Sandbox))).Error);
        Assert.Contains(FilesWords.Gone, (await k.From(w, "hash", One("path", b.P("never")))).Error);
        var slow = k.From(w, "hash", One("path", b.Big(b.P("big.bin"), 64, 1)));
        var next = await k.From(w, "hash", One("path", p));
        Assert.True(next.Ok, next.Error);
        var old = await slow;
        Assert.True(old.Ok || Yes(old.Result, "cancelled"), old.Error);      // stopped, unless it had just finished
    });

    [Fact]
    public void A_test_run_starts_and_copies_nothing() => Play(async k =>
    {
        string w = await k.Window();
        k.Disk.File(@"C:\Work\a.txt");
        foreach (var (verb, args) in new[] { ("openwith", """{"path":"C:\\Work\\a.txt","handler":"ed"}"""), ("openwithdialog", """{"path":"C:\\Work\\a.txt"}"""),
            ("copypath", """{"paths":["C:\\Work\\a.txt"]}"""), ("drag", """{"paths":["C:\\Work\\a.txt"]}"""), ("terminal", """{"path":"C:\\Work"}""") })
        {
            var r = await k.From(w, verb, O(args));
            Assert.True(r.Ok && Yes(r.Result, "dryRun"), verb + ": " + r.Error);
        }
        Assert.Empty(k.Copied);
        Assert.Empty(k.Started);
        Assert.Equal((0, 0), (k.Sent("files.openwith"), k.Sent("files.openwithdialog")));
    }, test: true);
}
