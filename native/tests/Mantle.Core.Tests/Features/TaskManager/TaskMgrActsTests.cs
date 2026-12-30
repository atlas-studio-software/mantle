using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager;
using Mantle.Core.Platform;
using Xunit;
using static Mantle.Core.Tests.Features.TaskManager.TaskMgrCoreTests;

namespace Mantle.Core.Tests.Features.TaskManager;

// Round 3c (TM-150..158, TM-162..164): Close, Force close and Trim through the sidecar's own taskmgr verbs, by pid + creation
// time, ported for function from Electron master 6f5735bb lib/features/taskmgr.js act / actOn / closeGroup / checkPending.
public class TaskMgrActsTests
{
    sealed class Fake
    {
        public readonly List<(string Verb, string Args)> Calls = new();
        public readonly List<string> Log = new();
        public double Now;
        public string Answer = "{\"done\":true,\"how\":\"wm_close\"}";
        public string? Error;
        public bool Empty;   // a yes with nothing in it
        public TaskMgrActs Acts(bool test = false) => new((verb, args) =>
        {
            Calls.Add((verb, args.ToJsonString()));
            return new ValueTask<PlatformReply>(Error != null ? PlatformReply.Fail(PlatformOutcome.Failed, Error)
                : Empty ? PlatformReply.Success(default)
                : PlatformReply.Success(JsonDocument.Parse(Answer).RootElement.Clone()));
        }, test, () => Now, Log.Add);
    }

    static JsonElement A(string key, string action, bool confirmed = false, bool dryRun = false) =>
        JsonDocument.Parse(new JsonObject { ["key"] = key, ["action"] = action, ["confirmed"] = confirmed, ["dryRun"] = dryRun }.ToJsonString()).RootElement.Clone();

    static string Key(TaskMgrActs a, string file) => a.Built.Groups.Single(g => g.File == file).Key;

