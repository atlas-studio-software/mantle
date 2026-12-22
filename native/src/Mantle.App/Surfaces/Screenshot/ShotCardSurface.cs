using System;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Screenshot;
using Mantle.Core.Look;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Mantle.App.Surfaces.Screenshot;

// The card after a capture: a small picture, "Screenshot copied", Save / Show in folder / Copy path (ui/screenshot/card.js,
// card.css; rows SHOT-078..121). The feature decides every word (ShotCards); this draws them and says what you did.
//
// THE WINDOW is made for a card and closed IdleCloseMs after the last one went, so at rest there is no window, no timer
// and no picture. (Kept parked instead, a WinUI window costs tens of MB; made at start, 0.4 to 0.7 % of a core for its
// first seconds: measured for the clipboard panel.) It never takes the keyboard when it appears; a click on it may.
// It has ONE size, the largest a card can need plus the way the bar can push it, at the bottom right of the main
// screen's work area. The card inside is laid out by its content, so no change of words can ever be cut by the window,
// and the window's SHAPE (a region) follows the card, so everywhere else clicks reach what is below.
//
// .Look = what is drawn; .Life = the time it stays, keys, buttons; .Place = corner, bar, shape, shadow; .Test = --test steps.
[Surface("screenshot-card", AtStart = true)]
internal sealed partial class ShotCardSurface : ISurface
{
    /// Not the overlay's title: a screen reader (and a test) can tell the two windows apart.
    internal const string Title = "Mantle Screenshot card";
    const int IdleCloseMs = 30000;

    ISurfaceContext _ctx = null!;
    IDisposable? _cardSub, _clearSub, _themeSub, _frameSub, _knownSub;
    DispatcherQueueTimerHandle? _idle;
    Window? _win;
    IntPtr _hwnd;
    bool _dark = true, _activated, _visible;
    /// The card on screen; null when there is none.
    ShotCard? _card;

    public bool Shown => _card != null;

    public void Create(ISurfaceContext ctx)
    {
        _ctx = ctx;
        _themeSub = ctx.On<ThemePayload>("theme", t => SetTheme(t.View.Theme == "dark"));
        _cardSub = ctx.On<ShotCard>(Shot.CardEvent, OnCard);
        _clearSub = ctx.On<ShotCardClear>(Shot.CardClearEvent, c =>
        {
            if (_card is not { } on) return;
            if (c.Seq != on.Seq) { _ctx.Log.Line($"#{c.Seq} was cleared; #{on.Seq} is on screen and stays"); return; }
            Gone(c.Why);
        });
        if (ctx.Test) TestCreate();
        ctx.Log.Line("listening; the window is made on the first card");
    }

    void OnCard(ShotCard c)
    {
        try
        {
            if (_card is { } on && on.Seq == c.Seq && !_leaving) { Update(c); return; }
            Begin(c);
        }
        catch (Exception e)
        {
            // the picture is on the clipboard whatever happens here; the feature still has to let go of the frame
            _ctx.Log.Line($"#{c.Seq}: the card could not be shown ({e.GetType().Name}: {e.Message})");
            _ = Tell(Shot.CardDismissCmd, new JsonObject { ["seq"] = c.Seq, ["why"] = "the card could not be shown" });
            Gone("it could not be shown");
        }
    }

    /// A new card: also over one that is still sliding out (it stays up, with the new words).
    void Begin(ShotCard c)
    {
        _idle?.Dispose(); _idle = null;
        bool fresh = !_visible;
        MakeWindow();
        ResetLife();
        _card = c;
        Fill(c);
        LoadPicture(c);
        Place();
        Reveal();
        SlideIn(fresh);
        StartLife(c.LifeMs);
        WatchLayout(c.Seq);
        _ctx.Log.Line($"#{c.Seq}: card up ({c.Kind}{(c.Saved ? ", saved" : c.CanSave ? ", can save" : "")}{(c.Warn != null ? ", warning" : "")}, {c.LifeMs} ms)");
    }

    /// The same card says something else (saved, a warning): no slide, at least the time the feature gives it.
    void Update(ShotCard c)
    {
        bool saved = c.Saved && _card is { Saved: false };
        _card = c;
        _warnHere = null;
        Fill(c);
        if (_pictureSeq != c.Seq) LoadPicture(c);
        if (saved) AfterSave();
        AtLeast(c.LifeMs);
        _ctx.Log.Line($"#{c.Seq}: card changed ({(c.Saved ? "saved" : c.CanSave ? "can save" : "no save")}{(c.Warn != null ? ", warning" : "")})");
    }

