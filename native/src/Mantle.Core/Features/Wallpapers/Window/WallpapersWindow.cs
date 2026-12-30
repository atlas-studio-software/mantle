using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Wallpapers.Window;

public enum WallpaperKey { Left, Right, Up, Down, Home, End, Enter, Delete, Escape }

/// <summary>Where the keyboard is when a key is pressed. <see cref="Typing"/> = a text box or an open list, which keep Escape to themselves.</summary>
public enum WallpaperPlace { Grid, Tabs, Typing, Elsewhere }

/// <summary>Where the keyboard goes: a card, or a tab when <paramref name="Card"/> is null.</summary>
public sealed record WallpaperGoTo(string? Card, WallpaperView View);

/// <summary>
/// The Wallpapers window without a window: what it shows, what each press does, and where the keyboard goes next. Everything
/// here is called on the UI thread and comes back on it; the library is only touched on the lanes, so no press ever waits.
/// </summary>
public sealed partial class WallpapersWindow : IDisposable
{
    public const string Title = "Wallpapers", WindowTitle = "Mantle wallpapers";
    public const string AddText = "Add wallpapers…", AddTip = "Videos (mp4, webm), GIFs, pictures, or a .zip of an HTML wallpaper. You can also drop files on this window.";
    public const string AddFolderText = "Add folder…", AddFolderTip = "A folder holding an HTML wallpaper (a Lively web wallpaper, or any index.html)";
    public const string DropTitle = "Drop to add to your library", DropText = "Videos, GIFs and pictures are copied in. A folder or .zip is added as an HTML wallpaper.";
    public const string PausesTitle = "When it pauses", LivelyTitle = "From Lively", PageNotesTitle = "The wallpaper's own page reported:";
    public const string DismissTip = "Dismiss", MinimiseTip = "Minimise", CloseTip = "Close";
    public const int WaitingCards = 6;

    /// The window's size in DIPs: as big as this where the display allows, never smaller than the other.
    public const int Width = 1100, Height = 720, MinWidth = 760, MinHeight = 480;

    readonly IWallpaperShelf _shelf;
    readonly WallpaperLanes _lanes;
    readonly Dictionary<WallpaperView, string?> _focus = new() { [WallpaperView.Library] = null, [WallpaperView.BuiltIn] = null };
    WallpaperListing? _list;
    string _failed = "";
    WallpaperView? _view;
    string _chip = WallpaperPresets.All;
    int _reading;          // 1 = a read is queued and has not started: another change needs no second one
    bool _gone;

    public WallpapersWindow(IWallpaperShelf shelf, WallpaperLanes lanes)
    {
        (_shelf, _lanes) = (shelf, lanes);
        Show = Build();
        shelf.Changed += Refresh;
        Refresh();
    }

    /// What to draw now.
    public WallpapersShow Show { get; private set; }
    /// The settings of the focused wallpaper. Build its controls again only when this is another object: a change from outside must not take the slider out of his hand.
    public WallpaperEditor? Editor { get; private set; }

    /// Draw <see cref="Show"/> again.
    public event Action? Changed;
    /// Move the keyboard there and scroll it into view. Comes after <see cref="Changed"/>.
    public event Action<WallpaperGoTo>? KeyboardTo;
    /// Scroll this card into view; the keyboard stays where it is.
    public event Action<string>? ScrollTo;
    /// Open this web page; if that fails call <see cref="PageFailed"/>.
    public event Action<string>? OpenPage;
    /// Escape with nothing left to dismiss: close the window.
    public event Action? CloseAsked;

    /// The view on screen; his own library until the first reading.
    public WallpaperView View => _view ?? WallpaperView.Library;
    /// The card the details are about, or null.
    public string? Focused => _focus[View];

    /// <summary>The window closed. What he was dragging is saved; adding and importing go on.</summary>
    public void Dispose()
    {
        if (_gone) return;
        _gone = true;
        _shelf.Changed -= Refresh;
        Editor?.Leave();
    }

    /// <summary>Where the window opens on a display's work area (all in DIPs): centred, with room around it, never bigger than the area.</summary>
    public static GlassRect Place(GlassRect work)
    {
        int w = Math.Min(work.W, Math.Max(MinWidth, Math.Min(Width, work.W - 80))), h = Math.Min(work.H, Math.Max(MinHeight, Math.Min(Height, work.H - 80)));
        return new(work.X + (work.W - w) / 2, work.Y + (work.H - h) / 2, w, h);
    }

    // ---- reading ----

    /// Any thread.
    void Refresh()
    {
        if (_gone || System.Threading.Interlocked.Exchange(ref _reading, 1) == 1) return;
        Work(_lanes.Quick, () => { System.Threading.Interlocked.Exchange(ref _reading, 0); return Look(); }, Take, ReadFailed);
    }

    void ReadFailed()
    {
        _failed = "something went wrong inside Mantle";
        Draw();
    }

    /// A reading, numbered when it started: the two lanes can finish in either order, and an older one never replaces a newer one.
    (int Turn, WallpaperListing List) Look() => (System.Threading.Interlocked.Increment(ref _looks), _shelf.Read());
    int _looks, _looked;

    void Take((int Turn, WallpaperListing List) look)
    {
        var now = look.List;
        if (!now.Loaded || look.Turn < _looked) { Draw(); return; }      // what was asked for ended all the same
        _looked = look.Turn;
        (_list, _failed) = (now, "");
        _view ??= now.Current?.Preset == true ? WallpaperView.BuiltIn : WallpaperView.Library;
        if (_chip != WallpaperPresets.All && !now.Categories.Contains(_chip)) _chip = WallpaperPresets.All;
        NextThumb();
        Settle();
    }

