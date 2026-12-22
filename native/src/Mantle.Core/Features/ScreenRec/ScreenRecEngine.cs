using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.ScreenRec;

/// <summary>What screenrec.start was asked for; all empty = nothing picked yet, so the picker opens.</summary>
public sealed record RecAsk(string? Kind = null, string? Mode = null, string? Hwnd = null, double? X = null, double? Y = null, double? W = null, double? H = null)
{
    public bool Empty => string.IsNullOrEmpty(Kind) && string.IsNullOrEmpty(Mode);
}

public sealed record RecAnswer(bool Ok, string? Why, JsonObject Body)
{
    public static RecAnswer Good(JsonObject? body = null) { JsonObject o = body ?? new(); o["ok"] = true; return new(true, null, o); }
    public static RecAnswer No(string why) => new(false, why, new JsonObject { ["ok"] = false });
}

public sealed record RecSettings(int Fps = 30, bool Audio = true, bool Mic = false, string? SaveDir = null);

/// <summary>The disk, as far as recording needs it.</summary>
public interface IRecFiles
{
    /// <summary>Make the folder (and those above it): null, or why not.</summary>
    string? MakeDir(string dir);
    bool Exists(string path);
    /// <summary>Unfinished recordings in the folder that no recorder is writing any more.</summary>
    IReadOnlyList<string> Unfinished(string dir);
}

public sealed class DiskRecFiles : IRecFiles
{
    public string? MakeDir(string dir)
    {
        try { Directory.CreateDirectory(dir); return null; }
        catch (Exception e) { return e.Message; }
    }

    public bool Exists(string path) => File.Exists(path);

    public IReadOnlyList<string> Unfinished(string dir)
    {
        var found = new List<string>();
        try {
            foreach (string f in Directory.EnumerateFiles(dir, "Recording *.part")) {
                // a file a recorder still writes cannot be opened alone: it is alive, not left behind
                try { using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.None); } catch (Exception) { continue; }
                found.Add(f);
            }
        } catch (Exception) { /* no such folder yet: nothing was left in it */ }
        return found;
    }
}

/// <summary>Everything the engine touches outside itself.</summary>
/// <param name="Ask">a sidecar verb: (verb, args, ms) to its reply</param>
/// <param name="Changed">the view changed: publish it (screenrec.view)</param>
/// <param name="Pick">ask the surface to show the picker with this number: null, or why there is none</param>
public sealed record ScreenRecWorld(HostClock Clock, ISidecarLauncher Launcher, string Exe, IRecFiles Files,
    Func<string, JsonObject, int, Task<PlatformReply>> Ask, Func<RecSettings> Settings, Action<JsonObject> Changed, Func<int, string?> Pick,
    Action<string> Log, Func<string> Videos, bool Test = false, RecStandIn? StandIn = null, int TestSecs = 0);

/// <summary>One recording at a time (port of createEngine in lib/features/screenrec.js). A recording is one child process,
/// Mantle.Sidecar.exe --record, fed one JSON line and asked to "stop" with another; between recordings there is no process,
/// no window and no timer. Everything here runs on the host thread.</summary>
public sealed class ScreenRecEngine
{
    public const int ScanMs = 1500, OwnerMs = 1000, StartWaitMs = 12_000, StopWaitMs = 15_000, RestWaitMs = 8_000, CardBackstopMs = 300_000, PickShowMs = 4_000;
    public const string Busy = "a recording is already running: press Win+Shift+S or Stop to end it";
    public const string NoVideos = "Windows did not say where the Videos folder is: pick a folder in Mantle Settings > Screen recording";

    sealed class Rec : ISidecarSink
    {
        public required ScreenRecEngine E;
        public RecStatus St = new("checking");
        public RecRect? Where;
        public ISidecarProcess? Proc;
        public string? StopWhy;
        public long StartMs = -1, T0;
        public DateTimeOffset? StartedAt;
        public IDisposable? StartTimer, StopTimer;
        public bool Quiet, Over;
        public readonly StringBuilder Line = new();
        public string Err = "";
        public readonly TaskCompletionSource<RecAnswer> Started = new();
        public readonly TaskCompletionSource<RecStatus> Ended = new();

