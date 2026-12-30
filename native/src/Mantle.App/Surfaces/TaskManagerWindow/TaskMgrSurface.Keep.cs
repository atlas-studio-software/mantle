using System;
using Mantle.App.Shell.Windowing;
using Mantle.Core.Features.TaskManager;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Mantle.App.Surfaces.TaskManagerWindow;

// "Keep Task Manager ready" (keep-ready.json; Core's KeepReadyWindow says when): Close hides the window instead of destroying it,
// and one is made ahead. Hidden, its shell is asleep: no sample, no timer, no page shown.
internal sealed partial class TaskMgrSurface
{
    static volatile bool _keep;
    static volatile TaskMgrSurface? _live;
    TaskMgrFeature? _madeFor;                                               // the feature the shell talks to: switched off and on it is another

    /// Any thread: from now on a closed window is hidden (true) or destroyed (false).
    public static void Keep(bool on) => _keep = on;

    /// Host thread: the window is made and stays hidden until its key. Null = asked, else why not.
    public static string? Ahead()
    {
        if (_live is not { } s) return "Mantle's windows are resting";
        if (TaskMgrFeature.Current == null) return "Task Manager is switched off";
        return s._ctx.Dispatcher.TryEnqueue(s.MakeAhead) ? null : "Mantle is closing";
    }

    /// Any thread: a hidden window is let go; one on screen stays, and is destroyed when it closes.
    public static void DropKept(string why)
    {
        if (_live is { } s) s._ctx.Dispatcher.TryEnqueue(() => { if (!_keep && s._win != null && !s._shown && !s._closing) s.LetGo(why); });
    }

    /// Made, hidden, and still talking to the feature that runs now.
    bool Kept
    {
        get
        {
            if (_win == null || _shown || _closing || _shell == null) return false;
            if (ReferenceEquals(_madeFor, TaskMgrFeature.Current)) return true;
            LetGo("Task Manager was switched off and on");
            return false;
        }
    }

    void MakeAhead()
    {
        if (!_keep || _win != null) return;
        try
        {
            Make();
            _shell?.View(false, false);
            _ctx.Log.Line("made ahead and kept hidden: keep ready is on");
        }
        catch (Exception x) when (x is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            _ctx.Log.Line("could not be made ahead (" + Brief(x) + "); it opens fresh");
            LetGo("it could not be made ahead");
        }
    }

    /// The close of a kept window, before it fades out: menus and questions go, and nothing is read any more.
    void Sleep()
    {
        _readingT?.Stop(); _subT?.Stop();
        if (_shell is not { } s) return;
        s.CloseMenu();
        s.Asks.CancelAll();
        s.View(false, false);
    }

    PageHold? _rest;                                                        // the page the hidden window stands on: laid out as it was, and drawing nothing

    /// It has faded out: hidden. Its page stays laid out under it (a page folded away came back with half its list until the first
    /// sample); the next open goes on with it, or puts it away for the page it is asked for.
    void HideKept(Window win)
    {
        WindowFrame.Keep(WinRT.Interop.WindowNative.GetWindowHandle(win));
        _lev?.Down();
        if (_here is { } h) { h.Table?.Show(false); h.View?.Hidden(); _rest = h; _here = null; }
        _shell?.SetSearch("");
        _closing = false;
        _ctx.Log.Line("hidden: keep ready is on");
        _saysGone?.Invoke();
    }

    /// The kept window as a new one would be: neither minimised nor maximised.
    void Unfold()
    {
        bool max = _ownMax;
        _ownMax = false; _minimized = false; _focused = false;
        if (max) DrawMax();
        if (_win!.AppWindow.Presenter is not OverlappedPresenter { State: not OverlappedPresenterState.Restored } p) return;
        _fixing = true;
        try { p.Restore(); } finally { _fixing = false; }
    }
}
