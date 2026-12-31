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
    sealed class Run(ManualTime time, string version = "1.0.0", bool test = false)
    {
        public readonly Rig R = new(time, test);
        public readonly PretendPc Pc = new();
        public readonly Web Web = new();
        public readonly OwnBanners Own = new();
        public readonly List<string> Log = new();
        public bool Offers;      // a copy that only offers: the app gives no parts
        public string Folder = Path.Combine(Path.GetTempPath(), "mantle-no-such-folder");

        public MemoryStore Kept => R.Stores.Get("features\\updates.json");
        public OwnBanner? Card => Own.List().SingleOrDefault();
        public int Said(string part) => Log.Count(l => l.Contains(part, StringComparison.Ordinal));

        public async Task<Run> Start()
        {
            var h = new UpdatesFeature.Host(HostClock.Inline(time), Web, Own, _ => Task.FromResult<string?>(null), null, Log.Add, null, version,
                Folder, Offers ? null : Pc.Parts);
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
        /// "Update now": why it did not go, or null.
        public async Task<string?> Now() => (await Call("update")).Error;
        public async Task Look() { await Call("check"); await Settle(); }
        public Task<CommandResult> Auto(bool on) => Call("auto", new JsonObject { ["on"] = on });
        public async Task<JsonElement> Install() => (await Call("state")).Result.GetProperty("install");
        public async Task<bool> Is(string key) => (await Install()).GetProperty(key).GetBoolean();
        public async Task<string?> Word(string key) => (await Install()).GetProperty(key).GetString();
        /// It may be fetched, not started.
        public void Busy() => Pc.Moment = UpdateMomentTests.Quiet with { Camera = true };
        /// Not even "Update now" may go on.
        public void Records() => Pc.Moment = UpdateMomentTests.Quiet with { Recording = true };
    }

    static void T(Func<Run, Task> body, bool test = false) => HostLoop.Run(async (_, time) => await body(new Run(time, test: test)));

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

    // ---- "Update now" and the switch

    [Fact]
    public void Update_now_says_each_time_why_it_does_not_go() => T(async s =>
    {
        await s.Start();
        await s.Auto(false);
        Assert.Equal(UpdateView.Idle.Reason, await s.Now());
        s.Web.Says = Out("v1.0.0");
        await s.Look();
        Assert.Equal("Mantle is up to date (v1.0.0)", await s.Now());
        s.Web.Says = new(200, UpdateCheckTests.Release(Tag, size: 5000));
        await s.Look();
        Assert.Matches("^Mantle was not updated: .+, so the download could not be checked$", await s.Now());
        s.Web.Says = Out();
        await s.Look();
        s.Records();
        Assert.Equal("Mantle was not updated: the screen is being recorded, or a clip is being saved", await s.Now());
        Assert.Empty(s.Pc.Download.Asked);
        s.Busy();   // what only the automatic road waits for
        s.Pc.Download.Says = new("the disk is full");
        Assert.Equal("Mantle was not updated: the disk is full", await s.Now());
        s.Pc.Download.Says = new();
        s.Pc.Start = () => Task.FromResult<string?>("Windows did not start it");
        Assert.Equal("Mantle was not updated: Windows did not start it", await s.Now());
        Assert.Null(s.Pc.Folder.Pending);
        s.Pc.Start = () => Task.FromResult<string?>(null);
        Assert.Null(await s.Now());
        Assert.Equal("Mantle was not updated: Mantle v2.0.0 is being installed already", await s.Now());
        await s.Pass(6 * Minute);
        Assert.Equal("Mantle was not updated: the installer Mantle started has not finished yet", await s.Now());
        s.R.Host.SetEnabled("updates", false, "a test");
        Assert.Equal(UpdatesFeature.OffSwitch, await s.Now());
        Assert.Equal(2, s.Pc.Started.Count);
    });

    [Fact]
    public void A_switch_that_was_not_understood_or_not_saved_stays_as_it_was() => T(async s =>
    {
        s.Busy();
        await s.Start();
        await s.Pass(First);
        foreach (var args in new[] { null, new JsonObject(), new JsonObject { ["on"] = "false" }, new JsonObject { ["on"] = 0 }, new JsonObject { ["on"] = null } })
            Assert.Equal("on must be true or false", (await s.Call("auto", args)).Error);
        s.Kept.FailWrites = "the disk is full";
        Assert.Equal("The switch was not saved: the disk is full", (await s.Auto(false)).Error);
        Assert.Equal((true, "ready"), (await s.Is("auto"), await s.Word("step")));
    });

    [Fact]
    public void The_three_days_of_waiting_go_on_after_a_restart() => T(async s =>
    {
        s.Busy();
        await s.Start();
        await s.Pass(First);
        await s.Pass(2 * Day);
        var n = await s.Next(before: x => x.Busy());
        await n.Pass(First);
        Assert.Equal(("ready", false, 0), (await n.Word("step"), await n.Is("waited"), n.Pc.Download.Asked.Count));
        await n.Pass(Day);
        Assert.True(await n.Is("waited"));
    });

    [Fact]
    public void Fetched_for_an_Update_now_the_three_days_begin_when_the_switch_is_turned_on() => T(async s =>
    {
        await s.Start();
        await s.Auto(false);
        await s.Pass(First);
        Assert.NotNull(s.Card);
        s.Pc.Looks = () => { var m = Task.FromResult(s.Pc.Moment); s.Records(); return m; };   // the recording begins during the download
        Assert.NotNull(await s.Now());
        await s.Pass(60 * Minute);
        Assert.Equal(("ready", JsonValueKind.Null), (await s.Word("step"), (await s.Install()).GetProperty("readyAt").ValueKind));
        await s.Auto(true);
        await s.Settle();
        Assert.Null(s.Card);
        await s.Pass(3 * Day - Minute);
        Assert.Equal(("ready", false), (await s.Word("step"), await s.Is("waited")));
        await s.Pass(Minute);
        Assert.Equal((true, 1), (await s.Is("waited"), s.Pc.Download.Asked.Count));
    });

    // ---- giving up

    [Theory]
    [InlineData(true, "the download failed three times in a row; the last time: it broke")]
    [InlineData(false, "three tries did not get it installed; the last time: it broke")]
    public void After_three_failures_the_offer_comes_back_with_the_reason_and_a_newer_version_starts_fresh(bool fetch, string why) => T(async s =>
    {
        void Breaks(Run x) { if (fetch) x.Pc.Download.Says = new("it broke"); else x.Pc.Start = () => Task.FromResult<string?>("it broke"); }
        int Tries(Run x) => fetch ? x.Pc.Download.Asked.Count : x.Pc.Started.Count;
        async Task Try(Run x) { await x.Look(); await x.Pass(Minute); }
        Breaks(s);
        await s.Start();
        await Try(s);
        await Try(s);
        Assert.Equal((2, null, null), (Tries(s), s.Card, await s.Word("byHand")));
        var n = await s.Next(before: Breaks);   // the count is kept
        await Try(n);
        Assert.Equal((1, why, 1), (Tries(n), await n.Word("byHand"), n.Said("v2.0.0 is not installed by itself any more: " + why)));
        Assert.Contains($"Mantle did not install it by itself: {why}. Download Mantle-Setup.exe", n.Card!.Body);
        await Try(n);
        Assert.Equal(1, Tries(n));
        n.Web.Says = Out("v2.1.0");
        await Try(n);
        Assert.Equal((2, null, null), (Tries(n), n.Card, await n.Word("byHand")));
    });

    // ---- the start after an update

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_new_copy_says_it_is_up_only_when_it_is_and_then_clears_up(bool inUse) => T(async s =>
    {
        var n = await s.Next("2.0.0", x => { x.Begun(Minute); x.Pc.Folder.InUse = inUse; });
        await n.Pass(Minute);
        Assert.False(n.Pc.Folder.Files.ContainsKey(UpdateFolder.UpOf(Id)));
        n.Pc.Up.SetResult();
        await n.Settle();
        Assert.True(n.Pc.Folder.Files.ContainsKey(UpdateFolder.UpOf(Id)));
        await n.Pass(Minute);
        Assert.True(await n.Is("finishing"));   // the installer has not said its last word
        n.Pc.Folder.Files[UpdateFolder.ResultOf(Id)] = "ok";
        await n.Pass(Minute);
        Assert.Equal((false, "updated"), (await n.Is("finishing"), (await n.Install()).GetProperty("after").GetProperty("kind").GetString()));
        await n.Pass(Day);
        Assert.Equal((inUse ? 3 : 0, inUse ? 1 : 0, 1), (n.Pc.Folder.Files.Count, n.Said("still in use"), n.Said("Mantle was updated from 1.0.0 to 2.0.0")));
        n = await n.Next("2.0.0");
        Assert.Equal((0, 0), (n.Pc.Folder.Files.Count, n.Said("Mantle was updated")));
        Assert.Equal(JsonValueKind.Null, (await n.Install()).GetProperty("after").ValueKind);
    });

    [Theory]
    [InlineData(9, null, "cut-off", "the update to 2.0.0 was cut off")]
    [InlineData(1, "refused: a file is in use", "refused", "the installer for 2.0.0 stopped before it changed anything: a file is in use")]
    public void The_old_copy_says_what_happened_and_tries_again(int minutes, string? result, string kind, string says) => T(async s =>
    {
        var n = await s.Next(before: x => x.Begun(minutes * Minute, result));
        Assert.Equal(result is null, await n.Is("finishing"));   // the installer may still be at work
        await n.Pass(First);
        Assert.Equal((false, 1), (await n.Is("finishing"), n.Said($"{says} (update {Id})")));
        Assert.Equal(kind, (await n.Install()).GetProperty("after").GetProperty("kind").GetString());
        await n.Look();
        await n.Pass(Minute);
        Assert.Single(n.Pc.Started);
        Assert.NotEqual(Id, n.Pc.Folder.Pending!.Id);
        n.Kept.TryGet("failed", out var f);
        Assert.Equal(1, f[0].GetProperty("stops").GetInt32());
    });

    // ---- what stops it, and what does not

    [Fact]
    public void A_look_that_fails_leaves_a_ready_installer_where_it_is() => T(async s =>
    {
        s.Busy();
        await s.Start();
        await s.Pass(First);
        s.Web.Says = new(500);
        await s.Look();
        Assert.False(s.R.Hub.Piece("updates").Ok);
        Assert.Equal(("ready", false), (await s.Word("step"), s.Pc.Steps.Contains("drop setup")));
        s.Pc.Moment = UpdateMomentTests.Quiet;
        await s.Pass(Minute);
        Assert.Single(s.Pc.Started);
    });

    [Fact]
    public void With_the_checks_turned_off_nothing_is_fetched_or_installed() => T(async s =>
    {
        s.Pc.Download.Slow = true;
        await s.Start();
        await s.Pass(First);
        Assert.Equal("fetching", await s.Word("step"));
        s.R.Host.SetEnabled("updates", false, "a test");
        await s.Pass(5 * Day);
        Assert.Equal((1, 1, 0, "none"), (s.Web.Asks, s.Pc.Download.Asked.Count, s.Pc.Started.Count, await s.Word("step")));
        Assert.Null(s.Pc.Folder.Setup);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_Update_now_goes_on_when_the_checks_are_turned_off_and_leaves_nothing_behind_when_it_is_refused(bool refused) => T(async s =>
    {
        s.Pc.Download.Slow = true;
        await s.Start();
        await s.Pass(First);
        var now = s.Now();
        await s.Settle();
        s.R.Host.SetEnabled("updates", false, "a test");
        await s.Settle();
        if (refused) s.Records();
        s.Pc.Download.Done();
        Assert.Equal(refused ? "Mantle was not updated: the screen is being recorded, or a clip is being saved" : null, await now);
        await s.Pass(Minute);
        Assert.Equal(refused ? (0, "none", null) : (1, "starting", Tag), (s.Pc.Started.Count, await s.Word("step"), await s.Word("tag")));
        Assert.Equal(refused, s.Pc.Folder.Setup is null);
    });

    [Fact]
    public void Turned_on_during_an_Update_now_that_is_then_refused_it_goes_on_by_itself() => T(async s =>
    {
        s.Pc.Download.Slow = true;
        await s.Start();
        await s.Auto(false);
        await s.Pass(First);
        var now = s.Now();
        await s.Settle();
        await s.Auto(true);
        s.Records();
        s.Pc.Download.Done();
        Assert.NotNull(await now);
        s.Pc.Moment = UpdateMomentTests.Quiet;
        await s.Pass(Minute);
        Assert.Single(s.Pc.Started);
    });

    // ---- a copy that only offers

    [Fact]
    public void Without_the_apps_parts_it_offers_as_before() => T(async s =>
    {
        s.Offers = true;
        await s.Start();
        await s.Pass(First);
        Assert.Contains("Download Mantle-Setup.exe and run it.", s.Card!.Body);
        Assert.Equal((false, false, "none", false), (await s.Is("can"), await s.Is("itself"), await s.Word("step"), await s.Is("finishing")));
        Assert.Equal(UpdatesFeature.Refuses, await s.Now());
        Assert.True((await s.Auto(false)).Ok);
        Assert.NotNull(s.Card);
    });

    [Fact]
    public void A_test_run_without_the_hook_never_touches_the_parts() => T(async s =>
    {
        s.Begun(Minute, "rolled-back");
        await s.Start();
        await s.Pass(Day);
        Assert.Equal(UpdatesFeature.Refuses, await s.Now());
        Assert.False(await s.Is("can"));
        Assert.Equal((0, 0, 2), (s.Web.Asks, s.Pc.Steps.Count, s.Pc.Folder.Files.Count));
    }, test: true);

    [Fact]
    public void The_opt_out_file_stops_updates_but_not_the_word_that_the_new_copy_is_up() => T(async s =>
    {
        s.Folder = Directory.CreateTempSubdirectory("mantle-updates-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(s.Folder, UpdatesFeature.OptOut), "");
            var n = await s.Next("2.0.0", x => { x.Folder = s.Folder; x.Begun(Minute); x.Pc.Up.SetResult(); });
            await n.Pass(Minute);
            Assert.True(n.Pc.Folder.Files.ContainsKey(UpdateFolder.UpOf(Id)));
            n.Pc.Folder.Files[UpdateFolder.ResultOf(Id)] = "ok";
            await n.Pass(Day);
            Assert.Equal(UpdatesFeature.OffFolder, await n.Now());
            Assert.Equal((0, 0, 0), (n.Web.Asks, n.Pc.Folder.Files.Count, n.Pc.Started.Count));
        }
        finally { Directory.Delete(s.Folder, true); }
    });
}
