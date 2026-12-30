using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Ocr;
using Mantle.Core.Features.Screenshot;
using Mantle.Core.Platform;
using Mantle.Core.State;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.Screenshot;

/// <summary>
/// The live screenshot feature (lib/features/screenshot.js) over the host test kit, with a stand-in for the overlay: the
/// test answers screenshot.ready / shown / commit as the surface would. The platform is a fake, so nothing here reads a
/// screen, writes a clipboard or opens a window; the only real files are in a throwaway folder.
/// </summary>
public partial class ScreenshotFeatureTests
{
    const string Two = """
        {"grab":7,"monitors":[
          {"index":0,"primary":true,"x":0,"y":0,"w":1920,"h":1080,"scale":1.25,"file":"f0.bmp","pixels":{"offset":66,"format":"rgba","w":1920,"h":1080},"frame":{"x":0,"y":0,"w":1920,"h":1080}},
          {"index":1,"primary":false,"x":1920,"y":0,"w":1280,"h":1024,"scale":1,"file":"f1.bmp","pixels":{"offset":66,"format":"rgba","w":1280,"h":1024},"frame":{"x":1920,"y":0,"w":1280,"h":1024}}],
         "windows":[{"hwnd":"500","kind":"window","x":10,"y":10,"w":300,"h":200}],"staleDeleted":0,"ms":{"blt":11,"write":7,"windows":1,"total":20}}
        """;

    sealed class Recorder : IRegionRecorder
    {
        public bool Available { get; set; } = true;
        public string? Why { get; set; }
        public bool Active { get; set; }
        public event Action? Changed;
        public readonly List<PickResult> Started = new();
        public readonly List<string> Stopped = new();
        public string? Refuse, RefuseStop;
        public ValueTask<string?> StartAsync(PickResult r) { if (Refuse != null) return new(Refuse); Started.Add(r); Active = true; Changed?.Invoke(); return new((string?)null); }
        public ValueTask<string?> StopAsync(string why) { Stopped.Add(why); if (RefuseStop != null) return new(RefuseStop); Active = false; Changed?.Invoke(); return new((string?)null); }
    }

    sealed class Clip : IOcrClipboard
    {
        public readonly List<string> Texts = new();
        public ValueTask WriteTextAsync(string text) { Texts.Add(text); return default; }
    }

    sealed class K : IDisposable
    {
        public Rig R = null!;
        public ManualTime Time = null!;
        public readonly string Tmp = Path.Combine(Path.GetTempPath(), "mantle-shot-unit-" + Guid.NewGuid().ToString("N"));
        public readonly Clip Clip = new();
        public Recorder? Rec;
        public readonly List<string> Opened = new();
        public string? OpenFails;
        public readonly Dictionary<string, string> Env = new();
        public int Grabs = 6;
        /// The surface says its overlay is off the screen as soon as it is told to go.
        public bool SaysGone = true;

        ValueTask<string?> Open(string kind, string what) { Opened.Add($"{kind} {what}"); return new(OpenFails); }
        public ScreenshotFeature.Host Host() => new(new HostClock(Time), Clip, Rec, u => Open("uri", u), f => Open("file", f), f => Open("folder", f), Tmp, n => Env.GetValueOrDefault(n));

        public MemoryStore Store => R.Stores.Get("features\\screenshot.json");
        public IEnumerable<P> Sent<P>(string ev) => R.Events.Published.Where(p => p.Name == ev).Select(p => (P)p.Payload!);
        public P Last<P>(string ev) => Sent<P>(ev).Last();
        public ShotCard Card => Last<ShotCard>(Shot.CardEvent);
        public ShotEnd End => Last<ShotEnd>(Shot.EndEvent);
        public FeaturePiece Piece => R.Hub.Piece(Shot.Feature);
        public List<FakePlatform.Call> Verb(string v) => R.Platform.Calls.Where(c => c.Verb == v).ToList();
        public int Seq => Last<ShotFrame>(Shot.FrameEvent).Seq;

        public Task<CommandResult> Call(string cmd, JsonObject? args = null) => R.Bus.CallAsync("screenshot." + cmd, args).AsTask();
        public async Task Ok(string cmd, JsonObject? args = null) { var r = await Call(cmd, args); Assert.True(r.Ok, cmd + ": " + r.Error); }
        public async Task<string?> No(string cmd, JsonObject? args = null) { var r = await Call(cmd, args); Assert.False(r.Ok, cmd + " was not refused"); return r.Error; }

        public void Press(string chord = "Win+Shift+S") => R.Host.RouteChord(chord, "hook");
        public async Task Ready() { foreach (var m in Last<ShotFrame>(Shot.FrameEvent).Monitors) await Ok("ready", new() { ["seq"] = Seq, ["monitor"] = m.Index, ["ms"] = 5 }); }
        public Task Shown(bool ok = true, string? why = null, string? exe = null, string? cls = null) =>
            Ok("shown", new() { ["seq"] = Seq, ["ok"] = ok, ["ms"] = 30, ["why"] = why, ["exe"] = exe, ["cls"] = cls });
        public async Task Up(string chord = "Win+Shift+S") { Press(chord); await Ready(); await Shown(); }
        public JsonObject Box(string mode = "rect", int x = 100, int y = 50, int w = 400, int h = 300, bool record = false) => new()
        {
            ["seq"] = Seq, ["grab"] = Last<ShotFrame>(Shot.FrameEvent).Grab, ["monitor"] = 0, ["mode"] = mode, ["via"] = "pointer",
            ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h, ["kind"] = "area", ["record"] = record, ["hwnd"] = "0",
        };
        public JsonObject S() => new() { ["seq"] = Card.Seq };
        /// Two presses the overlay could not answer: the keys are Windows' again.
        public async Task TwoFallbacks() { for (int i = 0; i < 2; i++) { Press(); await Ready(); await Shown(false, "a window stayed on top"); } }
        public void Dispose() { try { Directory.Delete(Tmp, true); } catch (IOException) { } }
    }