    [Fact]
    public async Task A_row_that_is_gone_and_an_unknown_action_are_refused_and_nothing_is_sent()
    {
        var f = new Fake(); var acts = f.Acts();
        acts.Update(Desk());
        Assert.Equal(TaskMgrActs.RowGone, (await acts.ActAsync(A("999|1", "close")))["reason"]!.GetValue<string>());
        Assert.Equal("unknown action \"kill\" (close, force or trim)", (await acts.ActAsync(A(Key(acts, "notepad.exe"), "kill")))["reason"]!.GetValue<string>());
        Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task A_protected_row_is_refused_in_its_own_words_and_the_sidecar_is_never_asked()
    {
        var f = new Fake(); var acts = f.Acts();
        acts.Update(Desk());
        var mantle = acts.Built.Mantle!.Key;
        var r = await acts.ActAsync(A(mantle, "close"));
        Assert.False(r["ok"]!.GetValue<bool>());
        Assert.Equal("Mantle can't close itself here", r["reason"]!.GetValue<string>());
        Assert.Equal("Mantle can't close itself here", acts.StateOf(mantle)!.Why);   // round 3c: the bare reason; the row reads "Refused · ..."
        var ex = await acts.ActAsync(A(Key(acts, "explorer.exe"), "force", confirmed: true));
        Assert.Equal("Windows needs this", ex["reason"]!.GetValue<string>());
        Assert.Empty(f.Calls);
    }

    [Fact]
    public async Task Force_close_needs_the_confirm_first_and_then_goes_by_pid_and_creation_time()
    {
        var f = new Fake(); var acts = f.Acts();
        acts.Update(Desk());
        var chrome = Key(acts, "chrome.exe");
        var ask = await acts.ActAsync(A(chrome, "force"));
        Assert.True(ask["needsConfirm"]!.GetValue<bool>());
        Assert.Equal("Force close Google Chrome? Anything unsaved in it is lost.", ask["title"]!.GetValue<string>());   // spec over Electron
        Assert.Equal(TaskMgrActs.ConfirmFirst, ask["reason"]!.GetValue<string>());
        Assert.Empty(f.Calls);
        f.Answer = "{\"done\":true,\"how\":\"taskkill_force\"}";
        var go = await acts.ActAsync(A(chrome, "force", confirmed: true));
        Assert.True(go["ok"]!.GetValue<bool>());
        var (verb, args) = f.Calls.Single();
        Assert.Equal("taskmgr.close", verb);
        var sent = JsonNode.Parse(args)!;
        Assert.True(sent["force"]!.GetValue<bool>());
        Assert.Equal(20, sent["root"]!.GetValue<int>());
        Assert.Equal(new[] { "20|5", "21|6", "22|7", "23|8" },
            sent["procs"]!.AsArray().Select(p => $"{p!["pid"]}|{p["created"]!.GetValue<string>()}").OrderBy(s => s));
    }

    [Fact]
    public async Task A_test_Mantle_only_ever_sends_dry_runs()
    {
        var f = new Fake(); var acts = f.Acts(test: true);
        acts.Update(Desk());
        f.Answer = "{\"done\":false,\"how\":\"wm_close\",\"why\":\"would send WM_CLOSE to 1 window\"}";
        var r = await acts.ActAsync(A(Key(acts, "notepad.exe"), "close"));
        Assert.True(r["dryRun"]!.GetValue<bool>());
        Assert.True(JsonNode.Parse(f.Calls.Single().Args)!["dryRun"]!.GetValue<bool>());
        Assert.Equal("dry", acts.StateOf(Key(acts, "notepad.exe"))!.State);
    }

    [Fact]
    public async Task A_close_is_Closed_once_every_process_is_gone_with_the_memory_it_freed()
    {
        var f = new Fake(); var acts = f.Acts();
        acts.Update(Desk());
        var chrome = Key(acts, "chrome.exe");
        Assert.True((await acts.ActAsync(A(chrome, "close")))["ok"]!.GetValue<bool>());
        Assert.Equal("closing", acts.StateOf(chrome)!.State);
        Assert.Equal(TaskMgrActs.AlreadyOnIt, (await acts.ActAsync(A(chrome, "close")))["reason"]!.GetValue<string>());   // a second press
        f.Now = 1500;
        acts.Update(TaskMgrCoreTests.Snap(Desk().Procs.Where(p => p.File != "chrome.exe").ToArray()));
        Assert.Equal("closed", acts.StateOf(chrome)!.State);
        Assert.Equal("Closed · freed 650 MB", acts.Recent[0].Text);   // spec over Electron: no "about"
        Assert.Contains(f.Log, l => l == "closed: pid 20 and its 3 other processes ended (650 MB)");
        Assert.DoesNotContain(f.Log, l => l.Contains("chrome") || l.Contains("Chrome") || l.Contains("Inbox"));   // pids and MB only
    }

    [Fact]
    public async Task Still_running_7_s_after_a_close_says_why_and_force_is_still_allowed_while_it_waits()
    {
        var f = new Fake(); var acts = f.Acts();
        acts.Update(Desk());
        var chrome = Key(acts, "chrome.exe");
        await acts.ActAsync(A(chrome, "close"));
        var waiting = await acts.ActAsync(A(chrome, "force"));
        Assert.True(waiting["needsConfirm"]!.GetValue<bool>());   // not "Already on it": a force may follow a close
        var noWindow = Desk().Procs.Select(p => p.Pid == 20 ? p with { Windows = 0 } : p).ToArray();
        f.Now = TaskMgrActs.CloseWaitMs - 1;
        acts.Update(TaskMgrCoreTests.Snap(noWindow));
        Assert.Equal("closing", acts.StateOf(chrome)!.State);
        f.Now = TaskMgrActs.CloseWaitMs;
        acts.Update(TaskMgrCoreTests.Snap(noWindow.Where(p => p.Pid != 23).ToArray()));
        var s = acts.StateOf(chrome)!;
        Assert.Equal("still-running", s.State);
        Assert.Equal("Its window closed but it kept running in the background (probably in the tray). Force close ends it. (1 of its 4 processes did end)", s.Why);
        Assert.False(acts.Recent[0].Ok);
    }

    [Fact]
    public async Task A_Windows_process_goes_to_endpid_and_a_sidecar_refusal_is_said_on_the_row()
    {
        var f = new Fake(); var acts = f.Acts();
        acts.Update(TaskMgrCoreTests.Snap(P(5, 2, "svchost.exe", 1, session: 0, path: null), P(60, 1, "a.exe", 1, windows: 1)));
        f.Answer = "{\"ok\":false,\"needsConfirm\":true,\"title\":\"Do you want to end the system process?\"}";
        var r = await acts.ActAsync(A(Key(acts, "svchost.exe"), "close"));
        Assert.Equal("taskmgr.endpid", f.Calls[^1].Verb);
        Assert.True(r["needsConfirm"]!.GetValue<bool>());
        Assert.Equal(5, JsonNode.Parse(f.Calls[^1].Args)!["pid"]!.GetValue<int>());
        f.Error = "access denied";
        var no = await acts.ActAsync(A(Key(acts, "a.exe"), "close"));
        Assert.Equal("Not closed: access denied", no["reason"]!.GetValue<string>());
        Assert.Equal(("failed", "access denied"), (acts.StateOf(Key(acts, "a.exe"))!.State, acts.StateOf(Key(acts, "a.exe"))!.Why));
    }

    [Fact]
    public async Task A_game_is_never_trimmed_and_a_trim_reports_before_and_after()
    {
        var f = new Fake(); var acts = f.Acts();
        acts.Update(TaskMgrCoreTests.Snap(P(31, 1, "cs2.exe", 2, mb: 2000, windows: 1), P(60, 1, "a.exe", 1, mb: 500, windows: 1)));
        var game = await acts.ActAsync(A(Key(acts, "cs2.exe"), "trim"));
        Assert.Equal("A game: Mantle never trims a game (it would stutter)", game["reason"]!.GetValue<string>());
        Assert.Empty(f.Calls);
        f.Answer = "{\"before\":524288000,\"after\":104857600,\"trimmed\":1,\"rows\":[]}";
        var t = await acts.ActAsync(A(Key(acts, "a.exe"), "trim"));
        Assert.True(t["ok"]!.GetValue<bool>());
        Assert.Equal("trimmed", acts.StateOf(Key(acts, "a.exe"))!.State);
        Assert.Contains(f.Log, l => l == "trim pid 60 (1 processes): 500 -> 100 MB");
    }

    [Fact]
    public async Task A_yes_with_nothing_in_it_is_said_as_no_answer_and_never_throws()
    {
        var f = new Fake { Empty = true }; var acts = f.Acts();
        acts.Update(TaskMgrCoreTests.Snap(P(5, 2, "svchost.exe", 1, session: 0, path: null), P(60, 1, "a.exe", 1, mb: 500, windows: 1)));
        var end = await acts.ActAsync(A(Key(acts, "svchost.exe"), "close"));
        Assert.False(end["ok"]!.GetValue<bool>());
        Assert.Equal("Not ended: Windows gave no answer", end["reason"]!.GetValue<string>());
        var trim = await acts.ActAsync(A(Key(acts, "a.exe"), "trim"));
        Assert.False(trim["ok"]!.GetValue<bool>());
        Assert.Equal("Not trimmed: Windows gave no answer", trim["reason"]!.GetValue<string>());
        Assert.Equal("failed", acts.StateOf(Key(acts, "a.exe"))!.State);
    }

    [Theory]   // exactly what the sidecar answers; the person reads why, never Windows' message names or numbers
    [InlineData("""{"done":false,"how":"none","why":"nothing in the group could be closed","refused":[{"pid":1,"why":"access denied: it runs as administrator or another user"},{"pid":2,"why":"access denied: it runs as administrator or another user"}]}""",
        "Windows did not allow it: it runs as administrator or as another user, or is protected")]
    [InlineData("""{"done":false,"how":"none","why":"nothing in the group could be closed","refused":[{"pid":1,"why":"refused: a Windows service (session 0)"}]}""", "a Windows service (session 0)")]
    [InlineData("""{"done":false,"how":"none","why":"nothing in the group could be closed","refused":[{"pid":1,"why":"refused: that pid is now a different process (Windows reused the number)"}]}""", "it has already ended")]
    [InlineData("""{"done":false,"how":"wm_close","windows":1,"posted":0,"failed":1,"why":"WM_CLOSE could not be sent to 1 window(s) (error 5: it runs as administrator)","refused":[]}""",
        "it runs as administrator, so Windows does not pass on the request to close. End task ends it")]
    [InlineData("""{"done":false,"how":"taskkill","code":128,"why":"it has no window to close and would only end with Force close","refused":[]}""", "it has no window to close and would only end with Force close")]
    [InlineData("""{"done":false,"how":"taskkill_force","code":1,"why":"access denied: it runs as administrator or is protected","refused":[]}""",
        "Windows did not allow it: it runs as administrator or as another user, or is protected")]
    [InlineData("""{"done":false,"how":"taskkill_force","code":128,"why":"taskkill /F answered 128: ERROR 0x1F","refused":[]}""", "Windows did not end it and gave no reason")]
    public async Task A_close_that_reached_nothing_says_why_in_plain_words(string answer, string why)
    {
        var f = new Fake { Answer = answer }; var acts = f.Acts();
        acts.Update(Desk());
        var chrome = Key(acts, "chrome.exe");
        var no = await acts.ActAsync(A(chrome, "force", confirmed: true));
        Assert.Equal((false, "Not closed: " + why), (no["ok"]!.GetValue<bool>(), no["reason"]!.GetValue<string>()));
        Assert.Equal(("failed", why), (acts.StateOf(chrome)!.State, acts.StateOf(chrome)!.Why));
    }

    [Theory]   // it used to read "Memory trimmed: 0 MB -> 0 MB", as if it had worked
    [InlineData("""{"trimmed":0,"before":0,"after":0,"rows":[],"refused":[{"pid":1,"why":"access denied: it runs as administrator or another user"}]}""",
        "Not trimmed: Windows did not allow it: it runs as administrator or as another user, or is protected")]
    [InlineData("""{"trimmed":0,"before":900,"after":900,"rows":[{"pid":1,"before":900,"after":900,"ok":false,"why":"EmptyWorkingSet failed (error 87)"}],"refused":[]}""",
        "Not trimmed: Windows did not take its memory back")]
    public async Task A_trim_that_reached_nothing_is_a_no_and_never_0_MB(string answer, string why)
    {
        var f = new Fake { Answer = answer }; var acts = f.Acts();
        acts.Update(Desk());
        var chrome = Key(acts, "chrome.exe");
        var no = await acts.ActAsync(A(chrome, "trim"));
        Assert.Equal((false, why), (no["ok"]!.GetValue<bool>(), no["reason"]!.GetValue<string>()));
        Assert.Equal(("failed", why), (acts.StateOf(chrome)!.State, acts.StateOf(chrome)!.Why));
    }

    [Fact]
    public async Task A_trim_that_reached_some_says_how_many_it_left_alone()
    {
        var f = new Fake { Answer = """{"trimmed":1,"before":900,"after":300,"rows":[{"pid":1,"before":900,"after":300,"ok":true}],"refused":[{"pid":2,"why":"refused: a Windows or Mantle process"}]}""" };
        var acts = f.Acts();
        acts.Update(Desk());
        var chrome = Key(acts, "chrome.exe");
        Assert.True((await acts.ActAsync(A(chrome, "trim")))["ok"]!.GetValue<bool>());
        Assert.Equal(("trimmed", "1 of its processes were left alone (a Windows or Mantle process)"), (acts.StateOf(chrome)!.State, acts.StateOf(chrome)!.Why));
    }
}