        public void Stdout(ISidecarProcess from, string chunk) => E.Heard(this, chunk);
        public void Stderr(ISidecarProcess from, string chunk) { Err += chunk; if (Err.Length > 2000) Err = Err[^2000..]; }
        public void Exited(ISidecarProcess from, int? code) => E.Exited(this, code);
    }

    readonly ScreenRecWorld _w;
    Rec? _rec;
    RecStatus? _last;
    long _lastStartMs = -1;
    string? _rest;
    string _show = "none";
    RecRect? _where;
    IDisposable? _backstop, _pickTimer;
    int _starts, _refused, _seq, _pickSeq;
    bool _picking, _closed;

    public ScreenRecEngine(ScreenRecWorld w) => _w = w;

    public bool Active => _rec != null;
    public bool Picking => _picking;
    public RecStatus? Last => _last;
    public string? RestWhy => _rest;

    // ---- the view ------------------------------------------------------------------------------------------------------------------

    /// <summary>screenrec.state and screenrec.view: what the pill and the card draw. The file's path is in it only in a test.</summary>
    public JsonObject View()
    {
        RecStatus st = _rec?.St ?? _last ?? new RecStatus();
        long startMs = _rec?.StartMs ?? _lastStartMs;
        var o = new JsonObject {
            ["phase"] = st.Phase, ["show"] = _show, ["seq"] = _seq, ["secs"] = st.Secs, ["w"] = Nz(st.W), ["h"] = Nz(st.H), ["fps"] = Nz(st.Fps),
            ["encoder"] = st.Encoder == null ? null : new JsonObject { ["name"] = st.Encoder, ["hardware"] = st.Hardware, ["why"] = st.EncoderWhy },
            ["audio"] = st.System == null && st.Mic == null ? null : new JsonObject { ["system"] = st.System, ["mic"] = st.Mic },
            ["late"] = st.Late, ["frames"] = st.Frames, ["bytes"] = st.Bytes, ["startMs"] = startMs >= 0 ? startMs : null,
            ["startedAt"] = _rec?.StartedAt?.ToUnixTimeMilliseconds(), ["name"] = st.Name, ["error"] = st.Error, ["note"] = st.Note,
            ["clock"] = ScreenRecCore.Clock(st.Secs), ["picking"] = _picking, ["starts"] = _starts, ["refused"] = _refused, ["test"] = _w.Test,
        };
        if (st.Ended) {
            RecCard c = ScreenRecCore.Card(st);
            o["words"] = new JsonObject { ["title"] = c.Title, ["detail"] = c.Detail, ["warn"] = c.Warn, ["note"] = c.Note, ["name"] = c.Name };
        }
        if (_where is { } r) o["rect"] = new JsonObject { ["x"] = r.X, ["y"] = r.Y, ["w"] = r.W, ["h"] = r.H };
        if (_w.Test && st.Path != null) o["path"] = st.Path;
        return o;
    }

    static JsonNode? Nz(int n) => n > 0 ? JsonValue.Create(n) : null;

    void Publish(string? show = null)
    {
        if (_closed) return;
        if (show != null) {
            _show = show;
            _seq++;
            _backstop?.Dispose();
            // the surface closes its own card after 12 s; a surface that died must not leave "a card is up" standing for ever
            _backstop = show == "card" ? _w.Clock.Later(TimeSpan.FromMilliseconds(CardBackstopMs), () => { if (_show == "card") CloseCard(); }) : null;
        }
        _w.Changed(View());
    }

    // ---- starting ------------------------------------------------------------------------------------------------------------------

    RecAnswer Refuse(string why, string via)
    {
        _refused++;
        _last = new RecStatus("failed") { Error = why, Refused = true };
        _lastStartMs = -1;
        _w.Log($"not recording ({via}): {why}");
        Publish("card");
        return RecAnswer.No(why);
    }