    static void T(Func<K, Task> body, Action<K>? before = null, bool surface = true, bool test = false) => HostLoop.Run(async (loop, time) =>
    {
        using var k = new K { Time = time, R = new Rig(time, test) };
        var p = k.R.Platform;
        k.R.HookTakesAll();
        p.Handle("shot.grab", _ => PlatformReply.Success(FeatureOptions.Parse(Two.Replace("\"grab\":7", "\"grab\":" + ++k.Grabs))));
        p.Answer("foreground", """{"hwnd":"900","exe":"C:\\apps\\notes.exe"}""");
        p.Answer("shot.copy", """{"w":400,"h":300,"ms":{"total":9}}""");
        p.Answer("shot.save", """{"path":"C:\\pics\\Shots\\Screenshot 2026-11-07 120000.png","name":"Screenshot 2026-11-07 120000.png","w":400,"h":300,"bytes":20480,"ms":{"encode":30,"total":41}}""");
        p.Answer("shot.release", """{"released":true,"filesDeleted":2}""");
        p.Answer("shot.folder", """{"path":"C:\\pics\\Shots","source":"known folder"}""");
        p.Answer("ocr.status", """{"available":true,"languages":["en-US"],"language":"en-US"}""");
        before?.Invoke(k);
        p.Start();
        var h = k.Host();
        var a = typeof(ScreenshotFeature).GetCustomAttribute<FeatureAttribute>()!;
        k.R.Host.Load(new[] { FeatureDescriptor.Of(a, () => new ScreenshotFeature(h), ScreenshotFeature.Options) });
        await k.R.Host.Installed;
        if (!test) await k.R.Host.ApplyLiveAsync();
        k.R.Events.Subscribe<ShotEnd>(Shot.EndEvent, e => { if (k.SaysGone && e.Why == Shot.Recording) _ = k.Call(Shot.GoneCmd, new() { ["seq"] = e.Seq }); });
        if (surface) await k.Ok("surface", new() { ["ok"] = true, ["windows"] = new JsonArray("41", "42") });
        await body(k);
        await k.R.Host.StopAllAsync("the test ended");
    });

    // ---- the switch, health, settings --------------------------------------------------------------------------------

    [Fact]
    public void It_is_Electrons_feature_with_its_two_chords_and_three_settings()
    {
        var a = typeof(ScreenshotFeature).GetCustomAttribute<FeatureAttribute>()!;
        Assert.Equal(("screenshot", "Screenshots (Win+Shift+S, PrintScreen)", true, true), (a.Name, a.Label, a.DefaultOn, a.Rest));
        Assert.Equal(new[] { "Win+Shift+S", "PrintScreen" }, a.Chords);
        Assert.Equal(new[] { "mode:Start in", "autoSave:Also save every screenshot automatically", "saveDir:Save screenshots to" }, ScreenshotFeature.Options.Select(o => $"{o.Key}:{o.Label}"));
        Assert.Equal(new[] { "rect:Rectangle", "window:Window", "full:Full screen" }, ScreenshotFeature.Options[0].Choices!.Select(c => $"{c.Value}:{c.Label}"));
        Assert.Equal("Windows' Screenshots folder", ScreenshotFeature.Options[2].DefaultLabel);
    }

    [Fact]
    public void Until_the_overlay_is_up_the_keys_stay_with_Windows_and_the_reason_is_said() => T(async k =>
    {
        Assert.False(k.Piece.Ok);
        Assert.Equal(ShotWords.NoSurface, k.Piece.Reason);
        k.Press();
        Assert.Empty(k.Verb("shot.grab"));
        Assert.False(k.Last<ShotNeedSurface>(Shot.StateEvent).Surface);
        await k.Ok("surface", new() { ["ok"] = true });
        Assert.True(k.Piece.Ok);
        k.Press();
        Assert.Single(k.Verb("shot.grab"));
        await k.Ok("surface", new() { ["ok"] = false, ["why"] = "the screenshot overlay page crashed" });
        Assert.Equal("the screenshot overlay page crashed", k.Piece.Reason);
        Assert.Equal("the overlay is gone", k.End.Why);
    }, surface: false);

    // ---- the main path -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Win+Shift+S")]
    [InlineData("PrintScreen")]
    public void A_press_freezes_the_screens_reveals_when_every_page_is_ready_copies_and_shows_the_card(string chord) => T(async k =>
    {
        int from = k.R.Platform.Calls.Count;
        k.Press(chord);
        // The grab is the first thing asked: nothing goes before it.
        Assert.Equal("shot.grab", k.R.Platform.Calls[from].Verb);
        var ga = FeatureOptions.Parse(k.Verb("shot.grab")[0].ArgsJson);
        Assert.Equal(Path.Combine(k.Tmp, "mantle-shot"), ga.GetProperty("dir").GetString());
        Assert.Equal("[41,42]", ga.GetProperty("exclude").GetRawText());
        Assert.False(ga.TryGetProperty("synthetic", out _));

        var f = k.Last<ShotFrame>(Shot.FrameEvent);
        Assert.Equal((7, "rect", 2, 1), (f.Grab, f.Mode, f.Monitors.Count, f.Windows.Count));
        Assert.Equal(("f1.bmp", 66, (string?)null), (f.Monitors[1].Path, f.Monitors[1].Offset, f.Monitors[1].Problem));
        Assert.Equal((false, false, ScreenshotFeature.NoRecorder), (f.Record.On, f.Record.Available, f.Record.Why));

        await k.Ok("ready", new() { ["seq"] = f.Seq, ["monitor"] = 0, ["ms"] = 4 });
        Assert.Empty(k.Sent<ShotReveal>(Shot.RevealEvent));
        k.Time.AdvanceMs(40);
        await k.Ok("ready", new() { ["seq"] = f.Seq, ["monitor"] = 1, ["ms"] = 6 });
        Assert.Equal("every page painted its frame", k.Last<ShotReveal>(Shot.RevealEvent).Why);
        k.Time.AdvanceMs(20);
        await k.Shown();
        Assert.True(k.R.Logged($"#1 {chord}: froze 1920x1080@1.25 + 1280x1024@1 (1 windows) - grab 20 ms (BitBlt 11.0, BMP 7.0), to the overlay 0 ms, pictures ready 40 ms (every page painted its frame), in front 60 ms after the chord"));

        await k.Ok("commit", k.Box());
        Assert.Equal(("captured", 900L), (k.End.Why, k.End.GiveBack));
        var copy = FeatureOptions.Parse(k.Verb("shot.copy").Single().ArgsJson);
        Assert.Equal((7, 100, 50, 400, 300), (copy.GetProperty("grab").GetInt32(), copy.GetProperty("x").GetInt32(), copy.GetProperty("y").GetInt32(), copy.GetProperty("w").GetInt32(), copy.GetProperty("h").GetInt32()));
        Assert.False(copy.TryGetProperty("dryRun", out _));
        Assert.Empty(k.Verb("shot.save"));
        Assert.Equal(("shot", "Screenshot copied", true, false, "Save", 7000), (k.Card.Kind, k.Card.Title, k.Card.CanSave, k.Card.Saved, k.Card.SaveLabel, k.Card.LifeMs));
        Assert.Single(k.Card.Pieces);
        Assert.Empty(k.Verb("shot.release"));   // held for the card's Save

        await k.Ok("cardDismiss", k.S());
        Assert.Equal("""{"grab":7}""", k.Verb("shot.release").Single().ArgsJson);
        Assert.Equal(1, k.Last<ShotCardClear>(Shot.CardClearEvent).Seq);
        Assert.Contains("no longer", await k.No("cardDismiss", new() { ["seq"] = 1 }));
    });

