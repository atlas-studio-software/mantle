using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Files;
using Mantle.Core.Platform;
using Xunit;
using static Mantle.Core.Tests.Files.FilesRig;

namespace Mantle.Core.Tests.Files;

/// <summary>File operations through the feature: what reaches the helper, what is asked first, and what undo and redo do
/// with the answer. The helper is a fake that only takes the job; the test ends each job itself.</summary>
[Collection("files feature")]
public class FilesOpRunTests
{
    static void Ready(FilesRig k)
    {
        foreach (string v in new[] { "files.op", "files.recycle.restore", "files.recycle.purge", "files.recycle.empty" })
            k.R.Platform.Handle(v, a => PlatformReply.Success(a));
        k.R.Platform.Answer("files.conflicts", """{"conflicts":[]}""").Answer("files.clip.set", "{}").Answer("files.clip.get", """{"paths":[],"cut":false}""")
            .Answer("files.recycle.list", """{"items":[{"key":"K1","n":"a.txt","orig":"C:\\Work"},{"key":"K2","n":"b.txt","orig":"C:\\Work"},{"key":"K3","n":"A.TXT","orig":"C:\\work\\"}]}""");
    }
    static void Go(Func<FilesRig, Task> body) => Play(body, before: Ready);
    static string Job(CommandResult r) { Assert.True(r.Ok, r.Error); return S(r.Result, "job"); }
    static string S(JsonElement e, string k) => e.GetProperty(k).GetString()!;
    static bool Has(JsonElement e, string k) => e.TryGetProperty(k, out _);
    static string? Text(JsonElement e, string k) => e.GetProperty(k).GetString();

    /// The helper ends a job: "src>dst" worked, "src!words" did not; "key=src" went to the Bin.
    static void End(FilesRig k, string job, string[] results, string more = "\"ok\":true")
    {
        var l = new JsonArray();
        foreach (string r in results)
        {
            var o = new JsonObject { ["ok"] = true };
            if (r.Split('!') is { Length: 2 } bad) { o["src"] = bad[0]; o["ok"] = false; o["why"] = bad[1]; }
            else if (r.Split('=') is { Length: 2 } bin) { o["key"] = bin[0]; o["src"] = bin[1]; }
            else { var t = r.Split('>'); o["src"] = t[0].Length == 0 ? null : t[0]; o["dst"] = t[1]; }
            l.Add((JsonNode?)o);
        }
        k.R.Platform.Raise("files.opdone", $"{{\"job\":\"{job}\",{more},\"results\":{l.ToJsonString()}}}");
    }

    [Fact]
    public void An_operation_reaches_the_helper_whole_and_its_end_reaches_the_window() => Go(async k =>
    {
        string w = await k.Window();
        var r = await k.From(w, "op", O("""{"op":"copy","items":["C:\\Work\\a.txt"],"dest":"D:\\Pics","conflict":"replace"}"""));
        var sent = k.LastSent("files.op");
        Assert.Equal(("copy", @"D:\Pics", "replace", Job(r)), (S(sent, "op"), S(sent, "dest"), S(sent, "conflict"), S(sent, "job")));
        Assert.Equal(@"C:\Work\a.txt", sent.GetProperty("items")[0].GetString());
        Assert.False(sent.GetProperty("confirmed").GetBoolean());
        k.R.Platform.Raise("files.progress", $"{{\"job\":\"{Job(r)}\",\"done\":5,\"total\":10,\"items\":0,\"itemsTotal\":1,\"item\":\"a.txt\"}}");
        var p = k.Last("files.progress");
        Assert.Equal((w, "copy", 5), (S(p, "win"), S(p, "op"), p.GetProperty("done").GetInt32()));
        End(k, Job(r), new[] { @"C:\Work\a.txt>D:\Pics\a.txt" });
        var d = k.Last("files.opdone");
        Assert.Equal((w, true, true, "Undo copy (1 item)"), (S(d, "win"), d.GetProperty("ok").GetBoolean(), d.GetProperty("undoable").GetBoolean(), S(d, "undoLabel")));
        Assert.Equal(new[] { @"C:\Work", @"D:\Pics" }, k.Last("files.changed").GetProperty("dirs").EnumerateArray().Select(x => x.GetString()!).Order());
        int n = k.Events("files.opdone").Length;
        End(k, Job(r), new[] { @"C:\Work\a.txt>D:\Pics\a.txt" });       // told twice: counted once
        Assert.Equal(n, k.Events("files.opdone").Length);
    });

    [Fact]
    public void An_update_waits_for_a_copy_also_when_its_window_is_closed_but_not_for_reading() => Go(async k =>
    {
        string w = await k.Window();
        await k.From(w, "list", O("""{"path":"C:\\Work"}"""));
        Assert.Equal((1, false), (k.F.JobCount, FilesFeature.Working));
        var r = await k.From(w, "op", O("""{"op":"copy","items":["C:\\Work\\a.txt"],"dest":"D:\\Pics","conflict":"replace"}"""));
        Assert.True(FilesFeature.Working);
        await k.From(w, "closed");
        Assert.Equal((1, true), (k.F.JobCount, FilesFeature.Working));
        End(k, Job(r), new[] { @"C:\Work\a.txt>D:\Pics\a.txt" });
        Assert.False(FilesFeature.Working);
    });

    [Fact]
    public void Nothing_refused_ever_reaches_the_helper() => Go(async k =>
    {
        string w = await k.Window();
        foreach (string bad in new[]
        {
            """{"op":"delete","items":["C:\\Work\\a"]}""", """{"op":"purge","keys":["K1"]}""", """{"op":"move","items":["C:\\Work"],"dest":"C:\\Work\\sub"}""",
            """{"op":"rename","items":["C:\\Work\\a"],"name":"a/b"}""", """{"op":"recycle","items":["C:\\Work\\a."]}""", """{"op":"recycle","items":["C:\\"]}""",
        })
            Assert.False((await k.From(w, "op", O(bad))).Ok);
        Assert.False((await k.From(w, "recycle", O("""{"op":"purge","keys":["K1"]}"""))).Ok);
        Assert.Equal("emptying the Recycle Bin needs the confirm first", (await k.From(w, "recycle", O("""{"op":"empty"}"""))).Error);
        Assert.Equal(0, k.Sent("files.op") + k.Sent("files.recycle.purge") + k.Sent("files.recycle.empty"));
        Assert.True((await k.From(w, "op", O("""{"op":"delete","items":["C:\\Work\\a"],"confirmed":true}"""))).Ok);
        Assert.True(k.LastSent("files.op").GetProperty("confirmed").GetBoolean());
        Assert.True((await k.From(w, "recycle", O("""{"op":"empty","confirmed":true}"""))).Ok);
        Assert.Equal(1, k.Sent("files.recycle.empty"));
    });

