using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Search;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Search;

/// <summary>File search behind the launcher (LAU-211, 213, 215, 221..227). A made-up profile; nothing is opened and no index is asked.</summary>
public sealed class FileSearchTests
{
    const string Home = @"C:\Users\tester";

    /// One search with everything outside it faked: what the index answers, the clock, the disk and the two ways to open.
    sealed class W
    {
        public readonly List<(string Verb, JsonObject Args, TimeSpan Timeout)> Asked = new();
        public readonly List<string> Log = new(), Opened = new(), Revealed = new();
        public readonly HashSet<string> Missing = new(StringComparer.OrdinalIgnoreCase);
        public PlatformReply Reply = Rows();
        public DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
        public string? OpenError;
        public Func<string, string, bool>? Recent;
        public readonly FileSearch S;

        public W(bool dry = false, Func<string, string, bool>? recent = null) => S = new FileSearch(new FileSearch.Deps(
            (verb, args, timeout, _) => { Asked.Add((verb, args, timeout)); return new(Reply); }, Home, dry, Log.Add)
        {
            Recent = recent, Now = () => Now, Exists = p => !Missing.Contains(p),
            Open = p => { Opened.Add(p); return OpenError; }, Reveal = p => { Revealed.Add(p); return OpenError; },
        });

        public async Task<string[]> Names(string q) => (await S.FilesAsync(q)).Items.Select(i => i.Name).ToArray();
    }

    static PlatformReply Ok(JsonObject o) => PlatformReply.Success(JsonDocument.Parse(o.ToJsonString()).RootElement.Clone());
    static PlatformReply Rows(params string[] paths)
    {
        var a = new JsonArray();
        foreach (var p in paths)
            a.Add((JsonNode)new JsonObject { ["path"] = p, ["name"] = Path.GetFileName(p), ["folder"] = Path.GetDirectoryName(p), ["isDir"] = !p.Contains('.') });
        return Ok(new JsonObject { ["ok"] = true, ["items"] = a, ["ms"] = 12.5 });
    }

    [Fact]
    public async Task AsksForTwentyFourInTheProfileAndShowsEight()      // LAU-211
    {
        var w = new W { Reply = Rows(Enumerable.Range(0, 24).Select(i => $@"{Home}\Documents\report{i:00}.txt").ToArray()) };
        var r = await w.S.FilesAsync("  report ");
        Assert.True(r.Ok);
        Assert.Equal(8, r.Items.Count);
        Assert.Equal(12.5, r.Ms);
        var (verb, args, timeout) = Assert.Single(w.Asked);
        Assert.Equal("search.files", verb);
        Assert.Equal(TimeSpan.FromSeconds(6), timeout);
        Assert.Equal("report", (string?)args["q"]);
        Assert.Equal(24, (int?)args["max"]);
        Assert.Equal(Home, (string?)args["scope"]);
        Assert.Equal(5000, (int?)args["ttl"]);
        // one letter never reaches the index (it was measured at 1.3 s)
        Assert.Empty((await w.S.FilesAsync("r")).Items);
        Assert.Single(w.Asked);
    }

    [Fact]
    public async Task RowsCarryTheFolderWithATildeAndTheRightGlyph()      // LAU-213
    {
        var w = new W { Reply = Ok((JsonObject)JsonNode.Parse("""
            {"ok":true,"items":[
              {"path":"C:\\Users\\tester\\Documents\\Plan.docx","name":"Plan.docx","folder":"C:\\Users\\tester\\Documents","isDir":false,"modified":"2026-11-01T10:00:00Z"},
              {"path":"C:\\Users\\tester\\Plans","name":"Plans","folder":"C:\\Users\\tester","isDir":true},
              {"path":"C:\\Users\\tester2\\plan b.txt","folder":"C:\\Users\\tester2"},
              {"name":"plan with no path"}]}
            """)!) };
        var r = await w.S.FilesAsync("plan");
        Assert.Equal(3, r.Items.Count);
        var doc = r.Items.Single(i => i.Name == "Plan.docx").Json();
        Assert.Equal("file", (string?)doc["kind"]);
        Assert.Equal("file", (string?)doc["glyph"]);
        Assert.Equal(@"~\Documents", (string?)doc["subtitle"]);
        Assert.Equal("2026-11-01T10:00:00Z", (string?)doc["modified"]);
        Assert.Equal(1000, (int?)doc["score"]);
        Assert.StartsWith("file:", (string?)doc["id"]);
        var dir = r.Items.Single(i => i.Name == "Plans");
        Assert.Equal("folder", dir.Glyph);
        Assert.Equal("~", dir.Subtitle);
        // a folder that only starts like the profile's name is not in it; a nameless row takes the path's
        Assert.Equal(@"C:\Users\tester2", r.Items.Single(i => i.Name == "plan b.txt").Subtitle);
    }