    /// <summary>Start recording what was asked for; with nothing picked, open the picker. Answers once the first frame is in the file.</summary>
    public async Task<RecAnswer> StartAsync(RecAsk a, string via)
    {
        if (_rec != null) return RecAnswer.No(Busy);
        if (_rest != null) return Refuse(ScreenRecCore.Resting(_rest), via);
        if (a.Empty) return OpenPicker(via);
        ClosePicker();
        (RecTarget? target, string? why) = ScreenRecCore.TargetFrom(a.Kind, a.Mode, a.Hwnd, a.X, a.Y, a.W, a.H);
        if (target == null) return Refuse(why!, via);
        RecRect? where = target.Crop;
        if (_w.Test) {
            if (_w.StandIn == null) return Refuse(ScreenRecCore.NoStandIn, via);
            target = ScreenRecCore.TestTarget(target, a.Kind, _w.StandIn);
        }

        // the slot is taken before the checks, so a second start cannot slip in between
        var rec = new Rec { E = this, Where = where, T0 = _w.Clock.NowMs };
        _rec = rec;
        _starts++;
        _last = null;
        _where = where;
        Publish("pill");

        RecAnswer Unclaim(string reason)
        {
            if (_rec == rec) _rec = null;
            rec.Over = true;
            if (rec.StopWhy == null) { RecAnswer no = Refuse(reason, via); rec.Ended.TrySetResult(_last!); return no; }
            const string early = "it was stopped before it started";
            rec.Ended.TrySetResult(new RecStatus("failed") { Error = early, Refused = true });
            _w.Log($"not recording ({via}): {early}");
            Publish("none");
            return RecAnswer.No(early);
        }

        PlatformReply scan = await _w.Ask("gamemode.scan", new JsonObject { ["procs"] = true }, ScanMs).ConfigureAwait(true);
        if (rec.StopWhy != null) return Unclaim("");
        if (!scan.Ok || scan.Result.ValueKind != JsonValueKind.Object)
            return Unclaim($"Mantle could not check for a game in front ({(string.IsNullOrEmpty(scan.Error) ? "no answer" : Clip(scan.Error, 160))}), so it did not record");
        JsonNode? s = JsonNode.Parse(scan.Result.GetRawText());
        string? file = null;
        int pid = 0;
        if (target.Mode == "window") {
            PlatformReply own = await _w.Ask("shot.owner", new JsonObject { ["windows"] = new JsonArray(target.Hwnd) }, OwnerMs).ConfigureAwait(true);
            if (rec.StopWhy != null) return Unclaim("");
            JsonElement row = own.Ok ? FirstRow(own.Result, target.Hwnd!) : default;
            if (row.ValueKind == JsonValueKind.Object) {
                if (ScreenRecCore.Obj(row, "exists").ValueKind == JsonValueKind.False) return Unclaim("that window closed before the recording could start");
                file = ScreenRecCore.Str(row, "exe");
                pid = (int)ScreenRecCore.Num(row, "pid");
            }
            // Electron went on when nobody could say whose window it is; a game must never be recorded by accident
            if (string.IsNullOrEmpty(file) && !_w.Test)
                return Unclaim($"Mantle could not check whose window that is ({(own.Ok ? ScreenRecCore.Str(row, "why") ?? "no answer" : Clip(own.Error ?? "no answer", 160))}), so it did not record");
        }
        string? no = ScreenRecCore.Refusal(target, GameModeJson.Fg(s?["fg"]), GameModeJson.Procs(s?["procs"]), file, _w.Test, _w.StandIn?.Pid ?? 0, _w.Test && pid == 0 ? _w.StandIn!.Pid : pid);
        if (no != null) return Unclaim(no);

        RecSettings set = _w.Settings();
        (string? dir, string? dirWhy) = OutDir(set);
        if (dir == null) return Unclaim(dirWhy!);
        if (_w.Files.MakeDir(dir) is { } mk) return Unclaim($"the folder {dir} could not be made ({Clip(mk, 160)}): pick another in Mantle Settings > Screen recording");

        DateTimeOffset local = TimeZoneInfo.ConvertTime(_w.Clock.Time.GetUtcNow(), _w.Clock.Time.LocalTimeZone);
        string path = Path.Combine(dir, ScreenRecCore.RecordingName(local));
        try { rec.Proc = _w.Launcher.Start(_w.Exe, new[] { "--record" }, rec); }
        catch (Exception e) { return Unclaim($"the recorder did not start ({Clip(e.Message, 200)})"); }
        string spec = ScreenRecCore.SpecFor(target, set.Fps, set.Audio, set.Mic, path, _w.Test, _w.StandIn?.Pid ?? 0, _w.TestSecs).ToJsonString();
        if (!rec.Proc.TryWriteLine(spec, w => End(rec, rec.St with { Phase = "failed", Error = $"the recorder did not take its settings ({Clip(w, 160)})" }, kill: true), out string? wrote)) {
            rec.Proc.Kill();
            return Unclaim($"the recorder did not start ({wrote})");
        }
        rec.St = rec.St with { Phase = "starting" };
        rec.StartTimer = _w.Clock.Later(TimeSpan.FromMilliseconds(StartWaitMs), () =>
            End(rec, rec.St with { Phase = "failed", Error = "the recorder never got a first frame from Windows, so nothing was saved" }, kill: true));
        Publish();
        return await rec.Started.Task.ConfigureAwait(true);
    }

