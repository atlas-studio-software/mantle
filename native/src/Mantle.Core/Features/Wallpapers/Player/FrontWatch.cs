using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>
/// Asks the helper which window is in front and tells the pauser: at once when the pauser says so or a full-screen app takes the
/// screen, else once a second, and only while <see cref="WallpaperPauser.WantsChecks"/>. In between, and in a game, there is no
/// timer at all. Host thread only.
/// </summary>
public sealed class FrontWatch : IDisposable
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    readonly IPlatform _platform;
    readonly IHostScheduler _host;
    readonly WallpaperPauser _pause;
    readonly Func<(int L, int T, int R, int B)> _workArea;
    readonly List<IDisposable> _offs = new();
    IDisposable? _next;
    double? _readyAt;
    bool _asking, _gone;

    public FrontWatch(IPlatform platform, IHostScheduler host, WallpaperPauser pause, Func<(int L, int T, int R, int B)> workArea)
    {
        (_platform, _host, _pause, _workArea) = (platform, host, pause, workArea);
        _offs.Add(platform.OnReady(() => _readyAt = host.NowMs));
        _offs.Add(platform.On("edgeclip", _ => Ask()));
        pause.CheckNow += Soon;
        pause.Changed += Settle;
    }

    /// Is the next question already waiting for its second? (tests, and the budget)
    public bool Waiting => _next != null;

    void Soon() => _host.Post(Ask);

    void Settle(PauseDecision _) => _host.Post(() => { if (!_pause.WantsChecks) Quiet(); });

    void Quiet() { _next?.Dispose(); _next = null; }

    async void Ask()
    {
        if (_gone || _asking) return;
        Quiet();
        if (!_pause.WantsChecks) return;
        _asking = true;
        try {
            var (what, window) = await AskAsync().ConfigureAwait(true);
            if (!_gone) _pause.Front(what, window, _workArea());
        } catch (Exception) {
            if (!_gone) _pause.Front(FrontCheck.Failed);
        } finally {
            _asking = false;
            if (!_gone && _pause.WantsChecks) { Quiet(); _next = _host.Delay(Every, Ask); }
        }
    }

    async System.Threading.Tasks.ValueTask<(FrontCheck, FrontWindow?)> AskAsync()
    {
        var s = _platform.Status;
        if (s.State == PlatformState.Starting) return (FrontCheck.Starting, null);
        if (!s.Ready) return (s.Reason.Contains("not answering", StringComparison.Ordinal) ? FrontCheck.NotAnswering : FrontCheck.NotRunning, null);
        TimeSpan? since = _readyAt is { } at ? TimeSpan.FromMilliseconds(_host.NowMs - at) : null;
        return Read(await _platform.CallAsync("foreground", null, WallpaperPause.Budget(false, since)).ConfigureAwait(true));
    }

    /// <summary>The helper's answer as the pauser takes it.</summary>
    public static (FrontCheck What, FrontWindow? Window) Read(PlatformReply r)
    {
        if (!r.Ok) return (r.Outcome is PlatformOutcome.TimedOut or PlatformOutcome.Expired ? FrontCheck.Late : FrontCheck.Failed, null);
        if (r.Result.ValueKind != JsonValueKind.Object) return (FrontCheck.OldHelper, null);
        var o = r.Result;
        bool? full = o.TryGetProperty("fullscreen", out var f) && f.ValueKind is JsonValueKind.True or JsonValueKind.False ? f.GetBoolean() : null;
        (int, int, int, int) rect = default;
        if (o.TryGetProperty("rect", out var q) && q.ValueKind == JsonValueKind.Array && q.GetArrayLength() == 4) rect = (Int(q[0]), Int(q[1]), Int(q[2]), Int(q[3]));
        var w = new FrontWindow(long.TryParse(Text(o, "hwnd"), out long h) ? h : 0, o.TryGetProperty("pid", out var p) ? Int(p) : 0, Text(o, "exe"), Text(o, "title"), full == true, rect);
        return (full == null ? FrontCheck.OldHelper : FrontCheck.Answered, w);
    }

    static int Int(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out double d) ? (int)Math.Clamp(d, int.MinValue, int.MaxValue) : 0;
    static string Text(JsonElement o, string name) => !o.TryGetProperty(name, out var e) ? "" : e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.ValueKind == JsonValueKind.Number ? e.GetRawText() : "";

    /// <summary>Is the PC on battery? From the bar's own battery reading; null = it does not say (no battery is not "on battery").</summary>
    public static bool? OnBattery(JsonObject? reading)
    {
        static bool? Flag(JsonNode? n) => n is JsonValue v && v.TryGetValue(out bool b) ? b : null;
        if (reading == null || Flag(reading["ok"]) == false) return null;
        if (Flag(reading["present"]) == false) return false;
        return Flag(reading["ac"]) is { } ac ? !ac : null;
    }

    public void Dispose()
    {
        _gone = true;
        Quiet();
        _pause.CheckNow -= Soon;
        _pause.Changed -= Settle;
        foreach (var o in _offs) o.Dispose();
        _offs.Clear();
    }
}
