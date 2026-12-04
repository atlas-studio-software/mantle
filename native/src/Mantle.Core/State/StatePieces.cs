using System;

namespace Mantle.Core.State;

/// <summary>
/// r19 item 5: the three ShellState pieces that only Mantle.App can see, reported here by the App.
/// Before this, nothing ever set them after <see cref="ShellState.Initial"/> (only ShellGuard.Unavailable's
/// failure case), so <see cref="ShellStateHub.Problems"/> listed "tray", "taskbar watch" and "window glass" as
/// "not started yet" for the whole session, on the desktop's "Needs attention" strip and in the tray's health list.
///   - "tray": the notification-area icons can be read (TrayPiece.Ok / Reason; main.js state.set('tray', { status })).
///   - "taskbar watch": the bar is kept above the Windows taskbar (TrayPiece.Watch / WatchReason; main.js armTrayWatch).
///   - "window glass": the windows' glass is applied (GlassPiece; main.js applyGlass, where healthy is the material
///     'acrylic-blur-behind', as lib/state.js problems() reads it).
/// Every report carries plain words, healthy or not; a later failure replaces an earlier success and is listed
/// again. Host thread only (the hub's rule): the App posts to the host loop and reports from there.
/// </summary>
public static class StatePieces
{
    public const string Tray = "tray", TaskbarWatch = "taskbar watch", WindowGlass = "window glass";

    /// The healthy glass material (lib/state.js problems(): anything else is a problem row).
    public const string GlassApplied = "acrylic-blur-behind";

    /// The reason used when a report brings none: said, never left blank.
    public const string NoReason = "no reason was given";

    /// <summary>Report one piece's health.</summary>
    /// <param name="piece"><see cref="Tray"/>, <see cref="TaskbarWatch"/> or <see cref="WindowGlass"/>.</param>
    /// <returns>True when the state changed (and was published), false when it already said exactly this.</returns>
    public static bool Report(IShellStateHub hub, string piece, bool healthy, string? why)
    {
        ArgumentNullException.ThrowIfNull(hub);
        string words = string.IsNullOrWhiteSpace(why) ? NoReason : why.Trim();
        Func<ShellState, ShellState> change = piece switch {
            Tray => s => s with { Tray = s.Tray with { Ok = healthy, Reason = words } },
            TaskbarWatch => s => s with { Tray = s.Tray with { Watch = healthy, WatchReason = words } },
            WindowGlass => s => s with { Glass = new GlassPiece(healthy ? GlassApplied : "none", words) },
            _ => throw new ArgumentException($"\"{piece}\" is not a piece the App reports (tray, taskbar watch, window glass)", nameof(piece)),
        };
        return hub.Set(change);
    }
}