    static JsonElement FirstRow(JsonElement r, string hwnd)
    {
        JsonElement rows = ScreenRecCore.Obj(r, "owners");
        if (rows.ValueKind != JsonValueKind.Array) return default;
        foreach (JsonElement x in rows.EnumerateArray()) if (ScreenRecCore.Str(x, "window") == hwnd) return x;
        return default;
    }

    /// <summary>Where recordings go: the setting, else Videos\Captures. A test run saves under the temp folder only.</summary>
    public (string? Dir, string? Why) OutDir(RecSettings set)
    {
        string? d = string.IsNullOrWhiteSpace(set.SaveDir) ? null : set.SaveDir.Trim();
        if (_w.Test) {
            string tmp = Path.GetFullPath(Path.GetTempPath());
            string t = d == null ? Path.Combine(tmp, "mantle-rec-feature-test") : Path.GetFullPath(d);
            return t.StartsWith(tmp, StringComparison.OrdinalIgnoreCase) ? (t, null) : (null, $"test mode only saves under {tmp}, not {t}");
        }
        if (d != null) return (d, null);
        string v = _w.Videos();
        return string.IsNullOrEmpty(v) ? (null, NoVideos) : (Path.Combine(v, "Captures"), null);
    }

    // ---- the picker ----------------------------------------------------------------------------------------------------------------

    RecAnswer OpenPicker(string via)
    {
        if (_show == "card") CloseCard();
        int n = ++_pickSeq;
        if (_w.Pick(n) is { } why) return Refuse(why, via);
        _picking = true;
        _pickTimer?.Dispose();
        _pickTimer = _w.Clock.Later(TimeSpan.FromMilliseconds(PickShowMs), () => { if (_picking && n == _pickSeq) { _picking = false; Refuse("the picker did not open", via); } });
        return RecAnswer.Good(new JsonObject { ["picking"] = true });
    }

    /// <summary>The surface says the picker is on the screen.</summary>
    public RecAnswer PickShown(int seq)
    {
        if (!_picking || seq != _pickSeq) return RecAnswer.No("that picker is not wanted any more");
        _pickTimer?.Dispose();
        _pickTimer = null;
        return RecAnswer.Good();
    }

    /// <summary>The picker went away with nothing picked: cancelled (no words), or it failed (why).</summary>
    public RecAnswer PickEnded(int seq, string? why)
    {
        if (!_picking || seq != _pickSeq) return RecAnswer.Good();
        ClosePicker();
        return why == null ? RecAnswer.Good() : Refuse(why, "the picker");
    }

