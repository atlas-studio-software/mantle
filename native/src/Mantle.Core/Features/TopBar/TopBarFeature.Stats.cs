using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.TopBar;

/// <summary>
/// The push gate (ui/topbar/stats-view.js pushGate, TOP-325): a sample the bar would draw exactly as the last one is held
/// back. Always let through: a null key (a pause, a detail sample, an open menu) and one every heartbeat.
/// </summary>
public sealed class TopBarStatsGate
{
    public const int HeartbeatMs = 5000;
    string? _last; long _lastAt; bool _any;
    public int Sent { get; private set; }
    public int Held { get; private set; }
    /// Held since the last one that went through: a menu opening asks for the newest (TOP-226).
    public int HeldSince { get; private set; }

    public bool Pass(string? key, long now)
    {
        if (key != null && _any && key == _last && now - _lastAt < HeartbeatMs) { Held++; HeldSince++; return false; }
        _last = key; _any = key != null; _lastAt = now; Sent++; HeldSince = 0;
        return true;
    }
    public void Reset() { _last = null; _any = false; _lastAt = 0; HeldSince = 0; }

    /// What the bar draws of a sample, as one string.
    public static string Shown(IEnumerable<TopBarCell> cells) =>
        string.Join('\u0002', cells.Select(c => string.Join('\u0001', c.Key, c.Label, c.Value, c.Why ?? "", c.Title ?? "", c.Warn ? "1" : "0")));
}

// The meters' samples (lib/features/topbar.js onStats, statsFlush: TOP-226, 324..326).
public sealed partial class TopBarFeature
{
    readonly TopBarStatsGate _statsGate = new();
    public TopBarStatsGate StatsGate => _statsGate;

    void OnStats(JsonElement body)
    {
        if (_fixture != null || _stopped) return;
        if (JsonNode.Parse(body.GetRawText()) is not JsonObject s) return;
        s.Remove("ev");
        bool paused = B(s, "paused");
        if (_stepAside && !_peekShown && !paused) return;   // a late sample while a game or a video has the screen; a peek shows live ones
        _stats = s;
        var key = paused || s["detail"] != null || _menuOpen ? null : TopBarStatsGate.Shown(TopBarModel.StatCells(s));
        if (_statsGate.Pass(key, Now)) Broadcast("topbar.stats", StatsPayload());
    }

    /// A menu that opens draws the newest sample at once, not the last one that differed.
    void StatsFlush()
    {
        if (_statsGate.HeldSince == 0 || _stats == null || !_statsOn.On) return;
        _statsGate.Pass(null, Now);
        Broadcast("topbar.stats", StatsPayload());
    }
}
