using System;
using System.Collections.Generic;
using Mantle.Core.Features.Ocr;

namespace Mantle.Core.Features.Screenshot;

// What the screenshot feature (Core) and its two surfaces (Mantle.App/Surfaces/Screenshot: the overlays, the card) say to
// each other. The payloads are typed and immutable. PRIVACY: none of them is ever logged whole; a log line may carry
// sizes, timings and window classes, never a pixel, a title, a path or recognised text (SHOT-414).
//
// The order of one capture:
//   chord -> feature: shot.grab (one freeze of every screen) -> FrameEvent (one payload, every monitor)
//   overlay surface: reads each picture, paints it while parked, then calls screenshot.ready per monitor
//   feature: every monitor ready, or 2500 ms -> RevealEvent; surface moves the overlays on screen, takes the keyboard,
//            checks they are really in front, and calls screenshot.shown {ok, why?, exe?, cls?, ms}
//   user: screenshot.commit or screenshot.cancel -> feature: EndEvent (surface parks and drops every picture)
//   feature: shot.copy (and shot.save) -> CardEvent -> the card surface

/// <summary>Event names, command names and the settings keys (Electron's own strings).</summary>
public static class Shot
{
    public const string Feature = "screenshot";

    // feature -> overlay surface
    /// <see cref="ShotFrame"/>: draw these pictures parked, then say ready.
    public const string FrameEvent = "screenshot.frame";
    /// <see cref="ShotReveal"/>: put them on screen now. Again for the same Seq (a second press, a monitor that was ready
    /// late): bring it forward again and report shown again.
    public const string RevealEvent = "screenshot.reveal";
    /// <see cref="ShotEnd"/>: park, drop every picture and selection.
    public const string EndEvent = "screenshot.end";
    /// <see cref="ShotEnd.Why"/> of a selection that is to be recorded: the surface answers with <see cref="GoneCmd"/>.
    public const string Recording = "recording";
    /// <see cref="ShotRecordState"/>: is Record on, and can it be used.
    public const string RecordEvent = "screenshot.record";
    /// <see cref="OcrForPage"/>: can Copy text be used (SHOT-034).
    public const string OcrEvent = "screenshot.ocr";
    /// <see cref="ShotNeedSurface"/> (replayed): the feature does not know the overlay surface yet; it answers screenshot.surface.
    /// Surface = the feature knows it; false: call screenshot.surface.
    public const string StateEvent = "screenshot.state";
    // feature -> card surface
    /// <see cref="ShotCard"/>: show (or update in place, same Seq) the card.
    public const string CardEvent = "screenshot.card";
    /// <see cref="ShotCardClear"/>: put the card away and drop its picture.
    public const string CardClearEvent = "screenshot.cardClear";

    // overlay surface -> feature (command arguments; the host adds the "screenshot." prefix from the feature name)
    /// {ok, why?, windows?}: the surface is up (Win+Shift+S becomes Mantle's), or cannot make its windows. windows: its own
    /// overlay and card hwnds as strings, left out of the picked-window list; call it again when they change.
    public const string SurfaceCmd = "surface";
    /// {seq, monitor, ms, problem?}: this monitor's picture is painted (or failed, and the page says so).
    /// Sent once for every monitor in the frame, one with a Problem too.
    public const string ReadyCmd = "ready";
    /// {seq, ok, ms, why?, exe?, cls?}: verified in front, or what stayed in front of it.
    public const string ShownCmd = "shown";
    /// {seq, why}: Esc / right-click / the close button / the keyboard moved on.
    /// lost?: true for the keyboard moving on, with exe? and cls? of the window that took it: soon after coming up that is a
    /// failed open (Windows' own tool opens), later a quiet end that gives no keyboard back.
    public const string CancelCmd = "cancel";
    /// {seq, grab, monitor, mode, via, x, y, w, h, kind, record, hwnd}
    public const string CommitCmd = "commit";
    /// {seq}: after an <see cref="EndEvent"/> with Why = <see cref="Recording"/>: the overlay is off the screen, and Windows has drawn
    /// the screen without it. Only then does the recording start.
    public const string GoneCmd = "gone";
    /// {mode}: the user picked another mode (remembered at the commit, Copy text never).
    public const string ModeCmd = "mode";
    /// {on}: the Record button.
    public const string RecordCmd = "record";
    // card surface -> feature. Every one carries {seq}; one for a card that is not showing is refused.
    /// cardHold: {seq, held, left}, left = ms of life remaining when released. A card whose life ran out says cardDismiss: its
    /// frame is held until then.
    public const string CardSaveCmd = "cardSave", CardOpenCmd = "cardOpen", CardFolderCmd = "cardFolder",
        CardCopyPathCmd = "cardCopyPath", CardDismissCmd = "cardDismiss", CardHoldCmd = "cardHold";
    /// {record?}: open the capture (the Win+G panel, a test). Same path as the chord.
    public const string StartCmd = "start";