    void ClosePicker()
    {
        _picking = false;
        _pickTimer?.Dispose();
        _pickTimer = null;
    }

    // ---- the recorder's side -------------------------------------------------------------------------------------------------------

    void Heard(Rec r, string chunk)
    {
        r.Line.Append(chunk);
        while (true) {
            string all = r.Line.ToString();
            int i = all.IndexOf('\n');
            if (i < 0) break;
            r.Line.Clear().Append(all, i + 1, all.Length - i - 1);
            Said(r, all[..i].Trim());
        }
        if (r.Line.Length > 65536) { _w.Log("the recorder sent a line with no end; dropped it"); r.Line.Clear(); }
    }

    void Said(Rec r, string line)
    {
        if (line.Length == 0) return;
        JsonElement e;
        try { using JsonDocument d = JsonDocument.Parse(line); e = d.RootElement.Clone(); }
        catch (JsonException) { _w.Log("the recorder said something that is not an event: " + Clip(line, 160)); return; }
        string? ev = ScreenRecCore.Str(e, "ev");
        if (r.Over) return;
        r.St = ScreenRecCore.Reduce(r.St, e, r.StopWhy);
        switch (ev) {
            case "ready":
                RecStatus s = r.St;
                _w.Log($"recording {s.W} x {s.H} at {s.Fps} fps with {s.Encoder ?? "an unnamed encoder"}{(s.Hardware ? "" : " (software)")}"
                    + (s.EncoderWhy == null ? "" : $"; {s.EncoderWhy}") + $"; capture border {s.Border}" + (s.BorderWhy == null ? "" : $" ({s.BorderWhy})")
                    + $"; sound {s.System ?? "?"}, microphone {s.Mic ?? "?"}");
                Publish();
                break;
            case "started":
                r.StartTimer?.Dispose();
                r.StartTimer = null;
                r.StartedAt = _w.Clock.Time.GetUtcNow();
                r.StartMs = _w.Clock.NowMs - r.T0;
                _w.Log($"recording, {r.StartMs} ms after the ask");
                r.Started.TrySetResult(RecAnswer.Good(new JsonObject { ["startMs"] = r.StartMs, ["w"] = r.St.W, ["h"] = r.St.H, ["fps"] = r.St.Fps }));
                Publish();
                break;
            case "tick": Publish(); break;
            case "log": _w.Log("recorder: " + Clip(ScreenRecCore.Str(e, "text") ?? "", 200)); break;
            case "done" or "error": End(r, r.St); break;
        }
    }

    void Exited(Rec r, int? code)
    {
        if (r.Line.Length > 0) { string rest = r.Line.ToString().Trim(); r.Line.Clear(); Said(r, rest); }
        if (r.Over) return;
        if (r.Err.Trim() is { Length: > 0 } err) _w.Log("the recorder's last words: " + Clip(err, 400));
        End(r, r.St with { Phase = "failed", Error = ScreenRecCore.ExitWords(code) });
    }

    /// <summary>The recording is over, once: free the slot, then say how it went.</summary>
    void End(Rec r, RecStatus st, bool kill = false)
    {
        if (r.Over) return;
        r.Over = true;
        r.StartTimer?.Dispose();
        r.StopTimer?.Dispose();
        if (kill) r.Proc?.Kill(); else r.Proc?.EndInput();
        r.St = st;
        if (_rec == r) _rec = null;
        _last = st;
        _lastStartMs = r.StartMs;
        _w.Log(st.Phase == "done"
            ? $"saved {st.Name}: {ScreenRecCore.Clock(st.Secs)}, {st.Frames} frames ({st.Late} late), {ScreenRecCore.Size(st.Bytes)}" + (st.Note == null ? "" : "; " + st.Note) + (st.SoundNote == null ? "" : "; " + st.SoundNote.Replace('\n', ';'))
            : "the recording failed: " + st.Error);
        Publish(r.Quiet ? "none" : "card");
        r.Started.TrySetResult(st.Phase == "done" ? RecAnswer.Good() : RecAnswer.No(st.Error ?? "the recorder stopped without finishing the file"));
        r.Ended.TrySetResult(st);
    }

