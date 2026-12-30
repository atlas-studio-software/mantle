// WallpapersSurface.Details.cs - the side: the picked wallpaper, what can be done with it, its controls (.Editor.cs), and under
// them two sections that open: when wallpapers pause, and what came from Lively. Made once; a draw only writes what changed.
using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.App.Shell.Levitate;
using Mantle.App.Surfaces.TaskManagerWindow;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Window;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.WallpapersIsland;

internal sealed partial class WallpapersSurface
{
    const double PictureDip = SideDip - 2 * Gutter;

    Border _preview = null!, _previewPhoto = null!;
    TextBlock _previewWait = null!, _hint = null!, _name = null!, _meta = null!, _desc = null!, _state = null!, _pageTitle = null!, _pauseNow = null!, _livelyText = null!, _livelyWhere = null!;
    TaskButton _sideCredit = null!, _set = null!, _pause = null!, _remove = null!, _pauseHead = null!, _livelyHead = null!, _copyNew = null!, _restore = null!;
    FrameworkElement _pauseMark = null!, _livelyMark = null!;
    Wrap _deeds = null!, _livelyDeeds = null!;
    StackPanel _card = null!, _stateBad = null!, _notes = null!, _pageNotes = null!, _editor = null!, _pauseBody = null!, _pauseNotes = null!, _rules = null!, _livelyBody = null!, _livelyLines = null!, _sections = null!;
    string? _previewFile;
    string _notesAre = "", _pageAre = "", _badAre = "", _pauseNotesAre = "";
    IReadOnlyList<WallpaperRuleLine>? _rulesAre;
    IReadOnlyList<WallpaperLivelyLine>? _livelyAre;
    string? _sideOf;

