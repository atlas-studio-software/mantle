using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Lifecycle;
using Mantle.Core.Logging;
using Mantle.Core.State;
using Microsoft.UI.Dispatching;
using Mantle.Core.Platform;

namespace Mantle.App.Shell.Hosting;

/// <summary>
/// The surface host (PLAN.md 3.5, ISurface.cs): every entry of Mantle.Generated.SurfaceCatalog.All, made through one
/// SurfaceSet on the shell UI thread. AtStart surfaces are made at start, hidden and parked, one per UI job; the others on
/// first use; all destroyed on a rest and at quit. Each surface gets its own SurfaceContext. The bar is not one of them yet
/// (BarWindow keeps its own creation path this round). UI thread, except <see cref="PostUi"/>.
/// </summary>
internal sealed class SurfaceHost
{
    readonly DispatcherQueue _q;
    readonly bool _test;
    readonly bool _testSurfaces;
    readonly ILogSink _log;

    public SurfaceHost(DispatcherQueue q, bool test, bool testSurfaces, ILogSink log)
    {
        _q = q; _test = test; _testSurfaces = testSurfaces; _log = log;
    }

    /// Null until <see cref="Start"/> ran.
    public SurfaceSet? Set { get; private set; }

    /// Run on the shell UI thread; false when its queue is gone (Mantle is closing). Any thread. After every job the
    /// list of the surfaces made now (<see cref="Made"/>) is taken again, so the host thread reads it without a hop.
    public bool PostUi(Action work) => PostUi(work, null);

    /// <param name="dropped">Lane quit-capture: run when the job was queued but the exit gate closed before it ran (a
    /// waiting caller answers instead of waiting for ever).</param>
    bool PostUi(Action work, Action? dropped)
    {
        Mantle.Core.Lifecycle.IdleTally.Hit("ui post (surfaces)", work);   // test runs only (the idle probe)
        // lane quit-exit (c): the surfaces are destroyed by then (the road's "destroy the surfaces"); nothing more goes to them.
        // Lane quit-capture: through the ONE gated road (UiPost.PostUi asks the gate before queuing and again when it runs).
        if (!UiExitGate.App.Pass("a surface host job")) return false;
        try { return _q.PostUi("a surface host job", () => { try { UiSlice.Run("a surface host job", null, work); } finally { Snap(); } }, () => dropped?.Invoke()); } catch (Exception) { return false; }
    }

    /// A surface that a press on the bar opened during a rest opens (true) or is closed (false). UI thread; set before Start.
    public Action<string, bool>? PressedOpen { get; set; }

    volatile string[] _made = Array.Empty<string>();

    /// The surfaces whose windows exist now (made, shown or parked), as of the last UI job the host posted. Any thread:
    /// the rest coordinator reads it on the host thread for "closed N windows" and "kept: ...". A KeepOnRest surface is
    /// left out: a rest never closes it, and it has no window while nobody uses it.
    public IReadOnlyList<string> Made => _made;

    static readonly HashSet<string> Keeps = Mantle.Generated.SurfaceCatalog.All.Where(d => d.KeepOnRest).Select(d => d.Name).ToHashSet(StringComparer.Ordinal);

    void Snap()
    {
        try { _made = Set is { } s ? s.List().Where(i => i.Phase == SurfacePhase.Made && !Keeps.Contains(i.Name)).Select(i => i.Name).ToArray() : Array.Empty<string>(); }
        catch (Exception) { /* keep the last list */ }
    }

    /// Does this build have a surface of that name? Any thread.
    public static bool Builds(string name) => Mantle.Generated.SurfaceCatalog.All.Any(d => d.Name == name);

    /// The names a --test second start may --open: the build's test stand-ins.
    public static IReadOnlyCollection<string> TestTargets()
        => Mantle.Generated.SurfaceCatalog.All.Select(d => d.Name).Where(SurfaceSet.IsTestOnly).ToArray();

