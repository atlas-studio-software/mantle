using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Kit;

public sealed partial class TaskShell
{
    private static readonly TimeSpan SnapTime = TimeSpan.FromSeconds(5), NetRetry = TimeSpan.FromSeconds(30);

    private sealed class ReadAt { public ReadLook Look = ReadLook.Waiting; public double? At; public bool Busy; }

    private readonly Dictionary<(string Page, string Read), ReadAt> _reads = new();
    private ReadLook _list = ReadLook.Waiting;
    private PageArg? _arg;
    private bool _visible, _focused, _minimized, _closed;
    // the next list has nothing to be compared with: nobody watched since the one before
    private bool _stale = true;
    // the first list after nobody watched has nothing to be compared with: the second one comes soon, so the rates are there at once
    private const int SecondMs = 300;
    private bool _soon;
    private IDisposable? _timer;
    private TaskCompletionSource? _running;
    private bool _again, _fresh;
    private bool _netOn;
    private double _netRetryAt;

    private double Now => Host.Clock.NowMs;

    /// Somebody can see the page. Nothing is asked of Windows otherwise.
    public bool Watching => _visible && !_minimized && !_closed;
    /// A next sample is coming.
    public bool Ticking => _timer is not null;
    /// Milliseconds between samples, as things are now. 0 = none.
    public int TickMs => Settings.TickMs(_focused);

    /// <summary>The window was shown, hidden, minimised or left. Call it at every such change.</summary>
    public void View(bool visible, bool focused, bool minimized = false)
    {
        var (was, tick) = (Watching, TickMs);
        (_visible, _focused, _minimized) = (visible, focused, minimized);
        if (visible) _closed = false;
        if (Watching && !was)
        {
            if (Page is { } p) { var arg = _arg; Guard(_here!, () => p.Shown(arg)); }
            _arg = null;
            ShowOld();
            _ = SampleAsync(true);
        }
        else if (!Watching && was)
        {
            CloseMenu();
            if (Page is { } p) Guard(_here!, p.Hidden);
            (_stale, _soon) = (true, false);
            Disarm();
            LeaveNet();
        }
        else if (Watching && TickMs != tick) Arm();
    }

    /// The window is closed: open questions are answered with no.
    public void Close()
    {
        View(false, false);
        if (!_closed && World.Last is { } last) Host.KeepLast(last);
        _closed = true;
        Asks.CancelAll();
    }

    private void Disarm() { _timer?.Dispose(); _timer = null; }

    private void Arm()
    {
        Disarm();
        if (!Watching || _running is not null || TickMs is not (> 0 and var ms)) return;
        if (_soon) ms = Math.Min(ms, SecondMs);
        // once only: if that second list is not read, the next one comes at the normal beat
        _timer = Host.Clock.Later(TimeSpan.FromMilliseconds(ms), () => { _timer = null; _soon = false; _ = SampleAsync(false); });
    }

    /// F5, and after something was done: everything is asked again, also while updates are paused.
    public Task RefreshAsync() => SampleAsync(true);

    /// How far one of the page's reads is.
    public ReadLook ReadOf(string name) => _reads.TryGetValue((PageId, name), out var r) ? r.Look : ReadLook.Waiting;
    /// The list of processes, which every page gets.
    public ReadLook List => _list;

    private Task SampleAsync(bool fresh)
    {
        if (!Watching) return Task.CompletedTask;
        _fresh |= fresh;
        if (_running is { } now) { _again |= fresh; return now.Task; }
        var done = _running = new TaskCompletionSource();
        _ = LoopAsync(done);
        return done.Task;
    }

    private async Task LoopAsync(TaskCompletionSource done)
    {
        Disarm();
        try
        {
            do
            {
                _again = false;
                var fresh = _fresh;
                _fresh = false;
                await OnceAsync(fresh).ConfigureAwait(true);
            }
            while (_again && Watching);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Host.Log($"task manager: a sample failed ({e.GetType().Name})"); }
        _running = null;
        Arm();
        done.TrySetResult();
    }