    [Fact]
    public void Move_undo_redo_and_undo_again() => Go(async k =>
    {
        string w = await k.Window();
        Assert.Equal("nothing to undo", (await k.From(w, "undo")).Error);
        Assert.Equal("nothing to redo", (await k.From(w, "redo")).Error);
        End(k, Job(await k.From(w, "op", O("""{"op":"move","items":["C:\\Work\\a","C:\\Work\\b"],"dest":"D:\\Pics"}"""))), new[] { @"C:\Work\a>D:\Pics\a", @"C:\Work\b!in use" }, "\"ok\":false,\"reason\":\"1 of 2 items failed\"");
        Assert.False(k.Last("files.opdone").GetProperty("ok").GetBoolean());
        Assert.Equal("Undo move (1 item)", Text(k.Last("files.undo"), "label"));

        var u = await k.From(w, "undo");
        var back = k.LastSent("files.op");
        Assert.Equal(("move", @"D:\Pics\a", @"C:\Work", "a", "ask"), (S(back, "op"), S(back.GetProperty("items")[0], "src"), S(back.GetProperty("items")[0], "dest"), S(back.GetProperty("items")[0], "name"), S(back, "conflict")));
        Assert.Equal(1, back.GetProperty("items").GetArrayLength());
        End(k, Job(u), new[] { @"D:\Pics\a>C:\Work\a" });
        Assert.True(k.Last("files.opdone").GetProperty("wasUndo").GetBoolean());
        Assert.Equal((null, "Redo move (1 item)"), (Text(k.Last("files.undo"), "label"), Text(k.Last("files.undo"), "redo")));

        End(k, Job(await k.From(w, "redo")), new[] { @"C:\Work\a>D:\Pics\a" });
        Assert.True(k.Last("files.opdone").GetProperty("wasRedo").GetBoolean());
        Assert.Equal(("Undo move (1 item)", null), (Text(k.Last("files.undo"), "label"), Text(k.Last("files.undo"), "redo")));

        End(k, Job(await k.From(w, "undo")), new[] { @"D:\Pics\a>C:\Work\a" });
        End(k, Job(await k.From(w, "op", O("""{"op":"newfolder","dest":"C:\\Work","name":"n"}"""))), new[] { @">C:\Work\n" });
        Assert.Equal(("Undo new folder", null), (Text(k.Last("files.undo"), "label"), Text(k.Last("files.undo"), "redo")));       // a new change: nothing left to redo
    });

    [Fact]
    public void An_undo_that_does_nothing_can_be_tried_again() => Go(async k =>
    {
        string w = await k.Window();
        End(k, Job(await k.From(w, "op", O("""{"op":"copy","items":["C:\\Work\\a"],"dest":"D:\\Pics"}"""))), new[] { @"C:\Work\a>D:\Pics\a" });
        End(k, Job(await k.From(w, "undo")), new[] { @"D:\Pics\a!in use" }, "\"ok\":false");
        Assert.Equal(("Undo copy (1 item)", null), (Text(k.Last("files.undo"), "label"), Text(k.Last("files.undo"), "redo")));
        k.R.Platform.Handle("files.op", _ => PlatformReply.Fail(PlatformOutcome.Busy, "the helper is busy"));
        var r = await k.From(w, "undo");
        Assert.Equal("Undo copy (1 item) did not work: the delete did not start: the helper is busy", r.Error);
        Assert.Equal("Undo copy (1 item)", Text(k.Last("files.undo"), "label"));
    });