    /// Make the set from the catalog and the AtStart surfaces (UI thread, once the host's bus, events and state exist). The
    /// first one is made before this returns, each other one in a UI job of its own (<see cref="PostUi(Action)"/>: its gate and
    /// its list hold for each). <paramref name="done"/>: told once, on the UI thread, when the start has nothing left to make
    /// (null) or ended before that (why).
    public void Start(SurfaceWires wires, string why, Action<string?> done)
    {
        if (Set != null) { _log.Line("surfaces: the host was started twice; the second start is ignored"); return; }
        var specs = Mantle.Generated.SurfaceCatalog.All
            .Select(d => new SurfaceSpec(d.Name, d.AtStart, () => new Slot(d, wires, _q, _test, work => PostUi(work)), d.KeepOnRest))
            .ToArray();
        Set = new SurfaceSet(specs, new SurfaceSetOptions { Test = _test, TestSurfaces = _testSurfaces, Log = _log.Line, Pressed = (name, open) => PressedOpen?.Invoke(name, open),
            Post = step => PostUi(step, () => Set?.StartEnded("Mantle is leaving")) });
        Set.Start(why, done);
    }

    /// Post <paramref name="work"/> on the set to the UI thread and finish when it has run (for the shutdown and the
    /// rest, which run on the host thread). A gone UI thread finishes at once with the reason.
    public Task<string> OnUiAsync(Func<SurfaceSet, string> work)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!PostUi(() => {
            try { tcs.TrySetResult(Set is { } s ? work(s) : "the surfaces were never set up"); }
            catch (Exception e) { tcs.TrySetResult("it threw: " + PlatformWords.Why(e)); }
        }, () => tcs.TrySetResult("Mantle is leaving"))) tcs.TrySetResult("the UI thread is gone");
        return tcs.Task;
    }

    /// One catalog entry made real: the ISurface and its context, from Create to Destroy.
    sealed class Slot : ISurfaceInstance
    {
        readonly Mantle.App.Shell.SurfaceDescriptor _d;
        readonly SurfaceWires _w;
        readonly DispatcherQueue _q;
        readonly bool _test;
        readonly Func<Action, bool> _post;
        ISurface? _s;
        SurfaceLink? _link;

        public Slot(Mantle.App.Shell.SurfaceDescriptor d, SurfaceWires w, DispatcherQueue q, bool test, Func<Action, bool> post) { _d = d; _w = w; _q = q; _test = test; _post = post; }

        public void Create()
        {
            _link = new SurfaceLink(_d.Name, _w);
            _s = _d.Create();
            try { _s.Create(new SurfaceContext(_link, _q, _test)); }
            catch { _link.Dispose(); throw; }
        }

        public void Show(string why) => _s?.Show(why);
        public void Hide(string why) => _s?.Hide(why);
        public bool Shown => _s?.Shown ?? false;

        // Lane n-bar-panels: posted, never run inside the surface's own hide: the host may destroy it there.
        public bool SaysGone => _s is ISurfaceSaysGone;
        public Action? Gone
        {
            get => (_s as ISurfaceSaysGone)?.Gone;
            set { if (_s is ISurfaceSaysGone g) g.Gone = value == null ? null : () => _post(value); }
        }

        public void Destroy(string why)
        {
            try { _s?.Destroy(why); }
            finally { _link?.Dispose(); _s = null; _link = null; }
        }
    }
}

/// <summary>ISurfaceContext over the UI-free SurfaceLink: everything the frozen contract asks, for the surface's UI thread.</summary>
internal sealed class SurfaceContext : ISurfaceContext
{
    readonly SurfaceLink _link;

    public SurfaceContext(SurfaceLink link, DispatcherQueue q, bool test) { _link = link; Dispatcher = q; Test = test; }

    public string Name => _link.Name;
    public bool Test { get; }
    public DispatcherQueue Dispatcher { get; }
    public ILogSink Log => _link.Log;
    public ShellState State => _link.State;
    public IDisposable OnState(Action<ShellState> handler) => _link.OnState(handler);
    public ValueTask<CommandResult> CallAsync(string name, JsonObject? args = null) => _link.CallAsync(name, args);
    public IDisposable On<T>(string ev, Action<T> handler) => _link.On(ev, handler);
}
