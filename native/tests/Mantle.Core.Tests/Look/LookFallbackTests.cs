using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Features.OnTop;
using Mantle.Core.Look;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// main.js lookFallbackSaid: the shared look cannot be used, so Mantle shows its own and says so once, with the reason.
public class LookFallbackTests
{
    static LookStatus S(string state, string? reason = null, string? recovered = null) => new(state, reason, null, null, null, Array.Empty<LookSkip>(), recovered);

    [Fact]
    public void Each_bad_state_is_said_once_until_the_look_is_fine_again()
    {
        var shown = new List<LookToast>(); var log = new List<string>();
        var f = new LookFallback(() => true, shown.Add, log.Add);
        f.Status(S("missing", "not started")); f.Status(S("off")); f.Status(S("ok"));
        Assert.Empty(shown);
        f.Status(S("error", "busy, trying again in 1 s")); f.Status(S("error", "busy, trying again in 5 s"));
        Assert.Equal(new[] { ("Look sync cannot reach the shared look", "busy, trying again in 1 s") }, shown.Select(t => (t.Text, t.Reason)));
        f.Status(S("newer", "a newer version wrote it"));
        f.Status(S("ok"));
        f.Status(S("error"));
        Assert.Equal(new[] { "Look sync cannot reach the shared look", "Look sync is read-only", "Look sync cannot reach the shared look" }, shown.Select(t => t.Text));
        Assert.Equal("the shared look cannot be used, and no reason was given", shown[^1].Reason);
        Assert.Equal("look sync: the shared look is error; a pop-up says why", log[0]);   // the state only, never the reason
        Assert.Equal(3, log.Count);
    }

    [Fact]
    public void Nothing_is_said_with_sync_off()
    {
        var shown = new List<LookToast>();
        new LookFallback(() => false, shown.Add, _ => { }).Status(S("corrupt", "damaged"));
        Assert.Empty(shown);
    }

    [Fact]
    public void A_reset_is_kept_for_a_pop_up_that_starts_later_and_dropped_once_drawn()
    {
        var q = new ToastQueue(() => null, _ => { }, null, _ => { });
        var f = new LookFallback(() => true, t => q.Say(t), _ => { });
        f.Status(S("corrupt", "damaged; moved aside")); f.Status(S("ok", null, "corrupt"));
        Assert.Equal("The shared look was reset", q.Owed?.Text);
        q.Owed!.Seen = true;
        Assert.Null(q.Owed);
        f.Status(S("error", "busy"));
        Assert.Equal("busy", q.Owed?.Reason);
        f.Status(S("ok"));
        Assert.Null(q.Owed);   // it works again: nothing is owed
    }

    [Fact]
    public void A_reason_never_shows_a_folder()
    {
        var shown = new List<LookToast>();
        new LookFallback(() => true, shown.Add, _ => { }).Status(S("error", @"Access to the path 'C:\Users\sample\AppData\Roaming\look-sync\look.json' is denied."));
        Assert.DoesNotContain("sample", shown.Single().Reason);
        Assert.Contains("denied", shown.Single().Reason);
    }

    [Fact]
    public void The_pop_up_draws_it_as_a_warning_long_enough_to_read()
    {
        var s = OnTopToast.Look("Look sync is read-only", "a newer Helm wrote it", LookFallback.HoldMs);
        Assert.Equal(("warn", 9000, false, "a newer Helm wrote it"), (s.Tone, s.HoldMs, s.LineIsHint, s.Line));
        Assert.NotEqual("pinned", s.Did);
    }

    [Theory]
    [InlineData("{\"schema\":1, half", "The shared look was reset")]
    [InlineData("{\"schema\":2,\"look\":{}}", "Look sync is read-only")]
    public async Task A_real_bad_file_reaches_the_pop_ups_event_even_when_it_listens_late(string text, string says)
    {
        using var dir = new TestDir("fallback");
        var log = new ListLog();
        using var loop = new Mantle.Core.Lifecycle.HostLoop();
        using var stores = new Stores(dir.Path, new SafeFile(WriteGate.Scratch(dir.Path)), log);
        Directory.CreateDirectory(dir.File("look-sync"));
        File.WriteAllText(Path.Combine(dir.File("look-sync"), "look.json"), text);
        var events = new EventHub(log.Line);
        var got = new TaskCompletionSource<LookToast>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var shell = new LookShell(new LookShellOptions {
            Stores = stores, Files = new SafeFile(WriteGate.Scratch(dir.Path)), LookDir = dir.File("look-sync"), WindowsMode = () => new WindowsMode("light", null),
            Post = loop.Post, Events = events, Log = log, Tune = o => o with { DebounceMs = 30, RetryDelays = new[] { 5, 10, 20 }, CorruptRetryMs = 60 },
        }).Start();
        for (int i = 0; i < 300 && !log.All.Contains("a pop-up says why"); i++) await Task.Delay(10);
        loop.Post(() => events.Subscribe<LookToast?>(LookShell.ToastEvent, t => { if (t != null) got.TrySetResult(t); }));
        Assert.Same(got.Task, await Task.WhenAny(got.Task, Task.Delay(5000)));
        var toast = await got.Task;
        Assert.Equal(says, toast.Text);
        Assert.NotEqual("", toast.Reason);
    }
}
