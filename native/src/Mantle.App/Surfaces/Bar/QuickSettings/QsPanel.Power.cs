using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.PowerMode;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Bar.QuickSettings;

/// <summary>
/// The power mode row's plan half and its keys (ui/bar/powermode.js, lane n-bar-qs). Off the Balanced plan the installed
/// power plans take the switch's place; on it they open from a small "Plan: ..." button. The state, the 3 s re-read and
/// what a refusal says are Mantle.Core's PowerModeRow and PowerModeView; here are the controls. Like Electron's radio
/// groups, one segment and one plan are tab stops: the arrows, Home and End move along, a mode is chosen as it is
/// reached, and a plan (heavier) only by Enter, Space or a click.
/// </summary>
internal sealed partial class QsPanel
{
    readonly PowerModeRow _pmc;
    readonly StackPanel _pmPlans = new() { Spacing = 2, Padding = new Thickness(2), Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
    readonly TextBlock _pmPlanNote;
    readonly Button _pmToggle;
    readonly List<Button> _pmPlanBtns = new();
    string _pmPlanKey = "";

    /// One timer of the 3 s re-read; disposing it stops it.
    sealed partial class QueueTimer : IDisposable
    {
        readonly DispatcherQueueTimer? _t;
        public QueueTimer(TimeSpan after, Action work)
        {
            _t = DispatcherQueue.GetForCurrentThread()?.CreateTimer();
            if (_t == null) return;
            _t.Interval = after; _t.IsRepeating = false;
            _t.Tick += (t, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); work(); };
            _t.Start();
        }
        public void Dispose() => _t?.Stop();
    }

    PowerModeRow NewPowerRow() => new(
        (verb, args) => _link != null ? _link.CallAsync(verb, args) : new ValueTask<CommandResult>(CommandResult.Fail("Mantle is still starting")),
        (after, work) => new QueueTimer(after, work),
        () => {
            if (!Open) return;
            Paint();
            DispatcherQueue.GetForCurrentThread()?.PostUi("bar quicksettings work", () => Fit());   // a longer row is not cut off
        });

    /// Electron's focus ring for the row's keyboard stops.
    void Stops(Button b)
    {
        b.UseSystemFocusVisuals = true;
        b.FocusVisualPrimaryThickness = new Thickness(1);
        b.FocusVisualSecondaryThickness = new Thickness(0);
        b.FocusVisualMargin = new Thickness(0);
    }

    static string KeyName(Windows.System.VirtualKey k) => k switch {
        Windows.System.VirtualKey.Left => "Left", Windows.System.VirtualKey.Right => "Right",
        Windows.System.VirtualKey.Up => "Up", Windows.System.VirtualKey.Down => "Down",
        Windows.System.VirtualKey.Home => "Home", Windows.System.VirtualKey.End => "End", _ => "",
    };

    void PowerSegKeys(Button b, int at)
    {
        Stops(b);
        b.KeyDown += (_, e) => {
            int to = PowerModeView.KeyTarget(KeyName(e.Key), at, PowerModeView.Modes.Length);
            if (to < 0) return;
            e.Handled = true;
            string mode = PowerModeView.Modes[to].Mode;
            _pmBtns[mode].IsTabStop = true;   // a control that is no tab stop takes no focus; the paint settles which one stays
            _pmBtns[mode].Focus(FocusState.Keyboard);
            _ = _pmc.SetAsync(mode);
        };
    }

    void BuildPlans(PowerModeRowView v)
    {
        string key = "";
        foreach (var p in v.Plans) key += p.Guid + "=" + p.Name + "|";
        if (key == _pmPlanKey) return;
        _pmPlanKey = key;
        _pmPlans.Children.Clear(); _pmPlanBtns.Clear();
        for (int i = 0; i < v.Plans.Count; i++) {
            int at = i;
            string guid = v.Plans[i].Guid;
            var b = Btn("qs.powermode.plan." + i, v.Plans[i].Name, double.NaN, 26);
            Stops(b);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Padding = new Thickness(9, 0, 9, 0);
            b.Content = new TextBlock { Text = v.Plans[i].Name, FontFamily = Font(), TextTrimming = TextTrimming.CharacterEllipsis };
            b.Click += (_, _) => _ = _pmc.SetPlanAsync(guid);
            b.KeyDown += (_, e) => {
                int to = PowerModeView.KeyTarget(KeyName(e.Key), at, _pmPlanBtns.Count);
                if (to < 0) return;
                e.Handled = true;
                _pmPlanBtns[to].IsTabStop = true;
                _pmPlanBtns[to].Focus(FocusState.Keyboard);
                RovePlan(to);
            };
            _pmPlanBtns.Add(b);
            _pmPlans.Children.Add(b);
        }
    }