    // settings
    public const string ModeKey = "mode", AutoSaveKey = "autoSave", SaveDirKey = "saveDir";

    public const string Rect = "rect", Window = "window", Full = "full", Text = "text";

    public static PickMode Pick(string mode) => mode switch { Window => PickMode.Window, Full => PickMode.Monitor, _ => PickMode.Area };
}

/// <summary>One frozen monitor. Path = the BMP the sidecar wrote: a <see cref="Offset"/>-byte header, then W x H x 4 bytes
/// RGBA, opaque, top-down. Null path = <see cref="Problem"/> says why in plain words.</summary>
public sealed record ShotMonitor(int Index, PxRect Rect, bool Primary, string? Path, int Offset, string? Problem);

/// <param name="ChordAt">Stopwatch timestamp of the chord: "chord to overlay" is measured from it.</param>
/// <param name="Windows">Physical, topmost first (Window mode).</param>
public sealed record ShotFrame(int Seq, int Grab, string Mode, IReadOnlyList<ShotMonitor> Monitors, IReadOnlyList<PickWindow> Windows,
    int CursorX, int CursorY, OcrForPage Ocr, ShotRecordState Record, long ChordAt);

public sealed record ShotReveal(int Seq, string Why);

/// <param name="GiveBack">The window that had the keyboard before the chord; give it back if an overlay still has it. 0 = do not.</param>
public sealed record ShotEnd(int Seq, string Why, long GiveBack);

public sealed record ShotRecordState(bool On, bool Available, string? Why);

public sealed record ShotNeedSurface(bool Surface);

/// <summary>A piece of the held frame the card's picture is cut from: one per monitor the box covers (SHOT-395).
/// (Sx,Sy,W,H) inside that monitor's picture, drawn at (Dx,Dy) inside the box.</summary>
public sealed record ShotPiece(string Path, int Offset, int MonW, int MonH, int Sx, int Sy, int Dx, int Dy, int W, int H);

/// <summary>What the card says; the words are ready to show. LifeMs: gone after this long, unless held.</summary>
/// <param name="Kind">"shot", "text" or "note" (a failure, or Windows' own tool was opened).</param>
/// <param name="Title">Always set. <paramref name="Status"/> the grey line, <paramref name="Warn"/> the warning line.</param>
/// <param name="CanSave">Save (or, after a failed save, "Try again": <paramref name="SaveLabel"/>).</param>
/// <param name="Saved">There is a file: the picture opens it, Show in folder and Copy path are offered.</param>
public sealed record ShotCard(int Seq, string Kind, string Title, string? Preview, string? Status, string? Warn, bool CanSave,
    string SaveLabel, bool Saved, string? FileName, int W, int H, IReadOnlyList<ShotPiece> Pieces, int LifeMs);

public sealed record ShotCardClear(int Seq, string Why);
