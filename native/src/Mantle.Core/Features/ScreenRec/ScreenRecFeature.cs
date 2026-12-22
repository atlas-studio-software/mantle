using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.ScreenRec;

/// <summary>Screen recording (port of lib/features/screenrec.js): an area, a window or a screen into an MP4 with the PC's
/// sound. It owns no chord: Win+Shift+S (Screenshots) and Win+G (Clips) call it.
///
/// COMMANDS (screenrec.*): start {kind:"region"|"window"|"screen", rect:{x,y,w,h} | hwnd} (nothing = the picker), stop, state,
/// pillStop, cardOpen, cardFolder, cardCopy, cardClose, picked {seq, kind, rect | hwnd}, pickShown {seq}, pickEnd {seq, why}.
/// EVENTS: screenrec.view (the whole view, replayed to a late surface), screenrec.pick {seq}.
///
/// FOR SCREENSHOTS (the overlay's Record mode): `screenrec.state` says active / available / why, `screenrec.stop` ends one on a
/// second Win+Shift+S, and a commit calls `screenrec.start` after the overlay is gone.</summary>
[Feature("screenrec", "Screen recording (Record in Win+Shift+S)", true, Rest = true)]
public sealed class ScreenRecFeature : IFeature
{
    public const string ViewEvent = "screenrec.view", PickEvent = "screenrec.pick", ToldKey = "toldUnfinished";
    public const string Off = "screen recording is switched off in the tray (Mantle Settings > Mantle)";
    public const string NoPicker = "this Mantle has no picker window, so say what to record: an area, a window or a screen";

    public static IReadOnlyList<FeatureOption> Options { get; } = new[] {
        new FeatureOption("fps", "Frame rate", FeatureOptionKind.Choice, "30") {
            Help = "60 is smoother for fast motion and makes bigger files",
            Choices = new[] { new FeatureChoice("30", "30 frames a second"), new FeatureChoice("60", "60 frames a second") },
        },
        new FeatureOption("audio", "Record the sound playing on this PC", FeatureOptionKind.Bool, true) { Help = "Whatever you hear while recording, in the video" },
        new FeatureOption("mic", "Record the microphone too", FeatureOptionKind.Bool, false) { Help = "Your default microphone, mixed in with the PC's sound" },
        new FeatureOption("saveDir", "Save recordings to", FeatureOptionKind.Folder, null) { Help = "Where every recording is saved as an MP4", DefaultLabel = "Videos\\Captures" },
    };

    /// <param name="Launcher">starts the recorder. It must NOT be in Mantle's kill-on-close job: when Mantle dies the
    /// recorder's input closes and it finishes the file itself (REC-061)</param>
    /// <param name="Exe">Mantle.Sidecar.exe, or null when it was not found</param>
    /// <param name="Picker">a surface draws the picker</param>
    /// <param name="Shell">opens a file (false) or shows it in its folder (true): null, or why not</param>
    /// <param name="StandIn">MANTLE_REC_TEST_STANDIN, for a test run</param>
    public sealed record Host(ISidecarLauncher? Launcher = null, string? Exe = null, HostClock? Clock = null, IRecFiles? Files = null, bool Picker = false,
        Func<string, bool, string?>? Shell = null, string? StandIn = null, Func<string>? Videos = null, Func<string, bool>? ExeThere = null);

    static Host? _configured;
    public static void Configure(Host host) => _configured = host;

    readonly Host? _given;
    IFeatureContext _ctx = null!;
    ScreenRecEngine _engine = null!;
    Host _h = null!;
    IDisposable? _look;
    bool _stopped;

    public ScreenRecFeature() { }
    public ScreenRecFeature(Host host) => _given = host;

