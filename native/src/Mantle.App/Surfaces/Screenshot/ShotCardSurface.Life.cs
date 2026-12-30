using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Commands;
using Mantle.Core.Features.Screenshot;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.System;
using CoreVirtualKeyStates = Windows.UI.Core.CoreVirtualKeyStates;

namespace Mantle.App.Surfaces.Screenshot;

// How long the card stays, and what you can do with it. The time rests while the pointer is on the card, while the
// keyboard is in it, and while something you asked for is on its way (SHOT-093, 107, 108); every change is told to the
// feature (screenshot.cardHold), whose backstop would otherwise put the card away.
internal sealed partial class ShotCardSurface
{
    const int AnswerMs = 15000, CopySaidMs = 2000, AfterActMs = 2000, AfterFailMs = 4000, SaveFailMs = 6000, SwapMs = 500;
    const string NoAnswer = "Mantle did not answer: try again", PathCopied = "Path copied";

    DispatcherQueueTimerHandle? _lifeT, _leaveT, _copyT;
    Storyboard? _timeBoard;
    double _left, _total;
    long _since;
    bool _held, _hover, _keyed, _keyFocus, _leaving, _saving, _opening, _copying, _savedHere, _saveByKey, _focusLater;
    long _swappedAt = -SwapMs;
    string? _copySaid;

    void ResetLife()
    {
        _lifeT?.Dispose(); _leaveT?.Dispose(); _copyT?.Dispose(); _unlaid?.Dispose();
        _lifeT = _leaveT = _copyT = _unlaid = null;
        _timeBoard?.Stop(); _timeBoard = null;
        _left = _total = 0;
        // the pointer or the keyboard may still be on the card when the next one takes its place
        _held = _leaving = _saving = _opening = _copying = _savedHere = _saveByKey = false;
        _copySaid = null; _warnHere = null;
        if (!_visible) _hover = _keyed = _keyFocus = false;
    }

    double Left => _held || _since == 0 ? _left : Math.Max(0, _left - Stopwatch.GetElapsedTime(_since).TotalMilliseconds);

    void StartLife(int ms)
    {
        _left = _total = Math.Max(1, ms);
        Run();
        Judge();
    }

