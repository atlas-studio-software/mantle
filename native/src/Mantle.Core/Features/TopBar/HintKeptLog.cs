using System.Collections.Generic;

namespace Mantle.Core.Features.TopBar;

/// <summary>
/// The rate limit of the "kept, not painted" hint line (look-sync CONTRACT "Top-row hints (v1)", "v2 Mantle (native,
/// 2026-11-27)": a Mantle on the islands look keeps hints and says so in its log, at most once per app per minute and on
/// each change of kind). Per app: the first hint is said; the same kind again is said only once a minute has passed; a new
/// kind is said at once, but never sooner than <see cref="KindFloorMs"/> after that app's last line, so a sender that
/// flips its kind on every message still cannot log per message (the flip is said with the next hint after the floor).
/// Pure and thread-safe: the pipe's callbacks run off the UI thread.
/// </summary>
public sealed class HintKeptLog
{
    /// The same app and kind: at most one line in this long.
    public const long EveryMs = 60_000;
    /// A change of kind: said at once, but never sooner than this after the app's last line.
    public const long KindFloorMs = 1_000;

    readonly Dictionary<string, (string Kind, long At)> _last = new();

    /// Should this hint be said? Records it when the answer is yes.
    public bool Say(string app, string kind, long nowMs)
    {
        lock (_last)
        {
            if (_last.TryGetValue(app, out var l))
            {
                long since = nowMs - l.At;
                if (l.Kind == kind ? since < EveryMs : since < KindFloorMs) return false;
            }
            _last[app] = (kind, nowMs);
            return true;
        }
    }
}
