using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.MaxFold;

/// <summary>
/// The quick unfold over a window that is maximized or restored (lib/features/maxfold.js). The sidecar does all of
/// it (sidecar/MaxFold.cs: when, the overlay, Windows' own animation and its put-back record); this hands it the
/// numbers, says its state on the strip and counts what it did. Rests for games.
/// </summary>
[Feature("maxfold", "Unfold when windows maximize", true, Rest = true)]
public sealed class MaxFoldFeature : IFeature
{
    const long SayEveryMs = 60_000;
    static readonly TimeSpan OnTimeout = TimeSpan.FromMilliseconds(4000), OffTimeout = TimeSpan.FromMilliseconds(2000),
        StateTimeout = TimeSpan.FromMilliseconds(3000);

    // Said once per process: an install after a game rest does not repeat them.
    static readonly HashSet<string> Said = new(StringComparer.Ordinal);

    readonly string _unfold, _theme;
    readonly HostClock _clock;
    readonly Dictionary<string, (long At, int Held)> _lastSaid = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _skips = new(StringComparer.Ordinal);
    int _plays, _done, _cancelled, _restoredStale, _seq;
    IFeatureContext _ctx = null!;
    MaxFoldNumbers _tokens = null!;
    bool _stopped;
    JsonElement? _last;
    string? _lastError;

    public MaxFoldFeature() : this(null) { }

    /// <summary>Tests bring the clock and their own token texts.</summary>
    public MaxFoldFeature(HostClock? clock, string? unfold = null, string? theme = null)
    {
        _clock = clock ?? new HostClock();
        _unfold = unfold ?? UnfoldTokens.Text;
        _theme = theme ?? UnfoldTokens.ThemeText;
    }

    internal static void ResetSaid() { lock (Said) Said.Clear(); }

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _tokens = MaxFoldTokens.Read(_unfold, _theme);
        foreach (string line in _tokens.Fallbacks)
        {
            bool first;
            lock (Said) first = Said.Add(line);
            if (first) ctx.Log($"fallback: {line}");
        }
        ctx.Platform.On("maxfold", e => OnEvent(e.Body));
        ctx.Command("state", async _ => await StateAsync().ConfigureAwait(true));
        ctx.Platform.OnReady(() => _ = ApplyAsync("sidecar ready"));
        ctx.OnEnabled(on => _ = ApplyAsync(on ? "switched on" : "switched off"));
        return ValueTask.CompletedTask;
    }

    public async ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        await ApplyAsync(stop.Rest ? "resting" : "stopped").ConfigureAwait(true);
    }

    async Task ApplyAsync(string why)
    {
        bool want = !_stopped && _ctx.Enabled;
        int my = ++_seq;
        var r = await _ctx.Platform.CallAsync("maxfold.config", MaxFoldTokens.BuildConfig(_tokens, want, _ctx.Flags.Test), want ? OnTimeout : OffTimeout).ConfigureAwait(true);
        if (my != _seq) return;   // a newer apply went after this one
        string verb = want ? "on" : "off";
        if (!r.Ok)
        {
            bool old = MaxFoldWords.IsOld(r.Error);
            string text = old ? MaxFoldWords.Old : $"the sidecar did not take the settings ({r.Error})";
            if (text != _lastError) { _lastError = text; _ctx.Log($"config {verb} ({why}) failed: {(old ? MaxFoldWords.Old : r.Error)}"); }
            if (_stopped) return;   // nothing to say on the strip once stopped
            if (old || want) _ctx.Health(false, text); else _ctx.Health(true);
            return;
        }
        _lastError = null;
        var res = r.Result;
        _last = res;
        bool failed = want && MaxFoldWords.Is(res, "armed", false);   // off and not armed is the point
        string? said = MaxFoldWords.Str(res, "why") is { Length: > 0 } w ? w : null;
        if (!_stopped)
        {
            if (failed) _ctx.Health(false, said ?? MaxFoldWords.NotSwitchedOn); else _ctx.Health(true);
        }
        _ctx.Log($"config {verb} ({why}): armed={Flag(res, "armed")} hooked={Flag(res, "hooked")} winAnim={Flag(res, "winAnim")}" +
            $" reduced={Flag(res, "reduced")} passive={Flag(res, "passive")}{(failed && said != null ? $" why: {said}" : "")}");
    }

    static string Flag(JsonElement e, string key) => MaxFoldWords.Is(e, key, true) ? "true" : MaxFoldWords.Is(e, key, false) ? "false" : "?";

    void OnEvent(JsonElement e)
    {
        switch (MaxFoldWords.Str(e, "kind"))
        {
            case "play": _plays++; break;
            case "skip": OnSkip(e); break;
            case "done":
                _done++;
                if (MaxFoldWords.Is(e, "cancelled", true)) _cancelled++;
                _ctx.Log(MaxFoldWords.DoneLine(e));
                break;
            case "restored-stale":
                _restoredStale++;
                _ctx.Log(MaxFoldWords.PutBack);
                break;
        }
    }

    void OnSkip(JsonElement e)
    {
        string reason = MaxFoldWords.CleanReason(MaxFoldWords.Str(e, "reason"));
        _skips[reason] = _skips.GetValueOrDefault(reason) + 1;
        long now = _clock.NowMs;
        bool before = _lastSaid.TryGetValue(reason, out var s);
        if (before && now - s.At < SayEveryMs) { _lastSaid[reason] = (s.At, s.Held + 1); return; }
        _lastSaid[reason] = (now, 0);
        _ctx.Log($"skip: {MaxFoldWords.CleanAction(MaxFoldWords.Str(e, "action"))}, {reason}{(s.Held > 0 ? $" (and {s.Held} more since the last line)" : "")}");
    }

    async Task<CommandResult> StateAsync()
    {
        var r = await _ctx.Platform.CallAsync("maxfold.state", new JsonObject(), StateTimeout).ConfigureAwait(true);
        var skips = new JsonObject();
        foreach (var (k, n) in _skips) skips[k] = n;
        var s = new JsonObject
        {
            ["ok"] = r.Ok,
            ["reason"] = r.Ok ? null : MaxFoldWords.IsOld(r.Error) ? MaxFoldWords.Old : r.Error,
            ["on"] = _ctx.Enabled,
            ["sidecar"] = r.Ok ? Node(r.Result) : null,
            ["config"] = _last is { } l ? Node(l) : null,
            ["tokens"] = new JsonObject
            {
                ["ms"] = _tokens.Ms, ["curveFrom"] = _tokens.CurveFrom, ["curvePoints"] = _tokens.Curve.Length,
                ["tint"] = new JsonObject { ["r"] = _tokens.Tint.R, ["g"] = _tokens.Tint.G, ["b"] = _tokens.Tint.B }, ["tintFrom"] = _tokens.TintFrom,
                ["blurFrac"] = _tokens.BlurFrac, ["blurFrom"] = _tokens.BlurFrom,
                ["fallbacks"] = new JsonArray(_tokens.Fallbacks.Select(f => (JsonNode?)f).ToArray()),
            },
            ["counts"] = new JsonObject { ["plays"] = _plays, ["done"] = _done, ["cancelled"] = _cancelled, ["skips"] = skips, ["restoredStale"] = _restoredStale },
        };
        return CommandResult.Success(JsonDocument.Parse(s.ToJsonString()).RootElement.Clone());
    }

    static JsonNode? Node(JsonElement e) => e.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(e.GetRawText());
}
