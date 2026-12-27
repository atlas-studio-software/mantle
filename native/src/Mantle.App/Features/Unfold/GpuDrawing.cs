using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Lifecycle;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Features.Unfold;

/// <summary>
/// The full unfold in one window: a <see cref="UnfoldPainter"/> draws every frame on its own thread with
/// <see cref="UnfoldGpu"/>, and this puts them in the window. When the graphics card cannot, the processor draws the same
/// thing; when that cannot either, the black fades (<see cref="FadeDrawing"/>). Each time the reason goes with the answer,
/// and the next play asks the card again.
/// <para>UI thread only. Each order takes the place of the one before (<see cref="Next"/>), which then ends at once, and
/// every wait has an end of its own, so all of it fits in the time the feature gives an order.</para>
/// </summary>
internal sealed class GpuDrawing : IUnfoldDrawing
{
    public const string TooSlow = "the graphics card took too long to get the full unfold ready, so the simpler unfold played",
        Stopped = "the display stopped taking frames, so the unfold ended early",
        Asked = "a test asked for the simpler unfold";
    /// Until the first frame is there: both ways of drawing together, and the card alone.
    const int ReadyMs = 900, CardMs = 650, LeastMs = 200;
    /// The first frame of the picture is in the window: this many frames of the window, or this long.
    const int ShownFrames = 2, ShownMs = 100;
    /// The black under the picture goes while the picture still covers all of it.
    const int SheetMs = 300;
    /// It broke off half way.
    const int BreakMs = 160;

    /// The UI tests' switch (UnfoldScript): "gpu", "software" or "fade"; null = the best there is.
    internal static string? Only { get; set; }

    readonly DispatcherQueue _queue;
    readonly Func<UnfoldDisplay> _at;
    readonly Action<string> _log;
    readonly Grid _root = new() { IsHitTestVisible = false };
    readonly SwapChainPanel _panel = new();
    readonly FadeDrawing _fade;
    readonly Fader _whole;
    UnfoldPainter? _painter;
    bool _fading;          // the fade has this order
    bool _shown;           // the painter's frames are in the window
    int _run;
    TaskCompletionSource _cut = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Task _leaving = Task.CompletedTask;

    /// <param name="at">The display it is on now.</param>
    public GpuDrawing(DispatcherQueue queue, Func<UnfoldDisplay> at, Action<string> log)
    {
        _queue = queue; _at = at; _log = log;
        _fade = new FadeDrawing(queue);
        _root.Children.Add(_fade.Root);   // the black, under the picture
        _root.Children.Add(_panel);
        _whole = new Fader(ElementCompositionPreview.GetElementVisual(_root), queue);
        Warm(log);
    }

    public FrameworkElement Root => _root;

    /* ---- orders ---- */

    public void Arm()
    {
        Next();
        _fade.Arm();
    }

    public void Park()
    {
        Next();
        _fade.Park();
    }

    public async Task<UnfoldAnswer> PlayAsync(UnfoldOrder order)
    {
        int run = Next();
        _fade.Arm();
        if (order.Reduced || order.Picture == null) return await Simple(f => f.PlayAsync(order), null);

        var (technique, why, prep) = await ReadyAsync(order.Picture, UnfoldMotion.Opening(0), run);
        if (run == _run && technique == null) return await Simple(f => f.PlayAsync(order), why);
        UnfoldAnswer Said(bool played, UnfoldStats? stats = null) => new() { Played = played, Technique = technique, Fallback = why, Prep = prep, Stats = stats };
        if (run != _run) { await _leaving; return Said(false); }

        _ = _fade.DropAsync(SheetMs);
        var moved = _painter!.Run(UnfoldTokens.FullMs, (_, t) => UnfoldMotion.Opening(t));
        await Task.WhenAny(moved, Task.Delay(UnfoldTokens.FullMs + IUnfoldDrawing.EndPadMs), _cut.Task);
        if (run != _run)
        {
            await _leaving;
            return Said(true, moved.IsCompletedSuccessfully ? moved.Result : null);
        }
        if (moved.IsCompletedSuccessfully) { Clear(); return Said(true, moved.Result); }
        why = Broke(moved);
        if (moved.IsFaulted) await _whole.To(null, 0, BreakMs);
        if (run == _run) { _whole.Still(0); Clear(); }
        return Said(true);
    }