    /// No answer is not "it did not run": it is told to stop, says so, and its end still counts when it comes.
    [Fact]
    public void A_helper_that_does_not_answer_is_told_to_stop_and_its_end_still_counts() => Go(async k =>
    {
        string w = await k.Window();
        k.R.Platform.Handle("files.op", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer"));
        var r = await k.From(w, "op", O("""{"op":"move","items":["C:\\Work\\a"],"dest":"D:\\Pics"}"""));
        Assert.False(r.Ok);
        Assert.EndsWith(FilesFeature.OpUnknownWords, r.Error);
        string job = S(r.Result, "job");
        Assert.Equal(job, S(k.LastSent("files.cancel"), "job"));
        End(k, job, new[] { @"C:\Work\a>D:\Pics\a" });
        Assert.Equal("Undo move (1 item)", Text(k.Last("files.undo"), "label"));
        // an undo that got no answer is not offered a second time while it may be running
        var u = await k.From(w, "undo");
        Assert.False(u.Ok);
        Assert.Equal("nothing to undo", (await k.From(w, "undo")).Error);
        End(k, S(k.LastSent("files.op"), "job"), new[] { @"D:\Pics\a!cancelled" }, "\"ok\":false,\"aborted\":true");
        Assert.Equal("Undo move (1 item)", Text(k.Last("files.undo"), "label"));
    });

    /// Windows calls an operation "aborted" when its items fail with nobody asked, too. That is a failure with names, not the user's cancel.
    [Theory]
    [InlineData("-2147024864", "5 of 6 items failed", false)]    // in use by another program
    [InlineData("-2144927744", "5 of 6 items failed", true)]     // 0x80270000: cancelled in Windows' own window
    [InlineData("0", "5 of 6 items failed", true)]               // never reached
    [InlineData("-2147024864", "cancelled", true)]
    public void Items_that_fail_are_not_a_cancel(string hr, string reason, bool aborted) => Go(async k =>
    {
        string w = await k.Window();
        string job = Job(await k.From(w, "op", O("""{"op":"copy","items":["C:\\Work\\a","C:\\Work\\b"],"dest":"D:\\Pics"}""")));
        k.R.Platform.Raise("files.opdone", $$"""{"job":"{{job}}","ok":false,"aborted":true,"reason":"{{reason}}","results":[{"src":"C:\\Work\\a","dst":"D:\\Pics\\a","ok":true,"hr":0},{"src":"C:\\Work\\b","ok":false,"hr":{{hr}},"why":"in use"}]}""");
        var d = k.Last("files.opdone");
        Assert.Equal((false, aborted, reason), (d.GetProperty("ok").GetBoolean(), d.GetProperty("aborted").GetBoolean(), S(d, "reason")));
    });

    [Fact]
    public void A_helper_that_dies_in_the_middle_ends_the_operation_in_words() => Go(async k =>
    {
        string w = await k.Window();
        await k.From(w, "op", O("""{"op":"copy","items":["C:\\Work\\a"],"dest":"D:\\Pics"}"""));
        k.R.Platform.SetStatus(PlatformState.Down, "gone");
        k.R.Platform.SetStatus(PlatformState.Ok, "back");
        var d = k.Last("files.opdone");
        Assert.Equal((false, true, false), (d.GetProperty("ok").GetBoolean(), d.GetProperty("aborted").GetBoolean(), d.GetProperty("undoable").GetBoolean()));
        Assert.Contains("check the folder", S(d, "reason"));
    });

    /// The user's older files in a folder the copy merged into are not the undo's to throw away.
    [Fact]
    public void Undoing_a_merge_leaves_what_was_there_before() => Go(async k =>
    {
        string w = await k.Window();
        k.Disk.Dir(@"D:\Pics\Trip").File(@"D:\Pics\one.txt");
        foreach (string op in new[] { "copy", "move" })
            foreach (string conflict in new[] { "replace", "ask" })
            {
                string job = Job(await k.From(w, "op", O($"{{\"op\":\"{op}\",\"conflict\":\"{conflict}\",\"dest\":\"D:\\\\Pics\",\"items\":[\"C:\\\\Work\\\\Trip\",\"C:\\\\Work\\\\one.txt\",\"C:\\\\Work\\\\new.txt\"]}}")));
                End(k, job, new[] { @"C:\Work\Trip>D:\Pics\Trip", @"C:\Work\one.txt>D:\Pics\one.txt", @"C:\Work\new.txt>D:\Pics\new.txt" });
                await k.From(w, "undo");
                var srcs = k.LastSent("files.op").GetProperty("items").EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : S(x, "src")).ToArray();
                // a moved FILE is all there is at that name now, so it can go home; a copy over an older file, and any folder that was there, cannot be told apart
                Assert.Equal(op == "copy" ? new[] { @"D:\Pics\new.txt" } : new[] { @"D:\Pics\one.txt", @"D:\Pics\new.txt" }, srcs);
                End(k, S(k.LastSent("files.op"), "job"), srcs.Select(s => s + "!no").ToArray(), "\"ok\":false");
            }
        string kb = Job(await k.From(w, "op", O("""{"op":"copy","conflict":"keepboth","dest":"D:\\Pics","items":["C:\\Work\\Trip"]}""")));
        End(k, kb, new[] { @"C:\Work\Trip>D:\Pics\Trip (2)" });
        await k.From(w, "undo");
        Assert.Equal(@"D:\Pics\Trip (2)", k.LastSent("files.op").GetProperty("items")[0].GetString());
    });

    /// The copy engine takes the older file away before it writes the new one, so a replace that will not fit is never sent.
    [Fact]
    public void A_replace_without_room_for_all_of_it_is_never_sent() => Go(async k =>
    {
        string w = await k.Window();
        k.Disk.File(@"D:\Pics\one.txt");
        Task<CommandResult> Ask(string op, string conflict, string item) => k.From(w, "op", O($"{{\"op\":\"{op}\",\"conflict\":\"{conflict}\",\"dest\":\"D:\\\\Pics\",\"items\":[\"C:\\\\Work\\\\{item}\"]}}"));
        foreach (var (fits, words) in new[] { (FilesRoom.Answer.Short, FilesOps.NoRoom), (FilesRoom.Answer.Unknown, FilesOps.RoomUnknown) })
        {
            k.Disk.Fits = fits;
            foreach (string op in new[] { "copy", "move" })
                foreach (string conflict in new[] { "replace", "ask" })
                    Assert.Equal(words, (await Ask(op, conflict, "one.txt")).Error);
        }
        Assert.Equal(0, k.Sent("files.op"));
        // nothing is replaced: the engine may try, a full drive then costs nobody a file
        int asked = k.Disk.RoomAsked;
        Assert.True((await Ask("copy", "keepboth", "one.txt")).Ok);
        Assert.True((await Ask("copy", "replace", "new.txt")).Ok);
        Assert.Equal(asked, k.Disk.RoomAsked);
        k.Disk.Fits = FilesRoom.Answer.Fits;
        Assert.True((await Ask("copy", "replace", "one.txt")).Ok);
        Assert.Equal(3, k.Sent("files.op"));
    });

