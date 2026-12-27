using System;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Features.Switcher;

namespace Mantle.App.Surfaces.Switcher;

// The "could not switch" notice (SWI-113, SWI-119): the switcher's own window, small, with one line of what happened and one of
// what to do. Core decides its words, its place and when it goes; here it is drawn, said to a screen reader, and clicked away.
internal sealed partial class SwitcherSurface
{
    Grid _note = null!;
    TextBlock _noteTitle = null!, _noteText = null!;
    long _noteId;

    /// Something of Core's is being drawn: a list of windows or a notice.
    bool Drawing => _seq > 0 || _noteId > 0;

    Grid NotePane()
    {
        // the whole panel takes the click; the brush is clear, but the pointer still finds it
        var clear = _ink.Of("LvBarFillHover").Color;
        clear.A = 0;
        var pane = new LauncherGrid(AutomationControlType.Text) { Visibility = Visibility.Collapsed, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(clear) };
        AutomationProperties.SetAutomationId(pane, "switcher.notice");
        AutomationProperties.SetLiveSetting(pane, AutomationLiveSetting.Assertive);
        TextBlock Line(double size, double height, string ink) => new()
        {
            FontSize = size, LineHeight = height, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = _ink.Of(ink),
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, IsHitTestVisible = false,
        };
        _noteTitle = Line(14, 20, "LvBarInk");
        _noteTitle.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _noteText = Line(12, 16, "LvBarInk2");
        var col = new StackPanel { Spacing = 4, Margin = new Thickness(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        col.Children.Add(_noteTitle);
        col.Children.Add(_noteText);
        pane.Children.Add(col);
        pane.Tapped += (_, e) =>
        {
            e.Handled = true;
            Go("a click on the notice", async () =>
            {
                var r = await _ctx.CallAsync("switcher.dismiss");
                if (!r.Ok) _ctx.Log.Line("switcher.dismiss did not go through (the notice goes by itself): " + r.Error);
            });
        };
        return pane;
    }

    void Note(SwitcherNoticeMsg m)
    {
        var lay = SwitcherLayout.Notice();
        _noteId = m.Id;
        _nudges = 0;
        (_winW, _winH, _left) = (m.WinW, m.WinH, lay.Margin);
        _noteTitle.Text = m.Title;
        _noteText.Text = m.Text ?? "";
        _noteText.Visibility = m.Text is null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(_note, m.Text is null ? m.Title : m.Title + " " + m.Text);
        _list.Visibility = _empty.Visibility = _foot.Visibility = Visibility.Collapsed;
        _note.Visibility = Visibility.Visible;
        Panel(lay.PanelW, lay.PanelH);
        PaintSoon();
    }

    void NoteEnd()
    {
        _noteId = 0;
        if (_seq <= 0) StopPaint();
        _note.Visibility = Visibility.Collapsed;
        _noteTitle.Text = _noteText.Text = "";                             // a window's title does not stay in a parked window
        AutomationProperties.SetName(_note, "");
    }

    async System.Threading.Tasks.Task NotePainted(long id)
    {
        var r = await _ctx.CallAsync("switcher.painted", new JsonObject { ["notice"] = id, ["vw"] = VW, ["vh"] = VH });
        if (!r.Ok) { _ctx.Log.Line("switcher.painted did not go through for a notice: " + r.Error); return; }
        if (_win == null || id != _noteId || _note.Visibility != Visibility.Visible) return;
        string said = AutomationProperties.GetName(_note);
        FrameworkElementAutomationPeer.CreatePeerForElement(_note)?.RaiseNotificationEvent(AutomationNotificationKind.Other,
            AutomationNotificationProcessing.ImportantMostRecent, said, "mantle.switcher.notice");
    }
}
