using System.Collections.Generic;

namespace Mantle.Core.Features.Switcher;

// What SwitcherSessions hands the switcher's window (ISwitcherOverlay.Send), one record per message of lib/switcher.js:
// switcher.session, .move, .windows, .thumbs and .end. Typed, because the app ships Native AOT (no reflection JSON).

/// <summary>switcher.session: a new Alt+Tab, drawn while the window is parked. <paramref name="Current"/> is the tile of the
/// window switched FROM (-1 = not in the list); WinW x WinH is the window's size in DIP.</summary>
public sealed record SwitcherOpenMsg(long Seq, int Sel, int Current, bool Backwards, bool Tracking, IReadOnlyList<SwitcherItem> List,
    SwitcherGeometry Lay, double WinW, double WinH);

/// <summary>switcher.move: the highlight goes to <paramref name="Sel"/> (Tab, Shift+Tab, an arrow).</summary>
public sealed record SwitcherMoveMsg(long Seq, int Sel, string? Key);

/// <summary>switcher.windows: the list changed while it is up. <paramref name="Grew"/>: the window got bigger.</summary>
public sealed record SwitcherListMsg(long Seq, int Sel, int Current, IReadOnlyList<SwitcherItem> List, SwitcherGeometry Lay,
    double WinW, double WinH, bool Grew, int Added, int Removed);

/// <summary>switcher.thumbs: how the live previews went; <paramref name="Reason"/> is said on the panel's last line.
/// <paramref name="Items"/>: each window's own outcome, so its tile can say why it has no picture; null when the overlay did not say.</summary>
public sealed record SwitcherThumbsMsg(long Seq, bool Ok, string? Reason, int Thumbs, IReadOnlyList<ThumbState>? Items = null);

/// <summary>switcher.end: the panel empties; it is already off screen.</summary>
public sealed record SwitcherEndMsg(long Seq, string Why);

/// <summary>switcher.notice: a switch that went wrong, said on a small panel near the bottom of <paramref name="Mon"/>. Drawn while
/// the window is parked; <paramref name="Rect"/> (physical px) is where it goes once <c>switcher.painted {notice}</c> comes back.</summary>
public sealed record SwitcherNoticeMsg(long Id, string Title, string? Text, double WinW, double WinH, PhysRect Mon, PhysRect Rect);

/// <summary>switcher.notice.end: the notice empties; it is already off screen.</summary>
public sealed record SwitcherNoticeEndMsg(long Id, string Why);
