// HingeMotion.cs - the hinge opening and closing the launcher and Task View share in Electron's look (lane n-motion,
// docs/lanes/motion.md; ui/shared/unfold-live.js size 'pop'). Numbers: Mantle.Core.Look.Hinge. Composition runs every
// animation: no frame loop of our own, nothing running at rest. Without Electron's edge blur: WinUI has no blur strip that
// is free at rest. "Animation effects" off in Windows: a 120 ms fade and nothing moves.
using System;
using System.Numerics;
using Mantle.App.Surfaces.Launcher;
using Mantle.Core.Look;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace Mantle.App.Shell.Levitate;

internal sealed class HingeMotion
{
    readonly DispatcherQueue _q;
    readonly UIElement _dim;
    readonly (UIElement El, double Over)[] _panes;
    readonly HingeTurn _turn = new();

    /// <paramref name="dim"/>: the shade over the moving half. <paramref name="panes"/>: what opens, and how far past the
    /// pane's right edge each one draws (a shadow).
    public HingeMotion(DispatcherQueue q, UIElement dim, params (UIElement El, double Over)[] panes) { _q = q; _dim = dim; _panes = panes; }

    public bool Closing => _turn.Closing;

    static Visual Vis(UIElement el) => ElementCompositionPreview.GetElementVisual(el);

    /// From the left half to the whole pane. <paramref name="landed"/> runs once at the end, unless something newer came first.
    public void Open(double paneW, Action? landed = null)
    {
        Reset();
        long turn = _turn.Start(closing: false);
        var comp = Vis(_dim).Compositor;
        var batch = landed == null ? null : comp.CreateScopedBatch(CompositionBatchTypes.Animation);
        if (LevitateMotion.Reduced())
        {
            Vis(_dim).Opacity = 0;
            foreach (var (el, _) in _panes)
            {
                var v = Vis(el);
                v.Clip = null;
                v.StartAnimation("Opacity", Even(comp, Hinge.ReducedMs, (0, 0), (1, 1)));
                el.Opacity = 1;                                             // XAML's own value is the resting one
            }
        }
        else
        {
            var ease = Ease(comp, Hinge.In);
            foreach (var (el, over) in _panes)
            {
                var clip = comp.CreateInsetClip(); Vis(el).Clip = clip;
                clip.StartAnimation("RightInset", Swing(comp, Hinge.Shut(paneW, over), 0, ease, Hinge.PopMs * Hinge.Land));
            }
            Vis(_dim).StartAnimation("Opacity", Soft(comp, Hinge.PopMs, (0, 1), (Hinge.Land, 1), (1, 0)));
        }
        if (batch != null) Answer(batch, turn, landed!);
    }

    /// Shut again. <paramref name="done"/> runs once when it has landed, by a timer if no frame comes, and never when an
    /// <see cref="Open"/> or a <see cref="Rest"/> came first.
    public void Close(double paneW, Action done)
    {
        Reset();
        long turn = _turn.Start(closing: true);
        var comp = Vis(_dim).Compositor;
        var batch = comp.CreateScopedBatch(CompositionBatchTypes.Animation);
        if (LevitateMotion.Reduced())
        {
            foreach (var (el, _) in _panes)
            {
                var v = Vis(el);
                v.Clip = null;
                v.StartAnimation("Opacity", Even(comp, Hinge.ReducedMs, (0, 1), (1, 0)));
            }
        }
        else
        {
            var ease = Ease(comp, Hinge.Out);
            foreach (var (el, over) in _panes)
            {
                var v = Vis(el);
                var clip = comp.CreateInsetClip(); v.Clip = clip;
                clip.StartAnimation("RightInset", Swing(comp, 0, Hinge.Shut(paneW, over), ease, Hinge.PopMs));
                // off over the last eighth, so the half that is left does not pop off
                v.StartAnimation("Opacity", Soft(comp, Hinge.PopMs, (0, 1), (Hinge.GoneFrom, 1), (1, 0)));
            }
            Vis(_dim).StartAnimation("Opacity", Soft(comp, Hinge.PopMs, (0, 0), (1, 1)));
        }
        Answer(batch, turn, done);
    }

    /// Whole, unclipped and undimmed at once.
    public void Rest()
    {
        Reset();
        foreach (var (el, _) in _panes) Vis(el).Clip = null;
        var d = Vis(_dim); d.StopAnimation("Opacity"); d.Opacity = 0;
    }

    void Answer(CompositionScopedBatch batch, long turn, Action done)
    {
        batch.End();
        void Landed() { if (_turn.Finish(turn)) done(); }
        batch.Completed += (_, _) => { if (!Mantle.Core.Lifecycle.UiExitGate.App.Closed) Landed(); };
        DispatcherQueueTimerLike.After(_q, (int)Hinge.AnswerMs, Landed);
    }

    void Reset()
    {
        _turn.Cancel();
        foreach (var (el, _) in _panes) { var v = Vis(el); v.StopAnimation("Opacity"); v.Opacity = 1; }
    }

    static CompositionEasingFunction Ease(Compositor c, Mantle.Core.Look.Levitate.Bezier b) =>
        c.CreateCubicBezierEasingFunction(new Vector2((float)b.X1, (float)b.Y1), new Vector2((float)b.X2, (float)b.Y2));

    static ScalarKeyFrameAnimation Swing(Compositor c, double from, double to, CompositionEasingFunction ease, double ms)
    {
        var a = c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, (float)from); a.InsertKeyFrame(1, (float)to, ease);
        a.Duration = TimeSpan.FromMilliseconds(ms);
        return a;
    }

    /// Straight lines between the points.
    static ScalarKeyFrameAnimation Even(Compositor c, double ms, params (double At, double V)[] keys) => Keys(c, ms, c.CreateLinearEasingFunction(), keys);
    /// Composition's own easing between the points (what the launcher's dim has always had).
    static ScalarKeyFrameAnimation Soft(Compositor c, double ms, params (double At, double V)[] keys) => Keys(c, ms, null, keys);

    static ScalarKeyFrameAnimation Keys(Compositor c, double ms, CompositionEasingFunction? ease, (double At, double V)[] keys)
    {
        var a = c.CreateScalarKeyFrameAnimation();
        foreach (var (at, v) in keys)
            if (ease == null) a.InsertKeyFrame((float)at, (float)v); else a.InsertKeyFrame((float)at, (float)v, ease);
        a.Duration = TimeSpan.FromMilliseconds(ms);
        return a;
    }
}
