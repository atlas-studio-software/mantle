// DeskShowGate.cs - may a late continuation still show the desktop layer, and how is the layer's window shown once it is
// under the icons (lane r17-desktop-show).
//
// The way under the icons is asynchronous: a try sends desktop {hwnd} to the sidecar and waits (AttemptAsync), the
// ladder's Done follows on the UI thread, and UnderTheIconsAsync may wait again for a pending fit before it shows.
// Between those waits the window can close (Explorer restarted and took its child, a test closed it), be given up on,
// be made again (a NEW window, held hidden until it is under the icons itself) or the surface can be destroyed. A late
// answer meant for the old window must then do nothing: before this gate it showed whatever window was current, so a
// fresh, held window could appear over every app before it was under the icons. Every window has a number (Made); a try
// remembers the number it attached; a show goes ahead only while that number is still the current, open window.
//
// Once the sidecar has made the layer a child of Explorer's desktop (SetParent + WS_CHILD, sidecar/Desktop.cs) WinUI's
// Window.AppWindow can be null: the shows, hides and reads then go through the window handle (Road), and the frame strip
// that writes WS_POPUP is skipped for a child (it would undo the attach's WS_CHILD).
//
// Pure C# (no WinUI): Mantle.Core.Tests compiles this file in as a link (DeskShowGateTests).
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.App.Surfaces.Desktop;

internal sealed class DeskShowGate
{
    int _gen, _attached;
    bool _open, _destroyed;

    /// The current window's number (0 before the first).
    public int Gen => _gen;

    /// The number of the window that last went under the icons, 0 when none is there now.
    public int AttachedGen => _attached;

    /// A new window was made: its number.
    public int Made()
    {
        _open = !_destroyed;
        return ++_gen;
    }

    /// The current window closed, was destroyed or was given up on: nothing late may show it.
    public void Closed() { _open = false; _attached = 0; }

    /// The surface was destroyed: nothing more is shown, ever.
    public void Destroyed() { _destroyed = true; _open = false; _attached = 0; }

    /// The try for window <paramref name="gen"/> came back under the icons: remembered when it is still the current, open
    /// window (true), else the answer is late and dropped (false).
    public bool Attached(int gen)
    {
        if (Late(gen) != null) return false;
        _attached = gen;
        return true;
    }

    /// Null when a continuation meant for window <paramref name="gen"/> may still act on it, else why it may not (words for
    /// the log line "a late show after ... was dropped: ...").
    public string? Late(int gen) =>
        _destroyed ? "the desktop layer was destroyed first"
        : gen <= 0 ? "no window of it is under the icons now (it closed or was given up on first)"
        : gen > _gen ? $"window {gen} was not made yet"
        : gen != _gen ? $"a newer window (number {_gen}) replaced the one it was meant for (number {gen})"
        : !_open ? "its window closed first"
        : null;

    /// How a show or hide reaches the window: "app" = WinUI's AppWindow (an ordinary top-level window, the --test layer),
    /// "handle" = Win32 on its hwnd (no AppWindow: a child of Explorer's desktop).
    public static string Road(bool hasAppWindow) => hasAppWindow ? "app" : "handle";

    /// The frame strip (WindowKinds.StripFrame) writes WS_POPUP and drops every other style bit: never on a child window.
    public static bool StripFrame(bool child) => !child;

    /// A fire-and-forget task's failure is logged (and so observed) instead of reaching TaskScheduler.UnobservedTaskException
    /// at some later collection. Returns the continuation (tests wait on it; it is cancelled when t did not fault).
    public static Task Observe(Task t, Action<string> log, string what) =>
        t.ContinueWith(x => {
            var e = x.Exception?.GetBaseException();
            log($"{what} failed ({e?.GetType().Name ?? "no exception"}: {e?.Message ?? "no message"}); nothing else was changed");
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
}
