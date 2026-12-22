using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Launcher;
using Mantle.Core.Features.Search;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// What the launcher says besides its rows (launcher.js showNote / renderFooter / the Files group's status): the line under a
/// row, the Files line, the footer's warnings, "Getting your apps ready", and the armed row's running line. Each is one
/// element, made the first time it is needed and used again: nothing here is built on a plain open.
/// </summary>
internal sealed partial class LauncherSurface
{
    (string Id, LauncherLine Line, bool Ok)? _note;
    TextBlock? _noteLine, _filesLine;
    Border? _armBar;
    Row? _armRow;
    string? _indexError;
    readonly List<TextBlock> _moreNotices = [];
    StackPanel _noticeLines = null!;
    DispatcherQueueTimerLike? _getting;

    /// ApplyTheme(): these wear the theme's inks, so they are made again when next needed.
    void NotesTheme()
    {
        _noteLine = null; _filesLine = null;
        DropArmBar(); _armBar = null;
        foreach (var t in _moreNotices) _noticeLines.Children.Remove(t);
        _moreNotices.Clear();
    }

    Brush Ink(string lv, string glass) => _lv ? Lv(lv) : _tok.Brush(glass, _dark);

    static void SetText(TextBlock t, string text) { if (t.Text != text) t.Text = text; }

    TextBlock StatusText(string id, Thickness margin)
    {
        var t = new TextBlock { FontSize = _lv ? _spec.SubFont : 12, TextWrapping = TextWrapping.Wrap, Margin = margin };
        AutomationProperties.SetAutomationId(t, id);
        AutomationProperties.SetLiveSetting(t, AutomationLiveSetting.Polite);
        return t;
    }

    // ------------------------------------------------------------------ the line under a row

    void SetNote(string id, string raw, bool ok) { _note = (id, LauncherWords.Line(raw), ok); Render(); BringNote(); }

    void ClearNote() { if (_note == null) return; _note = null; Render(); }

    /// Render(): the note's element when this row is the one it belongs to. Text in line with the name (8 + 24 + 12).
    TextBlock? NoteUnder(string id)
    {
        if (_note is not { } n || n.Id != id) return null;
        _noteLine ??= StatusText("launcher.note", new Thickness(44, 0, 12, 8));
        SetText(_noteLine, n.Line.Text);
        _noteLine.Foreground = n.Ok ? Ink("LvBarOk", "LgInk2") : Ink("LvBarWarn", "LgWarn");
        ToolTipService.SetToolTip(_noteLine, n.Line.Detail);
        AutomationProperties.SetItemStatus(_noteLine, n.Ok ? "ok" : "failed");
        return _noteLine;
    }

    void BringNote()
    {
        if (_note is { } n && _view.Flat.Count > _sel && _view.Flat[_sel].Item.Id == n.Id) ScrollTo(_sel);
    }

    // ------------------------------------------------------------------ the Files group's own line

    TextBlock FilesLine(GroupStatus s)
    {
        _filesLine ??= StatusText("launcher.status-files", new Thickness(_lv ? 8 : 12, 4, 8, 4));
        var line = LauncherWords.Line(s.Text);
        _filesSaid = line.Text;
        AutomationProperties.SetName(_filesLine, line.Text);                 // the dots that step are for the eye only
        if (s.Kind == "pending") Dots(); else { StopDots(); SetText(_filesLine, line.Text); }
        _filesLine.Foreground = s.Kind == "error" ? Ink("LvBarWarn", "LgWarn") : Ink("LvBarInk2", "LgInk2");
        ToolTipService.SetToolTip(_filesLine, line.Detail);
        AutomationProperties.SetItemStatus(_filesLine, s.Kind);
        return _filesLine;
    }

    string _filesSaid = "";
    int _dot;
    DispatcherQueueTimerLike? _dotTimer;

