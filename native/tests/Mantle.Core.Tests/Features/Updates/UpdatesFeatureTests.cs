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

// The [Feature("updates")] service on the feature host's test rig: a manual clock, a pretend GitHub, settings in memory.
public class UpdatesFeatureTests
{
    static readonly UpdateAnswer Newer = new(200, UpdateCheckTests.Release(), "\"e1\""), Same = new(200, UpdateCheckTests.Release("v1.0.0"));

    /// A pretend GitHub that says the next answer (the last one stays), or holds it until it is let go.
    sealed class Web : IUpdateWeb
    {
        public readonly List<IReadOnlyDictionary<string, string>> Asks = new();
        public readonly List<Uri> Addresses = new();
        public UpdateAnswer Says = Same;
        public TaskCompletionSource? Hold;
        public async Task<UpdateAnswer> GetAsync(Uri address, IReadOnlyDictionary<string, string> headers, TimeSpan limit, CancellationToken stop)
        {
            Asks.Add(headers);
            Addresses.Add(address);
            if (Hold is { } h) await h.Task.WaitAsync(stop);
            return Says;
        }
    }

    sealed class Set(Rig r)
    {
        public readonly Rig R = r;
        public readonly Web Web = new();
        public readonly OwnBanners Own = new();
        public readonly List<string?> Tray = new();
        public readonly List<string> Steps = new(), Opened = new();
        public string? File, Folder;
        public bool Banners = true;

        public MemoryStore Kept => R.Stores.Get("features\\updates.json");
        public OwnBanner? Card => Own.List().SingleOrDefault();
        public string? Row => Tray.Count == 0 ? null : Tray[^1];
        public int Asks => Web.Asks.Count;

