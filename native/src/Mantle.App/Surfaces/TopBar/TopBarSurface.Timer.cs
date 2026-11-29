using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Mantle.Core.Features.TopBar;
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
            _timerView = st.ValueKind == JsonValueKind.Object ? JsJson.FromElement(st) as JsonObject : null;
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

    /// The button's right edge in the bar's DIP (topbar.js: getBoundingClientRect().right), else 4 DIP in from the end.
    double TimerRight()
    {
        if (_timerBtn is { } b && b.ActualWidth > 0) return b.TransformToVisual(_root).TransformPoint(default).X + b.ActualWidth;
        return (_root.ActualWidth > 0 ? _root.ActualWidth : 1280) - 4;
    }
}
