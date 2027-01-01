using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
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

    /// Each release has its own installer: the same size, another sum.
    static UpdateAnswer Out(string tag = Tag) => new(200, UpdateCheckTests.Release(tag, size: 5000, digest: "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tag)))));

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
        public readonly List<string> Log = new(), Opened = new();
        public string? OpenSays, Row;   // why the browser did not open; the tray's row
        public bool Offers;      // a copy that only offers: the app gives no parts
        public string Folder = Path.Combine(Path.GetTempPath(), "mantle-no-such-folder");

        public MemoryStore Kept => R.Stores.Get("features\\updates.json");
        public OwnBanner? Card => Own.List().SingleOrDefault();
        public int Said(string part) => Log.Count(l => l.Contains(part, StringComparison.Ordinal));

        public async Task<Run> Start()
        {
            var h = new UpdatesFeature.Host(HostClock.Inline(time), Web, Own, u => { Opened.Add(u); return Task.FromResult(OpenSays); }, row => Row = row, Log.Add, null, version,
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
        /// What the state says is up, and the card's title and message.
        public async Task<(string? Kind, string? Title, string? Body)> Up() => ((await Call("state")).Result.GetProperty("posted").GetString(), Card?.Title, Card?.Body);
        public async Task<OwnActResult> Press(string action) { var r = await Own.ActAsync(Card!.Id, action); await Settle(); return r; }
        /// Hours of looks, one by one: a clock that jumps over one is a PC that slept.
        public async Task Hours(int h) { for (int i = 0; i < h * 2; i++) await Pass(30 * Minute); }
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

    // ---- the cards

    static readonly (string?, string?, string?) None = (null, null, null);
    const string Title = "Mantle v2.0.0 is out", Row = "Update Mantle to v2.0.0…",
        Now = "Mantle can install it now. It closes and starts again, which takes about a minute.",
        Itself = "Mantle installs it by itself when nobody is using the PC. It closes and starts again, which takes about a minute.",
        Waited = "It has waited 3 days for a moment when nobody uses the PC. It closes Mantle and starts it again, which takes about a minute.";

    [Fact]
    public void With_the_switch_off_a_card_asks_and_its_Later_is_a_day_also_over_a_restart() => T(async s =>
    {
        await s.Start();
        await s.Auto(false);
        await s.Pass(First);
        Assert.Equal((("install", Title, Now), Row), (await s.Up(), s.Row));
        await s.Press("later");
        await s.Hours(12);
        Assert.Equal((None, Row), (await s.Up(), s.Row));
        var n = await s.Next();
        await n.Hours(11);
        Assert.Equal((None, Row), (await n.Up(), n.Row));
        await n.Hours(8);                               // the next look after the day
        Assert.Equal(("install", Title, Now), await n.Up());
        Assert.Equal((0, 0), (s.Pc.Download.Asked.Count, n.Pc.Download.Asked.Count));
    });

    [Fact]
    public void Installing_by_itself_it_says_nothing_for_three_days_and_then_that_it_is_ready() => T(async s =>
    {
        s.Busy();
        await s.Start();
        await s.Pass(First);
        await s.Hours(71);
        Assert.Equal((None, Row, "ready"), (await s.Up(), s.Row, await s.Word("step")));
        await s.Hours(1);
        Assert.Equal(("waited", "Mantle v2.0.0 is ready to install", Waited), await s.Up());
        await s.Press("later");
        await s.Hours(23);
        Assert.Equal(None, await s.Up());
        await s.Hours(7);
        Assert.Equal("waited", (await s.Up()).Kind);
        var n = await s.Next(before: x => x.Busy());    // it has waited since before this start
        Assert.Equal(None, await n.Up());
        await n.Pass(First);
        Assert.Equal(("waited", 0), ((await n.Up()).Kind, n.Pc.Download.Asked.Count));
        Assert.True((await n.Press("update")).Ok);
        Assert.Equal((1, None), (n.Pc.Started.Count, await n.Up()));
    });

    [Fact]
    public void With_Smart_App_Control_on_nothing_is_fetched_or_started_until_it_is_off() => T(async s =>
    {
        s.Pc.Moment = UpdateMomentTests.Quiet with { SmartControl = true };
        await s.Start();
        await s.Pass(First);
        Assert.Equal((None, Row, "none", UpdateMoment.SmartControlOn), (await s.Up(), s.Row, await s.Word("step"), await s.Word("reason")));
        int asks = s.Web.Asks;
        await s.Hours(5);
        Assert.Equal(asks, s.Web.Asks);                 // it does not pass soon, so there is no look each half hour
        Assert.Equal("Mantle was not updated: " + UpdateMoment.SmartControlOn, await s.Now());
        Assert.True((await s.Call("show")).Ok);
        Assert.Equal(("offer", Title), ((await s.Up()).Kind, s.Card!.Title));
        Assert.Contains(UpdateMoment.SmartControlOn + ". Download Mantle-Setup.exe and run it.", s.Card.Body, StringComparison.Ordinal);
        await s.Press("later");
        Assert.Equal((0, 0), (s.Pc.Download.Asked.Count, s.Pc.Started.Count));
        s.Pc.Moment = UpdateMomentTests.Quiet;
        await s.Hours(7);
        Assert.Equal((1, 1), (s.Pc.Download.Asked.Count, s.Pc.Started.Count));
    });

    [Fact]
    public void Smart_App_Control_turned_on_after_the_download_is_the_reason_on_the_card_and_not_a_busy_PC() => T(async s =>
    {
        s.Busy();
        await s.Start();
        await s.Pass(First);
        s.Pc.Moment = UpdateMomentTests.Quiet with { SmartControl = true };
        await s.Hours(71);
        Assert.Equal((None, "ready", UpdateMoment.SmartControlOn), (await s.Up(), await s.Word("step"), await s.Word("reason")));
        await s.Hours(1);
        Assert.Equal(("offer", Title), ((await s.Up()).Kind, s.Card!.Title));
        Assert.Contains(UpdateMoment.SmartControlOn, s.Card.Body, StringComparison.Ordinal);
        Assert.Empty(s.Pc.Started);
    });

    [Fact]
    public void A_newer_release_is_not_called_ready_because_the_one_before_it_waited() => T(async s =>
    {
        s.Busy();
        await s.Start();
        await s.Pass(First);
        await s.Hours(72);
        Assert.Equal("waited", (await s.Up()).Kind);
        s.Web.Says = Out("v2.1.0");
        s.Pc.Download.Slow = true;
        await s.Look();
        Assert.Equal(("fetching", "v2.1.0"), (await s.Word("step"), await s.Word("tag")));
        Assert.Equal((None, "Update Mantle to v2.1.0…"), (await s.Up(), s.Row));
        s.Pc.Download.Done();
        await s.Hours(71);
        Assert.Equal(None, await s.Up());
        await s.Hours(2);
        Assert.Equal(("waited", "Mantle v2.1.0 is ready to install", Waited), await s.Up());
    });

    [Fact]
    public void Update_now_on_a_card_and_in_Settings_is_one_update_and_the_card_stays_through_a_look() => T(async s =>
    {
        s.Pc.Download.Slow = true;
        await s.Start();
        await s.Auto(false);
        await s.Pass(First);
        var press = s.Own.ActAsync(s.Card!.Id, "update");
        Assert.True(press.IsCompletedSuccessfully);     // nothing is downloaded yet
        await s.Settle();
        var fetching = ("fetching", "Mantle v2.0.0 is being downloaded", "Mantle closes when it is done and starts again.");
        Assert.Equal((fetching, "fetching"), (await s.Up(), await s.Word("step")));
        var settings = s.Now();
        Assert.Contains("no \"update\" button", (await s.Press("update")).Reason);
        await s.Look();
        Assert.True((await s.Call("show")).Ok);
        Assert.Equal(fetching, await s.Up());
        s.Pc.Download.Done();
        Assert.Null(await settings);
        Assert.Equal((1, 1, fetching), (s.Pc.Download.Asked.Count, s.Pc.Started.Count, await s.Up()));
        await s.Pass(6 * Minute);                       // the installer closed nothing
        var failed = ("failed", "Mantle was not updated", "The installer was started, but it did not close Mantle.");
        Assert.Equal(failed, await s.Up());
        await s.Look();
        Assert.Equal(failed, await s.Up());
        await s.Press("ok");
        Assert.Equal(None, await s.Up());
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_Update_now_that_fails_says_why_on_the_card_and_it_stays_until_it_is_read(bool auto) => T(async s =>
    {
        s.Pc.Download.Says = new("the disk is full");
        await s.Start();
        await s.Auto(auto);
        await s.Pass(First);
        Assert.Equal(auto ? null : "install", (await s.Up()).Kind);
        Assert.True((await s.Call("show")).Ok);
        Assert.Equal(("install", Title, auto ? Itself : Now), await s.Up());
        await s.Press("update");
        var failed = ("failed", "Mantle was not updated", "The disk is full.");
        Assert.Equal(failed, await s.Up());
        await s.Look();
        await s.Hours(7);
        Assert.Equal((failed, 0), (await s.Up(), s.Pc.Started.Count));
        await s.Press("ok");
        Assert.Equal(None, await s.Up());
        Assert.True((await s.Call("show")).Ok);         // the tray opens the offer again, by hand once Mantle has given up
        Assert.Equal(await s.Word("byHand") is null ? "install" : "offer", (await s.Up()).Kind);
    });

    [Theory]
    [InlineData("ok", "updated", "Mantle was updated to 2.0.0", "")]
    [InlineData("rolled-back", "rolled-back", "Mantle 2.0.0 did not start", "1.0.0 was put back and works as before. Mantle does not try this version by itself again.")]
    [InlineData("broken: a file is in use", "broken", "Mantle 2.0.0 did not start", "1.0.0 could not be put back: a file is in use. To install Mantle by hand:")]
    [InlineData("refused: a file is in use", null, null, null)]
    [InlineData(null, null, null, null)]
    public void What_became_of_an_update_is_on_a_card_once(string? result, string? kind, string? title, string? body) => T(async s =>
    {
        string v = result == "ok" ? "2.0.0" : "1.0.0";
        var n = await s.Next(v, x => { x.Begun(60 * Minute, result); x.Busy(); });
        Assert.Equal((kind, title, body), await n.Up());
        Assert.NotEqual(JsonValueKind.Null, (await n.Install()).GetProperty("after").ValueKind);
        await n.Look();                                 // for the old copy the release is still out
        Assert.Equal((kind, title, body), await n.Up());
        n = await n.Next(v, x => x.Busy());
        Assert.Equal(None, await n.Up());
        await n.Pass(First);
        Assert.Equal(kind is "rolled-back" or "broken" ? "offer" : null, (await n.Up()).Kind);
    });

    [Fact]
    public void Updated_goes_by_itself_and_its_Whats_new_opens_the_page_in_Mantles_repository() => T(async s =>
    {
        // two updates, so two ids: the starts share the settings, and what became of one update is said once
        Action<Run> Ended(string id) => x => { x.Begun(Minute, "ok", id); x.Web.Says = Out(); };
        var n = await s.Next("2.0.0", Ended(Id));
        n.Own.Drew(new[] { n.Card!.Id });
        await n.Pass(TimeSpan.FromSeconds(14));
        Assert.Equal("updated", (await n.Up()).Kind);
        await n.Pass(TimeSpan.FromSeconds(1));
        Assert.Equal((None, null), (await n.Up(), n.Row));
        n = await s.Next("2.0.0", Ended("fedcba9876543210"));
        await n.Press("page");
        Assert.Equal(("https://github.com/atlas-studio-software/mantle/releases/tag/v2.0.0", None), (Assert.Single(n.Opened), await n.Up()));
    });

    [Theory]
    [InlineData("https://example.com/release", "https://example.com/release")]   // the address GitHub gave for the release
    [InlineData("http://example.com/release", "https://github.com/atlas-studio-software/mantle/releases/tag/v2.0.0")]
    [InlineData("file:///X:/release", "https://github.com/atlas-studio-software/mantle/releases/tag/v2.0.0")]
    public void Whats_new_opens_the_releases_page_and_never_one_that_is_not_https(string given, string opened) => T(async s =>
    {
        s.Web.Says = s.Web.Says with { Body = s.Web.Says.Body.Replace("https://example.com/release", given, StringComparison.Ordinal) };
        await s.Start();
        await s.Auto(false);
        await s.Pass(First);
        await s.Press("page");
        Assert.Equal((opened, "install"), (Assert.Single(s.Opened), (await s.Up()).Kind));
        Assert.DoesNotContain(s.Log.Concat(s.R.Lines), l => l.Contains("://", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_copy_that_cannot_install_and_a_version_given_up_on_have_the_download(bool gaveUp) => T(async s =>
    {
        var n = await s.Next(before: x => { x.Offers = !gaveUp; if (gaveUp) x.Begun(Minute, "rolled-back"); x.OpenSays = "no browser answered"; });
        if (gaveUp) await n.Press("ok");
        await n.Pass(First);
        var (kind, title, body) = await n.Up();
        Assert.Equal(("offer", Title, gaveUp), (kind, title, body!.Contains("Mantle did not install it by itself: it did not start, so 1.0.0 was put back. Download", StringComparison.Ordinal)));
        Assert.Equal(new[] { "Download", "Release page", "Later" }, n.Card!.Actions.Select(a => a.Label));
        await n.Press("download");
        Assert.Equal(("link-failed", "Mantle could not open the download for v2.0.0", "No browser answered. Open the link below in a browser yourself."), await n.Up());
        n.OpenSays = null;
        Assert.True((await n.Call("show")).Ok);
        await n.Press("download");
        Assert.Equal((None, Row, 0), (await n.Up(), n.Row, n.Pc.Started.Count));
    });
}
