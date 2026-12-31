using System;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// Is this Mantle really up? The installer that put it here takes it away again without that sign. Up = the bar has drawn, the
/// link to Windows answered, Windows' taskbar is out of the way, and all of that held for <see cref="After"/>. When one of them
/// never happens <see cref="Up"/> never completes; nothing waits here for anything, so no start is held up. Any thread.
/// </summary>
/// <param name="takesOver">False in a test run, which leaves Windows' taskbar alone.</param>
/// <param name="ending">Mantle is on its way out.</param>
public sealed class LifeSign(TimeProvider time, bool takesOver, Func<bool> ending)
{
    public static readonly TimeSpan After = TimeSpan.FromSeconds(10);

    readonly TaskCompletionSource _up = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Lock _lock = new();
    bool _bar, _link, _taskbar = !takesOver, _counting;
    int _broke;   // how often the taskbar came back

    public Task Up => _up.Task;

    public void BarDrawn() { lock (_lock) _bar = true; Look(); }
    public void LinkReady() { lock (_lock) _link = true; Look(); }

    /// Is Windows' taskbar out of the way now?
    public void Taskbar(bool away)
    {
        if (!takesOver) return;
        lock (_lock) { if (_taskbar && !away) _broke++; _taskbar = away; }
        Look();
    }

    void Look()
    {
        lock (_lock)
        {
            if (_counting || !(_bar && _link && _taskbar) || _up.Task.IsCompleted) return;
            _counting = true;
        }
        _ = Count();
    }

    async Task Count()
    {
        for (;;)
        {
            int broke;
            lock (_lock) broke = _broke;
            await Task.Delay(After, time).ConfigureAwait(false);
            lock (_lock)
            {
                if (!_taskbar) { _counting = false; return; }   // the taskbar's next word begins it again
                if (broke != _broke) continue;
            }
            if (!ending()) _up.TrySetResult();
            return;
        }
    }
}