    public async Task<UnfoldAnswer> FinishAsync()
    {
        if (_fading) return await _fade.FinishAsync();
        _painter?.Hold();
        // The play this ends is answered with it, not before: its answer hides the window.
        var leaving = _leaving = _whole.To(null, 0, UnfoldTokens.FinishMs, keep: true);
        Cut();
        await leaving;
        return UnfoldAnswer.Done;
    }

    public async Task<UnfoldAnswer> CoverAsync(UnfoldOrder order)
    {
        int run = Next();
        _fade.Park();
        if (order.Picture == null) return await Simple(f => f.CoverAsync(order), null);

        var (technique, why, prep) = await ReadyAsync(order.Picture, UnfoldMotion.Covering(0, order.Reduced), run);
        if (order.Reduced && why != null) _log($"the cover is drawn the simpler way: {why}");   // nobody else says it then
        if (run != _run) { await _leaving; return UnfoldAnswer.Done; }
        if (technique == null) return await Simple(f => f.CoverAsync(order), why);

        int ms = UnfoldMotion.CoverMs(order.Reduced);
        var moved = _painter!.Run(ms, (_, t) => UnfoldMotion.Covering(t, order.Reduced));
        await Task.WhenAny(moved, Task.Delay(ms + IUnfoldDrawing.EndPadMs), _cut.Task);
        var stats = moved.IsCompletedSuccessfully ? moved.Result : null;
        if (run == _run && !moved.IsCompletedSuccessfully)
        {
            why = Broke(moved);
            if (moved.IsFaulted) return await Simple(f => f.CoverAsync(order), why);   // still covered, in black
        }
        return new UnfoldAnswer { Technique = technique, Fallback = why, Prep = prep, Stats = stats };
    }

    public async Task<UnfoldAnswer> RevealAsync(UnfoldOrder order)
    {
        if (_fading) return await _fade.RevealAsync(order);
        int run = Cut();
        if (_painter == null || !_shown) { Clear(); return UnfoldAnswer.Done; }   // nothing covers the screen yet
        int ms = UnfoldMotion.RevealMs(order.Reduced);
        var moved = _painter.Run(ms, (was, t) => UnfoldMotion.Revealing(was, t, order.Reduced));
        await Task.WhenAny(moved, Task.Delay(ms + IUnfoldDrawing.EndPadMs), _cut.Task);
        if (run != _run) { await _leaving; return UnfoldAnswer.Done; }
        if (moved.IsFaulted) await _whole.To(null, 0, BreakMs);
        if (run == _run) { _whole.Still(0); Clear(); }
        return UnfoldAnswer.Done;
    }

    /* ---- one order at a time ---- */

    /// Whoever waits for the order before goes on now, and sees that it was replaced.
    int Cut()
    {
        int run = ++_run;
        var was = _cut;
        _cut = new(TaskCreationOptions.RunContinuationsAsynchronously);
        was.TrySetResult();
        return run;
    }

    /// A new order from nothing: no picture, no fade, all of the window there again.
    int Next()
    {
        int run = Cut();
        Clear();
        _fading = false;
        _whole.Still(1);
        return run;
    }

    /// The painter gives the graphics memory back by itself, on its own thread.
    void Clear()
    {
        _shown = false;
        if (_painter == null) return;
        try { Attach(0); } catch (Exception e) { _log($"the last frame did not leave the window ({UnfoldCanvasException.ForLog(e)})"); }
        _painter.Stop();
        _painter = null;
    }

    async Task<UnfoldAnswer> Simple(Func<FadeDrawing, Task<UnfoldAnswer>> fade, string? why)
    {
        Clear();
        _whole.Still(1);
        _fading = true;
        return await fade(_fade) with { Fallback = why };
    }

    /* ---- the picture in the window ---- */