    /// The card is off the screen now, and its picture dropped (SHOT-111).
    void Gone(string why)
    {
        int seq = _card?.Seq ?? 0;
        ResetLife();
        _card = null;
        DropPicture();
        StopFollow();
        _lev?.Down();
        if (_visible) { Win32.ShowWindow(_hwnd, Bar.Frame.FrameNative.SW_HIDE); _visible = false; }
        if (_win != null)
        {
            _idle?.Dispose();
            _idle = new DispatcherQueueTimerHandle(_ctx.Dispatcher, IdleCloseMs, () => CloseWindow("no card for " + IdleCloseMs / 1000 + " s"));
        }
        if (seq != 0) _ctx.Log.Line($"#{seq}: card gone ({why}); its picture is dropped");
    }

    void MakeWindow()
    {
        if (_win != null) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        BuildLook();
        _win = new Window { Title = Title, Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;
        _win.SystemBackdrop = new TransparentBackdrop();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int pref = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, 4);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Mantle.App.Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        _win.Activated += OnActivated;
        _win.Closed += (_, _) => { if (_win != null) { _win = null; Forget(); _ctx.Log.Line("the window was closed from outside"); } };
        _activated = false; _visible = false; _flat = false;
        ShotCardWindow.Set(_hwnd);
        _ctx.Log.Line($"window made in {System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms");
    }

    /// On screen, on top, the keyboard left where it is.
    void Reveal()
    {
        IntPtr over = Win32.GetForegroundWindow();
        if (over == _hwnd) over = IntPtr.Zero;
        if (!_activated)
        {
            _activated = true;
            _win!.Activate();   // the first showing is WinUI's own; it can take the foreground, so that goes straight back
            if (over != IntPtr.Zero && Win32.GetForegroundWindow() == _hwnd) Win32.SetForegroundWindow(over);
            // From here on the window is shown with SW_SHOWNOACTIVATE. Without NOACTIVATE a click on the card gives it the
            // keyboard (Esc, arrows, Ctrl+S: SHOT-096, 104, 105); it still never takes it by itself.
            if (!Mantle.App.Host.Quiet)
                Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() & ~Win32.WS_EX_NOACTIVATE));
        }
        else if (!_visible) Win32.ShowWindow(_hwnd, Win32.SW_SHOWNOACTIVATE);
        WindowKinds.StripFrame(_hwnd);
        _visible = true;
        WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "screenshot-card", over, (ok, why) =>
        {
            if (!ok) _ctx.Log.Line("the card is not on top: " + why);
            else if (_ctx.Test) _ctx.Log.Line("raised: on top of everything");
        });
    }

    void CloseWindow(string why)
    {
        _idle?.Dispose(); _idle = null;
        if (_win is not { } w) return;
        _win = null;
        Forget();
        try { w.Close(); } catch (Exception e) { _ctx.Log.Line("the window did not close cleanly (" + e.Message + ")"); }
        _ctx.Log.Line("window closed (" + why + ")");
    }

    /// Everything that belonged to the window.
    void Forget()
    {
        ResetLife();
        _card = null;
        StopFollow();
        DropPicture();
        _lev?.Release(); _lev = null;
        _shadowKey = ""; _shape = default;
        _visible = false; _hwnd = IntPtr.Zero;
        ShotCardWindow.Set(IntPtr.Zero);
    }

    void SetTheme(bool dark)
    {
        if (dark == _dark) return;
        _dark = dark;
        if (_win == null) return;
        _root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _ink.Theme(dark);
        _lev?.Theme(dark);
        _lev?.Hover(_hover);   // the panel keeps the old theme's sheen until the next hover (dark 5 %, light 12 %)
        if (_ctx.Test) _ctx.Log.Line("theme " + (dark ? "dark" : "light"));
    }

    /// surface.show: a card only ever comes from a capture. In --test, the next step of MANTLE_TEST_SHOTCARD.
    public void Show(string why)
    {
        if (_ctx.Test) { TestStep(why); return; }
        _ctx.Log.Line("surface.show (" + why + "): the card shows after a capture; nothing was shown");
    }

    public void Hide(string why)
    {
        if (_card != null) Leave("hidden: " + why);
    }

    public void Destroy(string why)
    {
        _cardSub?.Dispose(); _clearSub?.Dispose(); _themeSub?.Dispose(); _frameSub?.Dispose(); _knownSub?.Dispose();
        _cardSub = _clearSub = _themeSub = _frameSub = _knownSub = null;
        CloseWindow(why);
        _ctx?.Log.Line("destroyed (" + why + ")");
    }
}
