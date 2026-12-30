using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Mantle.Core.Features.TopBar;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Surfaces.TopBar;

// Lane daily-driver (docs/lanes/daily-driver-cut.md): the timer button's menu (TOP-165..170), ui/topbar/topbar.js on
// Electron master 6f5735bb (openTool :194, toolClick :216, the timer.state listener :824). The rows are Core's
// TopBarTimer.Menu, the machine is Core's TopBarMenu (ForTool, CallFor, Commit, Key); this file only keeps the last
// timer.state and opens / closes the dropdown. The time itself is the timer feature's (TimerEngine), never this
// window's: the menu reads the wall clock only to word "ends 9:14 PM".
internal sealed partial class TopBarSurface
{
    /// The last timer.state (TimerEngine.View); null until the feature answers (the menu then says so, TOP-170).
    JsonObject? _timerView;
    /// The timer's button as drawn now (RenderRight makes it again on every redraw of the right side).
    Button? _timerBtn;

    /// Wall-clock ms: timer.state's endAt / startAt are wall-clock instants (NowMs is the monotonic count).
    static long WallMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// From InstallMenus: timer.state is replayed, so the last state arrives at once when the feature has one.
    void InstallTimer()
    {
        _subs.Add(_ctx.On<JsonElement>("timer.state", st =>
        {
            var was = _timerView;
            _timerView = st.ValueKind == JsonValueKind.Object ? JsJson.FromElement(st) as JsonObject : null;
            RenderRight(); Fit();   // TOP-161: the face follows the state (topbar.js:830 renderStats)
            Retick();
            // TOP-171 (topbar.js:203 refreshToolMenu): an open timer menu takes the new rows, keeping the hovered and armed ones
            if (_open is { Tool: "timer" } o && o.RefreshTool(TopBarTimer.Menu(_timerView, WallMs))) RenderMenus();
            // TIMER-025 (topbar.js:833): the pop-up did not come up, so the bar itself says that the time is over, once
            if (TopBarTimer.FailedNote(was, _timerView) is { } note) SetNote(note);
        }));
    }

    /// TOP-165 (topbar.js:216 toolClick, :194 openTool): a press opens the timer's menu hung from the button's right
    /// edge; a press on the open one closes it and gives the app the keyboard back.
    void OnTimerPress()
    {
        if (_open?.Tool == "timer") { CloseAll(true, "the timer pressed again"); _ctx.Log.Line("tool pressed: timer (closed; refocus)"); return; }
        _open = TopBarMenu.ForTool("timer", TopBarTimer.Menu(_timerView, WallMs), TimerRight());
        _openKey = "tool:timer";
        PaintTitles();
        RenderMenus();
        _ctx.Log.Line($"tool pressed: timer (open; {_open.Top.Items.Count} rows{(_timerView == null ? "; no timer.state yet" : "")})");
    }

    // ---- the face (TOP-161/162) and its tick (TOP-163)
    /// topbar.js PAUSE_GLYPH (:49): two strokes, 1.75 wide.
    const string PausePath = "M5.75,4.5 V11.5 M10.25,4.5 V11.5";
    /// The time's text, so a tick sets its words only (topbar.js tickCell); null while the plain glyph shows.
    Microsoft.UI.Xaml.Documents.Run? _timerRun;
    DispatcherQueueTimer? _timerTick;

    /// topbar.js toolsHtml (:157-171) and topbar.css:305-308: the 13 DIP glyph (the pause glyph while paused), 5 DIP,
    /// then the time right-aligned in at least 4.6ch with tabular figures. Paused,
    /// both are in ink-2 on a plain bar; on the islands every ink is the island's one (Ib), so only the glyph tells.
    StackPanel TimerFace(TimerCell c)
    {
        const string id = "topbar.tool.timer";
        string ink = c.Paused ? "LgInk2" : "LgInk";
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        row.Children.Add(c.Paused ? Glyph(PausePath, 13, Ib(id, ink), 1.75) : Glyph(TimerPath, 13, Ib(id, ink), TopBarIslands.IconStroke(_dark)));
        var v = new TextBlock { MinWidth = 4.6 * Ch(), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = Ib(id, ink) };
        if (_islands) v.FontSize = TopBarIslands.TextFs(_dark);
        var run = Tabular(c.Text);
        v.Inlines.Add(run);
        row.Children.Add(v);
        _timerRun = run;
        return row;
    }

    /// TOP-163 retick (topbar.js:173-180): one one-shot per shown second (the next change + 15 ms, at least 20 ms,
    /// TimerCore.BarRedrawMs); nothing is armed while nothing runs, it is paused, or the bar is hidden (TIMER-006:
    /// HideWin stops it; ShowWin writes the time before the bar is seen, so a peek is right at once, TIMER-007).
    void Retick()
    {
        _timerTick?.Stop();
        if (!_shown || TopBarTimer.StateOf(_timerView) is not { } st) return;
        if (global::Mantle.Core.Features.Timers.TimerCore.BarRedrawMs(st, WallMs) is not { } ms) return;
        if (_timerTick == null)
        {
            _timerTick = _win.DispatcherQueue.CreateTimer();
            _timerTick.IsRepeating = false;
            _timerTick.Tick += (t, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); TickCell(); Retick(); };
        }
        _timerTick.Interval = TimeSpan.FromMilliseconds(ms);
        _timerTick.Start();
    }

    /// tickCell (topbar.js:182-188): the words only; a new width ("9:59" after "10:00") lays the right side out again.
    void TickCell()
    {
        var c = TopBarTimer.Cell(TopBarTimer.StateOf(_timerView), WallMs);
        if (_timerRun == null || c == null || _timerRun.Text.Length != c.Text.Length) { RenderRight(); Fit(); return; }
        _timerRun.Text = c.Text;
        if (_timerBtn != null) { ToolTipService.SetToolTip(_timerBtn, c.Title); Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_timerBtn, c.Title); }
    }

    /// The button's right edge in the bar's DIP (topbar.js: getBoundingClientRect().right), else 4 DIP in from the end.
    double TimerRight()
    {
        if (_timerBtn is { } b && b.ActualWidth > 0) return b.TransformToVisual(_root).TransformPoint(default).X + b.ActualWidth;
        return (_root.ActualWidth > 0 ? _root.ActualWidth : 1280) - 4;
    }
}