    FrameworkElement Side()
    {
        _previewWait = _ui.T("", 12, "LvBarInk3");
        _previewWait.HorizontalAlignment = HorizontalAlignment.Center;
        _previewPhoto = new Border { CornerRadius = new CornerRadius(8) };
        _preview = new Border { CornerRadius = new CornerRadius(8), Height = Math.Round(PictureDip * 9 / 16), Background = _ui.B("LvBarSunk"), Margin = new Thickness(0, 0, 0, 12), Child = new Grid { Children = { _previewWait, _previewPhoto } } };
        AutomationProperties.SetAccessibilityView(_preview, AccessibilityView.Raw);

        _hint = Words("walls.hint", 13, "LvBarInk2");
        _name = Words("walls.name", 16, "LvBarInk", semi: true);
        AutomationProperties.SetHeadingLevel(_name, AutomationHeadingLevel.Level2);
        _meta = Words("walls.meta", 12, "LvBarInk2");
        _meta.Margin = new Thickness(0, 2, 0, 0);
        _sideCredit = LinkButton("walls.side.credit");
        _sideCredit.Margin = new Thickness(-4, 2, 0, 0);

        _set = Primary(_ui.Pill("", "walls.set", () => { if (_sideOf is { } id) _model?.Set(id); }, height: 32));
        _pause = _ui.Pill("", "walls.pause", () => _model?.TogglePause(), height: 32);
        _remove = _ui.Pill("", "walls.remove", () => { if (_sideOf is { } id) _model?.Remove(id); }, height: 32);
        _remove.Fills("", "LvBarFillHover");
        _deeds = new Wrap { Gap = 8, Margin = new Thickness(0, 12, 0, 0), Children = { _set, _pause, _remove } };

        _desc = Words("walls.desc", 13, "LvBarInk2");
        _desc.Margin = new Thickness(0, 12, 0, 0);
        _state = Words("walls.state", 12, "LvBarInk2");
        _state.Margin = new Thickness(0, 12, 0, 0);
        _stateBad = Stack("walls.trouble", 12);
        _notes = Stack("walls.notes", 12);
        _pageTitle = Words("walls.page", 12, "LvBarInk", semi: true);
        _pageTitle.Margin = new Thickness(0, 12, 0, 0);
        _pageNotes = Stack("walls.page.notes", 4);
        _editor = new StackPanel { Margin = new Thickness(0, 20, 0, 0), Spacing = 12, Visibility = Visibility.Collapsed };
        _card = new StackPanel { Children = { _preview, _name, _meta, _sideCredit, _deeds, _desc, _state, _stateBad, _notes, _pageTitle, _pageNotes, _editor } };

        (_pauseHead, _pauseMark) = Head(WallpapersWindow.PausesTitle, "walls.pauses", () => _model?.TogglePauses(), () => _model?.Show.Pauses?.Open == true);
        _pauseNow = Words("walls.pauses.now", 13, "LvBarInk");
        _pauseNotes = Stack("walls.pauses.notes", 0);
        _rules = Stack("walls.rules", 4);
        _rules.Spacing = 8;
        _pauseBody = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 12), Visibility = Visibility.Collapsed, Children = { _pauseNow, _pauseNotes, _rules } };

        (_livelyHead, _livelyMark) = Head(WallpapersWindow.LivelyTitle, "walls.lively", () => _model?.ToggleLively(), () => _model?.Show.Lively?.Open == true);
        _livelyText = Words("walls.lively.text", 13, "LvBarInk");
        _livelyLines = Stack("walls.lively.lines", 0);
        _copyNew = _ui.Pill("", "walls.lively.copy", () => _model?.Import(false));
        _restore = _ui.Pill("", "walls.lively.restore", () => _model?.Import(true));
        _livelyDeeds = new Wrap { Gap = 8, Children = { _copyNew, _restore } };
        _livelyWhere = Words("walls.lively.where", 12, "LvBarInk3");
        _livelyWhere.IsTextSelectionEnabled = true;
        _livelyBody = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 12), Visibility = Visibility.Collapsed, Children = { _livelyText, _livelyLines, _livelyDeeds, _livelyWhere } };

        _sections = new StackPanel { Margin = new Thickness(0, 20, 0, 0), Children = { new Border { Height = 1, Background = _ui.B("LvBarHair"), Margin = new Thickness(0, 0, 0, 8) }, _pauseHead, _pauseBody, _livelyHead, _livelyBody } };
        _previewFile = null; _sideOf = null;
        _notesAre = _pageAre = _badAre = _pauseNotesAre = "";
        _rulesAre = null; _livelyAre = null;
        return new StackPanel { Margin = new Thickness(Gutter, 0, Gutter, Gutter), Children = { _hint, _card, _sections } };
    }

    void ForgetSide()
    {
        if (_previewPhoto != null) _previewPhoto.Background = null;
        _previewFile = null; _sideOf = null;
    }

    TextBlock Words(string id, double size, string ink, bool semi = false)
    {
        var t = _ui.T("", size, ink, semi, wrap: true);
        t.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(t, id);
        return t;
    }

    static StackPanel Stack(string id, double above)
    {
        var s = new StackPanel { Spacing = 6, Margin = new Thickness(0, above, 0, 0), Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(s, id);
        return s;
    }

    /// The line that opens a section: its words, and an arrow that turns.
    (TaskButton, FrameworkElement) Head(string words, string id, Action act, Func<bool> open)
    {
        var b = new TaskButton(_ui, 6) { Height = 32, Act = act, Opened = open, Margin = new Thickness(-8, 0, -8, 0) };
        var mark = _ui.G("\uE76C", 10, "LvBarInk2");
        mark.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
        mark.RenderTransform = new RotateTransform();
        b.Plate.Padding = new Thickness(8, 0, 8, 0);
        b.Plate.Child = new Grid { ColumnDefinitions = { new(), new() { Width = GridLength.Auto } }, Children = { _ui.T(words, 13, semi: true), TaskUi.At(mark, 0, 1) } };
        return (TaskUi.Named(b, words, id), mark);
    }

    void DrawHead(TaskButton head, FrameworkElement mark, StackPanel body, bool open)
    {
        if ((body.Visibility == Visibility.Visible) == open) return;
        Seen(body, open);
        ((RotateTransform)mark.RenderTransform).Angle = open ? 90 : 0;
        FrameworkElementAutomationPeer.FromElement(head)?.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
            open ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded, open ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);
    }

    void Paragraphs(StackPanel host, ref string are, IReadOnlyList<string> said, bool warn = false)
    {
        string all = string.Join('\n', said);
        if (all != are)
        {
            are = all;
            host.Children.Clear();
            foreach (var w in said) host.Children.Add(warn ? WarnLine(w, id: "walls.trouble." + host.Children.Count) : _ui.T(w, 12, "LvBarInk2", wrap: true));
        }
        Seen(host, said.Count > 0);
    }

    void DrawSide(WallpapersShow v)
    {
        var d = v.Details;
        if (d.Id != _sideOf && _sideOf != null) _side.ChangeView(null, 0, null, true);   // another wallpaper starts at its top
        _sideOf = d.Id;
        Say(_hint, d.Id == null ? d.Hint : "");
        Seen(_card, d.Id != null);
        if (d.Id != null) DrawCard(d);
        else { _previewPhoto.Background = null; _previewFile = null; }

        Seen(_sections, v.Pauses != null || v.Lively != null);
        if (v.Pauses is { } p) DrawPauses(p);
        if (v.Lively is { } l) DrawLively(l);
    }

    void DrawPauses(WallpaperPauseSide p)
    {
        DrawHead(_pauseHead, _pauseMark, _pauseBody, p.Open);
        if (p.Open)
        {
            Say(_pauseNow, p.Now);
            Paragraphs(_pauseNotes, ref _pauseNotesAre, p.Notes);
            if (_rulesAre == null || !_rulesAre.SequenceEqual(p.Rules))
            {
                _rulesAre = p.Rules.ToArray();
                _rules.Children.Clear();
                foreach (var r in p.Rules) _rules.Children.Add(Rule(r));
            }
            Seen(_rules, p.Rules.Count > 0);
        }
    }

    void DrawLively(WallpaperLivelySide l)
    {
        DrawHead(_livelyHead, _livelyMark, _livelyBody, l.Open);
        if (!l.Open) return;
        Say(_livelyText, l.Text);
        if (_livelyAre == null || !_livelyAre.SequenceEqual(l.Lines))
        {
            _livelyAre = l.Lines.ToArray();
            _livelyLines.Children.Clear();
            foreach (var x in l.Lines)
            {
                var t = _ui.T(x.Title, 12, wrap: true);
                var s = _ui.T(x.Text, 12, x.Bad ? "LvBarWarn" : "LvBarInk2", wrap: true);
                _livelyLines.Children.Add(new StackPanel { Children = { t, s } });
            }
        }
        Seen(_livelyLines, l.Lines.Count > 0);
        Put(_copyNew, l.CopyNew);
        Put(_restore, l.Restore);
        Seen(_livelyDeeds, l.CopyNew != null || l.Restore != null);
        Say(_livelyWhere, l.Where);
    }

    void DrawCard(WallpaperDetails d)
    {
        Seen(_preview, !_stacked);
        if (_previewWait.Text != d.Placeholder) _previewWait.Text = d.Placeholder;
        string? file = _stacked ? null : d.Thumb;
        if (file != _previewFile)
        {
            _previewFile = file;
            _previewPhoto.Background = null;
            if (file != null)
            {
                var photo = _previewPhoto;
                Picture(new Ask(file, (int)PictureDip, () => _previewFile == file && ReferenceEquals(photo, _previewPhoto), b => photo.Background = Whole(b)));
            }
        }
        Say(_name, d.Title);
        Say(_meta, d.Meta);
        Seen(_sideCredit, d.Credit != null);
        if (d.Credit is { } c)
        {
            Link(_sideCredit, c.Text);
            Tip(_sideCredit, c.Tip);
            var ink = _ui.B(c.Id != null ? OwnedInk.AccentKey : "LvBarInk2");
            if (!ReferenceEquals(_sideCredit.Words!.Foreground, ink)) _sideCredit.Words.Foreground = ink;
            _sideCredit.IsTabStop = c.Id != null;
            _sideCredit.Act = c.Id is { } id ? () => _model?.OpenCredit(id) : null;
        }
        Put(_set, d.Set);
        // The accent is for what can be pressed; "On your desktop" is only said.
        bool can = d.Set?.Enabled == true;
        _set.Fills(can ? OwnedInk.AccentKey : "LvBarFillOn", can ? OwnedInk.AccentKey : "LvBarFillOn");
        var on = _ui.B(can ? OwnedInk.AccentOnKey : "LvBarInk");
        if (!ReferenceEquals(_set.Words!.Foreground, on)) _set.Words.Foreground = on;
        Put(_pause, d.Pause);
        Put(_remove, d.Remove);
        Say(_desc, d.Desc);
        Say(_state, d.Bad ? "" : d.Line);
        Paragraphs(_stateBad, ref _badAre, new[] { d.Bad ? d.Line : "", d.Trouble }.Where(x => x != "").ToArray(), warn: true);
        Paragraphs(_notes, ref _notesAre, d.Notes);
        Say(_pageTitle, d.PageNotes.Count > 0 ? WallpapersWindow.PageNotesTitle : "");
        Paragraphs(_pageNotes, ref _pageAre, d.PageNotes);
    }

    /// "Another app is full screen | Pause", and under it why Mantle cannot do it when it cannot.
    Grid Rule(WallpaperRuleLine r)
    {
        var g = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new(), new() { Width = GridLength.Auto } }, RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto } } };
        g.Children.Add(_ui.T(r.Label, 12, "LvBarInk", wrap: true));
        var value = _ui.T(r.Value, 12, r.Honoured ? "LvBarInk2" : "LvBarInk3", wrap: true);
        value.MaxWidth = 140;                                               // a long list of apps goes on to the next line
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Top;
        g.Children.Add(TaskUi.At(value, 0, 1));
        if (r.Note != "")
        {
            var note = _ui.T(r.Note, 12, r.Honoured ? "LvBarInk2" : "LvBarWarn", wrap: true);
            Grid.SetColumnSpan(note, 2);
            g.Children.Add(TaskUi.At(note, 1));
        }
        return g;
    }
}