    /// Stopped between taking the older file away and writing the new one, the destination has neither (shown by the engine
    /// test Stopping_a_replace_further_on_never_costs_the_new_file), so a job that may replace something is never stopped.
    [Fact]
    public void A_job_that_may_replace_something_is_not_stopped_and_says_why() => Go(async k =>
    {
        string w = await k.Window();
        k.Disk.Dir(@"D:\Pics\Trip").File(@"D:\Pics\one.txt");
        Task<CommandResult> Ask(string op, string conflict, string item) => k.From(w, "op", O($"{{\"op\":\"{op}\",\"conflict\":\"{conflict}\",\"dest\":\"D:\\\\Pics\",\"items\":[\"C:\\\\Work\\\\{item}\"]}}"));
        Task<CommandResult> Stop(string job) => k.From(w, "cancel", new JsonObject { ["job"] = job });
        foreach (string op in new[] { "copy", "move" })
            foreach (string conflict in new[] { "replace", "ask" })
                foreach (string item in new[] { "one.txt", "Trip" })
                {
                    string job = Job(await Ask(op, conflict, item));
                    var no = await Stop(job);
                    Assert.Equal((false, FilesFeature.NoStopWords), (no.Ok, no.Error));
                    Assert.True(no.Result.GetProperty("replacing").GetBoolean());
                    Assert.False(no.Result.GetProperty("cancelled").GetBoolean());
                    Assert.Equal(0, k.Sent("files.cancel"));
                    End(k, job, new[] { $@"C:\Work\{item}>D:\Pics\{item}" });      // it runs to its end, which is told
                    Assert.Equal(job, S(k.Last("files.opdone"), "job"));
                }
        // one that got no answer is not told to stop either
        k.R.Platform.Handle("files.op", _ => PlatformReply.Fail(PlatformOutcome.TimedOut, "no answer"));
        var late = await Ask("copy", "replace", "one.txt");
        Assert.EndsWith(FilesFeature.OpUnknownLeftWords, late.Error);
        Assert.Equal(0, k.Sent("files.cancel"));
        k.R.Platform.Handle("files.op", a => PlatformReply.Success(a));
        // nothing there to replace, or both are kept: stopped as ever
        foreach (var (conflict, item) in new[] { ("replace", "new.txt"), ("keepboth", "one.txt"), ("skip", "one.txt") })
        {
            string job = Job(await Ask("copy", conflict, item));
            Assert.True((await Stop(job)).Ok);
            Assert.Equal(job, S(k.LastSent("files.cancel"), "job"));
        }
    });

    /// Windows would ask about it in a box of its own and the job would hang on that, so it never gets there.
    [Fact]
    public void What_the_Bin_does_not_surely_take_is_never_sent_and_the_window_can_ask_for_a_permanent_delete() => Go(async k =>
    {
        string w = await k.Window();
        const string del = """{"op":"recycle","items":["C:\\Work\\small.txt","C:\\Work\\big.bin"]}""";
        foreach (var why in Enum.GetValues<FilesBin.Why>().Where(x => x != FilesBin.Why.Fits))
        {
            k.Disk.Bin = new(why, @"C:\Work\big.bin");
            var r = await k.From(w, "op", O(del));
            Assert.Equal((false, FilesBin.Words(k.Disk.Bin)), (r.Ok, r.Error));
            Assert.True(r.Result.GetProperty("refused").GetBoolean() && r.Result.GetProperty("needPermanent").GetBoolean());
            Assert.Equal((char.ToLowerInvariant(why.ToString()[0]) + why.ToString()[1..], @"C:\Work\big.bin", r.Error), (S(r.Result, "why"), S(r.Result, "item"), S(r.Result, "reason")));
            Assert.Equal(new[] { @"C:\Work\small.txt", @"C:\Work\big.bin" }, r.Result.GetProperty("items").EnumerateArray().Select(x => x.GetString()));
        }
        Assert.Equal(0, k.Sent("files.op"));
        Assert.Equal(new[] { @"C:\Work\small.txt", @"C:\Work\big.bin" }, k.Disk.BinAsked[0]);
        // the permanent road is the person's own choice, with its confirm, and never asks the Bin
        int asked = k.Disk.BinAsked.Count;
        Assert.Equal(FilesOps.NeedsConfirm, (await k.From(w, "op", O("""{"op":"delete","items":["C:\\Work\\big.bin"]}"""))).Error);
        Job(await k.From(w, "op", O("""{"op":"delete","items":["C:\\Work\\big.bin"],"confirmed":true}""")));
        Assert.Equal(("delete", true, asked), (S(k.LastSent("files.op"), "op"), k.LastSent("files.op").GetProperty("confirmed").GetBoolean(), k.Disk.BinAsked.Count));
        k.Disk.Bin = new(FilesBin.Why.Fits);
        Job(await k.From(w, "op", O(del)));
        Assert.Equal("recycle", S(k.LastSent("files.op"), "op"));
    });

    [Fact]
    public void A_look_at_the_Bin_that_takes_too_long_is_a_no() => Go(async k =>
    {
        string w = await k.Window();
        k.Disk.BinGate = new TaskCompletionSource();
        var going = k.From(w, "op", O("""{"op":"recycle","items":["C:\\Work\\a"]}"""));
        await Until(() => { lock (k.Disk.BinAsked) return k.Disk.BinAsked.Count == 1; }, "the Bin is looked at");
        k.Time.AdvanceMs(15000);
        var r = await going;
        k.Disk.BinGate.SetResult();
        Assert.Equal((FilesBin.Words(new(FilesBin.Why.Unknown, @"C:\Work\a")), "unknown", 0), (r.Error, S(r.Result, "why"), k.Sent("files.op")));
    });

    /// Undo of a copy, a new file and a new folder, and redo of a delete, all go to the Bin.
    [Fact]
    public void Undo_and_redo_ask_the_Bin_first_and_stay_there_to_try_again() => Go(async k =>
    {
        string w = await k.Window();
        async Task Stays(string step, string label, string item)
        {
            int sent = k.Sent("files.op");
            k.Disk.Bin = new(FilesBin.Why.TooBig, item);
            var r = await k.From(w, step);
            Assert.Equal((false, $"{label} did not work: {FilesBin.Words(k.Disk.Bin)}", sent), (r.Ok, r.Error, k.Sent("files.op")));
            Assert.True(r.Result.GetProperty("refused").GetBoolean() && r.Result.GetProperty("needPermanent").GetBoolean());
            Assert.Equal((item, r.Error), (r.Result.GetProperty("items")[0].GetString(), S(r.Result, "reason")));
            Assert.Equal(label, Text(k.Last("files.undo"), step == "undo" ? "label" : "redo"));
            k.Disk.Bin = new(FilesBin.Why.Fits);
        }
        End(k, Job(await k.From(w, "op", O("""{"op":"copy","items":["C:\\Work\\a"],"dest":"D:\\Pics"}"""))), new[] { @"C:\Work\a>D:\Pics\a" });
        await Stays("undo", "Undo copy (1 item)", @"D:\Pics\a");
        End(k, Job(await k.From(w, "op", O("""{"op":"newfile","dest":"C:\\Work","name":"n.txt"}"""))), new[] { @">C:\Work\n.txt" });
        await Stays("undo", "Undo new file", @"C:\Work\n.txt");
        End(k, Job(await k.From(w, "op", O("""{"op":"newfolder","dest":"C:\\Work","name":"n"}"""))), new[] { @">C:\Work\n" });
        await Stays("undo", "Undo new folder", @"C:\Work\n");
        End(k, Job(await k.From(w, "op", O("""{"op":"recycle","items":["C:\\Work\\a.txt"]}"""))), new[] { @"K9=C:\Work\a.txt" });
        End(k, Job(await k.From(w, "undo")), new[] { @">C:\Work\a.txt" });
        await Stays("redo", Text(k.Last("files.undo"), "redo")!, @"C:\Work\a.txt");
    });