    [Fact]
    public async Task BadQueriesAreAnsweredWithoutAskingTheIndex()      // LAU-221
    {
        var w = new W();
        var longOne = await w.S.FilesAsync(new string('a', 201));
        Assert.True(longOne.Ok);
        Assert.Equal("That's too long to be a file name.", longOne.Reason);
        var notText = await w.S.FilesAsync(null);
        Assert.False(notText.Ok);
        Assert.Equal("Type the name of a file to search for it.", notText.Reason);
        var one = await w.S.FilesAsync(" a ");
        Assert.True(one.Ok);
        Assert.Equal("", one.Reason);
        Assert.Empty(w.Asked);
        await w.S.FilesAsync(new string('a', 200));
        Assert.Single(w.Asked);
    }

    [Theory]
    [InlineData("budget.xlsx", "budget.xlsx", 1000)]        // the whole name
    [InlineData("Budget.xlsx", "budget", 1000)]             // the stem
    [InlineData("budget2026.xlsx", "budget", 896)]          // starts, 4 longer
    [InlineData("my budget.xlsx", "budget", 797)]           // a word starts
    [InlineData("mybudget.xlsx", "budget", 698)]            // contains
    [InlineData("plan for the budget.txt", "budget plan", 642)] // every typed term starts a word
    [InlineData("notes.txt", "budget", 600)]                // the index's own match
    public void ANameScoresByHowItMatches(string name, string q, int score) => Assert.Equal(score, FileSearch.Score(name, q));      // LAU-222

    [Fact]
    public async Task RanksByNameThenPersonalFoldersThenTheIndexsOrder()      // LAU-222
    {
        Assert.Equal(820, FileSearch.Score("budget" + new string('x', 200), "budget"));      // never more than 80 off
        Assert.InRange(FileSearch.Score("mon été.txt", "été"), 790, 800);                    // a word start in any alphabet
        var w = new W { Reply = Rows(
            $@"{Home}\code\budget-a.txt", $@"{Home}\code\budget-b.txt", $@"{Home}\OneDrive - Club\budget-c.txt",
            $@"{Home}\Documents\my budget.txt", $@"{Home}\code\budget.txt") };
        Assert.Equal(["budget.txt", "budget-c.txt", "budget-a.txt", "budget-b.txt", "my budget.txt"], await w.Names("budget"));
    }

    [Fact]
    public async Task ARecentFileRisesWithinItsTierOnly()      // LAU-222, LAU-223
    {
        var w = new W(recent: (name, _) => name is "budget-b.txt" or "my budget.txt") { Reply = Rows(
            $@"{Home}\Documents\budget-a.txt", $@"{Home}\Documents\budget-b.txt", $@"{Home}\Documents\my budget.txt") };
        var r = await w.S.FilesAsync("budget");
        Assert.Equal(["budget-b.txt", "budget-a.txt", "my budget.txt"], r.Items.Select(i => i.Name).ToArray());
        Assert.True(r.Items[0].Recent);
        Assert.Equal(958, r.Items[0].Score);
        Assert.False(r.Items[1].Recent);
        Assert.True((bool?)r.Items[2].Json()["recent"]);
    }

    [Fact]
    public void RecentMeansAShortcutThatPointsAtThisVeryFile()      // LAU-223
    {
        using var d = new TestDir("recent");
        d.Write("Plan.docx.lnk", "x"); d.Write("Broken.txt.lnk", "x"); d.Write("Notes.txt.lnk", "x");
        var now = new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
        var read = new List<string>();
        var r = new RecentFiles(d.Path, lnk =>
        {
            read.Add(Path.GetFileName(lnk));
            return Path.GetFileName(lnk) switch { "Plan.docx.lnk" => $@"{Home}\Documents\Plan.docx", "Broken.txt.lnk" => throw new InvalidDataException("not a shortcut"), _ => $@"{Home}\Desktop\Late.txt" };
        }, () => now);
        Assert.True(r.IsRecent("plan.DOCX", $@"{Home}\documents\plan.docx"));
        Assert.False(r.IsRecent("Plan.docx", $@"{Home}\Desktop\Plan.docx"));        // same name, another file
        Assert.False(r.IsRecent("Other.txt", $@"{Home}\Other.txt"));                // no shortcut: nothing is read
        Assert.False(r.IsRecent("Broken.txt", $@"{Home}\Broken.txt"));
        Assert.Equal(["Plan.docx.lnk", "Plan.docx.lnk", "Broken.txt.lnk"], read);
        // the listing is kept 60 s
        d.Write("Late.txt.lnk", "x");
        Assert.False(r.IsRecent("Late.txt", $@"{Home}\Desktop\Late.txt"));
        now += TimeSpan.FromSeconds(60);
        Assert.True(r.IsRecent("Late.txt", $@"{Home}\Desktop\Late.txt"));
        // no folder, or no reader: nothing is recent and nothing throws
        Assert.False(new RecentFiles(null, _ => "x").IsRecent("a", "b"));
        Assert.False(new RecentFiles(d.File("nope"), _ => "x").IsRecent("a", @"C:\b"));
        Assert.False(new RecentFiles(d.Path, null).IsRecent("Plan.docx", $@"{Home}\Documents\Plan.docx"));
    }

