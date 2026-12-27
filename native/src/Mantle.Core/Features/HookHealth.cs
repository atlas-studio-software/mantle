using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;
using Mantle.Core.State;

namespace Mantle.Core.Features;

/// <summary>
/// SC-126 (lib/hook-health.js, ported): Windows drops low-level hooks across a sleep or a lock without saying so. On
/// every wake and unlock the host asks the sidecar to put its hooks back (<c>hotkey {op:'rearm', why}</c>, 2 s); the
/// sidecar's hook word (event <c>switcher</c>, <c>op:"hook"</c>) says whether that worked. A failed re-install becomes
/// the Win key piece <c>{winTap:false, reason}</c>; the normal words come back with the first healthy word after it
/// ("the keyboard hook was put back"). Host thread only; never throws.
/// </summary>
public sealed class HookHealth
{
    public static readonly TimeSpan RearmTimeout = TimeSpan.FromMilliseconds(2000);
    public const string PutBack = "a tap of the Win key opens the Mantle launcher (the keyboard hook was put back)";
    public const string BackNoTap = "the keyboard hook is back, but the Win key tap is off, so the Win key opens Windows' Start";
    public const string DroppedWords = "Windows dropped the keyboard hook and Mantle could not put it back";

    readonly IPlatform _p;
    readonly IShellStateHub _s;
    readonly Action<string> _log;
    readonly Func<string?> _blocked;

    /// <param name="blocked">Why a sidecar call cannot be sent now, or null (the app passes the platform's
    /// BlockedReason); a blocked rearm is not asked (nothing to re-install in a sidecar that is not up).</param>
    public HookHealth(IPlatform platform, IShellStateHub state, Action<string>? log = null, Func<string?>? blocked = null)
    {
        _p = platform ?? throw new ArgumentNullException(nameof(platform));
        _s = state ?? throw new ArgumentNullException(nameof(state));
        _log = log ?? (_ => { });
        _blocked = blocked ?? (() => _p.Status.Ready ? null : _p.Status.Reason);
        _p.On("switcher", e => OnHook(e.Body));
    }

    /// A failed re-install was reported and no healthy word has come since.
    public bool Broken { get; private set; }

    /// The sidecar's hook word (Hotkey.cs Announce: {op:"hook", healthy, health, winTap, ...}).
    public void OnHook(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object) return;
        if (!m.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String || op.GetString() != "hook") return;
        if (!m.TryGetProperty("healthy", out var h) || (h.ValueKind != JsonValueKind.True && h.ValueKind != JsonValueKind.False)) return;
        if (h.ValueKind == JsonValueKind.False)
        {
            Broken = true;
            var words = m.TryGetProperty("health", out var w) && w.ValueKind == JsonValueKind.String && w.GetString() is { Length: > 0 } s ? s : DroppedWords;
            _s.Set(st => st with { Hotkey = new HotkeyPiece(false, words) });
            return;
        }
        if (!Broken) return;
        Broken = false;
        var tap = m.TryGetProperty("winTap", out var t) && t.ValueKind == JsonValueKind.True;
        _s.Set(st => st with { Hotkey = new HotkeyPiece(tap, tap ? PutBack : BackNoTap) });
    }

    /// <summary>A wake or an unlock: ask the sidecar to re-install the hooks it has. False when it was not asked or
    /// did not answer (said in one log line).</summary>
    public async Task<bool> RearmAsync(string? why)
    {
        var w = string.IsNullOrWhiteSpace(why) ? "main asked" : why!;
        if (w.Length > 80) w = w.Substring(0, 80);
        try
        {
            if (_blocked() is { } b) { _log($"hook health: the hooks were not re-installed ({w}): the sidecar cannot be asked ({b})"); return false; }
            var r = await _p.CallAsync("hotkey", new JsonObject { ["op"] = "rearm", ["why"] = w }, RearmTimeout);
            if (r.Ok) return true;
            _log($"hook health: could not ask the sidecar to re-install its hooks ({w}): {r.Error}");
            return false;
        }
        catch (Exception e)
        {
            _log($"hook health: could not ask the sidecar to re-install its hooks ({w}): {PlatformWords.Kind(e)}");
            return false;
        }
    }
}
