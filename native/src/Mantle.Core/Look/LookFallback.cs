using System;
using Mantle.Core.Lifecycle;

namespace Mantle.Core.Look;

/// The <c>look.toast</c> event: something Mantle says unasked in its result pop-up (the shared look cannot be used, it restarted after a crash).
/// <see cref="Seen"/> is set by the pop-up that drew it, <see cref="Withdrawn"/> when it is no longer true (the look is fine again).
public sealed record LookToast(string Text, string Reason)
{
    public bool Seen { get; set; }
    public bool Withdrawn { get; set; }
}

/// <summary>
/// main.js lookFallbackSaid: once per bad state of the shared look (damaged, newer, unreadable) one pop-up with the reason, until it is
/// fine again. Look sync says "error" once per try, so the same state is never said twice. With sync off Mantle's own look is the choice
/// and nothing is said.
/// </summary>
public sealed class LookFallback
{
    /// How long the pop-up stays: it comes unasked, so it is read slower than an answer to a click.
    public const int HoldMs = 9000;
    readonly object _lock = new();
    readonly Func<bool> _syncOn;
    readonly Action<LookToast> _show;
    readonly Action<string> _log;
    string? _said;
    LookToast? _last;

    public LookFallback(Func<bool> syncOn, Action<LookToast> show, Action<string> log) { _syncOn = syncOn; _show = show; _log = log; }

    /// Look sync's status, each time it is said and once at the start. Any thread.
    public void Status(LookStatus? s)
    {
        LookToast t;
        lock (_lock) {
            if (s == null) return;
            // a file that was moved aside is fine a moment later: its toast is still owed to a pop-up that starts after that
            if (s.State == "ok") { _said = null; if (s.Recovered == null && _last != null) { _last.Withdrawn = true; _last = null; } return; }
            string? text = s.State switch {
                "corrupt" => "The shared look was reset",
                "newer" => "Look sync is read-only",
                "error" => "Look sync cannot reach the shared look",
                _ => null,
            };
            if (text == null || !_syncOn() || s.State == _said) return;
            _said = s.State;
            _last = t = new LookToast(text, s.Reason is { Length: > 0 } r ? ExitTrace.NoPaths(r) : "the shared look cannot be used, and no reason was given");
        }
        _log($"look sync: the shared look is {s.State}; a pop-up says why");
        _show(t);
    }
}
