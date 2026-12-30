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
using Mantle.Core.Features.Screenshot;
using Mantle.Core.Features.ScreenRec;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.ScreenRec;

// lane rec-1221: the feature through its real commands, with a recorder that is a script. The real recorder runs in Mantle.UiTests/ScreenRec.
public sealed partial class ScreenRecFeatureTests
{
    const string Ready = "{\"ev\":\"ready\",\"w\":640,\"h\":480,\"fps\":30,\"encoder\":{\"name\":\"Fake H264\",\"hardware\":true},\"border\":\"off\",\"audio\":{\"system\":\"on\",\"mic\":\"off\"}}\n";
    const string Started = "{\"ev\":\"started\",\"ms\":120}\n";
    const string Done = "{\"ev\":\"done\",\"why\":\"stop\",\"path\":\"D:\\\\v\\\\Captures\\\\Recording A.mp4\",\"name\":\"Recording A.mp4\",\"secs\":5,\"frames\":150,\"late\":1,\"bytes\":2097152,\"w\":640,\"h\":480}\n";

    sealed class Proc : ISidecarProcess
    {
        public required ISidecarSink Sink;
        public readonly List<string> Lines = new();
        public bool Ended, Killed;
        public string? Refuse;
        public int Pid => 77;
        public bool HasExited => Killed;
        public bool TryWriteLine(string line, Action<string> onFailed, out string? reason) { reason = Refuse; if (Refuse != null) return false; Lines.Add(line); return true; }
        public void EndInput() => Ended = true;
        public void Kill() => Killed = true;
        public void Say(string s) => Sink.Stdout(this, s);
        public void Exit(int code) => Sink.Exited(this, code);
    }

    sealed class Launcher : ISidecarLauncher
    {
        public readonly List<Proc> Made = new();
        public readonly List<string> Args = new();
        public string? Fails, Refuses;
        public ISidecarProcess Start(string exe, IReadOnlyList<string> args, ISidecarSink sink)
        {
            if (Fails != null) throw new SaidException(Fails);
            Args.Add(string.Join(' ', args));
            var p = new Proc { Sink = sink, Refuse = Refuses };
            Made.Add(p);
            return p;
        }
    }

    sealed class Files : IRecFiles
    {
        public string? DirFails;
        public bool Gone;
        public readonly List<string> Dirs = new(), Left = new();
        public string? MakeDir(string dir) { Dirs.Add(dir); return DirFails; }
        public bool Exists(string path) => !Gone;
        public IReadOnlyList<string> Unfinished(string dir) => Left;
    }

    sealed class Kit
    {
        public required Rig R;
        public readonly Launcher L = new();
        public readonly Files F = new();
        public readonly List<string> Shell = new();
        public string? ShellFails;
        public string Videos = @"D:\v";
        public int Picks;
        public string? PickWhy;
        public RegionRecorder Join = null!;
        public int News;
        public Proc P => L.Made[^1];
        public MemoryStore Store => R.Stores.Get(@"features\screenrec.json");
        public ValueTask<CommandResult> Do(string cmd, string args = "{}") => R.Bus.CallAsync("screenrec." + cmd, JsonNode.Parse(args)!.AsObject());
        public JsonElement View => (JsonElement)R.Events.ReplayValue("screenrec.view")!;
        public JsonElement Sent(string ev) => (JsonElement)R.Events.Published.Last(e => e.Name == "screenrec." + ev).Payload!;
        public string Show => View.GetProperty("show").GetString()!;
        public string Phase => View.GetProperty("phase").GetString()!;
        public JsonElement Words => View.GetProperty("words");

        public async Task<CommandResult> Begin(string args = "{\"kind\":\"window\",\"hwnd\":\"42\"}")
        {
            ValueTask<CommandResult> t = Do("start", args);
            await Until(() => L.Made.Count > 0 && Phase == "starting");
            P.Say(Ready + Started);
            return await t;
        }

        public async Task Until(Func<bool> done)
        {
            for (int i = 0; i < 1500; i++) { if (done()) return; await Task.Delay(1); }
            Assert.Fail("never happened; the view is " + View);
        }
    }