    internal ScreenRecEngine Engine => _engine;

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host();
        HostClock clock = _h.Clock ?? new HostClock();
        bool test = ctx.Flags.Test;
        RecStandIn? standIn = test ? ScreenRecCore.ParseStandIn(_h.StandIn) : null;
        string exe = _h.Exe ?? "Mantle.Sidecar.exe";
        _engine = new ScreenRecEngine(new ScreenRecWorld(clock, _h.Launcher ?? new NoLauncher(), exe, _h.Files ?? new DiskRecFiles(),
            async (verb, args, ms) => await ctx.Platform.CallAsync(verb, args, TimeSpan.FromMilliseconds(ms)).ConfigureAwait(true), Settings,
            v => ctx.Broadcast(ViewEvent, El(Whole(v))), Pick, ctx.Log, _h.Videos ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)), test, standIn));

        ctx.Command("start", c => Run(() => !ctx.Enabled ? Task.FromResult(RecAnswer.No(Off))
            : _engine.StartAsync(AskOf(c.Args), ScreenRecCore.Str(c.Args, "from") ?? ScreenRecCore.Str(c.Args, "via") ?? "a command")));
        ctx.Command("picked", c => Run(() => {
            RecAnswer shown = _engine.PickShown((int)ScreenRecCore.Num(c.Args, "seq"));
            return !shown.Ok ? Task.FromResult(shown) : !ctx.Enabled ? Task.FromResult(RecAnswer.No(Off)) : _engine.StartAsync(AskOf(c.Args), "the picker");
        }));
        ctx.Command("pickShown", c => Run(() => _engine.PickShown((int)ScreenRecCore.Num(c.Args, "seq"))));
        ctx.Command("pickEnd", c => Run(() => _engine.PickEnded((int)ScreenRecCore.Num(c.Args, "seq"), ScreenRecCore.Str(c.Args, "why"))));
        ctx.Command("stop", c => Run(() => RecAnswer.Good(new JsonObject { ["stopped"] = _engine.Stop("screenrec.stop") })));
        ctx.Command("pillStop", c => Run(() => RecAnswer.Good(new JsonObject { ["stopped"] = _engine.Stop("the pill's Stop") })));
        ctx.Command("state", c => Run(() => RecAnswer.Good(Whole(_engine.View()))));
        ctx.Command("cardOpen", c => Run(() => WithFile("open", p => Shell(p, false))));
        ctx.Command("cardFolder", c => Run(() => WithFile("show", p => Shell(p, true))));
        ctx.Command("cardCopy", c => Run(CopyAsync));
        ctx.Command("cardClose", c => Run(() => {
            if (_engine.Active) return RecAnswer.No("a recording is running: its pill stays");
            _engine.CloseCard();
            return RecAnswer.Good();
        }));
        // switched off while one runs: it is stopped and saved, never lost
        ctx.OnEnabled(on => { if (!on && !_stopped) _engine.Stop("recording was switched off"); ctx.Broadcast(ViewEvent, El(Whole(_engine.View()))); });
        ctx.Replay(ViewEvent, () => El(Whole(_engine.View())));

        bool there = _h.Launcher != null && _h.Exe != null && (_h.ExeThere ?? File.Exists)(_h.Exe);
        ctx.Health(there, there ? "Win+Shift+S or Win+G starts one; nothing runs until then" : $"{Path.GetFileName(exe)} is missing, so nothing can be recorded");
        ctx.Log(test ? (standIn == null ? "ready (test: no stand-in, so every start is refused)" : $"ready (test: stand-in window of pid {standIn.Pid})")
            : "ready: nothing runs until a recording starts");
        // one look, once, for a file an earlier recorder never finished
        _look = clock.Later(TimeSpan.FromSeconds(8), () => { _ = LookAsync(); });
        return ValueTask.CompletedTask;
    }

    async Task LookAsync()
    {
        if (_stopped) return;
        try {
            var told = new List<string>();
            if (_ctx.Settings.TryGet(ToldKey, out JsonElement t) && t.ValueKind == JsonValueKind.Array)
                told.AddRange(t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
            IReadOnlyList<string> fresh = await _engine.TellUnfinishedAsync(told).ConfigureAwait(true);
            if (fresh.Count == 0 || _stopped) return;
            string[] all = told.Concat(fresh).TakeLast(50).ToArray();
            await _ctx.Settings.SetAsync(ToldKey, new JsonArray(all.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray())).ConfigureAwait(true);
        } catch (Exception e) { _ctx.Log($"could not look for unfinished recordings ({e.GetType().Name})"); }
    }

    JsonObject Whole(JsonObject v)
    {
        v["enabled"] = _ctx.Enabled;
        v["active"] = _engine.Active;
        v["available"] = _ctx.Enabled && _h.Launcher != null && _h.Exe != null;
        v["why"] = _ctx.Enabled ? null : Off;
        return v;
    }

    string? Pick(int seq)
    {
        if (!_h.Picker) return NoPicker;
        _ctx.Broadcast(PickEvent, El(new JsonObject { ["seq"] = seq }));
        return null;
    }

    RecSettings Settings()
    {
        IStore s = _ctx.Settings;
        // 30 unless it says 60: a string from Mantle Settings, a number from a hand-edited or an Electron file
        bool sixty = s.TryGet("fps", out JsonElement f) && (f.ValueKind == JsonValueKind.String ? f.GetString() == "60" : f.ValueKind == JsonValueKind.Number && f.TryGetDouble(out double d) && d == 60);
        bool audio = !(s.TryGet("audio", out JsonElement a) && a.ValueKind == JsonValueKind.False);
        bool mic = s.TryGet("mic", out JsonElement m) && m.ValueKind == JsonValueKind.True;
        string? dir = s.TryGet("saveDir", out JsonElement g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null;
        return new(sixty ? 60 : 30, audio, mic, dir);
    }

    static RecAsk AskOf(JsonElement a)
    {
        JsonElement r = ScreenRecCore.Obj(a, "rect"), h = ScreenRecCore.Obj(a, "hwnd");
        string? hwnd = h.ValueKind == JsonValueKind.String ? h.GetString() : h.ValueKind == JsonValueKind.Number ? h.GetRawText() : null;
        return new(ScreenRecCore.Str(a, "kind"), ScreenRecCore.Str(a, "mode"), hwnd,
            ScreenRecCore.NumOr(r, "x"), ScreenRecCore.NumOr(r, "y"), ScreenRecCore.NumOr(r, "w"), ScreenRecCore.NumOr(r, "h"));
    }

    // ---- the card's buttons -------------------------------------------------------------------------------------------------------

    RecAnswer WithFile(string verb, Func<string, RecAnswer> f)
    {
        if (_engine.Last is not { Phase: "done", Path: { } p }) return RecAnswer.No($"there is no saved recording to {verb}");
        if (!(_h.Files ?? new DiskRecFiles()).Exists(p)) return RecAnswer.No("the file is not there any more (moved or deleted)");
        return f(p);
    }

    RecAnswer Shell(string path, bool folder)
    {
        if (_ctx.Flags.Test) {
            _ctx.Log($"TESTREC {(folder ? "folder" : "open")} {Path.GetFileName(path)} (a test run never opens it)");
            return RecAnswer.Good(new JsonObject { ["test"] = true });
        }
        string? why = _h.Shell == null ? "this Mantle cannot open files" : _h.Shell(path, folder);
        return why == null ? RecAnswer.Good() : RecAnswer.No("Windows could not open it: " + why);
    }

    async Task<RecAnswer> CopyAsync()
    {
        string? path = null;
        RecAnswer r = WithFile("copy", p => { path = p; return RecAnswer.Good(); });
        if (path == null) return r;
        if (_ctx.Flags.Test) {
            _ctx.Log($"TESTREC copy {Path.GetFileName(path)} (a test run never touches the clipboard)");
            return RecAnswer.Good(new JsonObject { ["test"] = true });
        }
        // the FILE, like Explorer's Copy, so Ctrl+V in a chat attaches the video
        PlatformReply c = await _ctx.Platform.CallAsync("files.clip.set", new JsonObject { ["paths"] = new JsonArray(path), ["cut"] = false }, TimeSpan.FromSeconds(4)).ConfigureAwait(true);
        return c.Ok ? RecAnswer.Good() : RecAnswer.No($"Windows did not take it onto the clipboard ({c.Error ?? "no answer"})");
    }

    // ---- stopping ------------------------------------------------------------------------------------------------------------------

    public async ValueTask StopAsync(FeatureStop stop)
    {
        if (_stopped) return;
        _look?.Dispose();
        if (stop.Rest) {
            string why = stop.Reason.StartsWith("resting while ", StringComparison.Ordinal) ? stop.Reason[14..] : stop.Reason;
            _engine.SetResting(string.IsNullOrEmpty(why) ? "a game runs" : why);
        }
        // a game started, or Mantle is stopping: finish the file first, with no card over the game
        RecStatus? st = await _engine.StopAndWaitAsync(stop.Rest ? "a game started" : "Mantle closed", ScreenRecEngine.RestWaitMs, quiet: true).ConfigureAwait(true);
        if (st != null) _ctx.Log(st.Phase == "done" ? $"the recording was finished and saved as {st.Name} ({stop.Reason})" : $"the recording ended without a file ({stop.Reason}): {st.Error}");
        _stopped = true;
        _engine.Close();
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------------

    ValueTask<CommandResult> Run(Func<RecAnswer> f) => Run(() => Task.FromResult(f()));

    async ValueTask<CommandResult> Run(Func<Task<RecAnswer>> f)
    {
        if (_stopped) return CommandResult.Fail("screen recording is stopped");
        try {
            RecAnswer a = await f().ConfigureAwait(true);
            return a.Ok ? CommandResult.Success(El(a.Body)) : CommandResult.Fail(a.Why ?? "it did not say why");
        } catch (Exception e) {
            _ctx.Log($"a command failed ({e.GetType().Name}: {e.Message})");
            return CommandResult.Fail($"that did not work inside Mantle ({e.GetType().Name})");
        }
    }

    static JsonElement El(JsonNode n) { using JsonDocument d = JsonDocument.Parse(n.ToJsonString()); return d.RootElement.Clone(); }

    sealed class NoLauncher : ISidecarLauncher
    {
        public ISidecarProcess Start(string exe, IReadOnlyList<string> args, ISidecarSink sink) => throw new InvalidOperationException("this Mantle was started without a recorder");
    }
}