        public async Task Up()
        {
            var a = typeof(UpdatesFeature).GetCustomAttribute<FeatureAttribute>()!;
            var h = new UpdatesFeature.Host(HostClock.Inline(R.Time), Web, Banners ? Own : null, u => { Opened.Add(u); return Task.FromResult<string?>(null); },
                Tray.Add, Steps.Add, File, "1.0.0", Folder ?? Path.Combine(Path.GetTempPath(), "mantle-no-such-folder"));
            R.Platform.Start();
            R.Platform.Answer("hotkey", "{\"ok\":true}");
            R.Platform.Handle("toasts.quiet", _ => PlatformReply.Success(FeatureOptions.Parse($"{{\"quns\":{Quns}}}")));
            R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new UpdatesFeature(h)) });
            await R.Host.Installed;
        }

        public int Quns = 5;

        /// Time goes by, then whatever it started gets to finish.
        public async Task Pass(TimeSpan t) { R.Time.AdvanceMs((long)t.TotalMilliseconds); await Settle(); }
        public async Task Settle() { for (int i = 0; i < 40; i++) await Task.Yield(); }
        public Task<CommandResult> Call(string verb) => R.Bus.CallAsync("updates." + verb, new JsonObject()).AsTask();
        public async Task<JsonElement> State() => (await Call("state")).Result;
        public async Task<string> Reason() => (await State()).GetProperty("view").GetProperty("reason").GetString()!;
    }

    static readonly TimeSpan First = TimeSpan.FromMinutes(2), Every = TimeSpan.FromHours(6), Half = TimeSpan.FromMinutes(30), Second = TimeSpan.FromSeconds(1);

    static void T(Func<Set, Task> body, bool test = false) => HostLoop.Run(async (_, time) => await body(new Set(new Rig(time, test))));

    [Fact]
    public void It_is_on_by_default_and_looks_two_minutes_after_start_then_every_six_hours() => T(async s =>
    {
        var a = typeof(UpdatesFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("updates", "Check for Mantle updates", true), (a.Name, a.Label, a.DefaultOn));
        await s.Up();
        Assert.Equal("Mantle has not checked for updates yet", await s.Reason());
        await s.Pass(First - Second);
        Assert.Equal(0, s.Asks);
        await s.Pass(Second);
        Assert.Equal(1, s.Asks);
        Assert.Equal("Mantle is up to date (v1.0.0)", await s.Reason());
        Assert.True(s.R.Hub.Piece("updates").Ok);
        await s.Pass(Every - Second);
        Assert.Equal(1, s.Asks);
        await s.Pass(Second);
        Assert.Equal(2, s.Asks);
        Assert.Null(s.Row);
        Assert.Contains("looked: current: Mantle is up to date (v1.0.0)", s.Steps);
    });

    [Fact]
    public void A_failed_look_is_the_features_health_in_words_and_is_tried_again_in_half_an_hour() => T(async s =>
    {
        s.Web.Says = new(0, Fault: UpdateFault.NotFound);
        await s.Up();
        await s.Pass(First);
        const string why = "Couldn't check for updates: no internet connection (api.github.com could not be found)";
        Assert.Equal((false, why), (s.R.Hub.Piece("updates").Ok, s.R.Hub.Piece("updates").Reason));
        Assert.Equal(why, (await s.Call("check")).Error);
        Assert.Null(s.Card);
        s.Web.Says = Same;
        await s.Pass(Half - Second);
        Assert.Equal(2, s.Asks);
        await s.Pass(Second);
        Assert.Equal(3, s.Asks);
        Assert.True(s.R.Hub.Piece("updates").Ok);
    });

    [Fact]
    public void GitHubs_limit_sets_the_time_of_the_next_look() => T(async s =>
    {
        s.Web.Says = new(429, RetryAfter: "7200");
        await s.Up();
        await s.Pass(First);
        s.Web.Says = Same;
        await s.Pass(TimeSpan.FromHours(2) - Second);
        Assert.Equal(1, s.Asks);
        await s.Pass(Second);
        Assert.Equal(2, s.Asks);
    });

    [Fact]
    public void A_newer_release_is_offered_in_a_banner_and_the_tray_and_kept_for_the_next_look() => T(async s =>
    {
        s.Web.Says = Newer;
        await s.Up();
        await s.Pass(First);
        Assert.Equal(("Mantle v2.0.0 is out", "Update Mantle to v2.0.0…"), (s.Card!.Title, s.Row));
        var st = await s.State();
        Assert.Equal(("available", "v2.0.0", "https://example.com/Mantle-Setup.exe", "offer", "1.0.0"), (st.GetProperty("view").GetProperty("status").GetString(),
            st.GetProperty("view").GetProperty("tag").GetString(), st.GetProperty("view").GetProperty("download").GetString(), st.GetProperty("posted").GetString(), st.GetProperty("version").GetString()));
        s.Web.Says = new(304);
        await s.Pass(Every);
        Assert.Equal("\"e1\"", s.Web.Asks[1]["If-None-Match"]);
        Assert.NotNull(s.Card);
        await s.Own.ActAsync(s.Card!.Id, "download");
        await s.Settle();
        Assert.Equal("https://example.com/Mantle-Setup.exe", Assert.Single(s.Opened));
        Assert.Null(s.Card);
        Assert.Equal("v2.0.0", s.Kept.Snapshot().GetProperty("laterTag").GetString());
        Assert.DoesNotContain(s.Steps.Concat(s.R.Lines), l => l.Contains("example.com", StringComparison.Ordinal));
    });

    [Fact]
    public void Later_holds_until_the_tray_or_a_look_he_asked_for() => T(async s =>
    {
        s.Web.Says = Newer;
        await s.Up();
        await s.Pass(First);
        await s.Own.ActAsync(s.Card!.Id, "later");
        await s.Pass(Every);
        Assert.Null(s.Card);
        Assert.NotNull(s.Row);
        Assert.True((await s.Call("show")).Ok);
        Assert.NotNull(s.Card);
        Assert.Equal(0, s.Kept.Snapshot().GetProperty("laterUntil").GetInt64());
        await s.Own.ActAsync(s.Card!.Id, "later");
        Assert.True((await s.Call("check")).Ok);
        Assert.NotNull(s.Card);
    });

    [Fact]
    public void The_Electron_Mantles_own_settings_are_read_and_its_other_keys_are_left_alone() => T(async s =>
    {
        long until = s.R.Time.GetUtcNow().ToUnixTimeMilliseconds() + 3_600_000;
        s.Kept.Put("cache", JsonNode.Parse("{\"etag\":\"e9\",\"at\":1700000000000,\"release\":{\"tag\":\"v2.0.0\",\"name\":\"n\",\"url\":\"https://example.com/r\",\"publishedAt\":null,\"target\":\"master\",\"setup\":\"https://example.com/s.exe\",\"setupWhy\":null,\"size\":null,\"digest\":null}}"));
        s.Kept.Put("laterTag", "v2.0.0");
        s.Kept.Put("laterUntil", until);
        s.Kept.Put("skipTag", "v1.9.0");
        s.Web.Says = new(304);
        await s.Up();
        Assert.Equal(1_700_000_000_000, (await s.State()).GetProperty("view").GetProperty("checkedAt").GetInt64());
        await s.Pass(First);
        Assert.Equal("e9", s.Web.Asks[0]["If-None-Match"]);
        Assert.Null(s.Card);           // his Later from the other Mantle still counts
        Assert.NotNull(s.Row);
        Assert.Equal("v1.9.0", s.Kept.Snapshot().GetProperty("skipTag").GetString());
    });

    [Fact]
    public void Switched_off_it_stops_and_takes_the_offer_away_and_on_again_it_looks_soon() => T(async s =>
    {
        s.Web.Says = Newer;
        await s.Up();
        await s.Pass(First);
        s.R.Host.SetEnabled("updates", false, "a test");
        Assert.Null(s.Card);
        Assert.Null(s.Row);
        Assert.Equal("Update checks are turned off", (await s.Call("check")).Error);
        await s.Pass(Every + Every);
        Assert.Equal(1, s.Asks);
        s.R.Host.SetEnabled("updates", true, "a test");
        await s.Pass(TimeSpan.FromSeconds(5));
        Assert.Equal(2, s.Asks);
        Assert.NotNull(s.Card);
        s.Web.Hold = new();                                // turned off while a look is under way: its answer counts for nothing
        var asked = s.Call("check");
        await s.Settle();
        s.R.Host.SetEnabled("updates", false, "a test");
        Assert.Equal("Update checks are turned off", (await asked).Error);
        Assert.Null(s.Card);
    });

    [Fact]
    public void The_opt_out_file_and_a_test_run_never_ask_and_are_no_fault()
    {
        T(async s =>
        {
            s.Folder = Directory.CreateTempSubdirectory("mantle-updates-").FullName;
            try
            {
                File.WriteAllText(Path.Combine(s.Folder, UpdatesFeature.OptOut), "");
                await Never(s, UpdatesFeature.OffFolder);
            }
            finally { Directory.Delete(s.Folder, true); }
        });
        T(s => Never(s, UpdatesFeature.OffTest), test: true);

        static async Task Never(Set s, string why)
        {
            await s.Up();
            await s.Pass(Every);
            Assert.Equal(why, (await s.Call("check")).Error);
            Assert.Equal(why, await s.Reason());
            Assert.Equal((0, true), (s.Asks, s.R.Hub.Piece("updates").Ok));
        }
    }

    [Fact]
    public void A_test_run_with_the_hook_asks_only_its_own_pretend_GitHub() => T(async s =>
    {
        string dir = Directory.CreateTempSubdirectory("mantle-updates-").FullName;
        try
        {
            s.File = Path.Combine(dir, "hook.json");
            File.WriteAllText(s.File, "{\"apiBase\":\"http://127.0.0.1:8123\",\"firstMs\":2000,\"everyMs\":9000,\"packaged\":{\"version\":\"2.0.0\"}}");
            s.Web.Says = Newer;
            await s.Up();
            await s.Pass(TimeSpan.FromSeconds(2));
            Assert.Equal("127.0.0.1", Assert.Single(s.Web.Addresses).Host);
            Assert.Equal("Mantle is up to date (v2.0.0)", await s.Reason());
        }
        finally { Directory.Delete(dir, true); }
    }, test: true);

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Nothing_is_asked_while_something_full_screen_is_on(int quns) => T(async s =>
    {
        s.Quns = quns;
        s.Web.Says = Newer;
        await s.Up();
        await s.Pass(First);
        Assert.Equal((0, true), (s.Asks, s.R.Hub.Piece("updates").Ok));
        await s.Pass(Half);
        Assert.Equal(0, s.Asks);
        Assert.True((await s.Call("check")).Ok);           // he asked, so it looks
        Assert.Equal(1, s.Asks);
        s.Quns = 5;
        await s.Pass(Every);
        Assert.Equal(2, s.Asks);
    });

    [Fact]
    public void A_look_a_game_held_back_comes_seconds_after_the_game() => T(async s =>
    {
        await s.Up();
        await s.R.Host.RestAllAsync("a game runs");
        await s.Pass(First);
        Assert.Equal(0, s.Asks);
        await s.R.Host.WakeAllAsync("the game exited");
        await s.Pass(TimeSpan.FromSeconds(5));
        Assert.Equal(1, s.Asks);
    });

    [Fact]
    public void After_sleep_a_due_look_waits_a_minute_and_any_other_keeps_its_time() => T(async s =>
    {
        await s.Up();
        await s.Pass(First - TimeSpan.FromSeconds(3));
        Assert.True((await s.Call("resume")).Ok);          // three seconds were left
        await s.Pass(TimeSpan.FromSeconds(59));
        Assert.Equal(0, s.Asks);
        await s.Pass(Second);
        Assert.Equal(1, s.Asks);
        await s.Pass(TimeSpan.FromHours(5));
        await s.Call("resume");                            // an hour was left
        await s.Pass(TimeSpan.FromMinutes(59));
        Assert.Equal(1, s.Asks);
        await s.Pass(TimeSpan.FromMinutes(1));
        Assert.Equal(2, s.Asks);
    });

    [Fact]
    public void Two_who_ask_at_once_share_one_look() => T(async s =>
    {
        await s.Up();
        s.Web.Hold = new();
        var (a, b) = (s.Call("check"), s.Call("check"));
        await s.Settle();
        Assert.True((await s.State()).GetProperty("checking").GetBoolean());
        s.Web.Hold.SetResult();
        Assert.True((await a).Ok && (await b).Ok);
        Assert.Equal(1, s.Asks);
        Assert.False((await s.State()).GetProperty("checking").GetBoolean());
        Assert.False(((JsonElement)s.R.Events.Published.Last(p => p.Name == UpdatesFeature.StateEvent).Payload!).GetProperty("checking").GetBoolean());
    });

    [Fact]
    public void It_never_replaces_its_own_files_and_says_so_and_without_banners_the_tray_row_stays() => T(async s =>
    {
        s.Banners = false;
        s.Web.Says = Newer;
        await s.Up();
        Assert.Equal("Mantle was not updated: this copy does not install updates by itself. Download Mantle-Setup.exe and run it.", (await s.Call("update")).Error);
        Assert.Equal("Mantle has not checked for updates yet", (await s.Call("show")).Error);
        await s.Pass(First);
        Assert.NotNull(s.Row);
        Assert.Equal("This Mantle cannot show banners", (await s.Call("show")).Error);
        s.Kept.FailWrites = "the disk is full";
        await s.Call("check");
        Assert.True(s.R.Logged("the answer was not kept (the disk is full)"));
        await s.R.Host.StopAllAsync("a test");
        Assert.Null(s.Row);
    });
}