    [Fact]
    public void The_overlay_goes_up_after_2500_ms_with_the_pages_that_are_ready_and_a_late_one_is_brought_up() => T(async k =>
    {
        k.Press();
        await k.Ok("ready", new() { ["seq"] = 1, ["monitor"] = 0, ["ms"] = 4 });
        k.Time.AdvanceMs(2499);
        Assert.Empty(k.Sent<ShotReveal>(Shot.RevealEvent));
        k.Time.AdvanceMs(1);
        Assert.Contains("2500 ms", k.Last<ShotReveal>(Shot.RevealEvent).Why);
        k.Time.AdvanceMs(100);
        await k.Ok("ready", new() { ["seq"] = 1, ["monitor"] = 1, ["ms"] = 2600 });
        Assert.Equal(2, k.Sent<ShotReveal>(Shot.RevealEvent).Count());
        Assert.True(k.R.Logged("#1: monitor 1 was ready 2600 ms after the chord, late"));
        Assert.Contains("no longer open", await k.No("ready", new() { ["seq"] = 9, ["monitor"] = 0 }));
    });

    [Fact]
    public void No_page_ready_in_time_is_a_card_and_the_frame_is_let_go() => T(k =>
    {
        k.Press();
        k.Time.AdvanceMs(2500);
        Assert.Equal("not drawn in time", k.End.Why);
        Assert.Single(k.Verb("shot.release"));
        Assert.Equal(("note", "Screenshot not taken", "Mantle did not draw the picture of your screen in time: take it again"), (k.Card.Kind, k.Card.Title, k.Card.Warn));
        return Task.CompletedTask;
    });

    [Fact]
    public void A_picture_of_another_size_is_said_on_its_own_page_and_in_the_log_with_both_sizes() => T(k =>
    {
        k.R.Platform.Answer("shot.grab", Two.Replace("\"w\":1280,\"h\":1024},\"frame\"", "\"w\":1024,\"h\":768},\"frame\""));
        k.Press();
        var f = k.Last<ShotFrame>(Shot.FrameEvent);
        Assert.Null(f.Monitors[0].Problem);
        Assert.Null(f.Monitors[1].Path);
        Assert.Equal(ShotWords.Unusable("the picture is 1024 x 768, the screen is 1280 x 1024"), f.Monitors[1].Problem);
        Assert.Contains(k.R.Lines, l => l.Contains("monitor 1: its picture cannot be used: the picture is 1024 x 768, the screen is 1280 x 1024"));
        Assert.DoesNotContain(k.R.Lines, l => l.Contains("f1.bmp"));
        return Task.CompletedTask;
    });

    [Fact]
    public void A_screen_without_a_picture_is_named_on_its_own_page() => T(k =>
    {
        k.R.Platform.Answer("shot.grab", Two.Replace("\"file\":\"f1.bmp\"", "\"file\":null"));
        k.Press();
        var m = k.Last<ShotFrame>(Shot.FrameEvent).Monitors[1];
        Assert.Null(m.Path);
        Assert.Equal(ShotWords.NoPicture, m.Problem);
        return Task.CompletedTask;
    });

    [Fact]
    public void A_grab_that_fails_is_a_card_in_plain_words_and_the_log_names_no_path() => T(k =>
    {
        k.R.Platform.Handle("shot.grab", _ => PlatformReply.Fail(PlatformOutcome.Failed, @"BitBlt failed writing C:\Temp\mantle-shot\a.bmp"));
        k.Press();
        Assert.Empty(k.Sent<ShotFrame>(Shot.FrameEvent));
        Assert.Equal(("Screenshot not taken", "Windows did not let Mantle read the screen: try again"), (k.Card.Title, k.Card.Warn));
        Assert.True(k.R.Logged("the screen could not be captured: BitBlt failed"));
        Assert.False(k.R.Logged(@"C:\Temp"));
        Assert.True(k.Piece.Ok);
        return Task.CompletedTask;
    });