    static void T(Func<Kit, Task> body, bool test = false, bool picker = true, bool exe = true, string? standIn = null, Action<Kit>? before = null) => HostLoop.Run(async (_, time) => {
        var r = new Rig(time, test);
        var k = new Kit { R = r };
        r.Platform.Start();
        r.Platform.Answer("gamemode.scan", "{\"fg\":{\"exe\":\"notepad.exe\"},\"procs\":[]}");
        r.Platform.Answer("shot.owner", "{\"ok\":true,\"owners\":[{\"window\":\"42\",\"exists\":true,\"pid\":9,\"exe\":\"notepad.exe\"}]}");
        r.Platform.Answer("files.clip.set", "{}");
        var h = new ScreenRecFeature.Host(k.L, @"C:\app\Mantle.Sidecar.exe", HostClock.Inline(time), k.F, picker ? () => { k.Picks++; return Task.FromResult(k.PickWhy); } : null,
            (p, folder) => { k.Shell.Add((folder ? "folder " : "open ") + Path.GetFileName(p)); return k.ShellFails; }, standIn, () => k.Videos, _ => exe);
        k.Join = new RegionRecorder(r.Bus, r.Events, r.Lines.Add);
        k.Join.Changed += () => k.News++;
        before?.Invoke(k);
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(ScreenRecFeature).GetCustomAttribute<FeatureAttribute>()!, () => new ScreenRecFeature(h), ScreenRecFeature.Options) });
        await r.Host.Installed;
        await body(k);
    });

    [Fact]
    public void Idle_costs_nothing() => T(async k => {
        await k.Do("state");
        k.R.Time.AdvanceMs(9000);
        await Task.Delay(5);
        Assert.Empty(k.L.Made);
        Assert.Equal(("idle", "none"), (k.Phase, k.Show));
        Assert.Equal(0, k.R.Time.PendingTimers);
    });

    [Fact]
    public void Start_to_saved() => T(async k => {
        CommandResult a = await k.Begin("{\"kind\":\"region\",\"rect\":{\"x\":10,\"y\":20,\"w\":300,\"h\":200}}");
        Assert.True(a.Ok, a.Error);
        Assert.Equal((640, 480, 30), (a.Result.GetProperty("w").GetInt32(), a.Result.GetProperty("h").GetInt32(), a.Result.GetProperty("fps").GetInt32()));
        Assert.Equal(0, a.Result.GetProperty("startMs").GetInt64());
        Assert.Equal("--record", k.L.Args.Single());
        JsonNode spec = JsonNode.Parse(k.P.Lines[0])!;
        Assert.Equal(("monitor", 30, true, false), ((string)spec["mode"]!, (int)spec["fps"]!, (bool)spec["audio"]!, (bool)spec["mic"]!));
        Assert.Equal(@"D:\v\Captures\Recording 2026-11-07 120000.mp4", (string)spec["out"]!);
        Assert.Equal(new[] { @"D:\v\Captures" }, k.F.Dirs);
        Assert.Equal(("recording", "pill"), (k.Phase, k.Show));
        Assert.Equal(300, k.View.GetProperty("rect").GetProperty("w").GetInt32());
        // one recording at a time, and the running one is untouched
        CommandResult two = await k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}");
        Assert.Equal((false, "a recording is already running: press Win+Shift+S or Stop to end it"), (two.Ok, two.Error));
        Assert.Equal("pill", k.Show);

        k.P.Say("{\"ev\":\"tick\",\"secs\":5,\"fra");
        k.P.Say("mes\":150,\"late\":1,\"bytes\":2000}\n");
        Assert.Equal("0:05", k.View.GetProperty("clock").GetString());
        await k.Do("pillStop");
        Assert.Equal(("stopping", "stop"), (k.Phase, k.P.Lines[1]));
        await k.Do("pillStop");
        Assert.Equal(2, k.P.Lines.Count);
        k.P.Say(Done);
        k.P.Exit(0);
        Assert.Equal(("done", "card"), (k.Phase, k.Show));
        Assert.True(k.P.Ended);
        Assert.Equal("0:05 · 640 × 480 · 2.0 MB", k.Words.GetProperty("detail").GetString());
        Assert.True(k.R.Logged("saved Recording A.mp4: 0:05, 150 frames (1 late), 2.0 MB"));
        Assert.True(k.R.Logged("recording 640 x 480 at 30 fps with Fake H264; capture border off; sound on, microphone off"));
        Assert.True(k.R.Logged("recording, 0 ms after the ask"));
        Assert.False(k.View.TryGetProperty("path", out _));
        await k.Do("cardClose");
        Assert.Equal(("idle", "none"), (k.Phase, k.Show));

        // a whole screen, with an encoder that is not in hardware; the command's own stop
        Assert.False((await k.Do("stop")).Result.GetProperty("stopped").GetBoolean());
        ValueTask<CommandResult> t = k.Do("start", "{\"kind\":\"screen\",\"rect\":{\"x\":0,\"y\":0,\"w\":1920,\"h\":1080}}");
        await k.Until(() => k.L.Made.Count == 2 && k.Phase == "starting");
        k.P.Say(Ready.Replace("\"hardware\":true", "\"hardware\":false") + Started);
        Assert.True((await t).Ok);
        spec = JsonNode.Parse(k.P.Lines[0])!;
        Assert.Equal(("monitor", 960, 540), ((string)spec["mode"]!, (int)spec["x"]!, (int)spec["y"]!));
        Assert.Equal((0, 0, 1920, 1080), ((int)spec["crop"]!["x"]!, (int)spec["crop"]!["y"]!, (int)spec["crop"]!["w"]!, (int)spec["crop"]!["h"]!));
        Assert.True(k.R.Logged("with Fake H264 (software); capture border off"));
        Assert.True((await k.Do("stop")).Result.GetProperty("stopped").GetBoolean());
    });

    [Fact]
    public void The_settings_reach_the_recorder() => T(async k => {
        Assert.Equal(new[] {
            "fps|Frame rate|30|60 is smoother for fast motion and makes bigger files|",
            "audio|Record the sound playing on this PC|True|Whatever you hear while recording, in the video|",
            "mic|Record the microphone too|False|Your default microphone, mixed in with the PC's sound|",
            "saveDir|Save recordings to||Where every recording is saved as an MP4|Videos\\Captures",
        }, ScreenRecFeature.Options.Select(o => $"{o.Key}|{o.Label}|{o.Default}|{o.Help}|{o.DefaultLabel}"));
        Assert.Equal(new[] { "30: 30 frames a second", "60: 60 frames a second" }, ScreenRecFeature.Options[0].Choices!.Select(c => $"{c.Value}: {c.Label}"));
        k.Store.Put("fps", "60"); k.Store.Put("audio", false); k.Store.Put("mic", true); k.Store.Put("saveDir", @"E:\my videos");
        await k.Begin();
        JsonNode s = JsonNode.Parse(k.P.Lines[0])!;
        Assert.Equal((60, false, true), ((int)s["fps"]!, (bool)s["audio"]!, (bool)s["mic"]!));
        Assert.StartsWith(@"E:\my videos\Recording ", (string)s["out"]!);
        Assert.Equal(("window", "42"), ((string)s["mode"]!, (string)s["hwnd"]!));
    });

    [Fact]
    public void The_cards_buttons() => T(async k => {
        Assert.Equal("there is no saved recording to open", (await k.Do("cardOpen")).Error);
        await k.Begin();
        Assert.Equal("a recording is running: its pill stays", (await k.Do("cardClose")).Error);
        k.P.Say(Done);
        Assert.True((await k.Do("cardOpen")).Ok);
        Assert.True((await k.Do("cardFolder")).Ok);
        Assert.Equal(new[] { "open Recording A.mp4", "folder Recording A.mp4" }, k.Shell);
        Assert.True((await k.Do("cardCopy")).Ok);
        Assert.Contains("Recording A.mp4", k.R.Platform.Calls.Single(c => c.Verb == "files.clip.set").ArgsJson);
        k.R.Platform.Handle("files.clip.set", _ => PlatformReply.Fail(PlatformOutcome.Failed, "it is busy"));
        Assert.Equal("Windows did not take it onto the clipboard (it is busy)", (await k.Do("cardCopy")).Error);
        Assert.Equal("card", k.Show);
        k.ShellFails = "no app opens MP4";
        Assert.Equal("Windows could not open it: no app opens MP4", (await k.Do("cardOpen")).Error);
        k.F.Gone = true;
        Assert.Equal("the file is not there any more (moved or deleted)", (await k.Do("cardFolder")).Error);
    });

    async Task Refused(Kit k, string why, string args = "{\"kind\":\"window\",\"hwnd\":\"42\"}")
    {
        CommandResult a = await k.Do("start", args);
        Assert.False(a.Ok);
        Assert.Contains(why, a.Error);
        Assert.Equal("card", k.Show);
        Assert.Equal("Not recording", k.Words.GetProperty("title").GetString());
        Assert.Contains(why, k.Words.GetProperty("detail").GetString());
        Assert.True(k.Words.GetProperty("warn").GetBoolean());
        Assert.False(k.View.GetProperty("active").GetBoolean());
    }

    [Fact]
    public void Every_refusal_says_why_and_starts_nothing() => T(async k => {
        await Refused(k, "too small to record", "{\"kind\":\"region\",\"rect\":{\"x\":0,\"y\":0,\"w\":20,\"h\":20}}");
        k.R.Platform.Handle("gamemode.scan", _ => PlatformReply.Fail(PlatformOutcome.Failed, "it took too long"));
        await Refused(k, "Mantle could not check for a game in front (it took too long), so it did not record");
        k.R.Platform.Answer("gamemode.scan", "{\"fg\":{\"pid\":5,\"exe\":\"VALORANT-Win64-Shipping.exe\"},\"procs\":[]}");
        await Refused(k, "VALORANT-Win64-Shipping.exe is in front, and Mantle never records games. Game Bar records games: press Win+Alt+R");
        k.R.Platform.Answer("gamemode.scan", "{\"fg\":{\"exe\":\"notepad.exe\"},\"procs\":[]}");
        k.R.Platform.Answer("shot.owner", "{\"owners\":[{\"window\":\"42\",\"exists\":true,\"pid\":9,\"exe\":\"VALORANT.exe\"}]}");
        await Refused(k, "that window is VALORANT.exe, a game, and Mantle never records games. Game Bar records games: press Win+Alt+R");
        Assert.All(k.R.Platform.Calls.Where(c => c.Verb == "gamemode.scan"), c => Assert.Equal(1500, c.Timeout.TotalMilliseconds));
        Assert.All(k.R.Platform.Calls.Where(c => c.Verb == "shot.owner"), c => Assert.Equal(1000, c.Timeout.TotalMilliseconds));
        k.R.Platform.Answer("shot.owner", "{\"owners\":[{\"window\":\"42\",\"exists\":false}]}");
        await Refused(k, "that window closed before the recording could start");
        k.R.Platform.Handle("shot.owner", _ => PlatformReply.Fail(PlatformOutcome.Failed, "no answer in time"));
        await Refused(k, "could not check whose window that is (no answer in time)");
        k.R.Platform.Answer("shot.owner", "{\"owners\":[{\"window\":\"42\",\"exists\":true,\"pid\":9,\"exe\":\"notepad.exe\"}]}");
        k.F.DirFails = "access is denied";
        await Refused(k, @"the folder D:\v\Captures could not be made (access is denied): pick another in Mantle Settings > Screen recording");
        k.F.DirFails = null;
        k.Videos = "";
        await Refused(k, "Windows did not say where the Videos folder is: pick a folder in Mantle Settings > Screen recording");
        k.Videos = @"D:\v";
        k.L.Fails = "Windows blocked it";
        await Refused(k, "the recorder did not start (Windows blocked it)");
        Assert.Empty(k.L.Made);
        k.L.Fails = null;
        k.L.Refuses = "stdin is closed";
        await Refused(k, "the recorder did not start (stdin is closed)");
        Assert.True(k.P.Killed);
    });

    [Fact]
    public void A_recorder_that_fails_says_so_on_the_card() => T(async k => {
        // before the first frame: its own words (no encoder)
        ValueTask<CommandResult> t = k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}");
        await k.Until(() => k.Phase == "starting");
        k.P.Say("{\"ev\":\"error\",\"error\":\"no H.264 encoder would start\"}\n");
        k.P.Exit(3);
        Assert.Equal("no H.264 encoder would start", (await t).Error);
        Assert.Equal("Recording not saved", k.Words.GetProperty("title").GetString());
        // a crash half way
        await k.Begin();
        k.P.Sink.Stderr(k.P, "boom");
        k.P.Exit(-5);
        Assert.Equal("the recorder stopped unexpectedly (exit -5)", k.Words.GetProperty("detail").GetString());
        Assert.True(k.R.Logged("boom"));
        // no first frame in 12 s
        t = k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}");
        await k.Until(() => k.L.Made.Count == 3 && k.Phase == "starting");
        k.R.Time.AdvanceMs(ScreenRecEngine.StartWaitMs);
        Assert.Equal("the recorder never got a first frame from Windows, so nothing was saved", (await t).Error);
        Assert.True(k.P.Killed);
        // no end in 15 s
        await k.Begin();
        await k.Do("stop");
        k.R.Time.AdvanceMs(ScreenRecEngine.StopWaitMs);
        Assert.Contains("did not finish the file in time", k.Words.GetProperty("detail").GetString());
        Assert.Equal("Recording not saved", k.Words.GetProperty("title").GetString());
        Assert.True(k.P.Killed);
        // garbage is not an event
        await k.Begin();
        k.P.Say("not json\n" + Done);
        Assert.True(k.R.Logged("the recorder said something that is not an event: not json"));
        Assert.Equal("done", k.Phase);
    });

    [Fact]
    public void The_recorders_own_reason_to_stop_is_on_the_card() => T(async k => {
        foreach (string why in new[] { "the window closed", "the disk is nearly full", "the display changed" }) {
            await k.Begin();
            k.P.Say(Done.Replace("\"why\":\"stop\"", $"\"why\":\"{why}\""));
            Assert.Equal("Stopped because " + why, k.Words.GetProperty("note").GetString());
        }
    });

    [Fact]
    public void Stopped_while_still_checking_never_starts_a_recorder() => T(async k => {
        ValueTask<CommandResult> t = default, two = default;
        k.R.Platform.Handle("gamemode.scan", args => { two = k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}"); _ = k.Do("stop"); return PlatformReply.Success(JsonDocument.Parse("{\"procs\":[]}").RootElement.Clone()); });
        t = k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}");
        CommandResult a = await t;
        Assert.Equal("it was stopped before it started", a.Error);
        Assert.Equal(ScreenRecEngine.Busy, (await two).Error);   // the slot was taken before the check
        Assert.Empty(k.L.Made);
        Assert.Equal("none", k.Show);
    });

    // ---- what joins it to Win+Shift+S (RegionRecorder) -----------------------------------------------------------------------------

    [Fact]
    public void Nothing_picked_opens_the_overlay_with_Record_on_and_records_nothing_yet() => T(async k => {
        CommandResult a = await k.Do("start", "{\"via\":\"Win+G\"}");
        Assert.True(a.Ok && a.Result.GetProperty("picking").GetBoolean());
        Assert.Equal((1, "idle", "none"), (k.Picks, k.Phase, k.Show));
        Assert.True(k.R.Logged("Win+G: opened Win+Shift+S with Record on"));
        Assert.Empty(k.L.Made);
        // an overlay that did not open is said on the recorder's own card
        k.PickWhy = "the screens could not be read";
        await Refused(k, k.PickWhy, "{}");
        // one that opens takes that card away
        k.PickWhy = null;
        await k.Do("start");
        Assert.Equal("none", k.Show);
        // while one runs, nothing is picked and the running one stays
        await k.Begin();
        Assert.Equal(ScreenRecEngine.Busy, (await k.Do("start")).Error);
        Assert.Equal((3, "pill"), (k.Picks, k.Show));
    });

    [Fact]
    public void With_no_overlay_to_pick_in_a_bare_start_says_so() => T(k => Refused(k, RegionRecorder.NoOverlay, "{}"), picker: false);

    [Fact]
    public void The_overlay_is_asked_over_its_own_command() => T(async k => {
        Assert.Equal(RegionRecorder.NoOverlay, await RegionRecorder.PickAsync(k.R.Bus));
        string? asked = null;
        CommandResult answer = CommandResult.Success();
        using IDisposable c = k.R.Bus.Register(new CommandRegistration("screenshot.start", "test", call => { asked = call.Args.GetRawText(); return new(answer); }));
        Assert.Null(await RegionRecorder.PickAsync(k.R.Bus));
        Assert.Equal("{\"record\":true}", asked);
        answer = CommandResult.Fail("resting");
        Assert.Equal("resting", await RegionRecorder.PickAsync(k.R.Bus));
    });

    [Fact]
    public void The_overlay_knows_whether_it_can_record() => T(async k => {
        Assert.Equal((true, (string?)null, false, 1), (k.Join.Available, k.Join.Why, k.Join.Active, k.News));
        await k.Begin();
        Assert.True(k.Join.Active);
        int news = k.News;
        k.P.Say("{\"ev\":\"tick\",\"secs\":5,\"frames\":150,\"late\":1,\"bytes\":2000}\n");
        Assert.Equal(news, k.News);   // a tick is no news
        ValueTask<string?> stop = k.Join.StopAsync("Win+Shift+S");
        Assert.Equal("stop", k.P.Lines[1]);
        k.P.Say(Done);
        k.P.Exit(0);
        Assert.Null(await stop);
        Assert.False(k.Join.Active);
        k.R.Host.SetEnabled("screenrec", false, "test");
        Assert.Equal((false, ScreenRecFeature.Off), (k.Join.Available, k.Join.Why));
        k.R.Host.SetEnabled("screenrec", true, "test");
        Assert.True(k.Join.Available);
        await k.R.Host.StopAllAsync("quit");
        Assert.Equal((false, ScreenRecFeature.Stopped, false), (k.Join.Available, k.Join.Why, k.Join.Active));
    }, before: k => Assert.Equal((false, RegionRecorder.NotRunning), (k.Join.Available, k.Join.Why)));

    [Fact]
    public void Without_the_recorders_program_the_overlay_knows_why() => T(k => {
        Assert.Equal((false, "Mantle.Sidecar.exe is missing, so nothing can be recorded"), (k.Join.Available, k.Join.Why));
        return Task.CompletedTask;
    }, exe: false);

    [Theory]
    [InlineData("area", 0, "region", null)]
    [InlineData("window", 42, "window", "42")]
    [InlineData("desktop", 9, "screen", null)]
    [InlineData("monitor", 9, "screen", null)]
    public void A_selection_becomes_a_start(string kind, long hwnd, string want, string? handle)
    {
        JsonObject o = RegionRecorder.Ask(new PickResult(new PxRect(1, 2, 300, 200), kind, hwnd, "pointer"));
        Assert.Equal((want, handle, $"Win+Shift+S ({kind})"), ((string)o["kind"]!, (string?)o["hwnd"], (string)o["via"]!));
        Assert.Equal((1, 2, 300, 200), ((int)o["rect"]!["x"]!, (int)o["rect"]!["y"]!, (int)o["rect"]!["w"]!, (int)o["rect"]!["h"]!));
    }

    static PickResult Window => new(new PxRect(0, 0, 640, 480), "window", 42, "pointer");

    [Fact]
    public void A_selection_starts_a_recording_and_each_refusal_is_said_once() => T(async k => {
        ValueTask<string?> t = k.Join.StartAsync(Window);
        await k.Until(() => k.L.Made.Count > 0 && k.Phase == "starting");
        k.P.Say(Ready + Started);
        Assert.Null(await t);
        Assert.Equal("pill", k.Show);
        // another one meanwhile: the recorder shows no card for it, so the overlay has to say it
        Assert.Equal(ScreenRecEngine.Busy, await k.Join.StartAsync(Window));
        k.P.Say(Done);
        k.P.Exit(0);
        // the recorder's own card says this one
        k.F.DirFails = "the disk is full";
        Assert.Null(await k.Join.StartAsync(Window));
        Assert.Equal(("card", "Not recording"), (k.Show, k.Words.GetProperty("title").GetString()));
        Assert.True(k.R.Logged("did not start and the recorder said so itself"));
        // switched off in the meantime: no card of the recorder's own
        k.R.Host.SetEnabled("screenrec", false, "test");
        Assert.Equal(ScreenRecFeature.Off, await k.Join.StartAsync(Window));
    });

    [Fact]
    public void Stopped_before_it_began_is_no_refusal() => T(async k => {
        k.R.Platform.Handle("gamemode.scan", args => { _ = k.Do("stop"); return PlatformReply.Success(JsonDocument.Parse("{\"procs\":[]}").RootElement); });
        Assert.Null(await k.Join.StartAsync(Window));
        Assert.Empty(k.L.Made);
        Assert.Equal("none", k.Show);
    });

    [Fact]
    public void A_missing_recorder_is_the_features_state() => T(k => {
        Assert.Contains(k.R.Lines, l => l.Contains("Mantle.Sidecar.exe is missing, so nothing can be recorded"));
        return Task.CompletedTask;
    }, exe: false);

    [Fact]
    public void A_test_run_refuses_without_a_stand_in() => T(k => Refused(k, ScreenRecCore.NoStandIn), test: true);

    [Fact]
    public void A_test_run_records_the_stand_in_whatever_was_picked() => T(async k => {
        k.R.Platform.Answer("shot.owner", "{\"owners\":[{\"window\":\"55\",\"exists\":true,\"pid\":66,\"exe\":\"standin.exe\"}]}");
        await k.Begin("{\"kind\":\"screen\",\"rect\":{\"x\":0,\"y\":0,\"w\":1920,\"h\":1080}}");
        JsonNode s = JsonNode.Parse(k.P.Lines[0])!;
        Assert.Equal(("window", "55", true, 66), ((string)s["mode"]!, (string)s["hwnd"]!, (bool)s["test"]!, (int)s["allowPid"]!));
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), (string)s["out"]!);
        k.P.Say(Done);
        await k.Do("cardOpen"); await k.Do("cardCopy");
        Assert.Empty(k.Shell);
        Assert.DoesNotContain(k.R.Platform.Calls, c => c.Verb == "files.clip.set");
    }, test: true, standIn: "55:66:640:400");

    [Fact]
    public void Mantle_closing_finishes_the_file_first() => T(async k => {
        await k.Begin();
        Task stop = k.R.Host.StopAllAsync("quit");
        await k.Until(() => k.P.Lines.Count == 2);
        k.P.Say(Done);
        await stop;
        Assert.True(k.R.Logged("the recording was finished and saved as Recording A.mp4"));
        Assert.True(k.R.Logged("; Stopped because Mantle closed"));
        Assert.True(k.P.Ended);
        Assert.False(k.P.Killed);
        Assert.Equal("none", k.Sent("view").GetProperty("show").GetString());
    });

    [Fact]
    public void Switched_off_it_refuses_and_one_that_runs_is_saved() => T(async k => {
        await k.Begin();
        k.R.Host.SetEnabled("screenrec", false, "test");
        await k.Until(() => k.P.Lines.Count == 2);
        Assert.Equal("stop", k.P.Lines[1]);
        k.P.Say(Done);
        k.P.Exit(0);
        Assert.True(k.R.Logged("saved Recording A.mp4"));
        Assert.False(k.View.GetProperty("enabled").GetBoolean());
        CommandResult a = await k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}");
        Assert.Equal((false, "screen recording is switched off in the tray (Mantle Settings > Mantle)"), (a.Ok, a.Error));
        Assert.Single(k.L.Made);
        k.R.Host.SetEnabled("screenrec", true, "test");
        Assert.True((await k.Begin()).Ok);
    });

    [Fact]
    public void While_a_game_rests_Mantle_every_start_is_refused_before_any_check() => T(async k => {
        await k.R.Host.RestAllAsync("a game runs");
        int asked = k.R.Platform.Calls.Count;
        CommandResult a = await k.Do("start", "{\"kind\":\"window\",\"hwnd\":\"42\"}");
        Assert.False(a.Ok);
        Assert.Contains("resting while a game runs", a.Error);
        Assert.Empty(k.L.Made);
        Assert.Equal(asked, k.R.Platform.Calls.Count);
        await k.R.Host.WakeAllAsync("the game exited");
        Assert.True((await k.Begin()).Ok);
    });

    [Fact]
    public void A_game_starting_ends_it_with_no_card_over_the_game() => T(async k => {
        await k.Begin();
        Task rest = k.R.Host.RestAllAsync("a game runs");
        await k.Until(() => k.P.Lines.Count == 2);
        k.P.Say(Done);
        await rest;
        Assert.True(k.R.Logged("finished and saved as Recording A.mp4"));
        Assert.True(k.R.Logged("; Stopped because a game started"));
        Assert.DoesNotContain(k.R.Events.Published, e => e.Name == "screenrec.view" && ((JsonElement)e.Payload!).GetProperty("show").GetString() == "card");
    });

    [Fact]
    public void A_cut_off_recording_is_told_once_and_kept() => T(async k => {
        k.F.Left.Add(@"D:\v\Captures\Recording 2026-01-01 000000.mp4.part");
        k.R.Time.AdvanceMs(8000);
        await k.Until(() => k.Show == "card");
        Assert.Contains("cut off before the video was finished", k.Words.GetProperty("detail").GetString());
        Assert.Contains("Recording 2026-01-01", k.Store.Snapshot().GetProperty(ScreenRecFeature.ToldKey).GetRawText());
    });

    [Fact]
    public void A_cut_off_recording_told_before_stays_quiet() => T(async k => {
        k.F.Left.Add(@"D:\v\Captures\Recording X.mp4.part");
        k.Store.Put(ScreenRecFeature.ToldKey, new JsonArray("Recording X.mp4.part"));
        k.R.Time.AdvanceMs(8000);
        await Task.Delay(40);
        Assert.Equal("none", k.Show);
    });
}
