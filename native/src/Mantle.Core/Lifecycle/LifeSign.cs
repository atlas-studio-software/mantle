using System;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Lifecycle;

/// <summary>
/// Is this Mantle really up? The installer that put it here takes it away again without that sign. Up = the bar has drawn, the
/// link to Windows answered, Windows' taskbar is out of the way, and all of that held for <see cref="After"/>. When one of them
/// never happens <see cref="Up"/> never completes; nothing waits here for anything, so no start is held up. Any thread.
/// The taskbar alone may hold the sign back for <see cref="Longest"/> at most, counted from the bar and the link: a PC where Windows
/// never confirms it must not lose a good version.
/// </summary>
/// <param name="takesOver">False in a test run, which leaves Windows' taskbar alone.</param>
/// <param name="ending">Mantle is on its way out.</param>
public sealed class LifeSign(TimeProvider time, bool takesOver, Func<bool> ending, Action<string> log)
{
    public static readonly TimeSpan After = TimeSpan.FromSeconds(10), Longest = TimeSpan.FromSeconds(60);

    readonly TaskCompletionSource _up = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Lock _lock = new();
    bool _bar, _link, _taskbar = !takesOver, _counting, _limited = !takesOver;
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
        bool limit;
        lock (_lock)
        {
            limit = !_limited && _bar && _link;
            _limited |= limit;
        }
        if (limit) _ = Limit();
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
            else lock (_lock) _counting = false;   // Windows was put back from the tray: taking the taskbar again begins it again
            return;
        }
    }

    async Task Limit()
    {
        await Task.Delay(Longest, time).ConfigureAwait(false);
        if (!ending() && _up.TrySetResult())
            log($"Windows did not keep its taskbar out of the way for {After.TotalSeconds:0} s within the first {Longest.TotalSeconds:0} s; this Mantle counts as up all the same");
    }
}