    private async Task OnceAsync(bool fresh)
    {
        var here = _here;
        var page = Page;
        var reads = page?.Reads ?? Array.Empty<PageRead>();
        var first = _list.State != ReadState.Ready || page?.Table is { Count: 0 };
        var list = ListAsync();
        var rest = new List<Task>();
        if (!reads.Any(r => r.Name == PageRead.PerfName)) rest.Add(PerfAsync());
        if (!reads.Any(r => r.Name == PageRead.GpuName)) World.NoGpu(World.GpuElsewhere);
        foreach (var r in reads)
            if (r.Name == PageRead.NetName) rest.Add(NetAsync());
            else if (!r.AfterList) rest.Add(ReadAsync(here!, page!, r, fresh));
        await list.ConfigureAwait(true);
        if (here != _here || !Watching) { await Task.WhenAll(rest).ConfigureAwait(true); return; }
        foreach (var r in reads) if (r.AfterList) rest.Add(ReadAsync(here!, page!, r, fresh));
        var others = Task.WhenAll(rest);
        if (first && !others.IsCompleted) Publish(here, page);
        await others.ConfigureAwait(true);
        if (here == _here && Watching) Publish(here, page);
        await Icons.TickAsync().ConfigureAwait(true);
    }

    // a new window's first look: the list of the one before, until its own is there
    private void ShowOld() { if (Watching && World.Old) Publish(_here, Page); }

    private void Publish(Entry? here, TaskPage? page)
    {
        if (page is not null) Guard(here!, page.Sampled);
        Tell(ShellPart.Numbers | ShellPart.State | ShellPart.Notes | ShellPart.Bar);
    }

    // a page that throws says so on its own page; the window and the samples go on
    private void Guard(Entry e, Action what)
    {
        try { what(); e.Broken = null; }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            e.Broken = $"The {e.Title} page could not draw ({PlatformWords.Why(x)}).";
            Host.Log($"task manager: a page failed ({e.Id}, {x.GetType().Name})");
        }
    }

    private async ValueTask<PlatformReply> AskedAsync(string verb, JsonObject args, TimeSpan timeout)
    {
        try { return await Host.Call(verb, args, timeout).ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException) { return PlatformReply.Fail(PlatformOutcome.Failed, PlatformWords.Why(e)); }
    }

    private async Task ListAsync()
    {
        var r = await AskedAsync("taskmgr.snapshot", new JsonObject(), SnapTime).ConfigureAwait(true);
        if (r.Ok && TaskSnapshot.Parse(r.Result) is { Procs.Count: > 0 } snap)
        {
            var first = _stale;
            World.Put(snap, r.Result, first);
            // hidden while it was read: the next opening is a first list again
            (_stale, _soon) = (!Watching, first && Watching);
            _list = ReadLook.Ready;
            return;
        }
        var err = r.Error is { Length: > 0 } e ? e : "it gave no list";
        _list = TaskCalls.IsTooOld(r) ? new ReadLook(ReadState.TooOld, "Mantle's helper program is an older version without the task manager: restart Mantle to update it")
            : new ReadLook(ReadState.Failed, r.Outcome == PlatformOutcome.TimedOut
                ? "Mantle could not read the list of running apps: Windows took too long to answer. Trying again."
                : $"Mantle could not read the list of running apps ({err}). Trying again.");
        Host.Log($"task manager: the list was not read ({r.Outcome})");
    }

    private async Task PerfAsync()
    {
        var r = await AskedAsync("taskmgr.perf", new JsonObject(), TimeSpan.FromSeconds(4)).ConfigureAwait(true);
        if (r.Ok) World.PutPerf(r.Result);
        else World.NoPerf(r.Error is { Length: > 0 } e ? e : "the performance counters could not be read");
    }

    private Task ReadAsync(Entry here, TaskPage page, PageRead read, bool fresh)
    {
        var key = (here.Id, read.Name);
        if (!_reads.TryGetValue(key, out var at)) _reads[key] = at = new ReadAt();
        if (at.Busy) return Task.CompletedTask;
        if (!fresh && read.Every is { } every && at.At is { } last && Now - last < every.TotalMilliseconds) return Task.CompletedTask;
        JsonObject? args = null;
        if (read.Args is { } make) Guard(here, () => args = make(fresh)); else args = new JsonObject();
        if (args is null) return Task.CompletedTask;
        var t = ReadNowAsync(here, page, read, at, args);
        return read.Beside ? Task.CompletedTask : t;
    }

    private async Task ReadNowAsync(Entry here, TaskPage page, PageRead read, ReadAt at, JsonObject args)
    {
        at.Busy = true;
        OpAnswer a;
        try
        {
            a = read.Road switch
            {
                ReadRoad.Admin => await Calls.AdminAsync(read.Verb, args, read.Timeout).ConfigureAwait(true),
                ReadRoad.AdminFirst when Calls.HasAdmin => await Calls.AdminAsync(read.Verb, args, read.Timeout).ConfigureAwait(true),
                _ => await Calls.AskAsync(read.Verb, args, read.Timeout, retry: false).ConfigureAwait(true),
            };
            // the administrator helper is not needed for it, only better
            if (!a.Ok && read.Road == ReadRoad.AdminFirst && Calls.HasAdmin) a = await Calls.AskAsync(read.Verb, args, read.Timeout, retry: false).ConfigureAwait(true);
        }
        finally { at.Busy = false; at.At = Now; }
        if (here != _here || !Watching) { at.At = null; return; }   // for a page nobody sees any more
        if (a.Ok)
        {
            if (read.Name == PageRead.PerfName) World.PutPerf(a.Result);
            if (read.Name == PageRead.GpuName) World.PutGpu(a.Result);
            Guard(here, () => page.Take(read.Name, a.Result));
            at.Look = here.Broken is null ? ReadLook.Ready : new ReadLook(ReadState.Failed, here.Broken);
        }
        else
        {
            var why = a.Reason ?? "it did not work";
            if (read.Name == PageRead.PerfName) World.NoPerf(why);
            if (read.Name == PageRead.GpuName) World.NoGpu(why);
            at.Look = a.TooOld ? new ReadLook(ReadState.TooOld) : new ReadLook(ReadState.Failed, why);
            Guard(here, () => page.Failed(read.Name, why));
        }
        if (read.Beside) Publish(here, page);
    }

    // ------------------------------------------------------------------ Windows' network trace

    private async Task NetAsync()
    {
        if (!Calls.HasAdmin) { World.NoNet(World.NetNeedsAdmin); return; }
        if (!_netOn)
        {
            if (Now < _netRetryAt) return;
            var s = await Calls.AdminAsync("taskmgr.netsample", new JsonObject { ["action"] = "start" }, TimeSpan.FromSeconds(8)).ConfigureAwait(true);
            if (!s.Ok)
            {
                _netRetryAt = Now + NetRetry.TotalMilliseconds;
                World.NoNet(s.Reason ?? "per-app network use could not start");
                return;
            }
            (_netOn, _netRetryAt) = (true, 0);
            Host.Log("task manager: network trace started");
            if (!WantsNet) { LeaveNet(); return; }
        }
        var r = await Calls.AdminAsync("taskmgr.netsample", new JsonObject { ["action"] = "read" }, TimeSpan.FromSeconds(4)).ConfigureAwait(true);
        if (!_netOn) return;
        if (r.Ok && Json.Bool(r.Result, "running") != false) { World.PutNet(r.Result); return; }
        _netOn = false;
        World.NoNet(r.Reason ?? "the network trace stopped; Mantle starts it again on the next sample");
    }

    private bool WantsNet => Watching && Page is { } p && p.Reads.Any(r => r.Name == PageRead.NetName);

    private void LeaveNet()
    {
        if (!_netOn || WantsNet) return;
        _netOn = false;
        World.NoNet(World.NotYet);
        _ = StopNetAsync();
    }

    private async Task StopNetAsync()
    {
        var a = await Calls.AdminAsync("taskmgr.netsample", new JsonObject { ["action"] = "stop" }, TimeSpan.FromSeconds(4)).ConfigureAwait(true);
        Host.Log(a.Ok ? "task manager: network trace stopped" : "task manager: the network trace's stop was not confirmed; the helper stops it itself after 60 s");
    }
}