    /// <returns>How it is drawn, or null with the reason; the reason alone also when it is drawn a simpler way. Look at the run first.</returns>
    async Task<(string? Technique, string? Why, UnfoldPrep? Prep)> ReadyAsync(ScreenPicture picture, UnfoldFrame first, int run)
    {
        if (Only == "fade") return (null, Asked, null);
        string? why = Only == "software" ? Asked : null;
        long until = Environment.TickCount64 + ReadyMs;
        var at = _at();
        double step = UnfoldRate.StepMs(at.Id), wide = at.Width / at.Scale, high = at.Height / at.Scale;
        foreach (bool software in new[] { false, true })
        {
            if (!software && Only == "software") continue;
            long left = until - Environment.TickCount64;
            if (software && left < LeastMs) break;
            var painter = _painter = new UnfoldPainter(() => new UnfoldGpu(software, offscreen: false, wide, high), picture, at.Scale, first, step);
            var ready = painter.Ready;
            await Task.WhenAny(ready, Task.Delay((int)(software ? left : Math.Min(left, CardMs))), _cut.Task);
            if (run != _run) return (null, null, null);
            try
            {
                if (ready.IsCompleted)
                {
                    Attach(await ready);
                    _shown = true;
                    await ShownAsync();
                    return (software ? "software" : "gpu", why, painter.Prep);
                }
                why ??= TooSlow;
            }
            catch (Exception e)
            {
                why ??= e is UnfoldCanvasException own ? own.Message : UnfoldGpu.NoDraw;
                _log($"{(software ? "the processor" : "the graphics card")} did not draw the unfold: {UnfoldCanvasException.ForLog(e)}");
            }
            if (run != _run) return (null, null, null);
            Clear();
            if (Only == "gpu") break;
        }
        return (null, why ?? TooSlow, null);
    }

    string Broke(Task moved)
    {
        if (moved.Exception?.InnerException is not { } e) return Stopped;
        _log($"the unfold broke off: {UnfoldCanvasException.ForLog(e)}");
        return e is UnfoldCanvasException own ? own.Message : UnfoldGpu.NoDraw;
    }

    /// The frames of the window go on without a picture when the display sleeps: never waited for longer than ShownMs.
    static async Task ShownAsync()
    {
        int left = ShownFrames;
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<object> on = (_, _) => { if (UiExitGate.App.Closed) return; if (--left <= 0) seen.TrySetResult(); };
        CompositionTarget.Rendering += on;
        try { await Task.WhenAny(seen.Task, Task.Delay(ShownMs)); }
        finally { CompositionTarget.Rendering -= on; }
    }

    unsafe void Attach(nint chain)
    {
        Guid id = new("63aad0b8-7c24-40ff-85a8-640d944cc325");   // ISwapChainPanelNative
        nint panel = ((WinRT.IWinRTObject)_panel).NativeObject.ThisPtr, native = 0;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(nint**)panel)[0])(panel, &id, &native));
        try { Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)native)[3])(native, chain)); }
        finally { Marshal.Release(native); }
        GC.KeepAlive(_panel);
    }

    /* ---- ahead of the first unlock ---- */

    static int s_warm;

    /// Building the shaders and waking the card's driver costs more than all of a play's preparation: once, now, aside.
    static void Warm(Action<string> log)
    {
        if (Interlocked.Exchange(ref s_warm, 1) != 0) return;
        new Thread(() =>
        {
            long began = Environment.TickCount64;
            string? why = UnfoldGpu.WarmUp();
            log(why == null ? $"the full unfold is ready to draw ({Environment.TickCount64 - began} ms)" : "the full unfold may not play: " + why);
        }) { IsBackground = true, Name = "unfold warm-up", Priority = ThreadPriority.BelowNormal }.Start();
    }
}

/// <summary>How long one frame of a display stands.</summary>
internal static unsafe class UnfoldRate
{
    public static double StepMs(string display)
    {
        const int Size = 220, SizeAt = 68, RateAt = 184;   // DEVMODEW
        byte* mode = stackalloc byte[Size];
        new Span<byte>(mode, Size).Clear();
        *(ushort*)(mode + SizeAt) = Size;
        uint hz = EnumDisplaySettingsW(@"\\.\" + display, -1, mode) ? *(uint*)(mode + RateAt) : 0;
        return 1000.0 / (hz is >= 24 and <= 1000 ? hz : 60);   // 0 and 1 = "the driver's own"
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EnumDisplaySettingsW(string device, int mode, byte* into);
}