    [Fact]
    public void An_older_sidecar_without_the_command_gives_the_keys_back_with_the_reason() => T(k =>
    {
        k.R.Platform.Handle("shot.grab", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: shot.grab"));
        k.Press();
        Assert.Equal((false, ShotWords.GrabMissing), (k.Piece.Ok, k.Piece.Reason));
        return Task.CompletedTask;
    });

    [Fact]
    public void No_screen_in_the_grab_is_a_card() => T(k =>
    {
        k.R.Platform.Answer("shot.grab", """{"grab":7,"monitors":[],"windows":[],"ms":{"total":3}}""");
        k.Press();
        Assert.Equal(ShotWords.NoScreens, k.Card.Warn);
        Assert.Single(k.Verb("shot.release"));
        return Task.CompletedTask;
    });

    [Fact]
    public void Switched_off_while_the_screens_are_read_lets_that_frame_go() => T(k =>
    {
        k.R.Platform.Handle("shot.grab", _ => { k.R.Host.SetEnabled("screenshot", false, "a test"); return PlatformReply.Success(FeatureOptions.Parse(Two)); });
        k.Press();
        Assert.Equal("""{"grab":7}""", k.Verb("shot.release").Single().ArgsJson);
        Assert.Empty(k.Sent<ShotFrame>(Shot.FrameEvent));
        return Task.CompletedTask;
    });

    // ---- a second press ----------------------------------------------------------------------------------------------

    [Fact]
    public void A_second_press_brings_a_verified_capture_forward_again() => T(async k =>
    {
        await k.Up();
        k.Press("PrintScreen");
        Assert.Single(k.Verb("shot.grab"));
        Assert.Equal(2, k.Sent<ShotReveal>(Shot.RevealEvent).Count());
        Assert.Equal(1, k.Last<ShotReveal>(Shot.RevealEvent).Seq);
        await k.Shown();
        Assert.Single(k.R.Lines, l => l.Contains("in front") && l.Contains("froze"));   // one timing line per capture
    });

    [Fact]
    public void A_second_press_before_it_is_up_starts_again_and_keeps_who_had_the_keyboard() => T(async k =>
    {
        k.Press();
        k.R.Platform.Answer("foreground", """{"hwnd":"41","exe":"mantle.exe"}""");   // the overlay itself, by now
        k.Press();
        Assert.Equal("replaced by a new Win+Shift+S", k.End.Why);
        Assert.Equal("""{"grab":7}""", k.Verb("shot.release").Single().ArgsJson);
        Assert.Equal((2, 8), (k.Seq, k.Last<ShotFrame>(Shot.FrameEvent).Grab));
        await k.Ready(); await k.Shown();
        await k.Ok("cancel", new() { ["seq"] = 2, ["why"] = "Esc" });
        Assert.Equal(900L, k.End.GiveBack);
    });

    // ---- ends --------------------------------------------------------------------------------------------------------

    [Fact]
    public void Esc_ends_it_gives_the_keyboard_back_and_shows_no_card() => T(async k =>
    {
        await k.Up();
        await k.Ok("cancel", new() { ["seq"] = 1, ["why"] = "Esc" });
        Assert.Equal(("cancelled (Esc)", 900L), (k.End.Why, k.End.GiveBack));
        Assert.Single(k.Verb("shot.release"));
        Assert.Empty(k.Sent<ShotCard>(Shot.CardEvent));
        Assert.True(k.R.Logged("#1: cancelled (Esc)"));
        Assert.Equal(ShotWords.NotOpen, await k.No("commit", k.Box()));
    });

    [Fact]
    public void Nothing_picked_for_60_s_ends_it() => T(async k =>
    {
        await k.Up();
        k.Time.AdvanceMs(59_999);
        Assert.Empty(k.Sent<ShotEnd>(Shot.EndEvent));
        k.Time.AdvanceMs(1);
        Assert.Equal(ShotWords.NotSelected, k.End.Why);
        Assert.Single(k.Verb("shot.release"));
    });

    [Fact]
    public void Losing_the_keyboard_later_ends_it_quietly_and_takes_no_focus() => T(async k =>
    {
        await k.Up();
        k.Time.AdvanceMs(1500);
        await k.Ok("cancel", new() { ["seq"] = 1, ["why"] = "another window took the keyboard", ["lost"] = true });
        Assert.Equal(("another window took the keyboard", 0L), (k.End.Why, k.End.GiveBack));
        Assert.Empty(k.Opened);
        Assert.Empty(k.Sent<ShotCard>(Shot.CardEvent));
    });

    [Fact]
    public void Losing_the_keyboard_at_once_opens_Windows_own_tool() => T(async k =>
    {
        await k.Up();
        k.Time.AdvanceMs(1499);
        await k.Ok("cancel", new() { ["seq"] = 1, ["why"] = "another window took the keyboard", ["lost"] = true });
        Assert.Equal(new[] { "uri ms-screenclip:" }, k.Opened);
        Assert.True(k.R.Logged("another window took the keyboard, 1499 ms after it came up"));
    });

    // ---- Windows' own tool, and giving the keys back -----------------------------------------------------------------

    [Fact]
    public void An_overlay_that_cannot_come_forward_opens_Windows_own_tool_and_says_so() => T(async k =>
    {
        k.Press(); await k.Ready();
        await k.Shown(false, "a window stayed on top");
        Assert.Equal(new[] { "uri ms-screenclip:" }, k.Opened);
        Assert.Equal(("could not come forward", 0L), (k.End.Why, k.End.GiveBack));
        Assert.Equal(("Windows' Snipping Tool opened instead", "Another window stayed in front of Mantle's capture"), (k.Card.Title, k.Card.Warn));
        Assert.True(k.Piece.Ok);
    });

    [Fact]
    public void When_Windows_own_tool_does_not_open_either_the_card_says_what_to_do() => T(async k =>
    {
        k.OpenFails = "no app is set for it";
        k.Press(); await k.Ready();
        await k.Shown(false, "x", "StartMenuExperienceHost.exe", "Windows.UI.Core.CoreWindow");
        Assert.Equal(("Screenshot not taken", "Start stayed in front of Mantle's capture, and Windows' Snipping Tool did not open either: press Win+Shift+S again"), (k.Card.Title, k.Card.Warn));
        Assert.True(k.R.Logged("could not be opened either: no app is set for it"));
    });

    [Fact]
    public void Windows_own_shell_in_front_never_counts_and_its_snip_is_not_opened_twice() => T(async k =>
    {
        for (int i = 0; i < 4; i++) { k.Press(); await k.Ready(); await k.Shown(false, "x", "ScreenClippingHost.exe"); }
        Assert.True(k.Piece.Ok);
        Assert.Empty(k.Opened);
        Assert.Equal(("Windows' Snipping Tool is open", "It was already in front, so Mantle's capture stepped aside"), (k.Card.Title, k.Card.Warn));
        Assert.True(k.R.Logged("did NOT open Windows' Snipping Tool again"));
    });

    [Fact]
    public void Windows_snip_already_in_front_at_the_press_is_left_to_the_user() => T(k =>
    {
        k.R.Platform.Raise("keylate", """{"vk":44,"key":"PrintScreen","ms":310,"limitMs":300,"words":"PrintScreen came 310 ms late"}""");
        k.R.Platform.Answer("foreground", """{"hwnd":"77","exe":"C:\\Windows\\SystemApps\\ScreenClippingHost.exe"}""");
        k.Press();
        Assert.Empty(k.Sent<ShotFrame>(Shot.FrameEvent));
        Assert.Equal("Windows' Snipping Tool is open", k.Card.Title);
        Assert.Single(k.Verb("shot.release"));
        Assert.True(k.R.Logged("the press reached Windows too (PrintScreen came 310 ms late)"));
        return Task.CompletedTask;
    });

    [Fact]
    public void Two_in_a_row_give_the_keys_back_and_they_are_taken_again_after_30_s_2_min_and_10_min() => T(async k =>
    {
        await k.TwoFallbacks();
        Assert.False(k.Piece.Ok);
        Assert.Contains("could not come forward 2 times in a row (last: a window stayed on top), so Win+Shift+S and PrintScreen are Windows' own for now", k.Piece.Reason);
        Assert.Contains("at 12:00:30 (in 30 s, try 1)", k.Piece.Reason);
        Assert.Contains("2 times in a row", await k.No("start"));

        foreach (var (wait, next) in new[] { (30_000, "2 min"), (120_000, "10 min"), (600_000, "10 min") })
        {
            k.Time.AdvanceMs(wait - 1);
            Assert.False(k.Piece.Ok);
            k.Time.AdvanceMs(1);
            Assert.True(k.Piece.Ok);
            Assert.Contains("taken back from Windows by themselves", k.Piece.Reason);
            k.Press(); await k.Ready(); await k.Shown(false, "still covered");   // on trial: once is enough
            Assert.False(k.Piece.Ok);
            Assert.Contains($"(in {next}", k.Piece.Reason);
        }
    });

    [Fact]
    public void A_capture_that_comes_up_on_trial_keeps_the_keys_for_good() => T(async k =>
    {
        await k.TwoFallbacks();
        k.Time.AdvanceMs(30_000);
        await k.Up();
        Assert.Equal((true, "working"), (k.Piece.Ok, k.Piece.Reason));
        Assert.True(k.R.Logged("are Mantle's again for good"));
        await k.Ok("cancel", new() { ["seq"] = k.Seq, ["why"] = "Esc" });
        k.Press(); await k.Ready(); await k.Shown(false, "x");
        Assert.True(k.Piece.Ok);   // the count starts over
    });

    [Fact]
    public void Off_and_on_takes_the_keys_back_now() => T(async k =>
    {
        await k.TwoFallbacks();
        k.R.Host.SetEnabled("screenshot", false, "a test");
        k.R.Host.SetEnabled("screenshot", true, "a test");
        Assert.True(k.Piece.Ok);
        Assert.True(k.R.Logged("the overlay gets another try"));
        k.Press();
        Assert.Equal(3, k.Verb("shot.grab").Count);
        k.R.Host.SetEnabled("screenshot", false, "a test");
        Assert.Equal("switched off", k.End.Why);
    });

    // ---- modes, copy, save -------------------------------------------------------------------------------------------

    [Fact]
    public void The_mode_is_remembered_and_Copy_text_never() => T(async k =>
    {
        await k.Up();
        await k.Ok("mode", new() { ["mode"] = "window" });
        await k.Ok("commit", k.Box("window"));
        k.Press();
        Assert.Equal("window", k.Last<ShotFrame>(Shot.FrameEvent).Mode);
        await k.Ready(); await k.Shown();
        await k.Ok("commit", k.Box("text"));
        k.Press();
        Assert.Equal("window", k.Last<ShotFrame>(Shot.FrameEvent).Mode);
        Assert.NotNull(await k.No("mode", new() { ["mode"] = "circle" }));
    });

    [Fact]
    public void A_mode_that_cannot_be_written_is_logged_and_the_copy_still_works() => T(async k =>
    {
        k.Store.FailWrites = "the disk is full";
        await k.Up();
        await k.Ok("commit", k.Box("full"));
        Assert.Equal("Screenshot copied", k.Card.Title);
        Assert.True(k.R.Logged("the mode could not be remembered: the disk is full"));
    });

    [Fact]
    public void An_empty_selection_and_an_old_capture_are_refused_and_the_overlay_stays() => T(async k =>
    {
        await k.Up();
        Assert.Equal(ShotWords.Empty, await k.No("commit", k.Box(w: 1)));
        var old = k.Box(); old["seq"] = 99;
        Assert.Equal(ShotWords.NotOpen, await k.No("commit", old));
        old = k.Box(); old["grab"] = 99;
        Assert.Equal(ShotWords.NotOpen, await k.No("commit", old));
        Assert.Empty(k.Sent<ShotEnd>(Shot.EndEvent));
        Assert.Empty(k.Verb("shot.copy"));
    });

    [Fact]
    public void Automatic_saving_sends_the_copy_first_and_the_file_right_behind() => T(async k =>
    {
        await k.Up();
        await k.Ok("commit", k.Box());
        var v = k.R.Platform.Calls.Select(c => c.Verb).ToList();
        Assert.True(v.IndexOf("shot.save") == v.IndexOf("shot.copy") + 1);
        var a = FeatureOptions.Parse(k.Verb("shot.save").Single().ArgsJson);
        Assert.Equal((@"C:\pics\Shots", "Screenshot 2026-11-07 120000.png"), (a.GetProperty("dir").GetString(), a.GetProperty("name").GetString()));
        Assert.Equal(("Screenshot copied", true, false, 5000), (k.Card.Title, k.Card.Saved, k.Card.CanSave, k.Card.LifeMs));
        Assert.Contains("Saved to Shots", k.Card.Status);
        Assert.True(k.R.Logged("saved 400x300 (20 KB, encode 30 ms) to Windows' Screenshots folder; copied;"));
        Assert.DoesNotContain(k.R.Lines, l => l.Contains(@"C:\pics"));
    }, before: k => k.Store.Put(Shot.AutoSaveKey, JsonValue.Create(true)));

    [Fact]
    public void A_copy_that_fails_is_on_the_card_and_Save_still_works() => T(async k =>
    {
        k.R.Platform.Handle("shot.copy", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: shot.copy"));
        await k.Up();
        await k.Ok("commit", k.Box());
        Assert.Equal(("Screenshot not copied", true), (k.Card.Title, k.Card.CanSave));
        Assert.StartsWith("Not copied: ", k.Card.Warn);
        await k.Ok("cardSave", k.S());
        Assert.True(k.Card.Saved);
    });

    [Fact]
    public void A_copy_that_fails_after_the_next_press_is_said_when_that_capture_is_cancelled_or_on_its_card() => T(async k =>
    {
        k.R.Platform.Handle("shot.copy", _ => PlatformReply.Fail(PlatformOutcome.Failed, "it timed out"));
        async Task Late()
        {
            var back = k.R.Platform.Hold("shot.copy");
            await k.Up();
            var first = k.Call("commit", k.Box());
            await k.Up();
            back();
            Assert.True((await first).Ok);
        }
        int cards = k.Sent<ShotCard>(Shot.CardEvent).Count();
        await Late();
        Assert.Equal(cards, k.Sent<ShotCard>(Shot.CardEvent).Count());          // nothing over the open overlay
        await k.Ok("cancel", new() { ["seq"] = k.Seq, ["why"] = "Esc" });
        Assert.Equal(("note", "Capture not copied"), (k.Card.Kind, k.Card.Title));
        await Late();
        k.R.Platform.Answer("shot.copy", """{"w":400,"h":300,"ms":{"total":9}}""");
        await k.Ok("commit", k.Box());
        Assert.Equal(("Screenshot copied", "The capture before this was not copied."), (k.Card.Title, k.Card.Warn));
        await k.Up();
        await k.Ok("commit", k.Box());
        Assert.Null(k.Card.Warn);                                                // said once
    });

    [Fact]
    public void A_slow_save_never_puts_an_older_card_over_a_newer_one() => T(async k =>
    {
        var back = k.R.Platform.Hold("shot.save");
        await k.Up();
        var first = k.Call("commit", k.Box());
        await k.Up();
        await k.Ok("commit", k.Box("text"));                                     // a card that waits for no file
        int newer = k.Card.Seq;
        back();
        Assert.True((await first).Ok);
        Assert.Equal(newer, k.Card.Seq);
        Assert.Contains(k.Verb("shot.release"), c => c.ArgsJson == """{"grab":7}""");   // and its frame is let go
    }, before: k => k.Store.Put(Shot.AutoSaveKey, JsonValue.Create(true)));

    [Fact]
    public void The_cards_Save_cuts_the_same_box_from_the_held_frame_into_the_set_folder() => T(async k =>
    {
        await k.Up();
        await k.Ok("commit", k.Box());
        k.Time.AdvanceMs(3000);
        await k.Ok("cardSave", k.S());
        var a = FeatureOptions.Parse(k.Verb("shot.save").Single().ArgsJson);
        Assert.Equal((7, 100, 400, @"D:\my shots", "Screenshot 2026-11-07 120000.png"),
            (a.GetProperty("grab").GetInt32(), a.GetProperty("x").GetInt32(), a.GetProperty("w").GetInt32(), a.GetProperty("dir").GetString(), a.GetProperty("name").GetString()));
        Assert.Equal((1, "Saved to Shots", true, false, 4000), (k.Card.Seq, k.Card.Title, k.Card.Saved, k.Card.CanSave, k.Card.LifeMs));
        var again = await k.Call("cardSave", k.S());
        Assert.True(again.Ok && again.Result.GetProperty("already").GetBoolean());
        Assert.Single(k.Verb("shot.save"));
    }, before: k => k.Store.Put(Shot.SaveDirKey, JsonValue.Create(@"D:\my shots")));

    [Fact]
    public void A_save_that_fails_says_why_and_can_be_tried_again() => T(async k =>
    {
        k.R.Platform.Handle("shot.save", _ => PlatformReply.Fail(PlatformOutcome.Failed, "Mantle timed out"));
        await k.Up();
        await k.Ok("commit", k.Box());
        await k.No("cardSave", k.S());
        Assert.Equal((true, "Try again", 6000), (k.Card.CanSave, k.Card.SaveLabel, k.Card.LifeMs));
        Assert.Equal("Not saved: Mantle took too long to answer: take it again", k.Card.Warn);
        k.R.Platform.Answer("shot.save", """{"path":"C:\\pics\\Shots\\a.png","name":"a.png","w":400,"h":300,"bytes":10,"ms":{"encode":1,"total":2}}""");
        await k.Ok("cardSave", k.S());
        Assert.Equal((true, (string?)null), (k.Card.Saved, k.Card.Warn));
    });

    [Fact]
    public void Without_a_known_folder_the_save_says_so_and_the_copy_is_unharmed() => T(async k =>
    {
        await k.Up();
        await k.Ok("commit", k.Box());
        Assert.Empty(k.Verb("shot.save"));
        Assert.Equal(("Screenshot copied", "Not saved: the Screenshots folder is not known yet"), (k.Card.Title, k.Card.Warn));
    }, before: k =>
    {
        k.Store.Put(Shot.AutoSaveKey, JsonValue.Create(true));
        k.R.Platform.Handle("shot.folder", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no answer"));
    });

    [Fact]
    public void A_sidecar_without_the_screenshot_commands_is_said_at_start() => T(k =>
    {
        Assert.Equal((false, ShotWords.VerbsMissing), (k.Piece.Ok, k.Piece.Reason));
        return Task.CompletedTask;
    }, before: k => k.R.Platform.Handle("shot.folder", _ => PlatformReply.Fail(PlatformOutcome.Failed, "unknown command: shot.folder")));

    // ---- the card ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Open_show_in_folder_and_copy_path_need_a_saved_file_and_a_failure_is_on_the_card() => T(async k =>
    {
        Directory.CreateDirectory(k.Tmp);
        var file = Path.Combine(k.Tmp, "a.png");
        File.WriteAllText(file, "x");
        k.R.Platform.Answer("shot.save", $$$"""{"path":{{{JsonValue.Create(file)!.ToJsonString()}}},"name":"a.png","w":400,"h":300,"bytes":10,"ms":{"encode":1,"total":2}}""");
        await k.Up();
        await k.Ok("commit", k.Box());
        foreach (var c in new[] { "cardOpen", "cardFolder", "cardCopyPath" }) Assert.Equal(ShotWords.NothingSaved, await k.No(c, k.S()));
        await k.Ok("cardSave", k.S());
        await k.Ok("cardOpen", k.S());
        await k.Ok("cardFolder", k.S());
        await k.Ok("cardCopyPath", k.S());
        Assert.Equal(new[] { "file " + file, "folder " + file }, k.Opened);
        Assert.Equal(new[] { file }, k.Clip.Texts);
        k.OpenFails = "no app opens it";
        await k.No("cardOpen", k.S());
        Assert.Equal("Not opened: no app opens it", k.Card.Warn);
        File.Delete(file);
        await k.No("cardFolder", k.S());
        Assert.Contains("not there any more", k.Card.Warn);
        Assert.False(k.R.Logged(file));
    });

    [Fact]
    public void A_card_that_never_says_it_went_is_put_away_25_s_after_its_life_and_a_held_one_after_10_min() => T(async k =>
    {
        await k.Up();
        await k.Ok("commit", k.Box());
        await k.Ok("cardHold", new() { ["seq"] = 1, ["held"] = true });
        k.Time.AdvanceMs(500_000);
        Assert.Empty(k.Verb("shot.release"));
        await k.Ok("cardHold", new() { ["seq"] = 1, ["held"] = false, ["left"] = 2000 });
        k.Time.AdvanceMs(26_999);
        Assert.Empty(k.Verb("shot.release"));
        k.Time.AdvanceMs(1);
        Assert.Single(k.Verb("shot.release"));
        Assert.Equal(ShotWords.Backstop, k.Last<ShotCardClear>(Shot.CardClearEvent).Why);
    });

    [Fact]
    public void A_new_press_puts_the_old_card_away_after_asking_for_the_new_frame() => T(async k =>
    {
        await k.Up();
        await k.Ok("commit", k.Box());
        k.Press();
        Assert.Equal((1, "a new capture"), (k.Last<ShotCardClear>(Shot.CardClearEvent).Seq, k.Last<ShotCardClear>(Shot.CardClearEvent).Why));
        var v = k.R.Platform.Calls.Select(c => c.Verb).ToList();
        Assert.True(v.LastIndexOf("shot.release") > v.LastIndexOf("shot.grab"));
        Assert.Equal("""{"grab":7}""", k.Verb("shot.release").Single().ArgsJson);
    });

    // ---- Copy text ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Copy_text_reads_the_box_copies_plain_text_and_lets_the_frame_go() => T(async k =>
    {
        k.R.Platform.Answer("shot.ocr", """{"lines":[{"text":"hello there","words":[{"text":"hello","x":0,"y":0,"w":40,"h":12},{"text":"there","x":46,"y":0,"w":40,"h":12}]}],"language":"en-US","ms":{"total":30}}""");
        await k.Up();
        await k.Ok("commit", k.Box("text"));
        Assert.Equal("captured (Copy text)", k.End.Why);
        Assert.Empty(k.Verb("shot.copy"));
        Assert.Single(k.Verb("shot.ocr"));
        Assert.Single(k.Verb("shot.release"));
        Assert.Equal(new[] { "hello there" }, k.Clip.Texts);
        Assert.Equal(("text", false, 5000), (k.Card.Kind, k.Card.CanSave, k.Card.LifeMs));
        Assert.DoesNotContain(k.R.Lines, l => l.Contains("hello"));
    });

    [Fact]
    public void Text_that_cannot_be_read_is_a_card() => T(async k =>
    {
        k.R.Platform.Handle("shot.ocr", _ => PlatformReply.Fail(PlatformOutcome.Failed, "it timed out"));
        await k.Up();
        await k.Ok("commit", k.Box("text"));
        Assert.Equal("Text not copied", k.Card.Title);
        Assert.NotNull(k.Card.Warn);
        Assert.Empty(k.Clip.Texts);
        Assert.Single(k.Verb("shot.release"));
    });

    // ---- recording ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Without_a_recorder_Record_is_refused_with_the_reason() => T(async k =>
    {
        Assert.Equal(ScreenshotFeature.NoRecorder, await k.No("start", new() { ["record"] = true }));
        Assert.Empty(k.Verb("shot.grab"));
        await k.Up();
        Assert.Equal(ScreenshotFeature.NoRecorder, await k.No("record", new() { ["on"] = true }));
    });