    /// The copy engine restores over whatever has the name now, without asking. So it is never sent there.
    [Fact]
    public void A_restore_never_lands_on_something_newer() => Go(async k =>
    {
        string w = await k.Window();
        Assert.Equal(FilesOps.SamePlace, (await k.From(w, "recycle", O("""{"op":"restore","keys":["K1","K3"]}"""))).Error);
        k.Disk.File(@"C:\Work\a.txt");
        Assert.Equal(FilesOps.PlaceTaken(new[] { "a.txt" }), (await k.From(w, "recycle", O("""{"op":"restore","keys":["K2","K1"]}"""))).Error);
        Assert.Equal(0, k.Sent("files.recycle.restore"));
        Assert.True((await k.From(w, "recycle", O("""{"op":"restore","keys":["K2"]}"""))).Ok);
        // the same through undo: delete a.txt, write a new a.txt, Ctrl+Z
        End(k, Job(await k.From(w, "op", O("""{"op":"recycle","items":["C:\\Work\\a.txt"]}"""))), new[] { @"K1=C:\Work\a.txt" });
        var u = await k.From(w, "undo");
        Assert.Contains("already in the place it came from", u.Error);
        Assert.Equal("Undo delete (1 item)", Text(k.Last("files.undo"), "label"));                 // still there once the new file is out of the way
        k.Disk.Things.Remove(@"C:\Work\a.txt");
        Assert.True((await k.From(w, "undo")).Ok);
        Assert.Equal("K1", k.LastSent("files.recycle.restore").GetProperty("keys")[0].GetString());
        k.R.Platform.Handle("files.recycle.list", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no"));
        Assert.StartsWith("the Recycle Bin could not be read, so nothing was restored", (await k.From(w, "recycle", O("""{"op":"restore","keys":["K2"]}"""))).Error);
        Assert.Equal(2, k.Sent("files.recycle.restore"));
    });

    [Fact]
    public void A_destination_that_does_not_answer_makes_nothing_undoable_and_restores_nothing() => Go(async k =>
    {
        string w = await k.Window();
        var gate = new TaskCompletionSource();
        k.Disk.Slow = (@"D:\Pics\a", gate);
        var going = k.From(w, "op", O("""{"op":"copy","items":["C:\\Work\\a"],"dest":"D:\\Pics","conflict":"replace"}"""));
        await Until(() => { lock (k.Disk.Asked) return k.Disk.Asked.Contains(@"D:\Pics\a"); }, "the destination is looked at");
        k.Time.AdvanceMs(5000);
        string job = Job(await going);
        gate.SetResult();
        End(k, job, new[] { @"C:\Work\a>D:\Pics\a" });
        Assert.False(k.Last("files.opdone").GetProperty("undoable").GetBoolean());
    });

    [Fact]
    public void Paste_asks_about_a_clash_first_and_then_does_what_was_answered() => Go(async k =>
    {
        string w = await k.Window();
        Assert.Equal("the clipboard has no files", (await k.From(w, "paste", O("""{"dest":"D:\\Pics"}"""))).Error);
        k.R.Platform.Answer("files.clip.get", """{"paths":["C:\\Work\\a","C:\\Work\\b"],"cut":true}""")
            .Answer("files.conflicts", """{"conflicts":[{"src":"C:\\Work\\a","dst":"D:\\Pics\\a"}]}""");
        var r = await k.From(w, "paste", O("""{"dest":"D:\\Pics"}"""));
        Assert.True(r.Ok && r.Result.GetProperty("needConflict").GetBoolean() && !r.Result.GetProperty("started").GetBoolean());
        Assert.Equal(("move", 1, 2), (S(r.Result, "op"), r.Result.GetProperty("conflicts").GetArrayLength(), r.Result.GetProperty("items").GetArrayLength()));
        Assert.Equal(0, k.Sent("files.op"));
        r = await k.From(w, "paste", O("""{"dest":"D:\\Pics","conflict":"keepboth"}"""));
        Assert.Equal((2, "move", "keepboth"), (r.Result.GetProperty("count").GetInt32(), S(k.LastSent("files.op"), "op"), S(k.LastSent("files.op"), "conflict")));
        // the helper could not look: Windows asks instead, nothing is replaced silently
        k.R.Platform.Handle("files.conflicts", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no"));
        await k.From(w, "paste", O("""{"dest":"D:\\Pics"}"""));
        Assert.Equal("ask", S(k.LastSent("files.op"), "conflict"));
    });

    [Fact]
    public void Paste_where_they_already_are() => Go(async k =>
    {
        string w = await k.Window();
        k.R.Platform.Answer("files.clip.get", """{"paths":["C:\\Work\\a"],"cut":true}""");
        var r = await k.From(w, "paste", O("""{"dest":"C:\\work"}"""));
        Assert.Equal((true, FilesOps.AlreadyThere, 0), (r.Ok, S(r.Result, "reason"), k.Sent("files.op")));
        k.R.Platform.Answer("files.clip.get", """{"paths":["C:\\Work\\a"],"cut":false}""");
        Job(await k.From(w, "paste", O("""{"dest":"C:\\work"}""")));
        Assert.Equal("keepboth", S(k.LastSent("files.op"), "conflict"));
        k.R.Platform.Answer("files.clip.get", """{"paths":["C:\\Work"],"cut":false}""");
        Assert.Equal(FilesOps.IntoItself, (await k.From(w, "paste", O("""{"dest":"C:\\Work\\in"}"""))).Error);
    });

    [Fact]
    public void The_clipboard_is_Windows_own_and_an_old_cut_never_comes_back() => Go(async k =>
    {
        string w = await k.Window();
        await k.From(w, "clip", O("""{"op":"cut","paths":["C:\\Work\\a"]}"""));
        Assert.True(k.LastSent("files.clip.set").GetProperty("cut").GetBoolean());
        Assert.Equal(1, k.Last("files.clip").GetProperty("count").GetInt32());
        // the user has since copied text in another app: Windows' clipboard holds no files
        Assert.Equal("the clipboard has no files", (await k.From(w, "paste", O("""{"dest":"D:\\Pics"}"""))).Error);
        // Windows' clipboard could not be written: Mantle's own list works, and it says so
        k.R.Platform.Handle("files.clip.set", _ => PlatformReply.Fail(PlatformOutcome.Failed, "in use"));
        var c = await k.From(w, "clip", O("""{"op":"cut","paths":["C:\\Work\\a"]}"""));
        Assert.Contains("paste works inside Mantle Files only", S(c.Result, "note"));
        Assert.Equal("mantle", S((await k.From(w, "clipinfo")).Result, "from"));
        Job(await k.From(w, "paste", O("""{"dest":"D:\\Pics"}""")));
        Assert.Equal("move", S(k.LastSent("files.op"), "op"));
        Assert.Equal(0, k.Last("files.clip").GetProperty("count").GetInt32());                     // a cut is pasted once
        Assert.Equal("the clipboard has no files", (await k.From(w, "paste", O("""{"dest":"D:\\Pics"}"""))).Error);
    });

    /// Files another app put on the clipboard while something holds it: asked again, and never "no files".
    [Fact]
    public void A_clipboard_that_could_not_be_read_is_never_called_empty() => Play(async k =>
    {
        string w = await k.Window();
        const string paste = """{"dest":"D:\\Pics"}""";
        k.R.Platform.Handle("files.clip.get", _ => PlatformReply.Fail(PlatformOutcome.Failed, "it is busy"));
        Assert.Equal(FilesFeature.ClipBusyWords, (await k.From(w, "paste", O(paste))).Error);
        // the helper answers, but came away with an empty list although there are files
        int asked = 0;
        k.R.Platform.Handle("files.clip.get", _ => PlatformReply.Success(JsonDocument.Parse(++asked < 3 ? """{"paths":[],"cut":false}""" : """{"paths":["C:\\Work\\a"],"cut":false}""").RootElement));
        var going = k.From(w, "paste", O(paste));
        for (int i = 0; i < 60 && !going.IsCompleted; i++) { k.Time.AdvanceMs(150); await Task.Yield(); }
        Job(await going);
        Assert.Equal((3, @"C:\Work\a"), (asked, k.LastSent("files.op").GetProperty("items")[0].GetString()));
        asked = -100;
        going = k.From(w, "paste", O(paste));
        for (int i = 0; i < 60 && !going.IsCompleted; i++) { k.Time.AdvanceMs(150); await Task.Yield(); }
        Assert.Equal(FilesFeature.ClipBusyWords, (await going).Error);
        Assert.DoesNotContain("open in another app", Mantle.Core.Features.Files.Model.FilesModel.PlainReason(FilesFeature.ClipBusyWords) + Mantle.Core.Features.Files.Model.FilesModel.PlainReason(FilesFeature.ClipUnsureWords));
        // Mantle's own copy is on it, or was: something else may have been copied since, so an old cut is not run on a guess
        k.R.Platform.Answer("files.clip.set", "{}").Handle("files.clip.get", _ => PlatformReply.Fail(PlatformOutcome.Failed, "it is busy"));
        await k.From(w, "clip", O("""{"op":"cut","paths":["C:\\Work\\a"]}"""));
        int sent = k.Sent("files.op");
        Assert.Equal((FilesFeature.ClipBusyWords, sent), ((await k.From(w, "paste", O(paste))).Error, k.Sent("files.op")));
    }, before: k => { Ready(k); k.ClipHolds = () => true; });

    /// Windows' clipboard was busy and still holds what was copied before: a paste takes neither of them for the other.
    [Fact]
    public void A_paste_never_takes_the_older_files_when_the_clipboard_could_not_be_written() => Go(async k =>
    {
        string w = await k.Window();
        const string old = """{"paths":["C:\\Work\\old"],"cut":true}""", paste = """{"dest":"D:\\Pics"}""", copy = """{"op":"copy","paths":["C:\\Work\\new"]}""";
        k.R.Platform.Answer("files.clip.get", old).Handle("files.clip.set", _ => PlatformReply.Fail(PlatformOutcome.Failed, "in use"));
        await k.From(w, "clip", O(copy));
        Job(await k.From(w, "paste", O(paste)));
        Assert.Equal(("copy", @"C:\Work\new"), (S(k.LastSent("files.op"), "op"), k.LastSent("files.op").GetProperty("items")[0].GetString()));
        // the user has copied something in another app since: that is what is pasted
        k.R.Platform.Answer("files.clip.get", """{"paths":["C:\\Work\\later"],"cut":false}""");
        Job(await k.From(w, "paste", O(paste)));
        Assert.Equal(@"C:\Work\later", k.LastSent("files.op").GetProperty("items")[0].GetString());
        // it could not be read either, and now it holds files that may be the older ones: nothing is guessed
        k.R.Platform.Handle("files.clip.get", _ => PlatformReply.Fail(PlatformOutcome.Failed, "in use"));
        await k.From(w, "clip", O(copy));
        k.R.Platform.Answer("files.clip.get", old);
        int sent = k.Sent("files.op");
        Assert.Equal((FilesFeature.ClipUnsureWords, sent), ((await k.From(w, "paste", O(paste))).Error, k.Sent("files.op")));
        k.R.Platform.Answer("files.clip.set", "{}").Answer("files.clip.get", """{"paths":["C:\\Work\\new"],"cut":false}""");
        await k.From(w, "clip", O(copy));
        Job(await k.From(w, "paste", O(paste)));
    });

    /// Windows' clipboard goes on holding a cut after it was pasted: a new file under the old name must not follow it.
    [Fact]
    public void A_cut_that_was_pasted_is_not_pasted_again_and_what_could_not_move_can_be() => Go(async k =>
    {
        string w = await k.Window();
        const string paste = """{"dest":"D:\\Pics"}""";
        string[] Sent() => k.LastSent("files.op").GetProperty("items").EnumerateArray().Select(x => x.GetString()!).ToArray();
        k.R.Platform.Answer("files.clip.get", """{"paths":["C:\\Work\\a","C:\\Work\\b"],"cut":true}""");
        End(k, Job(await k.From(w, "paste", O(paste))), new[] { @"C:\Work\a>D:\Pics\a", @"C:\Work\b!in use" }, "\"ok\":false");
        string again = Job(await k.From(w, "paste", O(paste)));
        Assert.Equal(new[] { @"C:\Work\b" }, Sent());
        End(k, again, new[] { @"C:\Work\b>D:\Pics\b" });
        Assert.Equal("the clipboard has no files", (await k.From(w, "paste", O(paste))).Error);
        // undone: b is back where it was cut, and the cut can be pasted once more
        End(k, Job(await k.From(w, "undo")), new[] { @"D:\Pics\b>C:\Work\b" });
        Job(await k.From(w, "paste", O(paste)));
        Assert.Equal(2, Sent().Length);
    });

    /// The answer to a clash comes back as an operation of its own: that one uses the cut up too.
    [Fact]
    public void A_cut_is_used_up_when_its_name_clash_is_answered() => Go(async k =>
    {
        string w = await k.Window();
        await k.From(w, "clip", O("""{"op":"cut","paths":["C:\\Work\\a","C:\\Work\\b"]}"""));
        k.R.Platform.Answer("files.clip.get", """{"paths":["C:\\Work\\a","C:\\Work\\b"],"cut":true}""").Answer("files.conflicts", """{"conflicts":[{"src":"C:\\Work\\a","dst":"D:\\Pics\\a"}]}""");
        Assert.True((await k.From(w, "paste", O("""{"dest":"D:\\Pics"}"""))).Result.GetProperty("needConflict").GetBoolean());
        Assert.Equal(2, k.Last("files.clip").GetProperty("count").GetInt32());          // nothing answered yet: still cut
        End(k, Job(await k.From(w, "op", O("""{"op":"move","items":["C:\\Work\\a"],"dest":"D:\\Pics","conflict":"keepboth"}"""))), new[] { @"C:\Work\a>D:\Pics\a (2)" });
        End(k, Job(await k.From(w, "op", O("""{"op":"move","items":["C:\\Work\\b"],"dest":"D:\\Pics","conflict":"ask"}"""))), new[] { @"C:\Work\b>D:\Pics\b" });
        Assert.Equal(0, k.Last("files.clip").GetProperty("count").GetInt32());
        Assert.Equal("the clipboard has no files", (await k.From(w, "paste", O("""{"dest":"D:\\Pics"}"""))).Error);
    });

    /// Another app may offer a path Mantle cannot use: the rest is copied, and the person hears of what was not.
    [Fact]
    public void What_a_paste_or_drop_leaves_out_is_said() => Go(async k =>
    {
        string w = await k.Window();
        k.R.Platform.Answer("files.clip.get", """{"paths":["C:\\Work\\a","notes.txt","::{12345}"],"cut":false}""");
        End(k, Job(await k.From(w, "paste", O("""{"dest":"D:\\Pics"}"""))), new[] { @"C:\Work\a>D:\Pics\a" });
        Assert.Equal("2 items were left out: Mantle Files can't use their paths", S(k.Last("files.opdone"), "note"));
        End(k, Job(await k.From(w, "drop", O("""{"paths":["C:\\Work\\a","notes.txt"],"dest":"D:\\Pics"}"""))), new[] { @"C:\Work\a>D:\Pics\a" });
        Assert.Equal("1 item was left out: Mantle Files can't use its path", S(k.Last("files.opdone"), "note"));
        k.R.Platform.Answer("files.conflicts", """{"conflicts":[{"src":"C:\\Work\\a","dst":"D:\\Pics\\a"}]}""");
        Assert.Equal(2, (await k.From(w, "paste", O("""{"dest":"D:\\Pics"}"""))).Result.GetProperty("left").GetInt32());
        End(k, Job(await k.From(w, "op", O("""{"op":"copy","items":["C:\\Work\\a"],"dest":"D:\\Pics","conflict":"keepboth","left":2}"""))), new[] { @"C:\Work\a>D:\Pics\a (2)" });
        Assert.StartsWith("2 items were left out", S(k.Last("files.opdone"), "note"));
    });

    [Fact]
    public void A_drop_moves_on_one_drive_and_copies_to_another() => Go(async k =>
    {
        string w = await k.Window();
        async Task<string> Drop(string paths, string dest, string more = "")
        {
            Job(await k.From(w, "drop", O($"{{\"paths\":[{paths}],\"dest\":\"{dest}\"{more}}}")));
            return S(k.LastSent("files.op"), "op");
        }
        Assert.Equal("move", await Drop("\"C:\\\\Work\\\\a\"", @"C:\\Home"));
        Assert.Equal("copy", await Drop("\"C:\\\\Work\\\\a\"", @"D:\\Pics"));
        Assert.Equal("copy", await Drop("\"C:\\\\Work\\\\a\",\"D:\\\\b\"", @"C:\\Home"));
        Assert.Equal("move", await Drop("\"C:\\\\Work\\\\a\"", @"D:\\Pics", ",\"effect\":\"move\""));
        Assert.Equal("copy", await Drop("\"C:\\\\Work\\\\a\"", @"C:\\Home", ",\"effect\":\"copy\""));
        Assert.Equal("only files and folders can be dropped here", (await k.From(w, "drop", O("""{"paths":[],"dest":"C:\\Home"}"""))).Error);
        Assert.Equal("files can only go into a real folder", (await k.From(w, "drop", O("""{"paths":["C:\\Work\\a"],"dest":"shell:RecycleBin"}"""))).Error);
    });

    [Fact]
    public void Skipped_items_are_not_failures() => Go(async k =>
    {
        string w = await k.Window();
        End(k, Job(await k.From(w, "op", O("""{"op":"copy","items":["C:\\Work\\a","C:\\Work\\b"],"dest":"D:\\Pics","conflict":"skip"}"""))),
            new[] { @"C:\Work\a!skipped: already exists", @"C:\Work\b>D:\Pics\b" });
        var d = k.Last("files.opdone");
        Assert.True(d.GetProperty("ok").GetBoolean());
        Assert.True(d.GetProperty("results")[0].GetProperty("skipped").GetBoolean());
        Assert.False(Has(d.GetProperty("results")[1], "skipped"));
        Assert.Equal("Undo copy (1 item)", S(d, "undoLabel"));
    });

    [Fact]
    public void Undo_remembers_thirty_steps() => Go(async k =>
    {
        string w = await k.Window(), other = await k.Window();           // one history for every window
        for (int i = 0; i < 35; i++)
            End(k, Job(await k.From(w, "op", O($"{{\"op\":\"newfile\",\"dest\":\"C:\\\\Work\",\"name\":\"n{i}\"}}"))), new[] { $@">C:\Work\n{i}" });
        int n = 0;
        string? last = null;
        while ((await k.From(other, "undo")) is { Ok: true } u) { n++; last = k.LastSent("files.op").GetProperty("items")[0].GetString(); End(k, S(u.Result, "job"), new[] { "K=" + last }); }
        Assert.Equal((30, @"C:\Work\n5"), (n, last));
    });

    [Fact]
    public void Too_many_items_are_refused_at_once_and_reach_nobody() => Go(async k =>
    {
        string w = await k.Window();
        JsonObject Many(string key, int n, string more)
        {
            var l = new JsonArray();
            for (int i = 0; i < n; i++) l.Add((JsonNode?)JsonValue.Create(@"C:\Work\a"));
            var o = O(more); o[key] = l; return o;
        }
        var t = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (verb, key, more) in new[] { ("op", "items", """{"op":"copy","dest":"C:\\T"}"""), ("drop", "paths", """{"dest":"C:\\T"}"""), ("zip", "items", "{}"), ("clip", "paths", """{"op":"copy"}""") })
            Assert.Equal(FilesOps.TooMany, (await k.From(w, verb, Many(key, 100001, more))).Error);
        foreach (string verb in new[] { "verbs", "drag" })
            Assert.StartsWith("that is too many items at once (1", (await k.From(w, verb, Many("paths", 1001, "{}"))).Error);
        Assert.True(t.ElapsedMilliseconds < 10000, $"{t.ElapsedMilliseconds} ms");
        Assert.Equal(0, k.Sent("files.op") + k.Sent("files.clip.set") + k.Menus.All.Count);
    });

    [Fact]
    public void The_log_never_names_a_file_a_folder_or_what_was_searched() => Go(async k =>
    {
        const string Secret = "Tax letter";
        k.Disk.Dir($@"C:\Work\{Secret}").File($@"C:\Work\{Secret}\{Secret}.txt");
        string w = await k.Window($@"C:\Work\{Secret}");
        await k.From(w, "list", O($$"""{"path":"C:\\Work\\{{Secret}}","tab":"1"}"""));
        k.R.Platform.Answer("files.search", "{}");
        await k.From(w, "search", O($$"""{"path":"C:\\Work\\{{Secret}}","tab":"1","query":"{{Secret}}"}"""));
        k.R.Platform.Raise("files.found", $"{{\"job\":\"{S(k.LastSent("files.search"), "job")}\",\"items\":[{{\"n\":\"{Secret}.txt\"}}],\"done\":true,\"count\":1}}");
        Assert.Contains(k.R.Lines, l => l.Contains("search: 1 found"));
        End(k, Job(await k.From(w, "op", O($$"""{"op":"copy","items":["C:\\Work\\{{Secret}}\\{{Secret}}.txt"],"dest":"C:\\Work"}"""))), new[] { $@"C:\Work\{Secret}\{Secret}.txt!access is denied to {Secret}" }, "\"ok\":false,\"reason\":\"" + Secret + " failed\"");
        k.R.Platform.Handle("files.op", _ => PlatformReply.Fail(PlatformOutcome.Failed, $@"C:\Work\{Secret} could not be opened"));
        Assert.False((await k.From(w, "op", O($$"""{"op":"recycle","items":["C:\\Work\\{{Secret}}"]}"""))).Ok);
        Assert.Contains(k.R.Lines, l => l.Contains("copy: 0 ok, 1 failed"));
        Assert.DoesNotContain(k.R.Lines, l => l.Contains("tax", StringComparison.OrdinalIgnoreCase) || l.Contains("Work", StringComparison.Ordinal));
    });

    [Fact]
    public void In_a_test_run_nothing_outside_the_sandbox_is_written() => Play(async k =>
    {
        string w = await k.Window();
        foreach (string bad in new[]
        {
            """{"op":"recycle","items":["C:\\Work\\a"]}""", """{"op":"copy","items":["C:\\T\\sandbox\\a"],"dest":"C:\\Work"}""", """{"op":"copy","items":["C:\\Work\\a"],"dest":"C:\\T\\sandbox"}""",
            """{"op":"newfile","dest":"C:\\T\\sandbox\\..","name":"n"}""", """{"op":"restore","keys":["K1"]}""", """{"op":"restore","keys":["nope"]}""",
        })
        {
            var r = await k.From(w, "op", O(bad));
            Assert.False(r.Ok);
            Assert.StartsWith("test mode:", r.Error);
        }
        Assert.StartsWith("test mode:", (await k.From(w, "recycle", O("""{"op":"empty","confirmed":true}"""))).Error);
        await k.From(w, "clip", O("""{"op":"copy","paths":["C:\\T\\sandbox\\a"]}"""));
        Assert.Equal(0, k.Sent("files.op") + k.Sent("files.recycle.restore") + k.Sent("files.recycle.empty") + k.Sent("files.clip.set") + k.Sent("files.clip.get"));
        Assert.True((await k.From(w, "op", O("""{"op":"copy","items":["C:\\T\\sandbox\\a"],"dest":"C:\\T\\sandbox\\b"}"""))).Ok);
    }, test: true, before: k => { Ready(k); k.Disk.Dir(@"C:\T", @"C:\T\sandbox", @"C:\T\sandbox\b"); }, sandbox: new FilesPaths.Sandbox(@"C:\T\sandbox"));
}
