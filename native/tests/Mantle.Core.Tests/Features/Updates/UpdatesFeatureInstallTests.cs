using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Updates;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Updates;

// The [Feature("updates")] service on a copy that can install its updates (UpdatePretend.cs): what it does by itself, what it
// remembers, and what it says at the next start.
public class UpdatesFeatureInstallTests
{
    const string Tag = "v2.0.0", Id = "0123456789abcdef", Later = "Mantle was not updated: the last update is still being finished; try again in a few minutes";
    static readonly TimeSpan First = TimeSpan.FromMinutes(2), Minute = TimeSpan.FromMinutes(1), Day = TimeSpan.FromDays(1);

    static UpdateAnswer Out(string tag = Tag) => new(200, UpdateCheckTests.Release(tag, size: 5000, digest: "sha256:" + new string('a', 64)));

    sealed class Web : IUpdateWeb
    {
        public int Asks;
        public UpdateAnswer Says = Out();
        public Task<UpdateAnswer> GetAsync(Uri address, IReadOnlyDictionary<string, string> headers, TimeSpan limit, CancellationToken stop) { Asks++; return Task.FromResult(Says); }
    }

    /// One start of Mantle. Next() is the start after it: the same settings, update folder and clock.
    sealed class Run(ManualTime time, string version = "1.0.0")
    {
        public readonly Rig R = new(time, false);
        public readonly PretendPc Pc = new();
        public readonly Web Web = new();
        public readonly OwnBanners Own = new();
        public readonly List<string> Log = new();

        public MemoryStore Kept => R.Stores.Get("features\\updates.json");
        public OwnBanner? Card => Own.List().SingleOrDefault();
        public int Said(string part) => Log.Count(l => l.Contains(part, StringComparison.Ordinal));

        public async Task<Run> Start()
        {
            var h = new UpdatesFeature.Host(HostClock.Inline(time), Web, Own, _ => Task.FromResult<string?>(null), null, Log.Add, null, version,
                Path.Combine(Path.GetTempPath(), "mantle-no-such-folder"), Pc.Parts);
            R.Platform.Start();
            R.Platform.Answer("hotkey", "{\"ok\":true}");
            R.Platform.Handle("toasts.quiet", _ => PlatformReply.Success(FeatureOptions.Parse("{\"quns\":5}")));
            R.Host.Load(new[] { FeatureDescriptor.Of(typeof(UpdatesFeature).GetCustomAttribute<FeatureAttribute>()!, () => new UpdatesFeature(h)) });
            await R.Host.Installed;
            await Settle();
            return this;
        }

        public async Task<Run> Next(string v = "1.0.0", Action<Run>? before = null)
        {
            await R.Host.StopAllAsync("a test");
            var n = new Run(time, v);
            n.R.Stores.All["features\\updates.json"] = Kept;
            foreach (var (name, text) in Pc.Folder.Files) n.Pc.Folder.Files[name] = text;
            n.Pc.Folder.Setup = Pc.Folder.Setup;
            before?.Invoke(n);
            return await n.Start();
        }

        /// An update to 2.0.0 was begun this long ago.
        public void Begun(TimeSpan ago, string? result = null, string id = Id)
        {
            Pc.Folder.Files[UpdateFolder.Pending] = new UpdatePending(id, "1.0.0", "2.0.0", Tag, (time.GetUtcNow() - ago).ToUnixTimeMilliseconds()).ToText();
            if (result is not null) Pc.Folder.Files[UpdateFolder.ResultOf(id)] = result;
        }

        public async Task Pass(TimeSpan t) { time.Advance(t); await Settle(); }
        public async Task Settle() { for (int i = 0; i < 40; i++) await Task.Yield(); }
        public Task<CommandResult> Call(string verb, JsonObject? args = null) => R.Bus.CallAsync("updates." + verb, args).AsTask();
        public Task<CommandResult> Auto(bool on) => Call("auto", new JsonObject { ["on"] = on });
        public async Task<JsonElement> Install() => (await Call("state")).Result.GetProperty("install");
        public async Task<bool> Is(string key) => (await Install()).GetProperty(key).GetBoolean();
        public async Task<string?> Word(string key) => (await Install()).GetProperty(key).GetString();
        /// It may be fetched, not started.
        public void Busy() => Pc.Moment = UpdateMomentTests.Quiet with { Camera = true };
    }

    static void T(Func<Run, Task> body) => HostLoop.Run(async (_, time) => await body(new Run(time)));

