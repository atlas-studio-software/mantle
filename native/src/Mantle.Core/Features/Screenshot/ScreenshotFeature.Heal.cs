using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features.Ocr;

namespace Mantle.Core.Features.Screenshot;

// When the overlay cannot come forward: Windows' own Snipping Tool opens instead (the user always gets a snip), and after
// two in a row the keys go back to Windows for 30 s, 2 min, then 10 min at a time, until a press proves the overlay works.
public sealed partial class ScreenshotFeature
{
    int _fallbacks, _retakes;
    string? _downWhy, _trial;
    long _downAt;
    IDisposable? _retakeTimer;
    (int Seq, long At)? _ownSnip;

    int RetakeDelay(int n)
    {
        var test = (Env(TestRetakeVar) ?? "").Split(',').Select(x => int.TryParse(x.Trim(), out var v) ? v : 0).Where(v => v > 0).ToArray();
        return test.Length > 0 ? test[Math.Min(n, test.Length - 1)] : ShotWords.RetakeDelay(n);
    }

    void GoDown(string baseWhy)
    {
        int delay = RetakeDelay(_retakes);
        _trial = null;
        _downAt = _clock.NowMs;
        _downWhy = ShotWords.Down(baseWhy, _retakes, LocalNow.AddMilliseconds(delay), delay);
        _ctx.Log(_downWhy);
        _retakeTimer?.Dispose();
        _retakeTimer = _clock.Later(TimeSpan.FromMilliseconds(delay), () => {
            if (_stopped || _downWhy == null) return;
            _retakes++;
            _trial = baseWhy;
            _downWhy = null;
            _fallbacks = 0;
            _ctx.Log(ShotWords.TookBack(_clock.NowMs - _downAt, _retakes, RetakeDelay(_retakes)));
            Judge();
        });
        Judge();
    }

    void ClearDown(string why)
    {
        _retakeTimer?.Dispose(); _retakeTimer = null;
        bool was = _downWhy != null || _trial != null;
        _downWhy = _trial = null;
        _fallbacks = _retakes = 0;
        if (was) _ctx.Log(why);
        Judge();
    }

    string SnipWords() => ShotWords.Snip(_ownSnip is { } o ? (o.Seq, _clock.NowMs - o.At) : null, _late is { } l ? (l.Words, _clock.NowMs - l.At) : null);

    /// <summary>Windows' own snip was in front before the overlay came up: leave it to the user.</summary>
    void StepAside(Session s, ShotShellHost snip)
    {
        if (_s != s) return;
        _ctx.Log($"#{s.Seq} {s.Chord}: {SnipWords()}; Mantle's overlay did not open under it (not counted as a failure)");
        EndAndRelease("Windows' snip is in front", false);
        var (title, note) = ShotWords.Fallback(snip, true);
        ShowNote(s.Seq, title, note);
    }

    void LostKeyboard(Session s, string? why, JsonElement args)
    {
        why ??= "the overlay lost the keyboard to another window";
        double since = Since(s.T0) - s.ShownMs;
        if (!s.Verified || ShotWords.BlurIsFallback(since)) { NotInFront(s, s.Verified ? $"{why}, {since:0} ms after it came up" : why, args); return; }
        _ctx.Log($"#{s.Seq}: ended: {OcrWords.NoPaths(why)}");
        EndAndRelease(why, false);   // the user moved on: the keyboard stays where they put it
    }

    void NotInFront(Session s, string why, JsonElement args)
    {
        s.ShownWhy = why;
        why = OcrWords.NoPaths(why);
        var host = ShotWords.ShellHost(ShotReplies.Str(args, "exe"), ShotReplies.Str(args, "cls"));
        bool snipUp = host is { Snip: true };
        if (host == null) _fallbacks++;
        if (!s.Verified) _ctx.Log(TimingLine(s, null, null));
        var counted = host != null ? $"not counted as a failure (Windows' own {(host.Snip ? "snip" : "shell UI")}; {_fallbacks} in a row)"
            : $"{_fallbacks} in a row{(_trial != null ? ", on trial" : "")}";
        _ctx.Log($"#{s.Seq} {s.Chord}: the overlay could not come forward ({(snipUp ? SnipWords() : why)}); {counted}; cancelled it and "
            + (snipUp ? "did NOT open Windows' Snipping Tool again (it is the one in front)" : $"{(_test ? "would open" : "opened")} Windows' Snipping Tool instead"));
        EndAndRelease("could not come forward", false);

        var (title, note) = ShotWords.Fallback(host, snipUp);
        if (_test || snipUp) ShowNote(s.Seq, title, note);
        else _ = OpenWindowsSnipAsync(s.Seq, host, title, note);

        if (host != null || _downWhy != null) return;
        if (_trial != null) GoDown($"Mantle's screenshot overlay still could not come forward after the keys were taken back (try {_retakes}; last: {why})");
        else if (_fallbacks >= ShotWords.FallbacksBeforeDown) GoDown($"Mantle's screenshot overlay could not come forward {_fallbacks} times in a row (last: {why})");
    }

    async Task OpenWindowsSnipAsync(int seq, ShotShellHost? host, string title, string note)
    {
        _ownSnip = (seq, _clock.NowMs);
        var err = await OpenAsync(_h.OpenUri, ShotWords.FallbackUri).ConfigureAwait(true);
        if (_stopped || _s != null) return;   // a newer capture is up: its own card will speak
        if (err == null) { ShowNote(seq, title, note); return; }
        _ctx.Log($"#{seq}: Windows' Snipping Tool ({ShotWords.FallbackUri}) could not be opened either: {OcrWords.NoPaths(err)}");
        ShowNote(seq, "Screenshot not taken", ShotWords.NothingOpened(host));
    }

    /// <summary>Null = opened; else why not. An opener that throws is a reason, never an exception.</summary>
    static async Task<string?> OpenAsync(Func<string, ValueTask<string?>>? open, string what)
    {
        if (open == null) return "Mantle was not given a way to open it";
        try { return await open(what).ConfigureAwait(true); }
        catch (Exception e) { return e.Message.Split('\n')[0].Trim() is { Length: > 0 } m ? m : e.GetType().Name; }
    }
}
