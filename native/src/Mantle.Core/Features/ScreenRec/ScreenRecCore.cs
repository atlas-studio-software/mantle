using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.Core.Features.GameMode;

namespace Mantle.Core.Features.ScreenRec;

/// <summary>A rectangle in the virtual screen's physical pixels.</summary>
public readonly record struct RecRect(int X, int Y, int W, int H);

/// <summary>What to record: a window by its handle, or a monitor (the one under X,Y) cut down to Crop.</summary>
public sealed record RecTarget(string Mode, string? Hwnd = null, int X = 0, int Y = 0, RecRect? Crop = null)
{
    public static RecTarget Window(string hwnd) => new("window", hwnd);
    public static RecTarget Area(RecRect r) => new("monitor", null, r.X + r.W / 2, r.Y + r.H / 2, r);
}

/// <summary>The one window a test run may record: MANTLE_REC_TEST_STANDIN = hwnd:pid[:w:h].</summary>
public sealed record RecStandIn(string Hwnd, int Pid, int W, int H);

/// <summary>Where a recording is: idle, checking, starting, recording, stopping, done, failed. Every field is what the pill, the
/// card and screenrec.state show.</summary>
public sealed record RecStatus(string Phase = "idle")
{
    public double Secs { get; init; }
    public int W { get; init; }
    public int H { get; init; }
    public int Fps { get; init; }
    public string? Encoder { get; init; }
    public bool Hardware { get; init; }
    public string? EncoderWhy { get; init; }
    public string? System { get; init; }          // the PC's sound: on, off, or why it is not in the video
    public string? Mic { get; init; }
    public string? Border { get; init; }
    public string? BorderWhy { get; init; }
    public long Frames { get; init; }
    public long Late { get; init; }
    public long Bytes { get; init; }
    public string? Path { get; init; }
    public string? Name { get; init; }
    public string? Note { get; init; }            // why it stopped, in words; null when the user stopped it
    public string? SoundNote { get; init; }       // sound that was asked for and is not in the video, or not all of it, and why
    public string? Error { get; init; }
    public bool Refused { get; init; }            // it never started
    public bool Ended => Phase is "done" or "failed";
}

public sealed record RecCard(string Title, string Detail, bool Warn, string? Note = null, string? Name = null);

/// <summary>The rules and words of screen recording, with no Windows and no process in them (port of
/// lib/features/_screenrec-core.js; the words are the same, letter for letter).</summary>
public static class ScreenRecCore
{
    public const int MinSide = 64, MaxSide = 4096, MaxSecs = 4 * 3600, MinFreeMb = 1024;
    public const string GameBar = "Game Bar records games: press Win+Alt+R";
    public const string TestOnly = "a test run records only its own stand-in window, never the screen or another window";
    public const string NoStandIn = "a test run records only its own stand-in window, and MANTLE_REC_TEST_STANDIN names none";

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string RecordingName(DateTimeOffset local) => "Recording " + local.ToString("yyyy-MM-dd HHmmss", Inv) + ".mp4";

    /// <summary>A command's arguments (or a picker's answer) as a target, or why they name none.</summary>
    public static (RecTarget? Target, string? Why) TargetFrom(string? kind, string? mode, string? hwnd, double? x, double? y, double? w, double? h)
    {
        string? k = kind == "region" || mode == "rect" ? "region"
            : (kind == "window" || mode == "window") && kind != "desktop" && kind != "monitor" ? "window"
            : kind is "screen" or "monitor" or "desktop" || mode == "full" ? "screen" : null;
        if (k == null) return (null, "say what to record: an area, a window or a screen");
        if (k == "window")
            return Regex.IsMatch(hwnd ?? "", "^[1-9][0-9]{0,18}$") ? (RecTarget.Window(hwnd!), null) : (null, "no window was picked to record");
        if (!(Ok(x) && Ok(y) && Ok(w) && Ok(h))) return (null, k == "region" ? "no area was picked to record" : "no screen was picked to record");
        var r = new RecRect(Round(x!.Value), Round(y!.Value), Round(w!.Value), Round(h!.Value));
        if (r.W < MinSide || r.H < MinSide) return (null, $"the area is too small to record ({r.W} × {r.H}; pick at least {MinSide} × {MinSide})");
        if (r.W > MaxSide || r.H > MaxSide) return (null, $"the area is too big to record ({r.W} × {r.H}; at most {MaxSide} on a side)");
        return (RecTarget.Area(r), null);
    }

    static bool Ok(double? d) => d is double v && double.IsFinite(v) && Math.Abs(v) < 1e8;
    static int Round(double d) => (int)Math.Floor(d + 0.5);