/// <summary>An app's picture: the data, or why there is none, or neither while it is on its way.</summary>
public sealed record IconLook(string? Data, string? Why);

/// <summary>Each app's picture, asked for once and a few with each sample.</summary>
public sealed class AppIcons
{
    public const int PerTick = 6;
    private readonly TaskShellHost _host;
    private readonly Action _changed;
    private readonly Dictionary<string, IconLook> _have = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _wanted = new();

    internal AppIcons(TaskShellHost host, Action changed) { _host = host; _changed = changed; }

    /// By the program's path. Asking for one puts it in the line.
    public IconLook Of(string? path)
    {
        if (string.IsNullOrEmpty(path)) return new IconLook(null, "Windows did not say where this program is");
        if (_have.TryGetValue(path, out var look)) return look;
        _wanted.Enqueue(path);
        return _have[path] = new IconLook(null, null);
    }

    internal async Task TickAsync()
    {
        if (_wanted.Count == 0) return;
        for (var i = 0; i < PerTick && _wanted.Count > 0; i++)
        {
            var path = _wanted.Dequeue();
            string? data = null;
            try { data = await _host.Icon(path).ConfigureAwait(true); }
            catch (Exception e) when (e is not OutOfMemoryException) { _host.Log($"task manager: an icon was not read ({e.GetType().Name})"); }
            _have[path] = new IconLook(data, data is null ? "Windows had no icon for it" : null);
        }
        _changed();
    }
}