    [Fact]
    public void Record_puts_the_overlay_away_first_then_hands_the_area_over_and_a_press_stops_it() => T(async k =>
    {
        await k.Ok("start", new() { ["record"] = true });
        Assert.True(k.Last<ShotFrame>(Shot.FrameEvent).Record is { On: true, Available: true });
        await k.Ready(); await k.Shown();
        await k.Ok("commit", k.Box(record: true));
        Assert.Equal("recording", k.End.Why);
        Assert.Single(k.Verb("shot.release"));
        Assert.Equal(new PxRect(100, 50, 400, 300), k.Rec!.Started.Single().Rect);
        Assert.Contains("already running", await k.No("start", new() { ["record"] = true }));
        k.Press("PrintScreen");
        Assert.Equal(new[] { "PrintScreen" }, k.Rec.Stopped);
        Assert.Single(k.Verb("shot.grab"));
    }, before: k => k.Rec = new Recorder());

    [Fact]
    public void Nothing_is_recorded_until_the_overlay_is_off_the_screen() => T(async k =>
    {
        k.SaysGone = false;
        await k.Up();
        await k.Ok("record", new() { ["on"] = true });
        int seq = k.Seq;
        var commit = k.Call("commit", k.Box(record: true));
        await Task.Delay(5);
        Assert.Equal("recording", k.End.Why);
        await k.Call(Shot.GoneCmd, new() { ["seq"] = seq + 5 });   // another overlay's word
        await Task.Delay(5);
        Assert.Empty(k.Rec!.Started);
        await k.Ok(Shot.GoneCmd, new() { ["seq"] = seq });
        Assert.True((await commit).Ok);
        Assert.Single(k.Rec.Started);
        Assert.True(k.R.Logged("the overlay was off the screen after"));

        // an overlay that never says so is not waited for longer than a second
        await k.Rec.StopAsync("test");
        await k.Up();
        await k.Ok("record", new() { ["on"] = true });
        commit = k.Call("commit", k.Box(record: true));
        k.Time.AdvanceMs(900);
        await Task.Delay(5);
        Assert.Single(k.Rec.Started);
        k.Time.AdvanceMs(200);
        Assert.True((await commit).Ok);
        Assert.Equal(2, k.Rec.Started.Count);
        Assert.True(k.R.Logged("the overlay did not say it was gone within 1 s"));
    }, before: k => k.Rec = new Recorder());