    /// The clock and the hairline run from what is left.
    void Run()
    {
        _since = Stopwatch.GetTimestamp();
        _lifeT?.Dispose();
        _lifeT = new DispatcherQueueTimerHandle(_ctx.Dispatcher, (int)Math.Ceiling(_left), () => Leave("timeout"));
        double at = Math.Clamp(_left / _total, 0, 1);
        _timeBoard?.Stop();
        _timeScale.ScaleX = at;
        _time.Opacity = .35;
        var a = new DoubleAnimation { From = at, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(_left)) };
        Storyboard.SetTarget(a, _timeScale);
        Storyboard.SetTargetProperty(a, "ScaleX");
        _timeBoard = new Storyboard { Children = { a } };
        _timeBoard.Begin();
    }

    /// Held or not, from everything that can hold it. Told to the feature only when it changed.
    void Judge()
    {
        if (_card is not { } c || _leaving) return;
        bool held = _hover || _keyFocus || _saving || _opening || _copying;
        if (held == _held) return;
        if (held)
        {
            _left = Left; _held = true;
            _lifeT?.Dispose(); _lifeT = null;
            _timeBoard?.Stop(); _timeBoard = null;
            _timeScale.ScaleX = Math.Clamp(_left / _total, 0, 1);
            _time.Opacity = .15;
        }
        else { _held = false; Run(); }
        if (_ctx.Test) _ctx.Log.Line($"#{c.Seq}: {(held ? "held by " + (_hover ? "the pointer" : _keyFocus ? "the keyboard" : "its own work") : "let go")}, {_left:0} ms left");
        _ = Tell(Shot.CardHoldCmd, new JsonObject { ["seq"] = c.Seq, ["held"] = held, ["left"] = (int)Math.Round(_left) });
    }

    /// At least this long from now (after a save, a failure, "Path copied").
    void AtLeast(double ms)
    {
        if (_card == null || _leaving || Left >= ms) return;
        _left = ms; _total = Math.Max(_total, ms);
        if (_held) _timeScale.ScaleX = Math.Clamp(_left / _total, 0, 1);
        else Run();
    }

    /// The card goes: it slides out, and then the feature lets go of the frame. A new card in between stays (SHOT-109).
    void Leave(string why)
    {
        if (_card is not { } c || _leaving) return;
        _leaving = true;
        _lifeT?.Dispose(); _lifeT = null;
        int ms = _visible ? SlideOut() : 0;
        _leaveT = new DispatcherQueueTimerHandle(_ctx.Dispatcher, ms, () =>
        {
            if (_card != c && _card?.Seq != c.Seq) return;
            Gone(why);
            _ = Tell(Shot.CardDismissCmd, new JsonObject { ["seq"] = c.Seq, ["why"] = why });
        });
    }

    // ------------------------------------------------------------------ pointer and keyboard

    void SetHover(bool on)
    {
        if (on == _hover) return;
        _hover = on;
        _lev?.Hover(on);
        Judge();
        if (!on) ComeDown();
    }

    /// The card never takes the keyboard by itself; a click on it gives it (Esc, arrows, Ctrl+S: SHOT-096, 104, 105). Until the
    /// first one the window keeps NOACTIVATE, so that click does not put it in front before WinUI's Activate() has run: a window
    /// already in front stays deaf to keys (TopBarSurface.Prime). Later clicks are Windows' own business.
    void Pressed(object sender, PointerRoutedEventArgs e)
    {
        if (_win == null || Mantle.App.Host.Quiet) return;
        IntPtr h = _hwnd;
        long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64();
        if ((ex & Win32.WS_EX_NOACTIVATE) == 0) return;
        bool ground = !e.Handled;
        // once the press is dealt with: a button's own press comes first
        _ctx.Dispatcher.PostUi("the screenshot card's keyboard", () =>
        {
            if (_win == null || _hwnd != h || !_visible || _leaving) return;
            Win32.SetWindowLongPtr(h, Win32.GWL_EXSTYLE, new IntPtr(ex & ~Win32.WS_EX_NOACTIVATE));
            string got = Focus.Raise(h);
            if (Win32.GetForegroundWindow() != h) { _ctx.Log.Line("a click did not give the card the keyboard: " + got); return; }
            if (ground) _cardEl.Focus(FocusState.Programmatic);
        });
    }

    void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated)
        {
            _keyed = false;
            if (_keyFocus) { _keyFocus = false; Judge(); }   // the keyboard went elsewhere
            return;
        }
        // a click on the card's ground: keys reach the card, no button is ringed
        if (_visible && _root.XamlRoot != null && FocusManager.GetFocusedElement(_root.XamlRoot) is null) _cardEl.Focus(FocusState.Programmatic);
    }

    // _keyed: a key was pressed in the card since its window last got the keyboard. WinUI gives a window's first tab stop a
    // Keyboard focus by itself when the window is first shown, with nobody at the keys; that must not ring a button or hold
    // the card (it then never left).
    void Keyed()
    {
        if (_keyed) return;
        _keyed = true;
        LaterKeyFocus();
    }

    void OnGotFocus(object sender, RoutedEventArgs e)
    {
        if (_keyed && ReferenceEquals(e.OriginalSource, _cardEl) && _cardEl.FocusState == FocusState.Keyboard)
        {
            var on = Ring();
            if (on.Count > 0) (Down(VirtualKey.Shift) ? on[^1] : on[0]).Focus(FocusState.Keyboard);
            return;
        }
        LaterKeyFocus();
    }

    /// Once focus has settled: is the keyboard in the card? (A click also gives focus, and holds nothing.)
    void LaterKeyFocus()
    {
        if (_focusLater) return;
        _focusLater = true;
        _ctx.Dispatcher.PostUi("the screenshot card's focus", () =>
        {
            _focusLater = false;
            if (_win == null || _root.XamlRoot == null) return;
            bool on = _keyed && FocusManager.GetFocusedElement(_root.XamlRoot) is Control { FocusState: FocusState.Keyboard };
            if (on == _keyFocus) return;
            _keyFocus = on;
            Judge();
        });
    }

    static bool Down(VirtualKey k) => (InputKeyboardSource.GetKeyStateForCurrentThread(k) & CoreVirtualKeyStates.Down) != 0;

    /// The buttons that can be pressed now, in reading order.
    List<Button> Ring() => new[] { _pic, _save, _folder, _copy, _close }
        .Where(b => b.IsEnabled && b.Visibility == Visibility.Visible && (b != _pic || _picBox.Visibility == Visibility.Visible)).ToList();

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        Keyed();
        if (_card == null || _leaving) return;
        switch (e.Key)
        {
            case VirtualKey.Escape: e.Handled = true; Leave("Esc"); return;
            case VirtualKey.S when Down(VirtualKey.Control): e.Handled = true; Save("key"); return;
            case VirtualKey.Left or VirtualKey.Right:
                var on = Ring();
                if (on.Count == 0) return;
                int at = _root.XamlRoot != null && FocusManager.GetFocusedElement(_root.XamlRoot) is Button b ? on.IndexOf(b) : -1;
                int to = e.Key == VirtualKey.Right ? (at + 1) % on.Count : at <= 0 ? on.Count - 1 : at - 1;
                e.Handled = true;
                on[to].Focus(FocusState.Keyboard);
                return;
        }
    }

    static string Via(Button b) => b.FocusState == FocusState.Keyboard ? "key" : "button";

    // ------------------------------------------------------------------ what you can press

    async void Save(string via)
    {
        if (_card is not { CanSave: true, Saved: false } c || _leaving || _saving) return;
        _saving = true; _saveByKey = via == "key" && _keyFocus; _savedHere = true; _warnHere = null;
        Fill(c); Judge();
        var r = await Ask(Shot.CardSaveCmd, c.Seq, via);
        if (_card?.Seq != c.Seq) return;
        _saving = false;
        if (r is not { Ok: true })
        {
            if (!_card.Saved && _card.Warn == null) _warnHere = r == null ? NoAnswer : "Not saved: " + r.Error;
            AtLeast(SaveFailMs);
            if (_saveByKey) _ctx.Dispatcher.PostUi("back to Try again", () => { if (_save.Visibility == Visibility.Visible) _save.Focus(FocusState.Keyboard); });
        }
        Fill(_card); Judge();
    }

    /// Saved: the keyboard's user goes on at Show in folder, in the place Save had (SHOT-094).
    void AfterSave()
    {
        _swappedAt = Environment.TickCount64;
        if (!_saveByKey) return;
        _saveByKey = false;
        _ctx.Dispatcher.PostUi("on to Show in folder", () => { if (_folder.Visibility == Visibility.Visible) _folder.Focus(FocusState.Keyboard); });
    }

    async void Open(string via)
    {
        if (_card is not { Saved: true } c || _leaving || _opening) return;
        _opening = true;
        AtLeast(AfterActMs); Judge();
        var r = await Ask(Shot.CardOpenCmd, c.Seq, via);
        Answer(c, r, "Not opened: ", "opened", () => _opening = false);
    }

    async void Folder(string via)
    {
        if (_card is not { Saved: true } c || _leaving || _opening) return;
        // a quick save puts this button where Save was: the second half of a double-click on Save is not for it
        if (via == "button" && Environment.TickCount64 - _swappedAt < SwapMs) return;
        _opening = true;
        AtLeast(AfterActMs); Judge();
        var r = await Ask(Shot.CardFolderCmd, c.Seq, via);
        Answer(c, r, "Not opened: ", "folder", () => _opening = false);
    }

    void Answer(ShotCard c, CommandResult? r, string not, string went, Action done)
    {
        if (_card?.Seq != c.Seq) return;
        done();
        if (r is { Ok: true }) { Leave(went); return; }
        if (_card.Warn == null) _warnHere = r == null ? NoAnswer : not + r.Error;
        AtLeast(AfterFailMs);
        Fill(_card); Judge();
    }

    async void CopyPath(string via)
    {
        if (_card is not { Saved: true } c || _leaving || _copying || _copySaid == PathCopied) return;   // said already: a second press adds nothing
        _copying = true; Judge();
        var r = await Ask(Shot.CardCopyPathCmd, c.Seq, via);
        if (_card?.Seq != c.Seq) return;
        _copying = false;
        bool ok = r is { Ok: true };
        _copySaid = ok ? PathCopied : "Not copied";
        CopyWords(_copySaid, ok ? "accent" : "LvBarWarn", ok ? "The file's full path is on the clipboard" : "Not copied: " + (r == null ? "Mantle did not answer" : r.Error));
        AtLeast(CopySaidMs); Judge();
        _copyT?.Dispose();
        _copyT = new DispatcherQueueTimerHandle(_ctx.Dispatcher, CopySaidMs, () => { _copySaid = null; if (_card is { } on) Fill(on); });
    }

    /// Null = no answer in time.
    async Task<CommandResult?> Ask(string cmd, int seq, string via)
    {
        try
        {
            var t = _ctx.CallAsync("screenshot." + cmd, new JsonObject { ["seq"] = seq, ["via"] = via }).AsTask();
            if (await Task.WhenAny(t, Task.Delay(AnswerMs)) != t) { _ctx.Log.Line($"#{seq}: {cmd} had no answer in {AnswerMs / 1000} s"); return null; }
            var r = await t;
            _ctx.Log.Line($"#{seq}: {cmd} ({via}) {(r.Ok ? "ok" : "failed")}");   // the reason can hold a path: it is on the card, not here
            return r;
        }
        catch (Exception e)
        {
            _ctx.Log.Line($"#{seq}: {cmd} threw ({e.GetType().Name})");
            return CommandResult.Fail("that did not work: " + PlatformWords.Why(e));
        }
    }

    async Task Tell(string cmd, JsonObject args)
    {
        try
        {
            var r = await _ctx.CallAsync("screenshot." + cmd, args);
            if (!r.Ok) _ctx.Log.Line($"{cmd} was refused: {r.Error}");
        }
        catch (Exception e) { _ctx.Log.Line($"{cmd} threw ({e.GetType().Name})"); }
    }
}