    /// "Searching your files" with three dots that step (launcher.css grp-dots: 900 ms, 4 steps), only while the line is up.
    void Dots()
    {
        if (_filesLine == null) return;
        bool still = LauncherLook.Reduced();
        SetText(_filesLine, _filesSaid + LauncherWords.Dots(still ? 3 : _dot));
        if (still || _dotTimer != null) return;
        _dotTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, 225, () => { _dotTimer = null; if (!_shown || !_filePending) return; _dot++; Dots(); });
    }

    void StopDots() { _dotTimer?.Stop(); _dotTimer = null; _dot = 0; }

    // ------------------------------------------------------------------ the footer's warnings (LAU-078..081)

    void Footer()
    {
        var lines = LauncherWords.Footer(_indexError, _sources, (_lv ? LauncherWords.FrostFailed(_lvPanel?.State) : _look?.NoPicture), HelperLine(), _noKeyboard);
        if (_mode == RunMode && _run.Problem is { } p) lines.Add(LauncherWords.Line(p));   // LAU-107
        if (lines.Count == 0) { if (_noticeRow.Visibility != Visibility.Collapsed) _noticeRow.Visibility = Visibility.Collapsed; return; }
        while (_moreNotices.Count < lines.Count - 1)
        {
            var t = new TextBlock { FontSize = _notice.FontSize, TextWrapping = TextWrapping.Wrap, Foreground = _notice.Foreground, Margin = new Thickness(0, 2, 0, 0) };
            _moreNotices.Add(t);
            AutomationProperties.SetAutomationId(t, "launcher.notice-" + (_moreNotices.Count + 1));
            _noticeLines.Children.Add(t);
        }
        for (int i = 0; i <= _moreNotices.Count; i++)
        {
            var t = i == 0 ? _notice : _moreNotices[i - 1];
            t.Visibility = i < lines.Count ? Visibility.Visible : Visibility.Collapsed;
            if (i >= lines.Count) continue;
            SetText(t, lines[i].Text);
            ToolTipService.SetToolTip(t, lines[i].Detail);
        }
        _noticeRow.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ no answer yet, and no answer at all

    /// The first search has gone out and nothing is on screen: said only when it takes longer than 150 ms (LAU-072).
    void WaitForRows(int seq)
    {
        _getting?.Stop();
        _getting = DispatcherQueueTimerLike.After(_ctx.Dispatcher, LauncherWords.GettingAfterMs, () =>
        {
            _getting = null;
            if (seq != _seq || !_shown || Special || _view.Flat.Count > 0) return;
            _list.Children.Clear(); _rows.Clear();
            _list.Children.Add(EmptyLine(LauncherWords.Getting));
            SayCount(LauncherWords.Counts(false, 0));
        });
    }

    void SayCount(string words)
    {
        if (_counts.Text == words) return;
        AutomationProperties.SetName(_counts, words);
        _counts.Text = words;
    }

    /// A search that failed: its words where the rows were (LAU-077). The rows are gone, so no key can act on them.
    void ShowProblem(string text)
    {
        _getting?.Stop(); _getting = null;
        _hits = []; _view = new([], []); _sel = 0;
        Disarm();
        _list.Children.Clear(); _rows.Clear();
        var line = LauncherWords.Line(text);
        var t = StatusText("launcher.problem", _lv ? _spec.NonePadding : new Thickness(12, 16, 12, 16));
        t.FontSize = _lv ? _spec.NoneFont : 13;
        t.Foreground = Ink("LvBarWarn", "LgWarn");
        t.Text = line.Text;
        ToolTipService.SetToolTip(t, line.Detail);
        _list.Children.Add(t);
        SayCount(LauncherWords.Counts(true, 0));
        RenderHint();
    }

    // ------------------------------------------------------------------ the armed row's line: it runs out as the ask does

    void ShowArmBar(Row r, long leftMs)
    {
        if (ReferenceEquals(_armRow, r)) return;
        DropArmBar();
        _armBar ??= new Border
        {
            Height = 1, CornerRadius = new CornerRadius(.5), Opacity = .7, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(8, 0, 8, 2), IsHitTestVisible = false,
        };
        _armBar.Background = Ink("LvBarWarn", "LgWarn");
        r.Root.Children.Add(_armBar);
        _armRow = r;
        var v = ElementCompositionPreview.GetElementVisual(_armBar);
        v.StopAnimation("Scale.X");
        v.Scale = System.Numerics.Vector3.One;
        if (LauncherLook.Reduced()) return;                                   // LAU-043: it stands still when animations are off
        var a = v.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, Math.Clamp(leftMs / (float)ArmState.ArmMs, 0, 1));
        a.InsertKeyFrame(1, 0, v.Compositor.CreateLinearEasingFunction());
        a.Duration = TimeSpan.FromMilliseconds(Math.Max(1, leftMs));
        v.StartAnimation("Scale.X", a);
    }

    void DropArmBar()
    {
        if (_armRow == null) return;
        _armRow.Root.Children.Remove(_armBar);
        _armRow = null;
    }

    // ------------------------------------------------------------------ a row's full text, when the row cuts it (LAU-063)

    void RowTip(Row r)
    {
        var it = r.Item;
        string? tip = it == null ? null
            : it.Kind == "file" && it.Path.Length > 0 ? it.Path
            : r.Name.IsTextTrimmed || r.Sub.IsTextTrimmed ? LauncherWords.RowName(it) + (it.Subtitle.Length > 0 ? " · " + it.Subtitle : "")
            : null;
        if (r.Tip == tip) return;
        r.Tip = tip;
        ToolTipService.SetToolTip(r.Root, tip);
    }
}