    // ---- stopping ------------------------------------------------------------------------------------------------------------------

    /// <summary>End the recording and keep the file. False = nothing was running.</summary>
    /// <param name="why">null = the user's own Stop; else the card's reason ("a game started")</param>
    public bool Stop(string via, string? why = null)
    {
        if (_rec is not { } r) return false;
        if (r.St.Phase == "stopping") return true;
        r.StopWhy = why ?? "stop";
        if (r.Proc == null) { _w.Log($"stopped before it started ({via})"); return true; }
        _w.Log($"stopping ({via})");
        r.St = r.St with { Phase = "stopping" };
        r.StartTimer?.Dispose();
        r.StopTimer = _w.Clock.Later(TimeSpan.FromMilliseconds(StopWaitMs), () =>
            End(r, r.St with { Phase = "failed", Error = "the recorder did not finish the file in time" }, kill: true));
        if (!r.Proc.TryWriteLine("stop", _ => { }, out string? no)) _w.Log($"the recorder could not be asked to stop ({no}); waiting for it to end");
        Publish();
        return true;
    }

    /// <summary>End the recording and wait for its file: how it ended, or null when nothing was running. Past the time the
    /// recorder is left alone: its input closes, and it finishes the file by itself.</summary>
    public async Task<RecStatus?> StopAndWaitAsync(string why, int ms, bool quiet)
    {
        if (_rec is not { } r) return null;
        r.Quiet = quiet;
        Stop(why, why);
        var late = new TaskCompletionSource<bool>();
        using IDisposable t = _w.Clock.Later(TimeSpan.FromMilliseconds(ms), () => late.TrySetResult(true));
        await Task.WhenAny(r.Ended.Task, late.Task).ConfigureAwait(true);
        if (r.Ended.Task.IsCompleted) return await r.Ended.Task.ConfigureAwait(true);
        r.Proc?.EndInput();
        return r.St with { Phase = "failed", Error = "the recorder was still finishing the file; it goes on by itself" };
    }

    public void CloseCard()
    {
        if (_rec != null) return;
        _last = null;
        _lastStartMs = -1;
        _where = null;
        Publish("none");
    }

    /// <summary>Unfinished files from a recorder that was cut off (a crash, a power cut): said once per file, never deleted.</summary>
    public async Task<IReadOnlyList<string>> TellUnfinishedAsync(IReadOnlyCollection<string> told)
    {
        (string? dir, _) = OutDir(_w.Settings());
        if (dir == null) return Array.Empty<string>();
        IReadOnlyList<string> all = await Task.Run(() => _w.Files.Unfinished(dir)).ConfigureAwait(true);
        string[] fresh = all.Select(p => Path.GetFileName(p)).Where(n => !told.Contains(n)).ToArray();
        if (fresh.Length == 0 || _rec != null || _closed) return Array.Empty<string>();
        string one = fresh.Length == 1 ? $"“{fresh[0]}” was" : $"{fresh.Length} recordings were";
        _last = new RecStatus("failed") { Error = $"{one} cut off before the video was finished (Windows or the recorder stopped), so it cannot be played. What is left is in {Path.GetFileName(dir)}." };
        _w.Log($"{fresh.Length} unfinished recording(s) from an earlier run are in the folder");
        Publish("card");
        return fresh;
    }

    public void SetResting(string? why) => _rest = why;

    /// <summary>The feature is going: no more timers and no more words from here.</summary>
    public void Close()
    {
        ClosePicker();
        if (_show != "none") { _last = null; Publish("none"); }
        _closed = true;
        _backstop?.Dispose();
        _backstop = null;
    }

    static string Clip(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
