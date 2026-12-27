using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Lifecycle;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;

namespace Mantle.App.Features.Unfold;

/// <summary>
/// What one unfold window draws. Everything here is called on the UI thread; the window is made, placed, shown, hidden
/// and taken away by <see cref="UnfoldWindows"/>, and when to do what is the feature's (Mantle.Core).
/// <para>Two rules for whoever draws: every task ends, on a timer of its own if frames stop coming (duration +
/// <see cref="EndPadMs"/>), and nothing holds on to an order's picture after <see cref="Park"/> (its owner wipes it).</para>
/// </summary>
internal interface IUnfoldDrawing
{
    public const int EndPadMs = 400;

    /// The window's whole content. Its background is see-through where nothing is drawn.
    FrameworkElement Root { get; }
    /// Opaque black at once, no animation: the next frame shown is black.
    void Arm();
    /// The opening, answered when it ended (also when <see cref="FinishAsync"/> ended it early). Nothing is left drawn.
    Task<UnfoldAnswer> PlayAsync(UnfoldOrder order);
    /// Input came: gone in <see cref="UnfoldTokens.FinishMs"/> from wherever it is.
    Task<UnfoldAnswer> FinishAsync();
    /// Starts as the live screen and ends covered; stays so.
    Task<UnfoldAnswer> CoverAsync(UnfoldOrder order);
    /// From wherever the cover got to, back to the live screen.
    Task<UnfoldAnswer> RevealAsync(UnfoldOrder order);
    /// The window is hidden: stop everything, answer what still waits, let every copy of the picture go.
    void Park();
}

/// <summary>
/// A sheet of black that fades. It is all there is for a PC whose animations are off (UNF-034) and for a play without a
/// picture; for the rest it is the last resort of <see cref="GpuDrawing"/>, which has the reason and says it.
/// </summary>
internal sealed class FadeDrawing : IUnfoldDrawing
{
    readonly FrameworkElement _root;
    readonly Fader _sheet;

    public FadeDrawing(DispatcherQueue queue)
    {
        _root = (FrameworkElement)XamlReader.Load(
            "<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' IsHitTestVisible='False'>" +
            "<Border x:Name='Sheet' Background='{ThemeResource LgUnfoldBlack}'/></Grid>");
        _sheet = new Fader(ElementCompositionPreview.GetElementVisual((UIElement)_root.FindName("Sheet")), queue);
        _sheet.Still(0);
    }

    public FrameworkElement Root => _root;

    public void Arm() => _sheet.Still(1);
    public void Park() => _sheet.Still(0);

    /// The black goes at once, but only after <paramref name="ms"/>: something opaque covers it by then.
    public Task DropAsync(int ms) => _sheet.To(null, 0, 1, delayMs: ms);

    public async Task<UnfoldAnswer> PlayAsync(UnfoldOrder order)
    {
        await _sheet.To(1, 0, UnfoldTokens.ReducedMs);
        return new UnfoldAnswer { Played = !order.Reduced && order.Picture != null, Technique = "fade" };
    }

    public async Task<UnfoldAnswer> FinishAsync()
    {
        // The play that this ends is answered with it, not before: its answer hides the window.
        await _sheet.To(null, 0, UnfoldTokens.FinishMs, keep: true);
        return UnfoldAnswer.Done;
    }

    public async Task<UnfoldAnswer> CoverAsync(UnfoldOrder order)
    {
        await _sheet.To(0, 1, order.Reduced ? UnfoldTokens.ReducedMs : UnfoldTokens.FoldMs);
        return new UnfoldAnswer { Technique = "fade" };
    }

    public async Task<UnfoldAnswer> RevealAsync(UnfoldOrder order)
    {
        await _sheet.To(null, 0, order.Reduced ? UnfoldTokens.ReducedMs : UnfoldTokens.RevealMs);
        return UnfoldAnswer.Done;
    }
}

/// <summary>One visual's opacity, one movement at a time. Every movement ends, also when no frame comes any more.</summary>
internal sealed class Fader
{
    readonly Visual _on;
    readonly DispatcherQueue _queue;
    readonly List<TaskCompletionSource> _owed = new();
    DispatcherQueueTimer? _end;
    float _to;
    int _run;

    public Fader(Visual on, DispatcherQueue queue) { _on = on; _queue = queue; }

    /// <param name="from">Null = from where it is now.</param>
    /// <param name="keep">Who waits for the fade this one replaces goes on waiting, for this one.</param>
    public Task To(float? from, float to, int ms, bool keep = false, int delayMs = 0)
    {
        int run = ++_run;
        if (!keep) Answer();
        var done = new TaskCompletionSource();
        _owed.Add(done);
        _to = to;

        var c = _on.Compositor;
        var fade = c.CreateScalarKeyFrameAnimation();
        if (from is { } f) { _on.StopAnimation("Opacity"); _on.Opacity = f; fade.InsertKeyFrame(0, f); }
        else fade.InsertExpressionKeyFrame(0, "this.StartingValue");
        fade.InsertKeyFrame(1, to, c.CreateLinearEasingFunction());
        fade.Duration = TimeSpan.FromMilliseconds(ms);
        fade.DelayTime = TimeSpan.FromMilliseconds(delayMs);
        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        _on.StartAnimation("Opacity", fade);
        batch.End();
        batch.Completed += (_, _) => { if (UiExitGate.App.Closed) return; End(run); };

        // Frames can stop (a sleeping display, a lost graphics device): it ends all the same.
        _end?.Stop();
        _end = _queue.CreateTimer();
        _end.Interval = TimeSpan.FromMilliseconds(delayMs + ms + IUnfoldDrawing.EndPadMs);
        _end.IsRepeating = false;
        _end.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; End(run); };
        _end.Start();
        return done.Task;
    }

    void End(int run)
    {
        if (run == _run) Still(_to);
    }

    public void Still(float opacity)
    {
        _run++;
        _end?.Stop(); _end = null;
        _on.StopAnimation("Opacity");
        _on.Opacity = opacity;
        Answer();
    }

    void Answer()
    {
        var owed = _owed.ToArray();
        _owed.Clear();
        foreach (var o in owed) o.TrySetResult();
    }
}