    [Fact]
    public void A_new_capture_opened_while_the_overlay_leaves_is_not_recorded_over() => T(async k =>
    {
        k.SaysGone = false;
        await k.Up();
        await k.Ok("record", new() { ["on"] = true });
        int seq = k.Seq;
        var commit = k.Call("commit", k.Box(record: true));
        await Task.Delay(5);
        k.Press();
        await k.Ok(Shot.GoneCmd, new() { ["seq"] = seq });
        Assert.Equal("a new capture was opened first", (await commit).Error);
        Assert.Empty(k.Rec!.Started);
        Assert.True(k.Seq > seq);
    }, before: k => k.Rec = new Recorder());

    [Fact]
    public void A_recorder_that_refuses_is_a_card() => T(async k =>
    {
        await k.Up();
        await k.Ok("record", new() { ["on"] = true });
        await k.No("commit", k.Box(record: true));
        Assert.Equal(("Recording not started", "The encoder is busy"), (k.Card.Title, k.Card.Warn));
    }, before: k => k.Rec = new Recorder { Refuse = "the encoder is busy" });

    // ---- frames on disk, stop, --test --------------------------------------------------------------------------------

    [Fact]
    public void Frames_a_crash_left_are_deleted_at_start_and_nothing_else_is() => T(k =>
    {
        var dir = Path.Combine(k.Tmp, "mantle-shot");
        Assert.Equal(new[] { "notes.txt" }, Directory.GetFiles(dir).Select(Path.GetFileName));
        Assert.True(k.R.Logged("deleted 2 frozen frame file(s) a previous run left behind"));
        return Task.CompletedTask;
    }, before: k =>
    {
        var dir = Directory.CreateDirectory(Path.Combine(k.Tmp, "mantle-shot")).FullName;
        foreach (var f in new[] { "mantle-shot-1-0.bmp", "clip-3.png", "notes.txt" }) File.WriteAllText(Path.Combine(dir, f), "x");
    });

