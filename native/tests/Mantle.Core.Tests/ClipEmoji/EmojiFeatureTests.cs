using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Commands;
using Mantle.Core.Features.Emoji;
using Mantle.Core.Platform;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.ClipEmoji;

// lane r9-clipemoji-2: the [Feature("emoji")] service (lib/features/emoji.js) on the feature host's test rig: a fake
// sidecar, made-up windows, settings in memory (MemoryStores), never a file, the real keyboard or the clipboard.
public class EmojiFeatureTests
{
    const string Pick = "\U0001F600";
    const string Arm = "{\"hwnd\":\"5151\",\"app\":\"notes.exe\",\"elevated\":false,\"selfElevated\":false,\"caret\":{\"x\":10,\"y\":20,\"h\":18}}";

    static void T(Func<Rig, Task> body, bool test = true) => HostLoop.Run(async (_, time) => await body(new Rig(time, test)));

    static FeatureDescriptor D(Rig r) =>
        FeatureDescriptor.Of(typeof(EmojiFeature).GetCustomAttribute<FeatureAttribute>()!, () => new EmojiFeature(new EmojiFeature.Host(new HostClock(r.Time))), EmojiFeature.Options);

    static async Task Settle(Rig r, Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++) { await Task.Yield(); r.Time.AdvanceMs(5); }
    }

    static int Count(Rig r, string verb) => r.Platform.Calls.Count(c => c.Verb == verb);
    static int Sent(Rig r, string ev) => r.Events.Published.Count(p => p.Name == ev);
    static JsonElement LastOf(Rig r, string ev) => (JsonElement)r.Events.Published.Last(p => p.Name == ev).Payload!;
    static bool Piece(Rig r, Func<Mantle.Core.State.FeaturePiece, bool> test) => r.Hub.Current.Features.TryGetValue("emoji", out var p) && test(p);

    static async Task Up(Rig r, string arm = Arm)
    {
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        r.Platform.Answer("emoji.verdict", "{\"ok\":true}");
        r.Platform.Answer("emoji.arm", arm);
        r.Platform.Answer("emoji.watch", "{\"ok\":true}");
        r.Platform.Answer("emoji.windows", "{\"sent\":4}");
        r.Platform.Answer("emoji.type", "{\"dryRun\":true,\"units\":2}");
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        Assert.True((await r.Bus.CallAsync("emoji.ready", new JsonObject { ["panel"] = "7070" })).Ok);
        await Settle(r, () => Piece(r, p => p.Ok));
    }

    static void Chord(Rig r, string c = "Win+.") => r.Platform.Raise("chord", "{\"chord\":\"" + c + "\"}");

    [Fact]
    public void The_feature_is_emoji_on_by_default_rests_for_games_and_claims_Win_period_and_Win_semicolon()
    {
        var a = typeof(EmojiFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal("emoji", a.Name);
        Assert.Equal("Emoji picker (Win+.)", a.Label);
        Assert.True(a.DefaultOn);
        Assert.True(a.Rest);
        Assert.Equal(new[] { "Win+.", "Win+;" }, a.Chords);
        Assert.Empty(a.Observe);
        var o = Assert.Single(EmojiFeature.Options);
        Assert.Equal("closeAfterInsert", o.Key);
        Assert.Equal(FeatureOptionKind.Bool, o.Kind);
        Assert.False((bool)o.Default!);
    }

    // EMO-048
    [Fact]
    public void The_health_says_what_Win_period_does_or_that_the_sidecar_did_not_answer() => T(async r =>
    {
        r.Platform.Start();
        r.Platform.Answer("hotkey", "{\"ok\":true}");
        r.Platform.Handle("emoji.verdict", _ => PlatformReply.Fail(PlatformOutcome.Failed, "it stopped"));
        r.Host.Load(new[] { D(r) });
        await r.Host.Installed;
        await r.Bus.CallAsync("emoji.ready", new JsonObject { ["panel"] = "7070" });
        await Settle(r, () => Piece(r, p => p.Reason == "the sidecar did not answer (it stopped)"));
        Assert.True(Piece(r, p => !p.Ok && p.Reason == "the sidecar did not answer (it stopped)"));
    });

    [Fact]
    public void A_healthy_picker_says_what_Win_period_does() => T(async r =>
    {
        await Up(r);
        Assert.True(Piece(r, p => p.Ok && p.Reason == "Win+. opens the emoji picker"));
    });

    // DEVIATION + health: no panel, not healthy; an old sidecar exe without emoji.* is named
    [Fact]
    public void With_no_panel_or_an_old_sidecar_the_chords_stay_Windows_own() => T(async r =>
    {
        r.Platform.Start();
        r.Host.Load(new[] { D(r) });   // no emoji.verdict: "unknown command"
        await r.Host.Installed;
        await Settle(r, () => Count(r, "emoji.verdict") > 0);
        Assert.True(Piece(r, p => !p.Ok && p.Reason == EmojiFeature.NoPanel));
        await r.Bus.CallAsync("emoji.ready", new JsonObject { ["panel"] = "7070" });
        await Settle(r, () => Piece(r, p => p.Reason == EmojiFeature.TooOld));
        Assert.True(Piece(r, p => !p.Ok && p.Reason == EmojiFeature.TooOld));
    });

    [Fact]
    public void Win_period_opens_inactive_with_the_key_watch_leased_and_renewed_and_again_closes() => T(async r =>
    {
        await Up(r);
        Assert.True(Piece(r, p => p.Reason == EmojiFeature.ReadyWords));
        Chord(r);
        await Settle(r, () => Count(r, "emoji.watch") == 1);
        Assert.Equal(TimeSpan.FromMilliseconds(150), r.Platform.Calls.First(c => c.Verb == "emoji.arm").Timeout);
        var show = LastOf(r, EmojiFeature.ShowEvent);
        Assert.Equal("5151", show.GetProperty("arm").GetProperty("hwnd").GetString());
        Assert.Equal(JsonValueKind.Null, show.GetProperty("notice").ValueKind);
        var watch = r.Platform.Calls.First(c => c.Verb == "emoji.watch").ArgsJson;
        Assert.Contains("\"on\":true", watch, StringComparison.Ordinal);
        Assert.Contains("\"hwnd\":\"5151\"", watch, StringComparison.Ordinal);
        Assert.Contains("\"panel\":\"7070\"", watch, StringComparison.Ordinal);
        Assert.Contains("\"leaseMs\":6000", watch, StringComparison.Ordinal);
        await r.Bus.CallAsync("emoji.shown");   // the panel says so once it is on screen (PKG-048)
        r.Time.AdvanceMs(2001);
        Assert.Equal(2, Count(r, "emoji.watch"));

        r.Platform.Raise("emoji", "{\"what\":\"key\",\"key\":\"ArrowRight\",\"shift\":false}");
        Assert.Equal("ArrowRight", LastOf(r, EmojiFeature.KeyEvent).GetProperty("key").GetString());

        Chord(r, "Win+;");
        await Settle(r, () => Sent(r, EmojiFeature.HideEvent) == 1);
        Assert.Equal("again", LastOf(r, EmojiFeature.HideEvent).GetProperty("why").GetString());
        Assert.Contains("\"on\":false", r.Platform.Calls.Last(c => c.Verb == "emoji.watch").ArgsJson, StringComparison.Ordinal);
        int n = Count(r, "emoji.watch");
        r.Time.AdvanceMs(5000);
        Assert.Equal(n, Count(r, "emoji.watch"));   // no renewal after the close
    }, test: false);

    [Fact]
    public void Over_an_administrator_window_the_press_goes_to_Windows_panel_with_a_notice() => T(async r =>
    {
        await Up(r, "{\"hwnd\":\"5151\",\"app\":\"regedit.exe\",\"elevated\":true,\"selfElevated\":false}");
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.NoticeEvent) == 1);
        Assert.Equal(1, Count(r, "emoji.windows"));
        Assert.Equal(0, Sent(r, EmojiFeature.ShowEvent));
        Assert.Contains("runs as administrator, so Mantle can't type into it. Windows' emoji panel opened instead.",
            LastOf(r, EmojiFeature.NoticeEvent).GetProperty("text").GetString(), StringComparison.Ordinal);
    }, test: false);

    [Fact]
    public void A_pick_in_a_test_instance_is_a_dry_run_remembered_in_recents_and_never_logged() => T(async r =>
    {
        await Up(r);
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        Assert.Equal(0, Count(r, "emoji.arm"));     // a test never reads the real foreground
        Assert.Equal(0, Count(r, "emoji.watch"));   // nor takes the keyboard
        var res = await r.Bus.CallAsync("emoji.insert", new JsonObject { ["ch"] = Pick, ["via"] = "Enter" });
        Assert.True(res.Ok, res.Error);
        Assert.True(res.Result.GetProperty("dryRun").GetBoolean());
        Assert.False(res.Result.GetProperty("typed").GetBoolean());
        Assert.Equal(Pick, res.Result.GetProperty("recents")[0].GetString());
        var type = r.Platform.Calls.Last(c => c.Verb == "emoji.type").ArgsJson;
        Assert.Contains("\"hwnd\":\"7070\"", type, StringComparison.Ordinal);
        Assert.Contains("\"dryRun\":true", type, StringComparison.Ordinal);
        Assert.Equal(0, Sent(r, EmojiFeature.HideEvent));   // Enter types and the picker stays open
        Assert.True(r.Logged("pick: dry run by Enter"));
        Assert.DoesNotContain(r.Lines, l => l.Contains(Pick, StringComparison.Ordinal));

        var empty = await r.Bus.CallAsync("emoji.insert", new JsonObject { ["ch"] = "" });
        Assert.Equal("nothing to type", empty.Result.GetProperty("reason").GetString());
    });

    [Fact]
    public void A_lost_watch_closes_the_picker_and_switching_off_closes_it_too() => T(async r =>
    {
        await Up(r);
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        r.Platform.Raise("emoji", "{\"what\":\"lost\"}");
        Assert.Equal("lost", LastOf(r, EmojiFeature.HideEvent).GetProperty("why").GetString());
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 2);
        r.Host.SetEnabled("emoji", false, "the tray menu");
        await Settle(r, () => Sent(r, EmojiFeature.HideEvent) == 2);
        Assert.Equal("off", LastOf(r, EmojiFeature.HideEvent).GetProperty("why").GetString());
    }, test: false);

    const string ArmNoCaret = "{\"hwnd\":\"5151\",\"app\":\"notes.exe\",\"elevated\":false,\"selfElevated\":false,\"pid\":77}";

    static Task<CommandResult> Ready(Rig r, string panel, bool? ok = null)
    {
        var a = new JsonObject { ["panel"] = panel };
        if (ok is bool b) { a["ok"] = b; a["why"] = "the emoji panel could not be drawn"; }
        return r.Bus.CallAsync("emoji.ready", a).AsTask();
    }

    // the native window is made on the first press, so the key watch waits for its handle
    [Fact]
    public void The_key_watch_waits_for_the_window_and_starts_when_its_handle_arrives() => T(async r =>
    {
        await Up(r);
        await Ready(r, "");
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        r.Time.AdvanceMs(200);
        Assert.Equal(0, Count(r, "emoji.watch"));
        await Ready(r, "8080");
        await Settle(r, () => Count(r, "emoji.watch") == 1);
        Assert.Contains("\"panel\":\"8080\"", r.Platform.Calls.Last(c => c.Verb == "emoji.watch").ArgsJson, StringComparison.Ordinal);
        Assert.Equal(0, Sent(r, EmojiFeature.HideEvent));
    }, test: false);

    [Fact]
    public void A_window_that_fails_while_open_closes_the_picker_and_the_health_says_why() => T(async r =>
    {
        await Up(r);
        await Ready(r, "");
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        await Ready(r, "", ok: false);
        await Settle(r, () => Sent(r, EmojiFeature.HideEvent) == 1);
        Assert.Equal(1, Sent(r, EmojiFeature.HideEvent));
        Assert.True(Piece(r, p => !p.Ok));
        Assert.Equal(0, Count(r, "emoji.watch"));
    }, test: false);

    [Theory]
    [InlineData(false, 0, 1)]    // answered in time, untouched: it moves once
    [InlineData(true, 0, 0)]     // the user has already pressed a key: it stays
    [InlineData(false, 500, 0)]  // too late: it stays
    public void With_no_system_caret_the_picker_moves_once_to_a_late_answer(bool key, int lateMs, int moves) => T(async r =>
    {
        await Up(r, ArmNoCaret);
        r.Platform.Answer("emoji.caret", "{\"caret\":{\"x\":300,\"y\":400,\"h\":20}}");
        Action answer = r.Platform.Hold("emoji.caret");
        Chord(r);
        await Settle(r, () => Count(r, "emoji.caret") == 1);
        Assert.Equal(1, Sent(r, EmojiFeature.ShowEvent));   // it shows without waiting for the caret
        if (key) r.Platform.Raise("emoji", "{\"what\":\"key\",\"key\":\"ArrowRight\",\"shift\":false}");
        r.Time.AdvanceMs(lateMs);
        answer();
        for (int i = 0; i < 50; i++) await Task.Yield();
        Assert.Equal(moves, Sent(r, EmojiFeature.MovedEvent));
        if (moves == 1) Assert.Equal(300, LastOf(r, EmojiFeature.MovedEvent).GetProperty("caret").GetProperty("x").GetInt32());
        Assert.Equal(1, Count(r, "emoji.caret"));
    }, test: false);

    [Fact]
    public void In_a_test_instance_a_first_open_before_the_window_still_ends_in_a_dry_run() => T(async r =>
    {
        await Up(r);
        await Ready(r, "");
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        Assert.Equal(JsonValueKind.Null, LastOf(r, EmojiFeature.ShowEvent).GetProperty("notice").ValueKind);
        await Ready(r, "9090");
        var done = await r.Bus.CallAsync("emoji.insert", new JsonObject { ["ch"] = Pick, ["by"] = "click" });
        Assert.True(done.Ok);
        string type = r.Platform.Calls.Last(c => c.Verb == "emoji.type").ArgsJson;
        Assert.Contains("\"hwnd\":\"9090\"", type, StringComparison.Ordinal);
        Assert.Contains("\"dryRun\":true", type, StringComparison.Ordinal);
        Assert.Equal(0, Count(r, "emoji.arm") + Count(r, "emoji.watch"));
    });

    static async Task<JsonElement> Insert(Rig r, bool close = false)
    {
        var res = await r.Bus.CallAsync("emoji.insert", new JsonObject { ["ch"] = Pick, ["close"] = close, ["via"] = "click" });
        Assert.True(res.Ok, res.Error);
        return res.Result;
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void A_pick_is_typed_once_into_the_window_that_was_in_front_and_closes_only_when_asked(bool close, int hides) => T(async r =>
    {
        await Up(r);
        r.Platform.Answer("emoji.type", "{\"units\":2}");
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        var res = await Insert(r, close);
        Assert.True(res.GetProperty("typed").GetBoolean());
        Assert.False(res.GetProperty("copy").GetBoolean());
        string sent = Assert.Single(r.Platform.Calls, c => c.Verb == "emoji.type").ArgsJson;
        Assert.Contains("\"hwnd\":\"5151\"", sent, StringComparison.Ordinal);
        Assert.Contains("\"dryRun\":false", sent, StringComparison.Ordinal);
        Assert.Equal(hides, Sent(r, EmojiFeature.HideEvent));
        Assert.DoesNotContain(r.Lines, l => l.Contains(Pick, StringComparison.Ordinal) || l.Contains("notes", StringComparison.OrdinalIgnoreCase));
    }, test: false);

    [Fact]
    public void A_pick_that_could_not_be_typed_is_copied_said_and_never_sent_twice() => T(async r =>
    {
        await Up(r);
        r.Platform.Handle("emoji.type", _ => PlatformReply.Fail(PlatformOutcome.Failed, "that window is gone"));
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        var res = await Insert(r);
        Assert.False(res.GetProperty("typed").GetBoolean());
        Assert.True(res.GetProperty("copy").GetBoolean());
        Assert.Equal("That window is gone. It is copied: paste it with Ctrl+V.", res.GetProperty("reason").GetString());
        Assert.Equal("not typed", LastOf(r, EmojiFeature.HideEvent).GetProperty("why").GetString());
        Assert.Equal(1, Count(r, "emoji.type"));
    }, test: false);

    [Fact]
    public void With_no_window_in_front_it_says_a_pick_is_copied_and_types_nowhere() => T(async r =>
    {
        await Up(r, "{\"hwnd\":null,\"elevated\":false}");
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        Assert.Equal(EmojiFeature.NoWindow, LastOf(r, EmojiFeature.ShowEvent).GetProperty("notice").GetString());
        var res = await Insert(r);
        Assert.True(res.GetProperty("copy").GetBoolean());
        Assert.Equal("Copied: paste it with Ctrl+V.", res.GetProperty("reason").GetString());
        Assert.Equal(0, Count(r, "emoji.type"));
    }, test: false);

    [Fact]
    public void A_window_check_that_answers_yes_with_nothing_still_opens_the_panel() => T(async r =>
    {
        await Up(r);
        r.Platform.Handle("emoji.arm", _ => PlatformReply.Success(default));
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        Assert.Equal(EmojiFeature.NoWindow, LastOf(r, EmojiFeature.ShowEvent).GetProperty("notice").GetString());
        Assert.True((await Insert(r)).GetProperty("copy").GetBoolean());
        Assert.Equal(0, Count(r, "emoji.type"));
    }, test: false);

    [Fact]
    public void With_no_key_watch_the_panel_is_told_to_take_the_keyboard_and_a_pick_goes_back_and_closes() => T(async r =>
    {
        await Up(r);
        r.Platform.Handle("emoji.watch", _ => PlatformReply.Fail(PlatformOutcome.Failed, "the keys are taken"));
        r.Platform.Answer("emoji.typeback", "{\"units\":2}");
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.KeyboardEvent) == 1);
        Assert.Equal(1, Sent(r, EmojiFeature.KeyboardEvent));
        Assert.True((await Insert(r)).GetProperty("typed").GetBoolean());
        Assert.Equal(1, Count(r, "emoji.typeback"));
        Assert.Equal(0, Count(r, "emoji.type"));
        Assert.Equal("insert", LastOf(r, EmojiFeature.HideEvent).GetProperty("why").GetString());
    }, test: false);

    static async Task Pass(Rig r, int ms)
    {
        r.Time.AdvanceMs(ms);
        for (int i = 0; i < 20; i++) await Task.Yield();
    }

    // PKG-048: a picker that is not on screen within a second gives up, and Windows' own opens instead, never both
    [Fact]
    public void PKG048_a_picker_that_does_not_show_within_a_second_gives_way_to_Windows_own_once() => T(async r =>
    {
        await Up(r);
        Chord(r);
        await Settle(r, () => Count(r, "emoji.watch") == 1);
        await Pass(r, EmojiFeature.ShownWaitMs + 1);
        Assert.Equal("too late", LastOf(r, EmojiFeature.HideEvent).GetProperty("why").GetString());
        Assert.Equal(1, Count(r, "emoji.windows"));
        Assert.True(r.Logged("it did not show within 1000 ms; Windows' emoji panel was opened instead"));
        Assert.Contains("\"on\":false", r.Platform.Calls.Last(c => c.Verb == "emoji.watch").ArgsJson, StringComparison.Ordinal);

        // it comes up after all: closed again, so there are never two
        int hides = Sent(r, EmojiFeature.HideEvent);
        await r.Bus.CallAsync("emoji.shown");
        Assert.Equal(hides + 1, Sent(r, EmojiFeature.HideEvent));
        await Pass(r, 5000);
        Assert.Equal(1, Count(r, "emoji.windows"));

        // late once is no fault that lasts: the next press is Mantle's
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 2);
        await r.Bus.CallAsync("emoji.shown");
        await Pass(r, 5000);
        Assert.Equal(hides + 1, Sent(r, EmojiFeature.HideEvent));
        Assert.Equal(1, Count(r, "emoji.windows"));
    }, test: false);

    [Fact]
    public void PKG048_a_picker_that_breaks_while_it_is_asked_for_gives_way_and_one_closed_in_time_does_not() => T(async r =>
    {
        await Up(r);
        r.Platform.Handle("emoji.windows", _ => PlatformReply.Fail(PlatformOutcome.Failed, "Windows took no keys"));
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        Chord(r);   // closed again before it was up
        await Settle(r, () => Sent(r, EmojiFeature.HideEvent) == 1);
        await Pass(r, 5000);
        Assert.Equal(0, Count(r, "emoji.windows"));

        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 2);
        await r.Bus.CallAsync("emoji.ready", new JsonObject { ["ok"] = false, ["why"] = "made up" });
        await Pass(r, 5000);
        Assert.Equal(1, Count(r, "emoji.windows"));
        Assert.True(r.Logged("it did not open; Windows' emoji panel did not open either (Windows took no keys)"));
        await r.Bus.CallAsync("emoji.ready", new JsonObject { ["ok"] = false, ["why"] = "made up" });   // nobody asked
        await Pass(r, 5000);
        Assert.Equal(1, Count(r, "emoji.windows"));
    }, test: false);

    [Fact]
    public void PKG048_a_test_run_only_says_that_it_would_open_Windows_own() => T(async r =>
    {
        await Up(r);
        Chord(r);
        await Settle(r, () => Sent(r, EmojiFeature.ShowEvent) == 1);
        await Pass(r, 5000);
        Assert.True(r.Logged("test mode: would open Windows' emoji panel"));
        Assert.Equal((0, 0), (Count(r, "emoji.windows"), Sent(r, EmojiFeature.HideEvent)));
    });
}
