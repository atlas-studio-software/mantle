using System;
using Mantle.Core.Lifecycle;
using Microsoft.UI.Dispatching;

namespace Mantle.App;

/// <summary>
/// Lane quit-capture (EM t_21d774): the ONE road onto the UI thread for the app, the surface host and the bar. Every post
/// asks the exit gate (<see cref="UiExitGate.App"/>) twice: before it is queued (false = not queued, exactly as a queue
/// that is shutting down answers) and again when it runs, so work queued just before App.LeaveLoop closed the gate and
/// run after it is dropped too (CI runs 46596771043 and 46602007376 died after "exit: asked the app loop to end" when a
/// late job reached the closing bar). Each kind of dropped work is logged once by the gate.
/// The one raw post left in those folders is App.LeaveLoop's own exit (it must run after the gate is closed); the source
/// pin UiExitGateTests.No_raw_TryEnqueue_is_left_in_the_app_the_surface_host_or_the_bar holds that.
/// Any thread.
/// </summary>
internal static class UiPost
{
    public static bool PostUi(this DispatcherQueue? q, string what, DispatcherQueueHandler work)
        => PostUi(q, what, DispatcherQueuePriority.Normal, work, null);

    public static bool PostUi(this DispatcherQueue? q, string what, DispatcherQueuePriority priority, DispatcherQueueHandler work)
        => PostUi(q, what, priority, work, null);

    /// <param name="dropped">Run (on the UI thread) when the work was queued but the gate closed before it ran: a caller
    /// that waits on the work (a TaskCompletionSource) answers here instead of waiting for ever.</param>
    public static bool PostUi(this DispatcherQueue? q, string what, DispatcherQueueHandler work, Action dropped)
        => PostUi(q, what, DispatcherQueuePriority.Normal, work, dropped);

    static bool PostUi(DispatcherQueue? q, string what, DispatcherQueuePriority priority, DispatcherQueueHandler work, Action? dropped)
    {
        if (q == null || !UiExitGate.App.Pass(what)) return false;
        return q.TryEnqueue(priority, () => {
            if (UiExitGate.App.Pass(what)) work();
            else dropped?.Invoke();
        });
    }
}