    [Fact]
    public void Stopping_ends_the_capture_and_lets_the_frame_go() => T(async k =>
    {
        await k.Up();
        await k.R.Host.StopAllAsync("Mantle is quitting");
        Assert.Single(k.Sent<ShotEnd>(Shot.EndEvent));
        Assert.Single(k.Verb("shot.release"));
        Assert.Contains("is stopped", await k.No("start"));
        Assert.Single(k.Verb("shot.grab"));
    });

    [Fact]
    public void A_test_instance_reads_no_screen_writes_no_clipboard_opens_nothing_and_saves_under_temp() => T(async k =>
    {
        await k.Ok("start");
        var g = FeatureOptions.Parse(k.Verb("shot.grab").Single().ArgsJson);
        Assert.True(g.GetProperty("synthetic").GetBoolean());
        Assert.Equal(Path.Combine(k.Tmp, "mantle-shot-test"), g.GetProperty("dir").GetString());
        Assert.Empty(k.Verb("foreground"));
        await k.Ready(); await k.Shown();
        await k.Ok("commit", k.Box());
        Assert.True(FeatureOptions.Parse(k.Verb("shot.copy").Single().ArgsJson).GetProperty("dryRun").GetBoolean());
        Assert.Equal(1234, k.Card.LifeMs);
        await k.Ok("cardSave", k.S());
        Assert.StartsWith(k.Tmp, FeatureOptions.Parse(k.Verb("shot.save").Single().ArgsJson).GetProperty("dir").GetString());
        await k.Ok("cardOpen", k.S());
        await k.Ok("cardCopyPath", k.S());
        await k.TwoFallbacks();
        Assert.Empty(k.Opened);
        Assert.Empty(k.Clip.Texts);
        Assert.Contains("in 2 s", k.Piece.Reason);
    }, before: k => { k.Env[ScreenshotFeature.TestCardVar] = "1234"; k.Env[ScreenshotFeature.TestRetakeVar] = "1500,3000"; }, test: true);
}
