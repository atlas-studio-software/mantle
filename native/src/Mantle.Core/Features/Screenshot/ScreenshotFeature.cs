using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Ocr;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Screenshot;

/// <summary>
/// SCREENSHOTS (lib/features/screenshot.js), the half without windows: it freezes the screens (shot.grab), hands the
/// pictures to the overlay surface, and turns what the user picked into a clipboard picture, a file or text. The order of
/// one capture and every payload are in <see cref="Shot"/>. This file: the capture. ScreenshotFeature.Heal.cs: Windows'
/// own tool instead, giving the keys back and taking them again. ScreenshotFeature.Card.cs: the commit, the held frame
/// and the card.
///
/// Until the overlay surface says it is up (<c>screenshot.surface</c>) the feature is not healthy, so the host leaves
/// Win+Shift+S and PrintScreen to Windows.
///
/// THE CHORD PATH: only the grab is waited for. The foreground question, the old card's frame, the OCR re-check and the
/// setting reads run beside it, and the one timing line per capture says where the time went.
///
/// PRIVACY: no log line carries a pixel, a title, a path or recognised text: sizes, counts, timings, classes, reasons.
/// --test: the grab is synthetic (never the user's screen), copies are dry runs, saves go under %TEMP%, the foreground is
/// not asked, and nothing is opened.
/// </summary>
[Feature(Shot.Feature, "Screenshots (Win+Shift+S, PrintScreen)", true, Chords = new[] { "Win+Shift+S", "PrintScreen" }, Rest = true)]
public sealed partial class ScreenshotFeature : IFeature
{
    public static readonly IReadOnlyList<FeatureOption> Options = new[]
    {
        new FeatureOption(Shot.ModeKey, "Start in", FeatureOptionKind.Choice, Shot.Rect) {
            Help = "The mode Win+Shift+S opens in; the last one picked is remembered",
            Choices = new[] { new FeatureChoice(Shot.Rect, "Rectangle"), new FeatureChoice(Shot.Window, "Window"), new FeatureChoice(Shot.Full, "Full screen") } },
        new FeatureOption(Shot.AutoSaveKey, "Also save every screenshot automatically", FeatureOptionKind.Bool, false) {
            Help = "Off: a screenshot is copied, and the card's Save button saves it. On: every screenshot is also saved as a PNG" },
        new FeatureOption(Shot.SaveDirKey, "Save screenshots to", FeatureOptionKind.Folder, null) {
            Help = "Where the card's Save button (and saving automatically) puts the PNG", DefaultLabel = "Windows' Screenshots folder" },
    };

    public static readonly TimeSpan GrabTimeout = TimeSpan.FromSeconds(5), CopyTimeout = TimeSpan.FromSeconds(5), SaveTimeout = TimeSpan.FromSeconds(10),
        ReleaseTimeout = TimeSpan.FromSeconds(3), GoneTimeout = TimeSpan.FromSeconds(1), ForegroundTimeout = TimeSpan.FromSeconds(1), FolderTimeout = TimeSpan.FromSeconds(4), TestFolderTimeout = TimeSpan.FromSeconds(15);

    public const string NoRecorder = "this Mantle was started without a screen recorder";
    public const string TestDirVar = "MANTLE_SHOT_TEST_DIR", TestTimeoutVar = "MANTLE_SHOT_TEST_TIMEOUT_MS", TestCardVar = "MANTLE_SHOT_TEST_CARD_MS",
        TestRetakeVar = "MANTLE_SHOT_TEST_RETAKE_MS", TestExpectVar = "MANTLE_SHOT_TEST_EXPECT";

