using System;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Features.Unfold;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Bar.QuickSettings;

/// <summary>
/// The row "Power use" in quick settings and the view behind it. The row stands after "More settings" (the Electron look:
/// after the corners row) while the feature is on, or says why that could not be checked (PowerUseView.Row, asked at start,
/// each time the panel opens, and when a switch of the feature was changed). The view is the lists' own frame with <see cref="PowerUsePane"/> in place of the list. It reads only
/// while it is open, and not while the PC is locked or asleep. Ids: qs.power.row, and the pane's.
/// </summary>
internal sealed partial class QsPanel
{
    readonly DispatcherQueue _puUi = DispatcherQueue.GetForCurrentThread();
    PowerUsePane? _pu;
    Button? _puRow;
    TextBlock? _puName, _puSub;
    Canvas? _puChev;
    bool _puBad, _puLocked, _puAsleep, _puHears;
    bool _puKnown;                                       // an answer has been drawn: from then on the row neither comes nor goes while the panel is open
    (bool Show, bool Bad, string Sub)? _puLater;         // the newest answer that would have made it come or go: drawn in Closed

    /// Last in the constructor: BuildIslands has put "More settings" in its place by then.
    void BuildPowerUse()
    {
        if (_test && Environment.GetEnvironmentVariable("MANTLE_TEST_QS_NO_GAMEMODE") == "1") return;   // the qs pair compares like with like
        _pu = new PowerUsePane(B, Font(), async (verb, args) => await Call(verb, args), _log, _puUi);
        _pu.Root.Visibility = Visibility.Collapsed;
        Grid.SetRow(_pu.Root, 1);
        _sub.Children.Add(_pu.Root);

        _puRow = Btn("qs.power.row", PowerUseView.Name, double.NaN, L("LvQsGoRowH", 40));
        _puRow.HorizontalAlignment = HorizontalAlignment.Stretch;
        _puRow.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _puRow.Padding = LT("LvQsGoRowPad", new Thickness(12, 0, 8, 0));
        _puRow.CornerRadius = new CornerRadius(L("LvQsRCtl", 8));
        _puRow.IsTabStop = true;
        Stops(_puRow);
        var g = new Grid { ColumnSpacing = L("LvQsGoRowGap", 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _puName = Text(PowerUseView.Name, 13); _puSub = Text(PowerUseView.RowSub, 11);
        _puName.TextTrimming = TextTrimming.CharacterEllipsis; _puSub.TextTrimming = TextTrimming.CharacterEllipsis;
        _puChev = new Canvas { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_puChev, 1);
        g.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _puName, _puSub } });
        g.Children.Add(_puChev);
        _puRow.Content = g;
        _puRow.Visibility = Visibility.Collapsed;   // until usage.state says it is on
        _puRow.Click += (_, _) => Enter(PowerUseView.View);
        int after = _stack.Children.IndexOf(_isl && _moreRow != null ? _moreRow : _corners.Root);
        if (after >= 0) _stack.Children.Insert(after + 1, _puRow); else _stack.Children.Add(_puRow);
    }

    void PaintPowerUse()
    {
        if (_puRow == null || _puName == null || _puSub == null || _puChev == null) return;
        _puRow.Background = new SolidColorBrush();
        Line(_puName, L("LvQsLblFs", 13), L("LvQsLblLh", 18));
        Line(_puSub, L("LvQsSubFs", 11), L("LvQsSubLh", 15));
        _puName.Foreground = B("LgInk");
        _puSub.Foreground = B(_puBad ? "LgWarn" : "LgInk2");
        Fill(_puChev, ChevR, "LgInk2");
    }

    /// Is the row to be there? Asked when the host is up (so the first opening has it), when the panel opens and when a
    /// switch was changed. An answer that makes the row come or go waits until the panel is closed: nothing in the open
    /// panel moves under the pointer. Only when it was opened before any answer came is the first one drawn at once.
    async Task AskPowerUse()
    {
        if (_puRow == null || _puSub == null || _link == null) return;   // no road yet: Attach asks again
        var said = PowerUseView.Row(await Call("usage.state"));
        bool there = _puRow.Visibility == Visibility.Visible;
        _puLater = Open && _puKnown && said.Show != there ? said : null;
        if (_puLater == null) DrawPowerUseRow(said);
    }

    void DrawPowerUseRow((bool Show, bool Bad, string Sub) said)
    {
        if (_puRow == null || _puSub == null) return;
        var (show, bad, sub) = said;
        bool moved = show != (_puRow.Visibility == Visibility.Visible);
        _puKnown |= !bad;                                // "could not check" (Mantle's first moments) does not pin the row
        if (bad && !_puBad) _log("qs: power use: usage.state could not be read (the row says why)");
        if (moved) _log("qs: power use: the row " + (show ? "is there now" : "is gone"));
        _puBad = bad;
        _puSub.Text = sub;
        AutomationProperties.SetHelpText(_puRow, sub);
        ToolTipService.SetToolTip(_puRow, sub);
        _puRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PaintPowerUse();
        if (moved) Fit();   // only an open panel is fitted
    }

    /// The panel is closed: what had to wait is drawn for the next opening.
    void PowerUseClosed()
    {
        if (_puLater is { } said) { _puLater = null; DrawPowerUseRow(said); }
    }

    /// Enter: the pane stands in place of the list, or the list again.
    void FramePowerUse(bool on)
    {
        if (_pu != null) _pu.Root.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _vScroll.Visibility = _vMore.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
    }

    void OpenPowerUse()
    {
        if (_pu == null) return;
        var how = _puRow?.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;
        _puLocked = _puAsleep = false;
        if (!_puHears) { _puHears = true; SessionSignals.Shared.Locked += PowerUseLocked; }   // heard only while the view is open
        _pu.Awake(true);
        _pu.Theme();   // the theme may have changed since the view was last open
        _pu.Open();
        _puUi.PostUi("bar quicksettings work", () => { if (Open && _view == PowerUseView.View) _pu.First.Focus(how); });
    }

    void ClosePowerUse()
    {
        if (_puHears) { _puHears = false; SessionSignals.Shared.Locked -= PowerUseLocked; }
        _pu?.Close();
    }

    /// On the host loop.
    void PowerUseLocked(bool locked) => _puUi.PostUi("bar quicksettings work", () => { _puLocked = locked; _pu?.Awake(!_puLocked && !_puAsleep); });

    /// The PC goes to sleep, or woke (BarWindow.Start.cs PowerSaid), on the UI thread.
    internal void Asleep(bool on) { _puAsleep = on; _pu?.Awake(!_puLocked && !_puAsleep); }

    /// Esc in the view: the clear question first, then the view.
    bool EscapePowerUse()
    {
        if (_pu?.Escape() != true) Back("Esc");
        return true;
    }

    JsonObject? _madeUp;

    /// A --test run with MANTLE_TEST_QS_ANSWERS (verb -> one reply, or a list given one after the other, the last one stays;
    /// the history by "usage.power.history:<range>"; "<verb>:open" goes first while the panel is open): the made-up reply, or null when there is none for this verb.
    JsonObject? MadeUp(string verb, JsonObject? args)
    {
        if (!_test || Environment.GetEnvironmentVariable("MANTLE_TEST_QS_ANSWERS") is not { Length: > 0 } json) return null;
        _madeUp ??= JsonNode.Parse(json) as JsonObject ?? [];
        string key = args?["range"] is JsonValue range ? verb + ":" + range : verb;
        if (Open && _madeUp.ContainsKey(key + ":open")) key += ":open";   // how often it is asked before that is not the test's to know
        var said = _madeUp[key];
        if (said is JsonArray list) { said = list.Count > 0 ? list[0] : null; if (list.Count > 1) list.RemoveAt(0); }
        if (said is not JsonObject reply) return null;
        _log($"qs: test: a made-up answer for {key}");
        return (JsonObject)reply.DeepClone();
    }
}
