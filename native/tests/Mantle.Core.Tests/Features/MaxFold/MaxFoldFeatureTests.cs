using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.MaxFold;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.MaxFold;

// lib/features/maxfold.test.js featureChecks, on the feature host's test rig with a made-up sidecar.
public class MaxFoldFeatureTests
{
    const string Why = "Windows would not let Mantle watch windows (0x5)", Secret = "Quarterly sums - Sheets";

    static void T(Func<Rig, Task> body, bool test = true) => HostLoop.Run(async (_, time) => await body(new Rig(time, test)));

    static async Task Settle(Rig r) { for (int i = 0; i < 12; i++) { await Task.Yield(); r.Time.AdvanceMs(1); } }

    static async Task Start(Rig r, Func<JsonElement, PlatformReply>? config = null, string? unfold = null, string? theme = null)
    {
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        r.Platform.Handle("maxfold.config", config ?? (a => Ok($"{{\"armed\":{On(a)},\"hooked\":{On(a)},\"why\":null,\"winAnim\":true,\"reduced\":false,\"passive\":true}}")));
        r.Platform.Answer("maxfold.state", "{\"armed\":true,\"plays\":3}");
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(MaxFoldFeature).GetCustomAttribute<FeatureAttribute>()!, () => new MaxFoldFeature(new HostClock(r.Time), unfold, theme)) });
        await r.Host.Installed;
        await Settle(r);
    }

    static string On(JsonElement a) => a.GetProperty("on").GetBoolean() ? "true" : "false";
    static PlatformReply Ok(string json) => PlatformReply.Success(JsonDocument.Parse(json).RootElement.Clone());
    static List<string> Configs(Rig r) => r.Platform.Calls.Where(c => c.Verb == "maxfold.config").Select(c => c.ArgsJson).ToList();
    static bool IsOn(string json) => json.Contains("\"on\":true");
    static List<string> Lines(Rig r, string part) => r.Lines.Where(l => l.Contains(part, StringComparison.Ordinal)).ToList();
    static void Skip(Rig r, string reason, string action = "maximize") =>
        r.Platform.Raise("maxfold", $"{{\"ev\":\"maxfold\",\"kind\":\"skip\",\"action\":\"{action}\",\"reason\":\"{reason}\",\"title\":\"{Secret}\",\"exe\":\"SHEETS.EXE\",\"path\":\"C:\\\\hidden\\\\pay.xlsx\"}}");

    [Fact]
    public void It_is_on_by_default_rests_for_games_and_asks_for_no_key()
    {
        var a = typeof(MaxFoldFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("maxfold", "Unfold when windows maximize", true, true), (a.Name, a.Label, a.DefaultOn, a.Rest));
        Assert.Empty(a.Chords);
        Assert.Empty(a.Observe);
    }

    [Fact]
    public void One_config_goes_at_install_invisible_in_a_test_run_and_no_fallback_is_said() => T(async r =>
    {
        await Start(r);
        string c = Assert.Single(Configs(r));
        Assert.Contains("\"on\":true,\"ms\":240,", c);
        Assert.Contains("\"strips\":24", c);
        Assert.Contains("\"invisible\":true", c);
        Assert.True(r.Hub.Piece("maxfold").Ok);
        Assert.Empty(Lines(r, "fallback"));
        Assert.True(r.Logged("config on (sidecar ready): armed=true hooked=true winAnim=true reduced=false passive=true"));
    });

    [Fact]
    public void A_live_run_never_asks_for_an_invisible_overlay() => T(async r =>
    {
        await Start(r);
        string c = Assert.Single(Configs(r));
        Assert.True(IsOn(c));
        Assert.DoesNotContain("invisible", c);
    }, test: false);

    [Fact]
    public void The_switch_and_a_sidecar_restart_send_it_again() => T(async r =>
    {
        await Start(r);
        r.Host.SetEnabled("maxfold", false, "unit");
        await Settle(r);
        Assert.Equal("{\"on\":false}", Configs(r)[1]);
        Assert.True(r.Hub.Piece("maxfold").Ok);   // off and not armed is the point
        r.Host.SetEnabled("maxfold", true, "unit");
        await Settle(r);
        Assert.Equal(3, Configs(r).Count);
        Assert.True(IsOn(Configs(r)[2]));
        r.Platform.Start();   // ready again
        await Settle(r);
        Assert.Equal(4, Configs(r).Count);
        Assert.True(IsOn(Configs(r)[3]));
    });

    [Fact]
    public void A_skip_is_said_once_a_minute_for_each_reason_with_the_held_count() => T(async r =>
    {
        await Start(r);
        for (int i = 0; i < 5; i++) Skip(r, "too small to animate");
        Assert.EndsWith("skip: maximize, too small to animate", Assert.Single(Lines(r, "skip:")));
        Skip(r, "a tool window", "restore");
        Assert.EndsWith("skip: restore, a tool window", Lines(r, "skip:")[1]);
        r.Time.AdvanceMs(61_000);
        Skip(r, "too small to animate");
        Assert.EndsWith("too small to animate (and 4 more since the last line)", Lines(r, "skip:")[2]);
        Skip(r, Secret + " is too small");   // free text could carry a name
        Assert.EndsWith("skip: maximize, another reason", Lines(r, "skip:")[3]);
        Skip(r, "Windows would not let Mantle draw the window (0x80070005)");
        Assert.True(r.Logged("draw the window (0x80070005)"));
        Skip(r, "the window is invisible");
        Assert.EndsWith("skip: maximize, the window is invisible", Lines(r, "skip:")[5]);
    });

    [Fact]
    public void Plays_are_counted_and_a_finished_one_is_one_line_of_numbers_never_a_name() => T(async r =>
    {
        await Start(r);
        Skip(r, "a tool window");
        r.Platform.Raise("maxfold", $"{{\"kind\":\"play\",\"action\":\"maximize\",\"title\":\"{Secret}\"}}");
        r.Platform.Raise("maxfold", $"{{\"kind\":\"done\",\"action\":\"maximize\",\"firstFrameMs\":2.14,\"frames\":15,\"gapMedMs\":16.7,\"gapMaxMs\":17.93,\"missedDelta\":0,\"totalMs\":300,\"endedSharp\":true,\"cancelled\":false,\"title\":\"{Secret}\"}}");
        r.Platform.Raise("maxfold", $"{{\"kind\":\"done\",\"action\":\"{Secret}\",\"firstFrameMs\":\"x\",\"cancelled\":true}}");
        r.Platform.Raise("maxfold", $"{{\"kind\":\"restored-stale\",\"title\":\"{Secret}\",\"hwnd\":1234}}");
        var done = Lines(r, "done:");
        Assert.EndsWith("done: maximize, first frame 2.1 ms, 15 frames, worst gap 17.9 ms, missed 0", done[0]);
        Assert.EndsWith("done: a change, first frame ? ms, ? frames, worst gap ? ms, missed ?, cancelled", done[1]);
        Assert.True(r.Logged(MaxFoldWords.PutBack));

        var s = (await r.Bus.CallAsync("maxfold.state")).Result;
        Assert.True(s.GetProperty("ok").GetBoolean());
        Assert.Equal(3, s.GetProperty("sidecar").GetProperty("plays").GetInt32());
        Assert.Equal((240, 41), (s.GetProperty("tokens").GetProperty("ms").GetInt32(), s.GetProperty("tokens").GetProperty("curvePoints").GetInt32()));
        Assert.Equal("{\"plays\":1,\"done\":2,\"cancelled\":1,\"skips\":{\"a tool window\":1},\"restoredStale\":1}", s.GetProperty("counts").GetRawText());
        Assert.DoesNotContain("Quarterly", s.GetRawText());
        foreach (string word in new[] { "Quarterly", "SHEETS", "hidden", "pay.xlsx" }) Assert.False(r.Logged(word), word);
    });

    [Fact]
    public void A_rest_and_a_stop_switch_it_off_and_a_wake_on_again() => T(async r =>
    {
        await Start(r);
        await r.Host.RestAllAsync("a game runs");
        Assert.Equal("{\"on\":false}", Configs(r)[1]);
        await r.Host.WakeAllAsync("the game closed");
        await Settle(r);
        Assert.True(IsOn(Configs(r)[^1]));
        int n = Configs(r).Count;
        await r.Host.StopAllAsync("unit quit");
        Assert.Equal(n + 1, Configs(r).Count);
        Assert.Equal("{\"on\":false}", Configs(r)[^1]);
        r.Platform.Start();
        await Settle(r);
        Assert.Equal(n + 1, Configs(r).Count);   // a restart after the stop sends nothing
    });

    [Fact]
    public void An_older_sidecar_is_said_as_such() => T(async r =>
    {
        await Start(r, _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: maxfold.config"));
        Assert.Equal((false, MaxFoldWords.Old), (r.Hub.Piece("maxfold").Ok, r.Hub.Piece("maxfold").Reason));
        r.Platform.Handle("maxfold.state", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: maxfold.state"));
        var s = (await r.Bus.CallAsync("maxfold.state")).Result;
        Assert.Equal((false, MaxFoldWords.Old), (s.GetProperty("ok").GetBoolean(), s.GetProperty("reason").GetString()));
    });

    [Fact]
    public void Not_armed_is_a_fault_with_the_sidecars_reason_only_while_it_should_be_on() => T(async r =>
    {
        await Start(r, a => Ok($"{{\"armed\":false,\"hooked\":false,\"why\":\"{(On(a) == "true" ? Why : "switched off")}\",\"winAnim\":true,\"reduced\":false,\"passive\":true}}"));
        Assert.Equal((false, Why), (r.Hub.Piece("maxfold").Ok, r.Hub.Piece("maxfold").Reason));
        r.Host.SetEnabled("maxfold", false, "unit");
        await Settle(r);
        Assert.True(r.Hub.Piece("maxfold").Ok);
    });

    [Fact]
    public void A_config_with_no_answer_is_a_fault_in_words_logged_once() => T(async r =>
    {
        await Start(r, _ => PlatformReply.Fail(PlatformOutcome.Failed, "no answer in 4000 ms"));
        Assert.False(r.Hub.Piece("maxfold").Ok);
        Assert.Contains("did not take the settings", r.Hub.Piece("maxfold").Reason);
        r.Platform.Start();
        await Settle(r);
        Assert.Equal(2, Configs(r).Count);
        Assert.Single(Lines(r, "failed: no answer"));
    });

    [Fact]
    public void Missing_tokens_are_said_once_and_the_defaults_still_run() => T(async r =>
    {
        MaxFoldFeature.ResetSaid();
        await Start(r, unfold: "", theme: "");
        Assert.Equal(4, Lines(r, "fallback:").Count);
        Assert.Contains("\"ms\":240", Configs(r)[0]);
        Assert.Contains("\"b\":232", Configs(r)[0]);
        await r.Host.RestAllAsync("a game runs");
        await r.Host.WakeAllAsync("the game closed");
        await Settle(r);
        Assert.Equal(4, Lines(r, "fallback:").Count);
    });

    [Theory]
    [InlineData("a tool window", "a tool window")]
    [InlineData("Notes", "another reason")]
    [InlineData(null, "another reason")]
    public void Only_a_known_phrase_is_kept(string? said, string want) => Assert.Equal(want, MaxFoldWords.CleanReason(said));
}