    /// <summary>What the App hands in. The openers answer null, or why it did not open in plain words; one that is not
    /// given refuses with a reason. Nothing is opened in --test, whatever is given.</summary>
    /// <param name="Clipboard">Plain text only: Copy text and Copy path.</param>
    /// <param name="TempDir">%TEMP%; the frame folder is made inside it.</param>
    public sealed record Host(HostClock? Clock = null, IOcrClipboard? Clipboard = null, IRegionRecorder? Recorder = null,
        Func<string, ValueTask<string?>>? OpenUri = null, Func<string, ValueTask<string?>>? OpenFile = null, Func<string, ValueTask<string?>>? ShowInFolder = null,
        string? TempDir = null, Func<string, string?>? Env = null);

    static Host? _configured;
    public static void Configure(Host h) => _configured = h;
    readonly Host? _given;
    public ScreenshotFeature() { }
    public ScreenshotFeature(Host h) { _given = h; }

    /// <summary>One capture, from the chord to the pick.</summary>
    sealed class Session
    {
        public required int Seq;
        public required string Chord;
        public required long T0;
        public readonly HashSet<int> Ready = new();
        public IReadOnlyList<ShotGrabMonitor> Monitors = [];
        public int WindowCount;
        public ShotGrab? Grab;
        public long PrevFg;
        public ShotShellHost? SnipInFront;
        public bool Record, Shown, Verified;
        public string? ShownWhy;
        public double FramedMs, ReadyMs, ShownMs;
        public string ReadyHow = "";
        public IDisposable? HardTimer, ReadyTimer;
    }

    IFeatureContext _ctx = null!;
    Host _h = null!;
    HostClock _clock = null!;
    OcrService _ocr = null!;
    IOcrClipboard _text = null!;
    string _tmp = "", _frames = "";
    bool _test, _stopped, _surfaceUp;
    string? _surfaceWhy = ShotWords.NoSurface, _problem;
    long[] _surfaceWindows = [];
    string? _folder, _folderReason;
    bool _folderKnown;
    int _seq;
    Session? _s;
    (int Seq, TaskCompletionSource<bool> Gone)? _leaving;
    (string Words, long At)? _late;

    double Since(long t0) => _clock.Time.GetElapsedTime(t0).TotalMilliseconds;
    DateTime LocalNow => _clock.Time.GetLocalNow().DateTime;
    string? Env(string name) => _test ? (_h.Env ?? Environment.GetEnvironmentVariable)(name) : null;
    static CommandResult Fail(string why) => CommandResult.Fail(why);
    static ValueTask<CommandResult> Ok(bool ok, string why) => new(ok ? CommandResult.Success() : CommandResult.Fail(why));

    public async ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host();
        _clock = _h.Clock ?? new HostClock();
        _test = ctx.Flags.Test;
        _tmp = _h.TempDir ?? Path.GetTempPath();
        // A test instance runs beside the live shell: its clean-up must never delete the live one's frames.
        _frames = Path.Combine(_tmp, _test ? "mantle-shot-test" : "mantle-shot");
        _text = _h.Clipboard ?? NoOverlayClipboard.Instance;
        _ocr = new OcrService(OcrService.Via(ctx.Platform), _text, ctx.Log, () => _clock.NowMs, _test, Env(TestExpectVar));
        _ocr.Changed += p => Send(Shot.OcrEvent, p);

        ctx.Replay(Shot.StateEvent, () => new ShotNeedSurface(_surfaceUp));
        ctx.Replay(Shot.OcrEvent, () => _ocr.ForPage());
        ctx.Replay(Shot.RecordEvent, RecordState);
        Commands();
        CardCommands();

        ctx.Platform.On("keylate", e => {
            var words = ShotReplies.Str(e.Body, "words") ?? $"a key reached the keyboard hook {ShotReplies.Int(e.Body, "ms")} ms late";
            _late = (words, _clock.NowMs);
        });
        ctx.OnEnabled(on => {
            if (on) { ClearDown("switched back on: the overlay gets another try (the self-healing timer is cleared)"); return; }
            EndAndRelease("switched off");
            Park("switched off");
        });
        ctx.OnChord("Win+Shift+S", chord => _ = StartAsync("Win+Shift+S", false));
        ctx.OnChord("PrintScreen", chord => _ = StartAsync("PrintScreen", false));
        if (_h.Recorder is { } rec) rec.Changed += RecorderChanged;
        Judge();
        Send(Shot.StateEvent, new ShotNeedSurface(_surfaceUp));
        _ocr.AskOnReady(ctx.Platform);
        ctx.Platform.OnReady(() => _ = AskFolderAsync());