    /// <summary>Why this recording must not start, or null. Games are never recorded: neither the one in front nor a picked window.</summary>
    public static string? Refusal(RecTarget target, GameFg? fg, IReadOnlyList<GameProc>? procs, string? targetFile, bool test, int testPid, int targetPid)
    {
        GameDetect g = GameModePlan.DetectGame(fg, procs);
        if (g.Game) return $"{g.File} is in front, and Mantle never records games. {GameBar}";
        // the name alone decides, whether the platform said a name or a whole path
        targetFile = targetFile?[(targetFile.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
        if (target.Mode == "window" && !string.IsNullOrEmpty(targetFile) && GameModePlan.RunExes.Any(k => GameModePlan.SameFile(k, targetFile)))
            return $"that window is {targetFile}, a game, and Mantle never records games. {GameBar}";
        if (test && !(target.Mode == "window" && testPid > 0 && targetPid == testPid)) return TestOnly;
        return null;
    }

    public static string Resting(string why) => $"Mantle is resting while {why}, so it does not record. {GameBar}";

    /// <summary>The recorder's first stdin line (sidecar/Recorder.cs).</summary>
    public static JsonObject SpecFor(RecTarget t, int fps, bool audio, bool mic, string outPath, bool test = false, int allowPid = 0, int testSecs = 0)
    {
        var o = new JsonObject { ["mode"] = t.Mode };
        if (t.Hwnd != null) o["hwnd"] = t.Hwnd;
        if (t.Mode == "monitor") { o["x"] = t.X; o["y"] = t.Y; }
        if (t.Crop is { } c) o["crop"] = new JsonObject { ["x"] = c.X, ["y"] = c.Y, ["w"] = c.W, ["h"] = c.H };
        o["fps"] = fps == 60 ? 60 : 30;
        o["audio"] = audio;
        o["mic"] = mic;
        o["out"] = outPath;
        o["maxSecs"] = MaxSecs;
        o["minFreeMb"] = MinFreeMb;
        o["test"] = test;
        o["allowPid"] = test ? allowPid : 0;
        o["testSecs"] = test ? testSecs : 0;
        return o;
    }

    /// <summary>5 is "0:05", 65 "1:05", 3725 "1:02:05".</summary>
    public static string Clock(double secs)
    {
        long s = double.IsFinite(secs) ? (long)Math.Max(0, Math.Floor(secs)) : 0;
        long h = s / 3600, m = s % 3600 / 60, r = s % 60;
        return h > 0 ? string.Create(Inv, $"{h}:{m:00}:{r:00}") : string.Create(Inv, $"{m}:{r:00}");
    }

    public static string Size(long bytes)
    {
        const double K = 1024, M = K * 1024, G = M * 1024;
        return bytes >= G ? (bytes / G).ToString("0.0", Inv) + " GB" : bytes >= M ? (bytes / M).ToString("0.0", Inv) + " MB"
            : Math.Max(1, (long)Math.Floor(bytes / K + 0.5)).ToString(Inv) + " KB";
    }

    /// <summary>Why it stopped, for the card: null when the user stopped it.</summary>
    public static string? StopWords(string? why) => string.IsNullOrEmpty(why) || why == "stop" ? null
        : why == "Mantle closed" ? "Stopped because Mantle closed"
        : why.StartsWith("error: ", StringComparison.Ordinal) ? "Stopped early: " + why[7..]
        : "Stopped because " + why;

    /// <summary>One event from the recorder, folded into the status. An event it does not know changes nothing.</summary>
    public static RecStatus Reduce(RecStatus s, JsonElement e, string? stopWhy = null)
    {
        switch (Str(e, "ev"))
        {
            case "ready":
                JsonElement enc = Obj(e, "encoder"), au = Obj(e, "audio");
                return s with {
                    Phase = s.Phase == "stopping" ? s.Phase : "starting", W = (int)Num(e, "w"), H = (int)Num(e, "h"), Fps = (int)Num(e, "fps"),
                    Encoder = Str(enc, "name"), Hardware = True(enc, "hardware"), EncoderWhy = Str(enc, "why"),
                    System = Str(au, "system"), Mic = Str(au, "mic"), Border = Str(e, "border"), BorderWhy = Str(e, "borderWhy"),
                };
            case "started":
                return s with { Phase = s.Phase == "stopping" ? s.Phase : "recording", Secs = 0 };
            case "tick":
                return s with { Secs = Num(e, "secs"), Frames = (long)Num(e, "frames"), Late = (long)Num(e, "late"), Bytes = (long)Num(e, "bytes") };
            case "done":
                string? why = Str(e, "why");
                if (string.IsNullOrEmpty(why) || why == "stop") why = stopWhy;
                string? path = Str(e, "path");
                string? sys = LostWhy(e, "system sound"), mic = LostWhy(e, "microphone");
                return s with {
                    SoundNote = Lines(SoundWords("PC", s.System, sys), SoundWords("microphone", s.Mic, mic)), System = sys ?? s.System, Mic = mic ?? s.Mic,
                    Phase = "done", Path = path, Name = Str(e, "name") ?? (path == null ? null : GameModePlan.BaseName(path)), Secs = Num(e, "secs"),
                    Bytes = (long)Num(e, "bytes"), Frames = (long)Num(e, "frames"), Late = (long)Num(e, "late"), Note = StopWords(why),
                };
            case "error":
                return s with { Phase = "failed", Error = Str(e, "error") is { Length: > 0 } x ? x : "the recorder failed without saying why" };
            default:
                return s;
        }
    }

    /// <summary>What the recorder says at the end about one source of sound: why it gave none, or stopped giving it; null when it was fine.</summary>
    static string? LostWhy(JsonElement e, string source)
    {
        if (Obj(e, "audio") is not { ValueKind: JsonValueKind.Array } all) return null;
        foreach (JsonElement x in all.EnumerateArray())
            if (Str(x, "name") == source) return Str(x, "why") is { Length: > 0 } w ? w : null;
        return null;
    }

    /// <summary>Sound that was wanted and is missing, in words. <paramref name="began"/> is on, off or the reason at the start.</summary>
    static string? SoundWords(string what, string? began, string? lost)
    {
        if (began is { Length: > 0 } and not "on" and not "off") return $"No {what} sound in the video: {began}";
        return began == "on" && lost != null ? $"The {what} sound stopped early: {lost}" : null;
    }

    static string? Lines(params string?[] parts)
    {
        string t = string.Join('\n', parts.Where(p => !string.IsNullOrEmpty(p)));
        return t.Length == 0 ? null : t;
    }

    public static string ExitWords(int? code) => $"the recorder stopped unexpectedly (exit {(code?.ToString(Inv) ?? "unknown")})";

    /// <summary>The words of the card at the end.</summary>
    public static RecCard Card(RecStatus s)
    {
        if (s.Phase == "failed") return new(s.Refused ? "Not recording" : "Recording not saved", s.Error ?? "", true);
        var parts = new List<string> { Clock(s.Secs) };
        if (s.W > 0 && s.H > 0) parts.Add($"{s.W} × {s.H}");
        if (s.Bytes > 0) parts.Add(Size(s.Bytes));
        return new("Recording saved", string.Join(" · ", parts), false, Lines(s.Note, s.SoundNote), s.Name);
    }

    // ---- a test run's stand-in ------------------------------------------------------------------------------------------------------

    public static RecStandIn? ParseStandIn(string? s)
    {
        Match m = Regex.Match((s ?? "").Trim(), @"^([1-9][0-9]{0,18})[:,]([1-9][0-9]{0,8})(?:[:,]([0-9]{1,5})[:,]([0-9]{1,5}))?$");
        return m.Success ? new(m.Groups[1].Value, int.Parse(m.Groups[2].Value, Inv),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value, Inv) : 0, m.Groups[4].Success ? int.Parse(m.Groups[4].Value, Inv) : 0) : null;
    }

    /// <summary>In a test every pick becomes the stand-in: whole for a window or a screen, a centred cut-out of an area's size for an area.</summary>
    public static RecTarget TestTarget(RecTarget t, string? kind, RecStandIn si)
    {
        if (t.Crop is not { } c || kind != "region" || si.W <= 0 || si.H <= 0) return RecTarget.Window(si.Hwnd);
        int w = Math.Max(MinSide, Math.Min(c.W, si.W) & ~1), h = Math.Max(MinSide, Math.Min(c.H, si.H) & ~1);
        if (w >= si.W && h >= si.H) return RecTarget.Window(si.Hwnd);
        return new("window", si.Hwnd, 0, 0, new RecRect((si.W - w) / 2, (si.H - h) / 2, w, h));
    }

    // ---- JSON ----------------------------------------------------------------------------------------------------------------------

    public static JsonElement Obj(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out JsonElement v) ? v : default;
    public static string? Str(JsonElement e, string k) => Obj(e, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    public static bool True(JsonElement e, string k) => Obj(e, k).ValueKind == JsonValueKind.True;
    public static double? NumOr(JsonElement e, string k) => Obj(e, k) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out double d) ? d : null;
    public static double Num(JsonElement e, string k) => NumOr(e, k) is double d && double.IsFinite(d) ? d : 0;
}