    // ---- the faults found by reading

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Off_for_days_and_on_again_the_three_days_of_waiting_begin_anew(bool bySwitch) => T(async s =>
    {
        s.Busy();
        await s.Start();
        await s.Pass(First);
        Assert.Equal(("ready", false), (await s.Word("step"), await s.Is("waited")));
        async Task Turn(bool on) { if (bySwitch) await s.Auto(on); else s.R.Host.SetEnabled("updates", on, "a test"); await s.Settle(); }
        await Turn(false);
        await s.Pass(5 * Day);
        await Turn(true);
        await s.Pass(Minute);
        Assert.Equal(("ready", false), (await s.Word("step"), await s.Is("waited")));
        await s.Pass(3 * Day);
        Assert.True(await s.Is("waited"));
    });

    [Fact]
    public void A_copy_that_cannot_say_it_is_up_settles_after_ten_minutes_and_clears_nothing() => T(async s =>
    {
        var n = await s.Next("2.0.0", n => { n.Begun(Minute); n.Pc.Up.SetException(new InvalidOperationException(@"X:\secret")); });
        Assert.Equal(Later, (await n.Call("update")).Error);
        await n.Pass(11 * Minute);
        Assert.False(await n.Is("finishing"));
        Assert.Equal((true, false), (n.Pc.Folder.Pending is not null, n.Pc.Steps.Contains("clear")));
        Assert.Single(n.R.Lines, l => l.Contains("could not be found out", StringComparison.Ordinal));
        Assert.DoesNotContain(n.R.Lines, l => l.Contains("secret", StringComparison.Ordinal));
        n = await n.Next("2.0.0", x => x.Pc.Up.SetResult());   // the next start gets there
        await n.Pass(Minute);
        Assert.Equal((1, 0), (n.Said("Mantle was updated from 1.0.0 to 2.0.0"), n.Pc.Folder.Files.Count));
    });

    [Fact]
    public void A_copy_that_never_comes_up_settles_too() => T(async s =>
    {
        var n = await s.Next("2.0.0", n => n.Begun(Minute));
        await n.Pass(9 * Minute);
        Assert.True(await n.Is("finishing"));
        await n.Pass(2 * Minute);
        Assert.Equal((false, false, 1), (await n.Is("finishing"), n.Pc.Steps.Contains("clear"), n.Said("never got to say that it is up")));
    });

    [Theory]
    [InlineData("rolled-back", "rolled-back", true, 1)]
    [InlineData("refused: a file is in use", "refused", false, 1)]
    public void What_the_installer_says_after_the_five_minutes_is_still_reported_and_counts_as_one_try(string result, string kind, bool never, int stops) => T(async s =>
    {
        await s.Start();
        await s.Pass(First);
        await s.Pass(Minute);
        Assert.Single(s.Pc.Started);
        await s.Pass(5 * Minute);
        Assert.Equal("the installer was started, but it did not close Mantle", await s.Word("reason"));
        s.Pc.Folder.Files[UpdateFolder.ResultOf(s.Pc.Folder.Pending!.Id)] = result;
        var n = await s.Next();
        Assert.Equal(kind, (await n.Install()).GetProperty("after").GetProperty("kind").GetString());
        n.Kept.TryGet("failed", out var f);
        Assert.Equal((never, stops), (f[0].GetProperty("never").GetBoolean(), f[0].GetProperty("stops").GetInt32()));
        n = await n.Next();
        Assert.Equal(JsonValueKind.Null, (await n.Install()).GetProperty("after").ValueKind);   // once
    });

    [Fact]
    public void An_outcome_whose_saving_failed_is_saved_with_the_next_look_and_said_once() => T(async s =>
    {
        var n = await s.Next("1.0.0", n => { n.Begun(Minute, "rolled-back"); n.Kept.FailWrites = "the disk is full"; });
        Assert.Equal((1, false), (n.Said("so 1.0.0 was put back (update"), n.Pc.Steps.Contains("clear")));
        n.Kept.FailWrites = null;
        await n.Pass(First);
        n = await n.Next();
        Assert.Equal((0, 0), (n.Said("was put back (update"), n.Pc.Folder.Files.Count));
        await n.Pass(First);
        Assert.Equal((0, "it did not start, so 1.0.0 was put back"), (n.Pc.Download.Asked.Count, await n.Word("byHand")));
        Assert.NotNull(n.Card);
    });
}
