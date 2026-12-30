using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.ScreenRec;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.ScreenRec;

// lane n-prove-shots: the rows of the recording ledger the older tests left open
public sealed partial class ScreenRecFeatureTests
{
    static IEnumerable<JsonElement> Views(Kit k) => k.R.Events.Published.Where(e => e.Name == "screenrec.view").Select(e => (JsonElement)e.Payload!);

    [Fact]
    public void The_pill_is_up_before_the_first_check_and_a_second_start_cannot_slip_in() => T(async k => {
        (string phase, string show, int made, string? second) seen = default;
        k.R.Platform.Handle("shot.owner", _ => {
            ValueTask<CommandResult> again = k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"43\"}");
            seen = (k.Phase, k.Show, k.L.Made.Count, again.IsCompleted ? again.Result.Error : "it was still being asked");
            return PlatformReply.Success(JsonDocument.Parse("{\"ok\":true,\"owners\":[{\"window\":\"42\",\"exists\":true,\"pid\":9,\"exe\":\"notepad.exe\"}]}").RootElement.Clone());
        });
        Assert.True((await k.Begin()).Ok);
        Assert.Equal(("checking", "pill", 0, ScreenRecEngine.Busy), seen);
        Assert.Single(k.L.Made);
    });

    [Fact]
    public void The_state_tells_what_is_recorded_and_counts_every_start_and_refusal() => T(async k => {
        async Task<JsonElement> State() => (await k.Do("state")).Result;
        static int N(JsonElement v, string p) => v.GetProperty(p).GetInt32();
        JsonElement s = await State();
        Assert.Equal(("idle", 0, 0, "0:00"), (s.GetProperty("phase").GetString(), N(s, "starts"), N(s, "refused"), s.GetProperty("clock").GetString()));
        Assert.Equal(JsonValueKind.Null, s.GetProperty("startedAt").ValueKind);
        Assert.True(s.GetProperty("enabled").GetBoolean());
        await k.Begin();
        k.P.Say("{\"ev\":\"tick\",\"secs\":65,\"frames\":1950,\"late\":3,\"bytes\":4096}\n");
        s = await State();
        Assert.Equal(("recording", 640, 480, 30, 65, 1950, 3, 4096), (s.GetProperty("phase").GetString(), N(s, "w"), N(s, "h"), N(s, "fps"), N(s, "secs"), N(s, "frames"), N(s, "late"), N(s, "bytes")));
        Assert.Equal(("1:05", "Fake H264", true), (s.GetProperty("clock").GetString(), s.GetProperty("encoder").GetProperty("name").GetString(), s.GetProperty("encoder").GetProperty("hardware").GetBoolean()));
        Assert.Equal(("on", "off"), (s.GetProperty("audio").GetProperty("system").GetString(), s.GetProperty("audio").GetProperty("mic").GetString()));
        Assert.Equal(JsonValueKind.Number, s.GetProperty("startedAt").ValueKind);
        await k.Do("stop");
        k.P.Say(Done);
        s = await State();
        Assert.Equal(("done", "Recording A.mp4", "Recording saved"), (s.GetProperty("phase").GetString(), s.GetProperty("name").GetString(), s.GetProperty("words").GetProperty("title").GetString()));
        Assert.Equal(JsonValueKind.Null, s.GetProperty("startedAt").ValueKind);
        k.F.DirFails = "it is read-only";
        Assert.False((await k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}")).Ok);
        s = await State();
        Assert.Equal(("failed", 2, 1), (s.GetProperty("phase").GetString(), N(s, "starts"), N(s, "refused")));
        Assert.Contains("could not be made (it is read-only)", s.GetProperty("error").GetString());
    });

    [Fact]
    public void A_card_its_window_never_closed_goes_after_five_minutes_and_a_new_recording_is_not_cut_by_it() => T(async k => {
        await k.Begin();
        k.P.Say(Done);
        k.R.Time.AdvanceMs(299_000);
        Assert.Equal("card", k.Show);
        k.R.Time.AdvanceMs(2_000);
        Assert.Equal(("idle", "none"), (k.Phase, k.Show));
        // the last card's five minutes never end the recording that took its place
        ValueTask<CommandResult> t = k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}");
        await k.Until(() => k.L.Made.Count == 2 && k.Phase == "starting");
        k.P.Say(Ready + Started + Done);
        Assert.True((await t).Ok);
        t = k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}");
        await k.Until(() => k.L.Made.Count == 3 && k.Phase == "starting");
        k.P.Say(Ready + Started);
        await t;
        k.R.Time.AdvanceMs(301_000);
        Assert.Equal(("recording", "pill"), (k.Phase, k.Show));
    });

    [Fact]
    public void An_old_cut_off_recording_never_takes_the_place_of_the_card_of_one_just_saved() => T(async k => {
        k.F.Left.Add(@"D:\v\Captures\Recording 2026-01-01 000000.mp4.part");
        await k.Begin();
        k.P.Say(Done);
        await k.Until(() => k.Show == "card");
        string saved = k.Words.GetRawText();
        k.R.Time.AdvanceMs(8000);
        await Task.Delay(60);
        Assert.Equal(("card", saved), (k.Show, k.Words.GetRawText()));
        Assert.False(k.Store.Snapshot().TryGetProperty(ScreenRecFeature.ToldKey, out _), "it is told after the next start, so it is not marked as told");
    });

    [Fact]
    public void A_long_file_is_not_killed_when_a_game_starts_and_the_recorder_finishes_alone() => T(async k => {
        await k.Begin();
        Task rest = k.R.Host.RestAllAsync("a game runs");
        await k.Until(() => k.P.Lines.Count == 2);
        k.R.Time.AdvanceMs(2_600);                        // the game waits 2.5 s for any one feature, no more
        await rest;
        k.R.Time.AdvanceMs(5_300);
        await Task.Delay(20);
        Assert.False(k.P.Ended);
        Assert.Equal(("stopping", "pill"), (Views(k).Last().GetProperty("phase").GetString(), Views(k).Last().GetProperty("show").GetString()));
        k.R.Time.AdvanceMs(200);
        await k.Until(() => k.P.Ended && Views(k).Last().GetProperty("show").GetString() == "none");   // 8 s: the pill leaves the game
        Assert.False(k.Join.Active);                      // and Win+Shift+S is not taken for "stop" any more
        Assert.True(k.R.Logged("it goes on by itself"));
        // past the 15 s a stop has: the recorder still writes the file it was left to finish
        k.R.Time.AdvanceMs(20_000);
        Assert.False(k.P.Killed);
        k.P.Say(Done);
        Assert.True(k.R.Logged("saved Recording A.mp4"));
        Assert.DoesNotContain(Views(k), v => v.GetProperty("show").GetString() == "card");
    });

    [Fact]
    public void A_short_game_never_makes_a_new_recording_read_as_resting() => T(async k => {
        await k.Begin();
        Proc old = k.P;
        Task rest = k.R.Host.RestAllAsync("a game runs");
        await k.Until(() => old.Lines.Count == 2);
        k.R.Time.AdvanceMs(2_600);                        // the host stops waiting; the first recording's file is not finished
        await rest;
        await k.R.Host.WakeAllAsync("the game exited");
        Assert.True(k.Join.Available);
        ValueTask<CommandResult> begun = k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}");
        await k.Until(() => k.L.Made.Count == 2);
        k.P.Say(Ready + Started);
        Assert.True((await begun).Ok);
        int from = Views(k).Count();
        k.R.Time.AdvanceMs(6_000);                        // 8 s after the game began: the stop of the first one ends now
        await k.Until(() => old.Ended);
        await Task.Delay(20);
        Assert.True(k.Join.Available, k.Join.Why);
        Assert.True(k.Join.Active);                       // Win+Shift+S still stops the new one
        old.Say(Done);
        Assert.True(k.R.Logged("saved Recording A.mp4"));  // and the first file is still finished and kept
        Assert.All(Views(k).Skip(from), v => {
            Assert.Equal("pill", v.GetProperty("show").GetString());
            Assert.True(v.GetProperty("available").GetBoolean());
        });
        Assert.False(k.P.Ended);
    });

    [Fact]
    public void A_recorder_that_hangs_after_a_game_started_is_ended_in_the_end() => T(async k => {
        await k.Begin();
        Task rest = k.R.Host.RestAllAsync("a game runs");
        await k.Until(() => k.P.Lines.Count == 2);
        k.R.Time.AdvanceMs(8_100);
        await rest;
        await k.Until(() => k.P.Ended);
        Assert.False(k.P.Killed);
        k.R.Time.AdvanceMs(ScreenRecEngine.FinishAloneMs + 100);
        Assert.True(k.P.Killed);
    });

    [Fact]
    public void The_folder_is_made_with_its_missing_parents_and_one_that_cannot_be_says_why_in_words()
    {
        string root = Path.Combine(Path.GetTempPath(), "mantle-rec-proof-" + Guid.NewGuid().ToString("N"));
        try {
            var disk = new DiskRecFiles();
            string deep = Path.Combine(root, "a", "b", "Captures");
            Assert.Null(disk.MakeDir(deep));
            Assert.True(Directory.Exists(deep));
            Assert.Null(disk.MakeDir(deep));
            string file = Path.Combine(root, "taken");
            File.WriteAllText(file, "x");
            string why = disk.MakeDir(Path.Combine(file, "Captures"))!;
            Assert.False(string.IsNullOrWhiteSpace(why));
            Assert.DoesNotContain(root, why);
            Assert.DoesNotContain("Exception", why);
            Assert.DoesNotContain("0x", why);
        } finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void It_is_on_from_the_start_rests_for_a_game_and_asks_Windows_for_no_keys() => T(k => {
        FeatureAttribute a = typeof(ScreenRecFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("screenrec", "Screen recording (Record in Win+Shift+S)"), (a.Name, a.Label));
        Assert.True(k.View.GetProperty("enabled").GetBoolean());
        Assert.Empty(a.Chords);
        // the two chords that stop it are the overlay's
        Assert.Equal(new[] { "Win+Shift+S", "PrintScreen" }, typeof(Mantle.Core.Features.Screenshot.ScreenshotFeature).GetCustomAttribute<FeatureAttribute>()!.Chords);
        return Task.CompletedTask;
    });
}