        int n = await Task.Run(CleanFrames).ConfigureAwait(true);
        if (n > 0) ctx.Log($"deleted {n} frozen frame file(s) a previous run left behind (a crash skipped its stop)");
    }

    public async ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        if (_h.Recorder is { } rec) rec.Changed -= RecorderChanged;
        _retakeTimer?.Dispose(); _retakeTimer = null;
        int grab = _s?.Grab?.Id ?? 0;
        End(stop.Reason, false);
        if (grab != 0) await ReleaseAsync(0, grab).ConfigureAwait(true);
        if (Unheld() is { } h) {
            Send(Shot.CardClearEvent, new ShotCardClear(h.Seq, stop.Reason));
            if (h.Grab != 0) await ReleaseAsync(h.Seq, h.Grab).ConfigureAwait(true);
        }
        await Task.Run(CleanFrames).ConfigureAwait(true);
    }

    [GeneratedRegex(@"^(mantle-shot-.*\.bmp|clip-\d+.*\.png)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FrameName();

    /// <summary>Frames are pictures of the screen: none may outlive its capture. One in use is deleted by the next grab.</summary>
    int CleanFrames()
    {
        int n = 0;
        try
        {
            Directory.CreateDirectory(_frames);
            foreach (var f in Directory.EnumerateFiles(_frames).Where(f => FrameName().IsMatch(Path.GetFileName(f))).ToList())
                try { File.Delete(f); n++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _clock.Post(() => _ctx.Log($"the frame folder could not be made ({e.GetType().Name}); a capture will say so")); }
        return n;
    }

    // ---- health ------------------------------------------------------------------------------------------------------

    /// <summary>Why a press cannot open a capture now; null = it can.</summary>
    string? Unusable => _problem ?? _surfaceWhy ?? _downWhy;

    void Judge()
    {
        if (_stopped) return;
        if (Unusable is { } why) _ctx.Health(false, why);
        else _ctx.Health(true, _trial == null ? null : ShotWords.OnTrial(_trial, _retakes));
    }

    void Send<T>(string ev, T payload)
    {
        try { _ctx.Broadcast(ev, payload); }
        catch (Exception e) { _ctx.Log($"{ev} did not go out ({e.GetType().Name})"); }
    }

    ShotRecordState RecordState()
    {
        var rec = _h.Recorder;
        bool can = rec is { Available: true };
        return new(_s?.Record == true && can, can, can ? null : rec == null ? NoRecorder : rec.Why ?? "the screen recorder cannot start now");
    }

    void RecorderChanged() => _clock.Post(() => { if (!_stopped) Send(Shot.RecordEvent, RecordState()); });

    async Task AskFolderAsync()
    {
        var f = await _ctx.Platform.CallAsync("shot.folder", null, _test ? TestFolderTimeout : FolderTimeout).ConfigureAwait(true);
        if (_stopped) return;
        _problem = !f.Ok && OcrWords.MissingCommand(f.Error) ? ShotWords.VerbsMissing : null;
        if (f.Ok)
        {
            _folder = ShotReplies.Str(f.Result, "path");
            _folderKnown = ShotReplies.Str(f.Result, "source") == "known folder";
            _folderReason = ShotReplies.Str(f.Result, "reason");
            var to = SaveTarget();
            _ctx.Log(to.Dir != null ? $"saves go to {OcrWords.NoPaths(to.Why)}" : $"saves will fail: {OcrWords.NoPaths(to.Why)}");
        }
        else if (_problem == null) _ctx.Log($"the Screenshots folder could not be read ({OcrWords.NoPaths(f.Error)}); saves will say so");
        Judge();
    }

    // ---- the capture -------------------------------------------------------------------------------------------------

    /// <summary>Null = a capture is open (or the press did its other job: raised it, or stopped a recording); else why not.</summary>
    async Task<string?> StartAsync(string chord, bool record)
    {
        try { return await StartCoreAsync(chord, record).ConfigureAwait(true); }
        catch (Exception e)
        {
            var why = "that did not work: " + PlatformWords.Why(e);
            _ctx.Log($"{chord}: the capture threw ({e.GetType().Name})");
            if (_stopped) return why;
            EndAndRelease("it failed");
            ShowNote(_seq, "Screenshot not taken", ShotWords.Cap(why));
            return why;
        }
    }

    async Task<string?> StartCoreAsync(string chord, bool record)
    {
        long t0 = _clock.Time.GetTimestamp();
        if (_stopped || !_ctx.Enabled) return "Screenshots is off in the tray, so there is no overlay to pick an area or a window in";
        if (_h.Recorder is { Active: true } rec)
        {
            if (record) return "a recording is already running: press Win+Shift+S or Stop to end it";
            if (await rec.StopAsync(chord).ConfigureAwait(true) is { } no)
            {
                no = OcrWords.PlainError(no);
                _ctx.Log($"{chord}: the screen recording did not stop ({OcrWords.NoPaths(no)})");
                if (!_stopped) ShowNote(_seq, "Recording not stopped", ShotWords.Cap(no));
                return no;
            }
            _ctx.Log($"{chord}: stopped the screen recording");
            return null;
        }
        if (Unusable is { } down) { _ctx.Log($"{chord} while down: {down}"); return OcrWords.PlainError(down); }
        if (record && RecordState() is { Available: false } r) return r.Why;

        long carried = 0;
        if (_s is { } old)
        {
            var d = ShotWords.SecondPress(old.Seq, old.Shown, old.Verified, old.Verified ? true : null, old.ShownWhy, Since(old.T0));
            if (d.Raise)
            {
                _ctx.Log($"{chord}: {d.Why}; brought it forward again");
                if (record && !old.Record) { old.Record = true; Send(Shot.RecordEvent, RecordState()); }
                Send(Shot.RevealEvent, new ShotReveal(old.Seq, "pressed again"));
                return null;
            }
            _ctx.Log($"{chord}: {d.Why}; cancelled it and started a new capture");
            carried = old.PrevFg;
            EndAndRelease($"replaced by a new {chord}");
        }

        var s = _s = new Session { Seq = ++_seq, Chord = chord, T0 = t0, Record = record, PrevFg = carried };
        // No capture outlives this, whatever happens below: Esc and a click are not the only way out.
        int hard = int.TryParse(Env(TestTimeoutVar), out var t) && t > 0 ? t : ShotWords.HardMs;
        s.HardTimer = _clock.Later(TimeSpan.FromMilliseconds(hard), () => {
            if (_s != s) return;
            _ctx.Log($"#{s.Seq}: ended: {ShotWords.NotSelected}");
            EndAndRelease(ShotWords.NotSelected);
        });

        // Sent together; only the grab is waited for.
        var args = new JsonObject { ["dir"] = _frames, ["exclude"] = new JsonArray(_surfaceWindows.Select(h => (JsonNode?)JsonValue.Create(h)).ToArray()) };
        if (_test) args["synthetic"] = true;
        var grabbing = _ctx.Platform.CallAsync("shot.grab", args, GrabTimeout);
        if (!_test) _ = AskForegroundAsync(s);
        _ocr.RecheckAtCapture();
        Park("a new capture");
        var g = await grabbing.ConfigureAwait(true);

        if (_s != s)
        {
            // Replaced, cancelled or switched off while Windows was reading the screens: its frame is nobody's.
            if (g.Ok && ShotReplies.Int(g.Result, "grab") is not 0 and var lost) await ReleaseAsync(s.Seq, lost).ConfigureAwait(true);
            return "that capture was replaced";
        }
        if (!g.Ok)
        {
            End("the screen could not be captured");
            if (OcrWords.MissingCommand(g.Error)) { _problem = ShotWords.GrabMissing; Judge(); }
            var why = OcrWords.PlainError(_problem ?? g.Error);
            _ctx.Log($"#{s.Seq} {chord}: the screen could not be captured: {OcrWords.NoPaths(g.Error)}");
            ShowNote(s.Seq, "Screenshot not taken", ShotWords.Cap(why));
            return why;
        }

        var grab = s.Grab = ShotReplies.Grab(g.Result);
        s.Monitors = grab.Monitors;
        s.WindowCount = grab.Windows.Count;
        if (grab.StaleDeleted > 0) _ctx.Log($"#{s.Seq}: the grab deleted {grab.StaleDeleted} older frame file(s)");
        if (s.SnipInFront is { } snip) { StepAside(s, snip); return "Windows' Snipping Tool is open"; }
        if (grab.Monitors.Count == 0)
        {
            _ctx.Log($"#{s.Seq} {chord}: the grab named no screen");
            EndAndRelease("no screen");
            ShowNote(s.Seq, "Screenshot not taken", ShotWords.NoScreens);
            return ShotWords.NoScreens;
        }

        ReadCursor(g.Result, grab, out int cx, out int cy);
        foreach (var m in grab.Monitors) if (m.Why != null) _ctx.Log($"#{s.Seq}: monitor {m.Index}: its picture cannot be used: {m.Why}");
        s.ReadyTimer = _clock.Later(TimeSpan.FromMilliseconds(ShotWords.ReadyMs), () => Reveal(s, "2500 ms passed without every page saying ready"));
        s.FramedMs = Since(s.T0);
        Send(Shot.FrameEvent, new ShotFrame(s.Seq, grab.Id, Mode(),
            grab.Monitors.Select(m => new ShotMonitor(m.Index, m.Rect, m.Primary, m.File, m.Offset, m.File != null ? null : m.Why != null ? ShotWords.Unusable(m.Why) : ShotWords.NoPicture)).ToList(),
            grab.Windows, cx, cy, _ocr.ForPage(), RecordState(), s.T0));
        return null;
    }

    /// <summary>The pointer's place: the grab's own, else the primary screen's middle (the surface reads the live one anyway).</summary>
    static void ReadCursor(JsonElement r, ShotGrab g, out int x, out int y)
    {
        var p = (g.Monitors.FirstOrDefault(m => m.Primary) ?? g.Monitors[0]).Rect;
        (x, y) = (p.X + p.W / 2, p.Y + p.H / 2);
        if (r.TryGetProperty("cursor", out var c) && c.ValueKind == JsonValueKind.Object) (x, y) = (ShotReplies.Int(c, "x"), ShotReplies.Int(c, "y"));
    }

    string Mode() => _ctx.Settings.TryGet(Shot.ModeKey, out var v) && v.ValueKind == JsonValueKind.String && ShotWords.Remembered(v.GetString()) ? v.GetString()! : Shot.Rect;

    /// <summary>Who has the keyboard: to give it back, and to see Windows' own snip already in front. Beside the grab, so
    /// an answer that comes after the overlay is up is not used to step aside.</summary>
    async Task AskForegroundAsync(Session s)
    {
        var f = await _ctx.Platform.CallAsync("foreground", null, ForegroundTimeout).ConfigureAwait(true);
        if (_s != s || !f.Ok || s.Shown) return;
        long h = ShotReplies.Handle(f.Result, "hwnd");
        if (h != 0 && !_surfaceWindows.Contains(h)) s.PrevFg = h;
        if (ShotWords.ShellHost(ShotReplies.Str(f.Result, "exe"), ShotReplies.Str(f.Result, "cls")) is not { Snip: true } snip) return;
        s.SnipInFront = snip;
        if (s.Grab != null) StepAside(s, snip);
    }

    void Reveal(Session s, string how)
    {
        if (_s != s || s.Shown) return;
        s.ReadyTimer?.Dispose(); s.ReadyTimer = null;
        if (s.Ready.Count == 0)
        {
            _ctx.Log($"#{s.Seq} {s.Chord}: {ShotWords.NotDrawn}; the frame was thrown away");
            EndAndRelease("not drawn in time");
            ShowNote(s.Seq, "Screenshot not taken", ShotWords.TooSlow);
            return;
        }
        s.ReadyMs = Since(s.T0);
        s.ReadyHow = how;
        s.Shown = true;
        Send(Shot.RevealEvent, new ShotReveal(s.Seq, how));
    }

    string TimingLine(Session s, double? shown, double? painted) => ShotWords.Timing(s.Seq, s.Chord, ShotWords.Froze(s.Monitors), s.WindowCount,
        s.Grab?.TotalMs ?? 0, s.Grab?.BltMs ?? 0, s.Grab?.WriteMs ?? 0, s.FramedMs, s.ReadyMs, s.ReadyHow, shown, painted);

    /// <summary>Puts the overlay away and forgets the session. Its frame is the caller's to release.</summary>
    void End(string why, bool giveBack = true)
    {
        if (_s is not { } s) return;
        _s = null;
        s.HardTimer?.Dispose();
        s.ReadyTimer?.Dispose();
        Send(Shot.EndEvent, new ShotEnd(s.Seq, why, giveBack ? s.PrevFg : 0));
    }

    void EndAndRelease(string why, bool giveBack = true)
    {
        if (_s is not { } s) return;
        End(why, giveBack);
        if (s.Grab is { Id: not 0 } g) _ = ReleaseAsync(s.Seq, g.Id);   // still in flight: StartCoreAsync releases it
    }

    async Task ReleaseAsync(int seq, int grab)
    {
        var r = await _ctx.Platform.CallAsync("shot.release", new JsonObject { ["grab"] = grab }, ReleaseTimeout).ConfigureAwait(true);
        if (!r.Ok) _ctx.Log($"#{seq}: the frozen frame could not be released ({OcrWords.NoPaths(r.Error)}); the next capture replaces it");
    }

    // ---- the overlay's commands --------------------------------------------------------------------------------------

    /// <summary>The open capture this call is about, or null (a page of an older one).</summary>
    Session? For(CommandCall c) => _s is { } s && ShotReplies.Int(c.Args, "seq") == s.Seq ? s : null;

    void Commands()
    {
        _ctx.Command(Shot.SurfaceCmd, c => {
            bool ok = ShotReplies.Bool(c.Args, "ok");
            _surfaceUp = true;
            if (ok && _surfaceWhy != null) _ctx.Log("the capture overlay is up");
            _surfaceWhy = ok ? null : ShotReplies.Str(c.Args, "why") ?? "the capture overlay could not make its windows";
            _surfaceWindows = c.Args.ValueKind == JsonValueKind.Object && c.Args.TryGetProperty("windows", out var w) && w.ValueKind == JsonValueKind.Array
                ? w.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String && long.TryParse(e.GetString(), out var h) ? h
                    : e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out h) ? h : 0).Where(h => h != 0).ToArray() : [];
            if (!ok) EndAndRelease("the overlay is gone");
            Judge();
            return Ok(true, "");
        });
        _ctx.Command(Shot.ReadyCmd, c => {
            if (For(c) is not { Grab: not null } s) return Ok(false, ShotWords.NotOpen);
            int m = ShotReplies.Int(c.Args, "monitor");
            if (!s.Monitors.Any(x => x.Index == m)) return Ok(false, $"this capture has no screen {m}");
            if (ShotReplies.Str(c.Args, "problem") is { } p) _ctx.Log($"#{s.Seq}: monitor {m}: {OcrWords.NoPaths(p)}");
            s.Ready.Add(m);
            if (s.Shown)
            {
                _ctx.Log($"#{s.Seq}: monitor {m} was ready {Since(s.T0):0} ms after the chord, late");
                Send(Shot.RevealEvent, new ShotReveal(s.Seq, $"monitor {m} was ready late"));
            }
            else if (s.Monitors.All(x => s.Ready.Contains(x.Index))) Reveal(s, "every page painted its frame");
            return Ok(true, "");
        });
        _ctx.Command(Shot.ShownCmd, c => {
            if (For(c) is not { Shown: true } s) return Ok(false, ShotWords.NotOpen);
            string? why = ShotReplies.Str(c.Args, "why");
            if (ShotReplies.Bool(c.Args, "ok")) Verified(s, ShotReplies.Num(c.Args, "ms"));
            else if (s.Verified) LostKeyboard(s, why, c.Args);
            else NotInFront(s, why ?? "it could not be measured", c.Args);
            return Ok(true, "");
        });
        _ctx.Command(Shot.CancelCmd, c => {
            if (For(c) is not { } s) return Ok(false, ShotWords.NotOpen);
            string why = ShotReplies.Str(c.Args, "why") ?? "no reason given";
            if (ShotReplies.Bool(c.Args, "lost")) { LostKeyboard(s, why, c.Args); return Ok(true, ""); }
            _ctx.Log($"#{s.Seq}: cancelled ({OcrWords.NoPaths(why)})");
            EndAndRelease($"cancelled ({why})");
            PayOwed(s.Seq);
            return Ok(true, "");
        });
        _ctx.Command(Shot.GoneCmd, c => {
            if (_leaving is { } l && l.Seq == ShotReplies.Int(c.Args, "seq")) l.Gone.TrySetResult(true);
            return Ok(true, "");   // later than it was waited for is no fault
        });
        _ctx.Command(Shot.ModeCmd, c => Ok(ShotWords.IsMode(ShotReplies.Str(c.Args, "mode")), "that is not a screenshot mode"));
        _ctx.Command(Shot.RecordCmd, c => {
            if (_s is not { } s) return Ok(false, ShotWords.NotOpen);
            bool on = ShotReplies.Bool(c.Args, "on");
            if (on && RecordState() is { Available: false } r) return Ok(false, r.Why!);
            s.Record = on;
            Send(Shot.RecordEvent, RecordState());
            return Ok(true, "");
        });
        _ctx.Command(Shot.StartCmd, async c => {
            var why = await StartAsync("screenshot.start", ShotReplies.Bool(c.Args, "record")).ConfigureAwait(true);
            return why == null ? CommandResult.Success() : Fail(why);
        });
        _ctx.Command(Shot.CommitCmd, async c => {
            try { return await CommitAsync(c).ConfigureAwait(true); }
            catch (Exception e)
            {
                _ctx.Log($"#{ShotReplies.Int(c.Args, "seq")}: the capture threw ({e.GetType().Name})");
                var why = "that did not work: " + PlatformWords.Why(e);
                if (!_stopped) { EndAndRelease("it failed"); ShowNote(ShotReplies.Int(c.Args, "seq"), "Screenshot not taken", ShotWords.Cap(why)); }
                return Fail(why);
            }
        });
    }

    void Verified(Session s, double paintedMs)
    {
        if (s.Verified) return;   // raised again by a second press
        s.Verified = true;
        s.ShownMs = Since(s.T0);
        _ctx.Log(TimingLine(s, s.ShownMs, paintedMs));
        _fallbacks = 0;
        if (_trial != null || _retakes > 0) ClearDown($"#{s.Seq} came forward, so taking the keys back worked: Win+Shift+S and PrintScreen are Mantle's again for good");
    }
}
