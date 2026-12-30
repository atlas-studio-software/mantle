using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.App.Surfaces.Switcher;
using Mantle.Core.Features.Icons;
using Mantle.Core.Features.Switcher;
using Mantle.Core.Features.TaskView;
using Mantle.Core.Features.WindowList;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.TaskView;

/// <summary>
/// The bridge between Task View's feature (host thread) and its window (UI thread): every call of
/// <see cref="ITaskViewSurface"/> is posted to the window's own queue, and one that waits for an answer always gets one,
/// also while Mantle is closing. It keeps what the shared window list says about each window (its program, for the name
/// the filter box matches, and its icon), and hands icons over one by one after the page is up. Nothing here runs while
/// Task View is closed except taking the shared list as it comes.
/// </summary>
internal sealed class TaskViewOverlay : ITaskViewSurface
{
    public static TaskViewOverlay Instance { get; } = new();

    /// The window in front is this one, or belongs to it (a dialog it has open).
    public static bool InFront(string hwnd)
    {
        if (!long.TryParse(hwnd, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long n) || n == 0) return false;
        // Up through the owners: a dialog belongs to its window whatever its style (GetAncestor follows only a pop-up's owner).
        IntPtr want = new(n), at = Win32.GetForegroundWindow();
        for (int i = 0; i < 32 && at != IntPtr.Zero; i++) { if (at == want) return true; at = Win32.GetWindow(at, Win32.GW_OWNER); }
        return false;
    }

    /// One window's icon: a data url, or the reason there is none.
    public sealed record IconMsg(long Seq, string Hwnd, string? Url, string? Reason);

    const string NoSeat = "Task View's window is not there right now", Closing = "Mantle is closing";

    readonly object _lock = new();
    readonly HashSet<string> _iconAsked = new(StringComparer.Ordinal);
    Dictionary<string, WinEntry> _windows = new(StringComparer.Ordinal);
    volatile TaskViewSurface? _seat;
    volatile bool _ready;
    int _iconRound;
    long _open;

    /// The host's clock (the numbers of the "opened" line count from the key on it).
    public Mantle.Core.Features.HostClock? Clock { get; set; }

    /* ---- the surface's side (UI thread) --------------------------------------------------------- */

    internal void Seat(TaskViewSurface s) { _ready = false; _seat = s; }
    internal void Unseat(TaskViewSurface s) { if (ReferenceEquals(_seat, s)) { _seat = null; _ready = false; } }
    /// The window is made and can open at once (or it is gone).
    internal void Made(bool ready) => _ready = ready;

    /* ---- the feature's side (host thread) -------------------------------------------------------- */

    public bool Ready => _ready && _seat != null;

    public ValueTask<string?> MakeAsync(string via) => Ask("making the window", s => s.MakeNow(via));

    public ValueTask<string?> OpenAsync(TaskViewSession session)
    {
        // what the key has cost so far on the host's clock; the window counts on from here on its own
        double before = Clock is { } c ? Math.Max(0, c.NowMs - session.AskedMs) : 0;
        long at = System.Diagnostics.Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref _open, session.Seq);
        var names = Names(session.List);
        var got = Ask("opening", s => s.Open(session, names, before, at));
        _ = SendIcons(session.Seq, session.List);
        return got;
    }

    public void End(TaskViewSession s, string why, bool giveBack)
    {
        Interlocked.CompareExchange(ref _open, 0, s.Seq);
        Interlocked.Increment(ref _iconRound);                 // no more icons for it
        Tell("closing", v => v.End(s.Seq, why, giveBack));
    }

    public void Push(string name, object payload)
    {
        switch (payload)
        {
            case TaskViewUpdate u:
                var names = Names(u.List);
                Tell("a new window list", v => v.Update(u, names));
                _ = SendIcons(u.Seq, u.List);
                break;
            case TaskViewNotice n:
                Tell("a notice", v => v.Notice(n));
                break;
        }
    }

    public void Drop(string why)
    {
        Interlocked.Increment(ref _iconRound);
        Tell("dropping the window", v => v.DropNow(why));
    }

    /// The sidecar's shared window list ("windows"), as it comes: which program each window is.
    public void Windows(JsonElement body)
    {
        var next = new Dictionary<string, WinEntry>(StringComparer.Ordinal);
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var e in list.EnumerateArray())
                if (WinEntry.From(e) is { } w) next[w.Hwnd] = w;
        lock (_lock) _windows = next;
    }

    /* ---- helpers --------------------------------------------------------------------------------- */

    ValueTask<string?> Ask(string what, Func<TaskViewSurface, Task<string?>> work)
    {
        if (_seat is not { } s) return new(NoSeat);
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        async void Run()
        {
            try { done.TrySetResult(await work(s)); }
            catch (Exception e) { s.Say($"{what} failed ({PlatformWords.Why(e)})"); done.TrySetResult("its window could not be drawn"); }
        }
        if (!s.Queue.PostUi("taskview " + what, Run, () => done.TrySetResult(Closing))) return new(Closing);
        return new(done.Task);
    }

    void Tell(string what, Action<TaskViewSurface> work)
    {
        if (_seat is not { } s) return;
        s.Queue.PostUi("taskview " + what, () => s.Try(what, () => work(s)));
    }

    WinEntry? Entry(string hwnd) { lock (_lock) return _windows.TryGetValue(hwnd, out var w) ? w : null; }

    /// The program's name, for the filter box: the exe's file name, or a store app's id.
    static string? NameOf(WinEntry? w)
    {
        if (w is null) return null;
        if (w.Exe is { Length: > 0 } exe)
        {
            try { return System.IO.Path.GetFileNameWithoutExtension(exe); }
            catch (ArgumentException) { return exe; }
        }
        return w.Aumid;
    }

    Dictionary<string, string> Names(TaskViewList list)
    {
        var o = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var w in list.Windows) if (NameOf(Entry(w.Hwnd)) is { Length: > 0 } n) o[w.Hwnd] = n;
        return o;
    }

    /// Icons after the page, one at a time, the ones already known first; a newer list takes over.
    async Task SendIcons(long seq, TaskViewList list)
    {
        int round = Interlocked.Increment(ref _iconRound);
        await Task.Yield();                                     // the open itself never waits for an icon
        string[] order;
        lock (_lock) order = list.Windows.Select(w => w.Hwnd).OrderBy(h => _iconAsked.Contains(h) ? 0 : 1).ToArray();
        foreach (string hwnd in order)
        {
            if (round != Volatile.Read(ref _iconRound) || Interlocked.Read(ref _open) != seq) return;
            var w = Entry(hwnd);
            string? url = w?.Icon, reason = null;
            if (url == null && w != null && SwitcherOverlay.Instance.IconSource is { } icons)
            {
                try
                {
                    (url, reason) = await icons.ForAsync(new[] { w.Exe, w.Aumid is { } id ? IconResolver.AppsFolder + id : null }).ConfigureAwait(true);
                }
                catch (Exception e) when (e is InvalidOperationException or System.IO.IOException or OperationCanceledException) { reason = PlatformWords.Why(e); }
            }
            lock (_lock)
            {
                if (_iconAsked.Count > 500) _iconAsked.Clear();   // handles of windows long gone
                _iconAsked.Add(hwnd);
            }
            if (round != Volatile.Read(ref _iconRound)) return;
            var msg = new IconMsg(seq, hwnd, url, url != null ? null : w == null ? TaskViewSurface.IconUnread : reason ?? TaskViewSurface.IconNone);
            Tell("an app's icon", v => v.Icon(msg));
        }
    }
}