    void RovePlan(int stop)
    {
        for (int i = 0; i < _pmPlanBtns.Count; i++) _pmPlanBtns[i].IsTabStop = i == stop;
    }

    /// The plan half, after the switch itself (PaintPower); <paramref name="v"/> is the same view.
    void PaintPlans(PowerModeRowView v)
    {
        bool hadFocus = PlanFocused();
        _pmHead.Text = v.Head;
        _pmSeg.Visibility = v.PickPlan ? Visibility.Collapsed : Visibility.Visible;
        int seg = 1, plan = 0;
        for (int i = 0; i < v.Segs.Count; i++) if (v.Segs[i].On) seg = i;
        for (int i = 0; i < v.Segs.Count; i++) _pmBtns[v.Segs[i].Mode].IsTabStop = i == seg;

        BuildPlans(v);
        for (int i = 0; i < v.Plans.Count; i++) if (v.Plans[i].On) plan = i;
        RovePlan(plan);
        _pmPlans.Visibility = v.PlansOpen && v.Plans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _pmPlans.CornerRadius = new CornerRadius(_isl ? L("LvQsRCtl", 8) : RCtl);
        _pmPlans.Background = _isl || !_dark ? B("LgTile") : B("LgField");
        _pmPlans.BorderBrush = B("LgEdgeOut");
        _pmPlans.BorderThickness = new Thickness(!_isl && _dark ? 1 : 0);
        AutomationProperties.SetName(_pmPlans, v.PickPlan ? v.Aria : "Power plan");
        for (int i = 0; i < v.Plans.Count; i++) {
            var p = v.Plans[i];
            var b = _pmPlanBtns[i];
            var tb = (TextBlock)b.Content;
            if (_isl) Line(tb, 13, 16); else tb.FontSize = _dark ? 13 : 12;
            b.CornerRadius = new CornerRadius(_isl ? L("LvQsRSeg", 6) : _dark ? RCtl - 2 : 5);
            bool block = p.On && !_isl && !_dark;   // light Electron look: the accent block; else the quiet chosen fill
            b.Background = !p.On ? B("LgFill0") : _isl ? B("LvBarFillOn") : block ? B("LgAcc") : B("LgPress");
            var ink = block ? B("LgAccOn") : p.On || !(_isl || _dark) ? B("LgInk") : B("LgInk2");
            b.Foreground = ink; tb.Foreground = ink;
            b.Opacity = p.Pending ? .6 : 1;
            b.FocusVisualPrimaryBrush = B("LgAcc");
            ToolTipService.SetToolTip(b, p.Title);
            AutomationProperties.SetHelpText(b, p.Title);
            AutomationProperties.SetItemStatus(b, p.On ? "chosen" : "");
        }
        foreach (var b in _pmBtns.Values) b.FocusVisualPrimaryBrush = B("LgAcc");

        _pmToggle.Visibility = v.PlanToggle != null ? Visibility.Visible : Visibility.Collapsed;
        if (v.PlanToggle != null) {
            var tb = (TextBlock)_pmToggle.Content;
            tb.Text = v.PlanToggle; tb.Foreground = B("LgInk2");
            _pmToggle.Background = B("LgFill0");
            _pmToggle.FocusVisualPrimaryBrush = B("LgAcc");
            AutomationProperties.SetName(_pmToggle, v.PlanToggle);
            AutomationProperties.SetItemStatus(_pmToggle, v.PlansOpen ? "open" : "closed");
        }
        if (v.PickPlan) _pmNote.Visibility = Visibility.Collapsed;
        _pmPlanNote.Text = v.PlanNote ?? "";
        _pmPlanNote.Foreground = B("LgWarn");
        Type(_pmPlanNote, Fs, 1.4);
        _pmPlanNote.Visibility = v.PlanNote != null ? Visibility.Visible : Visibility.Collapsed;

        // the list left with the keyboard in it: the toggle takes it, else the current segment (never lost)
        if (hadFocus && _pmPlans.Visibility == Visibility.Collapsed) {
            var to = _pmToggle.Visibility == Visibility.Visible ? _pmToggle : _pmBtns[PowerModeView.Modes[seg].Mode];
            if (!to.Focus(FocusState.Keyboard))
                DispatcherQueue.GetForCurrentThread()?.PostUi("bar quicksettings work", () => { if (Open) to.Focus(FocusState.Keyboard); });
        }
    }

    bool PlanFocused()
        => _pmPlans.Visibility == Visibility.Visible && Root.XamlRoot != null
            && FocusManager.GetFocusedElement(Root.XamlRoot) is Button b && _pmPlanBtns.Contains(b);
}
