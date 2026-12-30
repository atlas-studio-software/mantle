// WindowFade.cs - the opacity of a whole window of Mantle's while it comes or goes (WindowFrame.cs uses it, nothing else does).
//
// Windows blends the window as one picture (a layered window with one alpha), so nothing of it can be seen alone. The values and
// the times are Core's (WindowMotion); this writes them, once per frame of Windows' own compositor, on a thread that lives as
// long as the motion: the UI thread is at its busiest just then (a first layout, a page starting), and the fade must not wait for it.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.Core.Lifecycle;
using Mantle.Core.Look.Levitate;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Shell.Windowing;

internal static class WindowFade
{
    static readonly WindowFades s_all = new((h, a) => Win32.SetLayeredWindowAttributes(h, 0, a, Win32.LWA_ALPHA));

    /// The longest a window waits for its first frame. One that never says it drew is shown anyway: its ground is clear.
    const int FirstFrameMs = 1000;

    public static void Add(IntPtr h, bool quiet) => s_all.Add(h, quiet);
    public static void Forget(IntPtr h) => s_all.Forget(h);

    /// Nothing of it is there, at once; whatever was being played is over.
    public static void Empty(IntPtr h) => s_all.Put(h, s_all.Begin(h, out _), 0);

    /// <summary>Plays the window in or out. UI thread. <paramref name="done"/> comes on the UI thread and always comes, also when
    /// something else was played meanwhile: then it gets false.</summary>
    public static void Run(IntPtr h, bool inward, Action<bool> done)
    {
        var ui = DispatcherQueue.GetForCurrentThread();
        bool reduced = LevitateMotion.Reduced();
        int turn = s_all.Begin(h, out double from);
        var first = inward ? new FirstFrame() : null;

        void End()
        {
            ui.TryEnqueue(() => {
                first?.Stop();
                if (!UiExitGate.App.Closed) done(s_all.Is(h, turn));
            });
        }
        void Play()
        {
            first?.Wait(FirstFrameMs);
            var clock = Stopwatch.StartNew();
            double faded = WindowMotion.FadeMs(inward, reduced), end = WindowMotion.EndMs(inward, reduced);
            for (double ms = 0; ms < faded; ms = clock.Elapsed.TotalMilliseconds) {
                if (!s_all.Put(h, turn, WindowMotion.At(inward, reduced, from, ms))) break;
                NextFrame();
            }
            s_all.Put(h, turn, inward ? 1 : 0);
            double left = end - clock.Elapsed.TotalMilliseconds;
            if (left > 0) Thread.Sleep((int)Math.Ceiling(left));
            End();
        }
        try { new Thread(Play) { IsBackground = true, Name = "window fade" }.Start(); }
        catch (Exception e) when (e is OutOfMemoryException or ThreadStartException) { s_all.Put(h, turn, inward ? 1 : 0); End(); }   // no motion then: one step
    }

    /// The window's first frame is drawn when the frame after it begins.
    sealed class FirstFrame
    {
        readonly ManualResetEventSlim _drawn = new(false);
        int _frames;
        public FirstFrame() => CompositionTarget.Rendering += Frame;
        void Frame(object? sender, object e) { if (++_frames > 1) Stop(); }
        public void Stop() { CompositionTarget.Rendering -= Frame; _drawn.Set(); }
        public void Wait(int ms) => _drawn.Wait(ms);
    }

    [DllImport("dcomp.dll")] static extern uint DCompositionWaitForCompositorClock(uint count, IntPtr handles, uint timeoutMs);
    static volatile bool s_noClock;

    /// Until Windows composes its next frame; a PC without that clock, or one whose clock answers at once, gets 8 ms.
    static void NextFrame()
    {
        long at = Stopwatch.GetTimestamp();
        if (!s_noClock) {
            try { DCompositionWaitForCompositorClock(0, IntPtr.Zero, 20); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { s_noClock = true; }
        }
        if (Stopwatch.GetElapsedTime(at).TotalMilliseconds < 1) Thread.Sleep(8);
    }
}