    [Fact]
    public async Task EnterOpensAndCtrlEnterShowsTheFolder()      // LAU-215
    {
        string p = $@"{Home}\Documents\Plan.docx";
        var w = new W { Reply = Rows(p) };
        await w.S.FilesAsync("plan");
        Assert.Equal(new OpenAnswer(true), w.S.OpenFile(p, false));
        Assert.Equal(new OpenAnswer(true), w.S.OpenFile(p, true));
        Assert.Equal([p], w.Opened);
        Assert.Equal([p], w.Revealed);
        // a dry run says what it would do and does nothing
        var dry = new W(dry: true) { Reply = Rows(p) };
        await dry.S.FilesAsync("plan");
        Assert.Equal(new OpenAnswer(true, "dry run: would open " + p, true), dry.S.OpenFile(p, false));
        Assert.Equal(new OpenAnswer(true, "dry run: would run explorer.exe /select,\"" + p + "\"", true), dry.S.OpenFile(p, true));
        Assert.Empty(dry.Opened);
        Assert.Empty(dry.Revealed);
    }

    [Fact]
    public async Task OnlyAnOfferedFileOpensAndOnlyForHalfAnHour()      // LAU-224
    {
        string p = $@"{Home}\Documents\Plan.docx", other = $@"{Home}\Documents\Other.docx";
        var w = new W { Reply = Rows(p) };
        Assert.Equal(SearchWords.NotOffered, w.S.OpenFile(p, false).Reason);
        await w.S.FilesAsync("plan");
        Assert.True(w.S.OpenFile(p.ToUpperInvariant(), false).Ok);                                  // case-blind
        Assert.True(w.S.OpenFile($@"C:/Users/tester/Music/../Documents/Plan.docx", false).Ok);      // another spelling of the same file
        Assert.Equal(SearchWords.NotOffered, w.S.OpenFile(other, false).Reason);
        foreach (var bad in new[] { "", @"Documents\Plan.docx", @"\\server\share\Plan.docx", @"\\?\C:\Users\tester\Plan.docx", "C:Plan.docx", p + "\0.txt", @"C:\" + new string('a', 32768) })
            Assert.Equal(SearchWords.BadPath, w.S.OpenFile(bad, false).Reason);
        Assert.Equal(SearchWords.BadPath, w.S.OpenFile(null, false).Reason);
        Assert.Equal(SearchWords.Outside, w.S.OpenFile($@"{Home}\..\someone\Plan.docx", false).Reason);
        Assert.Equal(SearchWords.Outside, w.S.OpenFile(@"C:\Users\tester2\Plan.docx", false).Reason);
        w.Now += TimeSpan.FromMinutes(30);
        Assert.True(w.S.OpenFile(p, false).Ok);
        w.Now += TimeSpan.FromSeconds(1);
        Assert.Equal(SearchWords.NotOffered, w.S.OpenFile(p, false).Reason);
        // 400 are remembered, the oldest dropped
        await w.S.FilesAsync("plan");
        for (int i = 0; i < 50; i++)
        {
            w.Reply = Rows(Enumerable.Range(0, 8).Select(k => $@"{Home}\Documents\f{i}-{k}.txt").ToArray());
            await w.S.FilesAsync("f" + i);
        }
        Assert.Equal(400, w.S.OfferedCount);
        Assert.Equal(SearchWords.NotOffered, w.S.OpenFile(p, false).Reason);
        Assert.True(w.S.OpenFile($@"{Home}\Documents\f0-0.txt", false).Ok);
    }

    [Fact]
    public async Task EveryRefusalIsPlainWordsAndNeverThePath()      // LAU-225
    {
        Assert.Equal("Mantle only opens files from its own search results. Search for the file again.", SearchWords.NotOffered);
        Assert.Equal("That isn't a file Mantle can open.", SearchWords.BadPath);
        Assert.Equal("Mantle only opens files inside your user folder.", SearchWords.Outside);
        string p = $@"{Home}\Documents\Secret plan.docx";
        var w = new W { Reply = Rows(p), OpenError = "Access is denied. " + p };
        await w.S.FilesAsync("plan");
        Assert.Equal(new OpenAnswer(false, "Windows couldn't open this file."), w.S.OpenFile(p, false));
        Assert.Equal(new OpenAnswer(false, "Windows couldn't show this file in its folder."), w.S.OpenFile(p, true));
        w.Missing.Add(p);
        Assert.Equal(new OpenAnswer(false, "That file isn't there any more. It may have been moved or deleted."), w.S.OpenFile(p, false));
        Assert.Equal(2, w.Opened.Count + w.Revealed.Count);
        Assert.Equal(["open file failed (open)", "open file failed (show in folder)"], w.Log);
    }

    [Theory]
    [InlineData(PlatformOutcome.Failed, "unknown command: search.files", "old-sidecar", SearchWords.Old)]
    [InlineData(PlatformOutcome.Failed, "expired after 6000 ms", "expired", SearchWords.Slow)]
    [InlineData(PlatformOutcome.Expired, "it was not needed any more", "expired", SearchWords.Slow)]
    [InlineData(PlatformOutcome.TimedOut, "no answer", "timeout", SearchWords.Slow)]
    [InlineData(PlatformOutcome.Failed, "the sidecar is not running", "sidecar-down", SearchWords.Starting)]
    [InlineData(PlatformOutcome.Refused, "cannot run it", "sidecar-down", SearchWords.Starting)]
    [InlineData(PlatformOutcome.Failed, "something odd about secret plan", "call-failed", SearchWords.Generic)]
    public async Task AFailedCallIsWordsForTheScreenAndAKindForTheLog(PlatformOutcome outcome, string error, string kind, string words)      // LAU-226
    {
        var w = new W { Reply = PlatformReply.Fail(outcome, error) };
        var r = await w.S.FilesAsync("secret plan");
        Assert.False(r.Ok);
        Assert.False(r.Superseded);
        Assert.Equal(words, r.Reason);
        Assert.Equal("file search failed: " + kind, Assert.Single(w.Log));
    }

    [Fact]
    public async Task ANewerQueryTakingOverIsNotAnError()      // LAU-226, LAU-083
    {
        var w = new W { Reply = PlatformReply.Fail(PlatformOutcome.Cancelled, "cancelled") };
        var r = await w.S.FilesAsync("plan");
        Assert.True(r.Ok && r.Superseded);
        Assert.True((bool?)r.Json()["superseded"]);
        Assert.Equal("", r.Reason);
        Assert.Empty(w.Log);
        w.Reply = PlatformReply.Fail(PlatformOutcome.Failed, "cancelled");      // the helper's own word for it
        Assert.True((await w.S.FilesAsync("plan")).Superseded);
    }

    [Fact]
    public async Task AReasonThatReadsLikeAnInternalIsReplaced()      // LAU-227
    {
        foreach (var bad in new[] { "the sidecar said no", "OLE DB error", "HRESULT 0x80040E14", "0x80041820", "System.Exception: x", "Search.cs line 4", "undefined", "null", "NaN", "[object Object]", "at stack", "the provider failed", "dry run", "EPIPE", "", "  " })
            Assert.Equal("fallback", SearchWords.Plain(bad, "fallback"));
        Assert.Equal("Windows Search is turned off.", SearchWords.Plain(" Windows Search is turned off. ", "fallback"));
        // the index's own answer: its plain reason shows, its detail reaches the log only as a known error name
        var w = new W { Reply = Ok(new JsonObject { ["ok"] = false, ["reason"] = "Windows Search is turned off.", ["detail"] = "OleDbException" }) };
        var r = await w.S.FilesAsync("secret plan");
        Assert.False(r.Ok);
        Assert.Equal("Windows Search is turned off.", r.Reason);
        w.Reply = Ok(new JsonObject { ["ok"] = false, ["reason"] = "CollatorDSO 0x80041820" });
        Assert.Equal(SearchWords.Generic, (await w.S.FilesAsync("secret plan")).Reason);
        Assert.Equal(["file search: the index could not answer (OleDbException)", "file search: the index could not answer (no detail)"], w.Log);
        // rows came but part of the profile is not indexed: said beside them
        w.Reply = Ok(new JsonObject { ["ok"] = true, ["items"] = new JsonArray(), ["reason"] = "Your folder isn't in the Windows Search index." });
        r = await w.S.FilesAsync("plan");
        Assert.True(r.Ok);
        Assert.Equal("Your folder isn't in the Windows Search index.", r.Reason);
    }

    [Theory]
    [InlineData("secret plan")]
    [InlineData("secretplan")]
    [InlineData(@"C:\Users\tester\secret plan.txt")]
    [InlineData("SecretplanException")]
    [InlineData("OleDbException: secret plan")]
    public async Task AnIndexErrorNeverPutsTheQueryOrAPathInTheLog(string detail)
    {
        var w = new W { Reply = Ok(new JsonObject { ["ok"] = false, ["reason"] = "Windows Search is turned off.", ["detail"] = detail }) };
        await w.S.FilesAsync("secret plan");
        Assert.Equal(["file search: the index could not answer (an unlisted kind of error)"], w.Log);
    }
}
