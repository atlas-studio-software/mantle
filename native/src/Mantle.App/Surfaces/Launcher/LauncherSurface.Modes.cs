using Mantle.Core.Features.Launcher;
using Microsoft.UI.Xaml;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// What an open starts with (launcher.js MantleLauncherOpen / reset): the kept query for 90 s, a clean box after a launch, or
/// the mode it was asked for. The modes are LauncherMemory's: apps, search (Win+S), quick (Win+X, LauncherSurface.Quick.cs)
/// and run (Win+R, LauncherSurface.Run.cs). <see cref="OpenIn"/> is the way in for a mode.
/// </summary>
internal sealed partial class LauncherSurface
{
    readonly LauncherMemory _memory = new();

    /// Win+S (Core's SearchFeature, on the host thread) opens this window in search mode. Null = it is opening, else why it cannot.
    void ModesCreate() => Mantle.Core.Features.Search.SearchFeature.OpenLauncher = (mode, why) =>
        _ctx.Dispatcher.TryEnqueue(() => OpenIn(mode, null, why)) ? null : "the launcher's window is gone";

    /// Show(), before anything is drawn. Quick links sets itself up (EnterQuick).
    void StartOpen()
    {
        if (_mode == QuickMode) { _memory.Open(NowMs); return; }
        var s = _memory.Open(NowMs);
        SetMode(s.Mode);
        if (s.Mode == RunMode) { RunStart(s.Query); return; }
        if (s.Kept && _q.Text == s.Query) return;                            // the text, its rows and its files stand as they were
        _userMoved = false;
        ClearFiles();
        PutText(s.Query);
        // Quick links' and Run's rows never stand in for a search's while the first answer is on its way
        if (_view.Flat.Count > 0 && (_view.Flat[0].Item.Kind == "quick" || RunPage.Is(_view.Flat[0].Item.Kind))) { _view = new([], []); _sel = 0; _list.Children.Clear(); _rows.Clear(); }
    }

    void SetMode(string mode)
    {
        _mode = mode;
        Placeholder(LauncherWords.Placeholder(mode));
    }

    /// The empty box's words, which a screen reader hears as the box's help text (the mode is said there too).
    void Placeholder(string words)
    {
        if (_q.PlaceholderText == words) return;
        _q.PlaceholderText = words;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(_q, words);
    }

    /// The box's text without the search its change would start (the caller searches).
    void PutText(string text)
    {
        _queuedQ = text;
        if (_q.Text == text) return;
        _q.Text = text;
        _q.Select(text.Length, 0);                                           // WinUI leaves the caret at the start; a browser's box puts it at the end
    }

    /// Opens in a mode, with a query if one came (null = an empty box). The mode is set before the window shows. Over an open launcher it changes over in place.
    public void OpenIn(string mode, string? query, string why)
    {
        if (!_shown) { if (_mode == QuickMode) QuickHidden(); _memory.Pend(mode, query, NowMs); Show(why); return; }
        if (_mode == QuickMode) QuickHidden();
        Disarm(); _note = null; _userMoved = false;
        _hideTimer?.Stop(); _hideTimer = null;
        _ctx.Log.Line(mode + " mode over the open launcher (" + why + ")");
        if (mode == RunMode)
        {
            _debounce?.Stop(); _debounce = null;
            if (_mode == RunMode) { _q.SelectAll(); Render(); }              // it is up already
            else RunOver(string.IsNullOrEmpty(query) ? _q.Text : query);
            if (!_ctx.Test || _keys) _q.Focus(FocusState.Programmatic);
            return;
        }
        if (_mode == RunMode) RunStop();
        SetMode(mode);
        // no query of its own: what is typed stays, with its rows and files (LAU-009)
        if (!string.IsNullOrEmpty(query)) { ClearFiles(); PutText(query); }
        RunSearch(_q.Text, 0);
        if (_q.Text.Length > 0) QueueFiles();
        if (!_ctx.Test || _keys) _q.Focus(FocusState.Programmatic);
    }
}
