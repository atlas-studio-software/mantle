using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Player;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace Mantle.App.Surfaces.Player;

/// <summary>Keys: a list's own first, then a menu's, then the model decides, told where the focus is.</summary>
internal sealed partial class PlayerWindow
{
    static bool Down(VirtualKey k) => (InputKeyboardSource.GetKeyStateForCurrentThread(k) & CoreVirtualKeyStates.Down) != 0;

    public void FocusSearch()
    {
        if (_narrow && _win != null && !_m.Maximized) return;                // no search box in a narrow window
        _search.Focus(FocusState.Keyboard);
        _search.SelectAll();
    }

    readonly PlayerKeyOwner _keyOwner = new();
    /// The mouse is in use: a button that Tab had reached lets go of its ring and of Space.
    void MouseDown()
    {
        var b = _root.XamlRoot is { } x ? FocusManager.GetFocusedElement(x) as TaskButton : null;
        _keyOwner.MouseDown(b);
        if (b != null && b.FocusState != FocusState.Pointer) b.Focus(FocusState.Pointer);
    }
    void GiveBack(Control? to, bool openedByMouse)
    {
        bool quiet = _keyOwner.GiveBack(to, openedByMouse);
        to?.Focus(quiet ? FocusState.Pointer : FocusState.Keyboard);
    }

    /// Where the focus is, in the model's words.
    KeyPlace Where(DependencyObject? at)
    {
        KeyPlace p = 0;
        if (at is TextBox) p |= KeyPlace.Typing;
        if (at is TaskButton && _keyOwner.Owns(at)) p |= KeyPlace.OnButton;
        for (var d = at; d != null; d = VisualTreeHelper.GetParent(d))
        {
            if (ReferenceEquals(d, _menu?.Box)) p |= KeyPlace.InMenu;
            if (ReferenceEquals(d, _bar)) p |= KeyPlace.InBar;
            if (_tiles is { } t && ReferenceEquals(d, t.View)) p |= KeyPlace.InList;
        }
        return p;
    }

    void OnKey(object s, KeyRoutedEventArgs e)
    {
        if (Closing) return;
        var k = e.Key;
        bool ctrl = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift), alt = Down(VirtualKey.Menu), win = Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows);
        var at = FocusManager.GetFocusedElement(_root.XamlRoot) as DependencyObject;
        _keyOwner.KeyDown(at);
        var place = Where(at);
        bool plain = !ctrl && !alt && !win && !shift;
        if (e.KeyStatus.WasKeyDown && k is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down or VirtualKey.J or VirtualKey.L or VirtualKey.PageDown or VirtualKey.PageUp))
        {
            // held down: one press is one press, except where it walks; typing repeats as it should
            if ((place & (KeyPlace.Typing | KeyPlace.OnButton)) == 0) e.Handled = true;
            return;
        }
        if (_m.SaveDialog && k == VirtualKey.Enter && at is TextBox) { e.Handled = true; SaveIt(); return; }
        if (_menu != null && plain && k is (VirtualKey.Up or VirtualKey.Down)) { e.Handled = MenuKey(k == VirtualKey.Down ? 1 : -1); return; }
        if (plain && (place & KeyPlace.InList) != 0)
        {
            if (_tiles!.Key(k)) { e.Handled = true; return; }
            if (k == VirtualKey.Delete && _m.View == PlayerView.Queue) { e.Handled = true; Remove(_tiles.Here); return; }
        }
        if (plain && ReferenceEquals(at, _vol) && k is (VirtualKey.Left or VirtualKey.Right)) { e.Handled = true; _m.VolumeBy(k == VirtualKey.Right ? 0.05 : -0.05); return; }
        if (_m.Key((int)k, ctrl, shift, alt, win, place)) { e.Handled = true; return; }
        if (k == VirtualKey.Escape && at is TextBox && !_m.SaveDialog) { e.Handled = true; _play.Focus(FocusState.Programmatic); }
    }

    /// Off the queue, with the focus left on the line that took its place.
    void Remove(int i)
    {
        _m.RemoveAt(i);
        if (_tiles is { } t && t.Count > 0) t.Focus(System.Math.Min(i, t.Count - 1));
    }
}