    /// Something has the focus whenever there is something to focus, and the editor is about it.
    void Settle()
    {
        var shown = Shown();
        if (Focused is not { } id || shown.All(c => c.Id != id)) _focus[View] = (shown.FirstOrDefault(c => c.Selected) ?? shown.FirstOrDefault())?.Id;
        Edit();
        Draw();
    }

    void Draw() { if (_gone) return; Show = Build(); Changed?.Invoke(); }

    IReadOnlyList<WallpaperCard> All() => _list is not { } l ? Array.Empty<WallpaperCard>() : View == WallpaperView.Library ? l.Own : l.BuiltIn;
    IReadOnlyList<WallpaperCard> Shown() => View == WallpaperView.Library || _chip == WallpaperPresets.All ? All() : All().Where(c => c.Category == _chip).ToArray();
    WallpaperCard? Card(string? id) => id == null ? null : _list?.Own.Concat(_list.BuiltIn).FirstOrDefault(c => c.Id == id);

    // ---- moving about ----

    /// <summary>A card is clicked or gets the keyboard: the details are about it now.</summary>
    public void Pick(string id)
    {
        if (id == Focused || Shown().All(c => c.Id != id)) return;
        _focus[View] = id;
        Settle();
    }

    /// <summary>A tab. The card on the desktop is focused if it is in that view.</summary>
    public void Switch(WallpaperView view, bool keyboard = false)
    {
        if (_list == null) return;
        if (view != View) {
            _view = view;
            _focus[view] = null;
            Settle();
            if (Focused is { } id) ScrollTo?.Invoke(id);
        }
        if (keyboard) KeyboardTo?.Invoke(new(null, view));
    }

    /// <summary>A category of the built-in photos, or All.</summary>
    public void PickChip(string name)
    {
        if (_list is not { } l || name == _chip || (name != WallpaperPresets.All && !l.Categories.Contains(name))) return;
        _chip = name;
        Settle();
        if (Focused is { } id) ScrollTo?.Invoke(id);
    }

    /// <summary>The link of the empty library: the built-in photos, with the keyboard on one.</summary>
    public void EmptyLink()
    {
        Switch(WallpaperView.BuiltIn);
        KeyboardTo?.Invoke(new(Focused, View));
    }

    /// <summary>Focus a card in whichever view it is.</summary>
    void FocusOn(string id, bool keyboard)
    {
        if (Card(id) is not { } c) return;
        _view = c.Preset ? WallpaperView.BuiltIn : WallpaperView.Library;
        if (c.Preset && _chip != WallpaperPresets.All && c.Category != _chip) _chip = WallpaperPresets.All;
        _focus[View] = id;
        Settle();
        if (keyboard) KeyboardTo?.Invoke(new(id, View)); else ScrollTo?.Invoke(id);
    }

    /// <summary>A key press. True = it did something here, so nothing else may act on it.</summary>
    /// <param name="columns">How many cards are in a row now</param>
    /// <param name="held">The key was down already: arrows go on, but one press removes or sets one card</param>
    public bool Key(WallpaperKey key, WallpaperPlace place, int columns = 1, bool held = false)
    {
        if (key == WallpaperKey.Escape) {
            if (place == WallpaperPlace.Typing) return false;
            if (_notice != null) DismissNotice(); else CloseAsked?.Invoke();
            return true;
        }
        if (place == WallpaperPlace.Tabs) {
            if (key is not (WallpaperKey.Left or WallpaperKey.Right)) return false;
            Switch(View == WallpaperView.Library ? WallpaperView.BuiltIn : WallpaperView.Library, keyboard: true);
            return true;
        }
        if (place != WallpaperPlace.Grid) return false;
        var shown = Shown();
        if (shown.Count == 0) return false;
        int at = Math.Max(0, shown.ToList().FindIndex(c => c.Id == Focused));
        if (held && key is WallpaperKey.Enter or WallpaperKey.Delete) return true;
        if (key is WallpaperKey.Enter) { Set(shown[at].Id); return true; }
        if (key is WallpaperKey.Delete) { Remove(shown[at].Id, keyboardInGrid: true); return true; }
        columns = Math.Max(1, columns);
        int to = Math.Clamp(key switch {
            WallpaperKey.Left => at - 1, WallpaperKey.Right => at + 1, WallpaperKey.Up => at - columns, WallpaperKey.Down => at + columns,
            WallpaperKey.Home => 0, _ => shown.Count - 1,
        }, 0, shown.Count - 1);
        if (to != at) FocusOn(shown[to].Id, keyboard: true);
        return true;
    }

    /// <summary>One of the closed sections on the side is opened or closed.</summary>
    public void TogglePauses() { _pausesOpen = !_pausesOpen; Draw(); }
    public void ToggleLively() { _livelyOpen = !_livelyOpen; Draw(); }
    bool _pausesOpen, _livelyOpen;

    // ---- the lanes ----

    /// Run on a lane and take the answer on the UI thread. An exception never gets lost: the log has it, and he is told.
    void Work<T>(Action<Action> lane, Func<T> job, Action<T> done, Action failed) => lane(() => {
        T answer;
        try { answer = job(); }
        catch (Exception e) {
            _lanes.Log?.Invoke("the Wallpapers window: " + e.GetType().Name);
            _lanes.Ui(() => { if (!_gone) failed(); });
            return;
        }
        _lanes.Ui(() => { if (!_gone) done(answer); });
    });
}
