using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Unfold;

// What the unfold's logic (Core) and its windows (Mantle.App) say to each other. The logic decides when and why;
// the windows only do as they are told and answer; the drawing (IUnfoldDrawing in the App) fills the picture in.

/// <summary>Every wait and deadline of the unfold, in milliseconds (lib/features/_unfold-core.js T).</summary>
public static class UnfoldTimes
{
    /// The picture of the screen must be there by then, or the black just fades out.
    public const int CaptureMax = 900;
    /// A play not ended by its own length plus this is hidden by hand.
    public const int PlayPad = 1500;
    /// Input in the first moments of a play does not count (the Enter that finished the PIN).
    public const int Grace = 280;
    /// Armed, unlocked and the display on for this long: it plays by itself, whatever signal was missed.
    public const int ArmedOn = 1200;
    /// Input while the session is really locked (typing the PIN): look again after this.
    public const int LockedRelook = 1000;
    public const int CoverMax = 15 * 60_000;
    /// Unlock, display on and resume all arrive for the same wake.
    public const int Debounce = 3000;
    public const int FailsForHealth = 3;
    public const int Remake = 1500, RemakeMax = 60_000;
    public const int DisplaySync = 400;
    public const int ArmedPoll = 100, LivePoll = 16, ArmedWatch = 30 * 60_000;
    public const int ArmWait = 1500, FinishWait = 400, ParkWait = 1000, RevealPad = 800;
    /// How far past its time a window may be before it is taken away without asking anyone (<see cref="UnfoldFuse"/>).
    public const int FusePad = 500;
    /// How often the fuse looks at a black window that waits for the unlock.
    public const int FuseLook = 2000;
}

/// <summary>One display in screen pixels.</summary>
public sealed record UnfoldDisplay(string Id, int X, int Y, int Width, int Height, double Scale = 1)
{
    /// What a remembered fact about this display hangs on: a changed size is another display.
    public string Key => $"{Id}:{Width}x{Height}";
}

public enum UnfoldOp
{
    /// Turn black, at once and still.
    Arm,
    /// Open the screen from black onto <see cref="UnfoldOrder.Picture"/>; without one, fade the black out.
    Play,
    /// Input came: hold the frame and be gone in 90 ms.
    Finish,
    /// Start as the picture itself, sharp, and fold it into blur; stay blurred.
    Cover,
    /// Unfold from wherever the fold got to and dissolve into the live screen.
    Reveal,
    /// Hidden now: drop every copy of the picture and stop every timer.
    Park,
}

/// <param name="Picture">The screen under the window. It belongs to the feature, which wipes it once the window is parked.</param>
/// <param name="Reduced">Windows' animations are off: a plain fade, no movement.</param>
public sealed record UnfoldOrder(UnfoldOp Op, ScreenPicture? Picture = null, bool Reduced = false);

/// <summary>What one window says once it did (or could not do) an order.</summary>
public sealed record UnfoldAnswer
{
    /// Plain words, or null: it did what it was told.
    public string? Error { get; init; }
    /// An opening was really drawn (a plain fade because there was no picture is not one).
    public bool Played { get; init; }
    /// "fade", or the drawing's own word for how it draws.
    public string? Technique { get; init; }
    /// Why it draws a simpler way than it could, or null.
    public string? Fallback { get; init; }
    public UnfoldStats? Stats { get; init; }
    public UnfoldPrep? Prep { get; init; }

    public static readonly UnfoldAnswer Done = new();
    public static UnfoldAnswer Failed(string why) => new() { Error = why };
}

/// <summary>How a play ran. Null = not measured.</summary>
/// <param name="Early">Dropped frames in the first 200 ms.</param>
/// <param name="Late">Frames that reached the drawing late.</param>
/// <param name="Every">How many of the display's frames each drawn one stayed for, at the end. A drawing that takes two on purpose drops none.</param>
public sealed record UnfoldStats(int Frames, double P95, int Dropped, int Early = 0, double? Worst = null, double? WorstAt = null,
    int? Late = null, double LateMax = 0, double DrawMax = 0, int LongTasks = 0, double LongTasksMs = 0, int Every = 1);

/// <summary>What the first frame waited for.</summary>
public sealed record UnfoldPrep(double? DecodeMs, double? BuildMs, double? FirstFrameMs);

/// <summary>
/// The overlay windows, one per display (Mantle.App). Called on the host thread; <see cref="Vanish"/>, <see cref="Up"/>
/// and <see cref="Ready"/> from any. Nothing here decides anything.
/// </summary>
public interface IUnfoldWindows
{
    /// The displays with a window that can draw now.
    IReadOnlyList<UnfoldDisplay> Ready { get; }
    /// A window may be on the screen: true from the moment <see cref="ShowAsync"/> is called until all are really hidden.
    bool Up { get; }
    /// One window per display, at its bounds; a removed display's window goes. Hidden until shown.
    Task SyncAsync();
    /// All of them, without focus, above every other window. The answer is why one may not be on top, or null.
    Task<string?> ShowAsync();
    void Hide();
    /// Off the screen now, from any thread, without waiting for the UI thread. A show still on its way comes to nothing.
    void Vanish();
    /// Always answers once: done, or in words why not ("the overlay window is gone").
    Task<UnfoldAnswer> SendAsync(UnfoldDisplay display, UnfoldOrder order);
    /// The feature stopped: every window hidden and closed. A later <see cref="SyncAsync"/> makes new ones.
    void Close();
    /// A window died, with the words for the log and the strip. Any thread.
    event Action<string>? Gone;
    /// The windows are back after <see cref="Gone"/>. Any thread.
    event Action? Back;
    /// A display came, went or changed. Any thread.
    event Action? DisplaysChanged;
}

/// <summary>
/// A picture of one display, top-down BGRA. It lives in memory for one play or cover, is never saved, logged or sent,
/// and is wiped when disposed.
/// </summary>
public sealed class ScreenPicture : IDisposable
{
    public ScreenPicture(int width, int height, byte[] bgra)
    {
        if (width <= 0 || height <= 0 || bgra.Length != (long)width * height * 4) throw new ArgumentException("the picture's size and its pixels do not match");
        Width = width; Height = height; Bgra = bgra;
    }

    public int Width { get; }
    public int Height { get; }
    /// The pixels; all zero once disposed.
    public byte[] Bgra { get; }
    public bool Gone { get; private set; }

    public void Dispose() { if (Gone) return; Gone = true; Array.Clear(Bgra); }

    /// Never the pixels, in any log.
    public override string ToString() => $"picture {Width}x{Height}";
}

/// <summary>Turns the sidecar's answer (<c>data:image/...;base64,...</c>) into pixels, off the host thread. Null = it could not be read.</summary>
public interface IPictureReader
{
    Task<ScreenPicture?> ReadAsync(string dataUrl);
}

/// <summary>Windows' lock and unlock, raised by the App on the host thread.</summary>
public sealed class SessionSignals
{
    public static readonly SessionSignals Shared = new();
    public event Action<bool>? Locked;
    public void Raise(bool locked) => Locked?.Invoke(locked);
}
