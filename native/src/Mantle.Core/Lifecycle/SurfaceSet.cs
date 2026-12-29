using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Platform;

namespace Mantle.Core.Lifecycle;

// The surface host's logic without UI types (PLAN.md 3.5): Mantle.App adapts each ISurface from
// Mantle.Generated.SurfaceCatalog to ISurfaceInstance and keeps one SurfaceSet on the shell UI thread;
// the unit tests drive it with fakes. Every member of SurfaceSet runs on that UI thread.

/// <summary>One surface as the host sees it. Every member is called on the surface's UI thread.</summary>
public interface ISurfaceInstance
{
    /// Build the window(s), hidden (ISurface.Create with its context).
    void Create();
    void Show(string why);
    void Hide(string why);
    bool Shown { get; }
    void Destroy(string why);

    /// It says when it has left the screen (its way out drawn to the end) by calling <see cref="Gone"/>. One that does not
    /// is taken as gone as soon as a hide returns.
    bool SaysGone => false;
    /// Set by the host after <see cref="Create"/>; the surface calls it on its UI thread, however it was closed.
    Action? Gone { get => null; set { } }
}

/// <summary>Who asks for a surface. Only a press on the bar wakes one while Mantle rests for a game.</summary>
public enum SurfaceAsk
{
    /// A key, a hot corner, a pop-up that comes by itself, a second start, another surface.
    Other,
    /// The user pressed something on the bottom bar.
    BarPress,
}

/// <summary>The rest's rule for opening things, in one place: a press on the bar opens what it names, and nothing else does.</summary>
public static class RestRule
{
    /// The field of the surface.* and feature arguments that says "this is a press", and its one value.
    public const string PressField = "press", PressBar = "bar";

    /// The field of a feature command that names the panel the press opened: the feature stays awake until that panel closes.
    public const string PanelField = "panel";

    /// May this ask put a surface on screen now?
    public static bool MayShow(bool resting, bool keepOnRest, SurfaceAsk ask) => !resting || keepOnRest || ask == SurfaceAsk.BarPress;

    /// A surface that was opened by a press during a rest and is still on screen outlives a rest that starts or changes.
    public static bool Spared(bool keepOnRest, bool pressedOpen, bool shown) => keepOnRest || (pressedOpen && shown);

    /// Is a closed surface destroyed again? Only one that a press woke, while a rest is still on.
    public static bool RestsAgain(bool resting, bool pressedOpen, bool shown) => resting && pressedOpen && !shown;

    /// The ask behind a command: a press only when the bar itself says so, whatever the words around it are.
    public static SurfaceAsk AskOf(string caller, string? press)
        => press == PressBar && caller == PressBar ? SurfaceAsk.BarPress : SurfaceAsk.Other;
}

/// <summary>A catalog entry without the UI types: the name, made at start or on first use, and how to make one.</summary>
/// <param name="KeepOnRest">a rest while a game runs leaves it made and usable (Clips: Win+G works in a game)</param>
public sealed record SurfaceSpec(string Name, bool AtStart, Func<ISurfaceInstance> Make, bool KeepOnRest = false);

public enum SurfacePhase
{
    /// Not made yet (an on-first-use surface), or destroyed by a rest.
    NotMade,
    /// Made: its windows exist, shown or parked.
    Made,
    /// The last try to make it threw; the next show tries again.
    Failed,
    /// A test-only stand-in in a run that does not make them.
    Skipped,
    /// Mantle is quitting: never made again.
    Closed,
}

/// <summary>One surface now, for <c>surface.list</c>, the log and the tests.</summary>
public sealed record SurfaceInfo(string Name, bool AtStart, SurfacePhase Phase, bool Shown, string Reason);

/// <summary>The answer to a show, hide or toggle: whether it worked, whether the surface is on screen now, and the words.</summary>
public sealed record SurfaceAnswer(bool Ok, string Name, bool Shown, string Said);

public sealed class SurfaceSetOptions
{
    /// A --test run (a test-only stand-in is made only in one, and only with TestSurfaces).
    public bool Test { get; init; }
    /// MANTLE_TEST_SURFACES=1 in a --test run: the "test-" stand-ins are made too.
    public bool TestSurfaces { get; init; }
    public Action<string> Log { get; init; } = _ => { };
    /// A surface that a press on the bar woke during a rest is about to open (true), or is closed again (false). What it asks of
    /// resting features is let through between the two (FeatureHost.PressedOpen). UI thread.
    public Action<string, bool>? Pressed { get; init; }
    /// How the start's next step gets onto the UI thread's queue, behind what already waits there: one AtStart surface is made
    /// per UI job, so input and drawing get in between. False = the queue is gone. Null = all of them in one go.
    public Func<Action, bool>? Post { get; init; }
}

/// <summary>
/// Every surface of the build: the AtStart ones made at start, hidden and parked (Electron keeps the launcher
/// made and hidden so it opens at once), one per UI job when the host gives <see cref="SurfaceSetOptions.Post"/>; the
/// others made on first use. All but the KeepOnRest ones destroyed on a
/// rest (made again on the wake when they are AtStart), and all at quit. During a rest only a press on the bar opens one
/// (<see cref="RestRule"/>), and it is destroyed again when it closes. A name nobody built answers in words, never a silent no-op.
/// UI thread only.
/// </summary>
public sealed class SurfaceSet
{
    /// A surface whose name starts with this is a test stand-in: never made in a live or scratch run.
    public const string TestPrefix = "test-";
    public const string TestSurfacesEnv = "MANTLE_TEST_SURFACES";

    public static bool IsTestOnly(string name) => name.StartsWith(TestPrefix, StringComparison.Ordinal);

    /// The stand-ins are made only in a --test run with MANTLE_TEST_SURFACES=1.
    public static bool TestSurfacesWanted(bool test, Func<string, string?> env) => test && env(TestSurfacesEnv) == "1";

    sealed class Slot
    {
        public required SurfaceSpec Spec;
        public ISurfaceInstance? It;
        public SurfacePhase Phase;
        public string Reason = "not made yet";
        /// A press on the bar opened it during a rest and it has not closed since.
        public bool Pressed;
    }

    readonly List<Slot> _slots = new();
    readonly Dictionary<string, Slot> _byName = new(StringComparer.Ordinal);
    readonly SurfaceSetOptions _o;
    string? _rest;
    bool _started;
    Action<string?>? _startDone;

    public SurfaceSet(IEnumerable<SurfaceSpec> specs, SurfaceSetOptions o)
    {
        _o = o;
        foreach (var s in specs) {
            if (_byName.ContainsKey(s.Name)) { Log($"surface {s.Name}: named twice in the catalog; the second is ignored"); continue; }
            var slot = new Slot { Spec = s };
            if (IsTestOnly(s.Name) && !(o.Test && o.TestSurfaces)) {
                slot.Phase = SurfacePhase.Skipped;
                slot.Reason = o.Test
                    ? $"{s.Name} is a test stand-in; this --test run did not ask for it ({TestSurfacesEnv}=1)"
                    : $"{s.Name} is a test stand-in, never made outside a --test run";
            }
            _slots.Add(slot);
            _byName[s.Name] = slot;
        }
    }

    void Log(string line) { try { _o.Log(line); } catch (Exception) { } }

    /// Every name in the catalog, in its order (stand-ins included).
    public IReadOnlyList<string> Names => _slots.Select(s => s.Spec.Name).ToArray();

    /// Is there a surface of this name that this run can make?
    public bool Has(string name) => _byName.TryGetValue(name, out var s) && s.Phase != SurfacePhase.Skipped;

    public bool Resting => _rest != null;
    public bool Closed { get; private set; }

    public IReadOnlyList<SurfaceInfo> List()
        => _slots.Select(s => new SurfaceInfo(s.Spec.Name, s.Spec.AtStart, s.Phase, s.Phase == SurfacePhase.Made && SafeShown(s), s.Reason)).ToArray();

    /// One line for the log at start: what this build has, what is made now and what waits for first use.
    public string Describe()
    {
        if (_slots.Count == 0) return "surfaces: none in this build (the bar is made on its own path)";
        string Of(IEnumerable<Slot> l) { var a = l.Select(s => s.Spec.Name).ToArray(); return a.Length == 0 ? "none" : string.Join(", ", a); }
        var usable = _slots.Where(s => s.Phase != SurfacePhase.Skipped).ToArray();
        var skipped = _slots.Where(s => s.Phase == SurfacePhase.Skipped).ToArray();
        return $"surfaces: {_slots.Count} in this build; made at start: {Of(usable.Where(s => s.Spec.AtStart))}; on first use: {Of(usable.Where(s => !s.Spec.AtStart))}" +
               (skipped.Length > 0 ? $"; test stand-ins not made in this run: {Of(skipped)}" : "");
    }

    /// Make every AtStart surface, hidden and parked. Once; a second call says so. With <see cref="SurfaceSetOptions.Post"/>
    /// the first one is made here and each other one in a UI job of its own; one that was asked for before its turn is made
    /// there and then, and its turn passes it by.
    /// <param name="done">told once, when the start has nothing left to make: null, or why it ended before that. A surface that
    /// could not be made does not count (its own line says why, and the next show tries again).</param>
    public void Start(string why, Action<string?>? done = null)
    {
        if (_started) { Log($"surfaces: already started; {why} changes nothing"); return; }
        _started = true;
        _startDone = done;
        Log(Describe());
        StartStep();
    }

    /// The start ended outside a step: its posted step was dropped, because Mantle is leaving.
    public void StartEnded(string why) => EndStart(why);

    void StartStep()
    {
        while (true) {
            if (Closed) { EndStart("Mantle is quitting"); return; }
            if (NextAtStart() is not { } s) { EndStart(null); return; }
            Make(s, "at start, hidden and parked");
            if (_o.Post is not { } post || NextAtStart() == null) continue;
            bool queued;
            try { queued = post(StartStep); }
            catch (Exception e) { Log($"surfaces: posting the start's next step threw: {PlatformWords.Kind(e)}"); queued = false; }
            if (!queued) EndStart("the UI thread takes no more work");
            return;
        }
    }

    /// The next one the start has to make. While a game rests Mantle only the KeepOnRest ones are (a rest leaves those usable);
    /// the wake makes the others.
    Slot? NextAtStart() => _slots.FirstOrDefault(s => s.Spec.AtStart && s.Phase == SurfacePhase.NotMade && (_rest == null || s.Spec.KeepOnRest));

    void EndStart(string? why)
    {
        var done = _startDone;
        _startDone = null;
        try { done?.Invoke(why); } catch (Exception e) { Log($"surfaces: telling that the start is over threw: {PlatformWords.Kind(e)}"); }
    }

    bool Make(Slot s, string how)
    {
        ISurfaceInstance? it = null;
        try {
            it = s.Spec.Make();
            Mantle.Core.Logging.UiSlice.Run("making the surface", s.Spec.Name, it.Create);
            if (it.SaysGone) it.Gone = () => Gone(s.Spec.Name);
            s.It = it; s.Phase = SurfacePhase.Made; s.Reason = "made " + how;
            Log($"surface {s.Spec.Name}: made {how}");
            return true;
        } catch (Exception e) {
            s.It = null; s.Phase = SurfacePhase.Failed;
            s.Reason = $"could not be made ({how}): {PlatformWords.Why(e)}";
            Log($"surface {s.Spec.Name}: {s.Reason}");
            if (it != null) { try { it.Destroy("it failed to be made"); } catch (Exception) { } }
            return false;
        }
    }

    static bool SafeShown(Slot s) { try { return s.It?.Shown ?? false; } catch (Exception) { return false; } }

    /// Why <paramref name="name"/> cannot be used now, or null when it can.
    string? Refusal(string name, string verb, out Slot? slot)
    {
        if (!_byName.TryGetValue(name, out slot))
            return $"there is no {name} surface in this build, so nothing was {verb}" +
                   (_slots.Count == 0 ? " (this build has no surfaces yet)" : $" (it has: {string.Join(", ", Names)})");
        if (slot.Phase == SurfacePhase.Skipped) return slot.Reason;
        if (Closed) return $"Mantle is quitting, so {name} was not {verb}";
        return null;
    }

    public SurfaceAnswer Show(string name, string why, SurfaceAsk ask = SurfaceAsk.Other)
    {
        if (Refusal(name, "shown", out var s) is { } no) { Log($"surface {name}: not shown ({why}): {no}"); return new(false, name, false, no); }
        if (!RestRule.MayShow(_rest != null, s!.Spec.KeepOnRest, ask)) {
            string r = $"Mantle is resting while a game runs ({_rest}), so {name} was not shown";
            Log($"surface {name}: {r}");
            return new(false, name, false, r);
        }
        if (s.Phase != SurfacePhase.Made && !Make(s, $"on first use ({why})")) return new(false, name, false, s.Reason);
        if (_rest != null && !s.Spec.KeepOnRest) Mark(s, true);
        try {
            s.It!.Show(why);
        } catch (Exception e) {
            string r = $"{name} could not be shown ({why}): {PlatformWords.Why(e)}";
            Log($"surface {name}: {r}");
            bool left = SafeShown(s);
            Settle(s);
            return new(false, name, left, r);
        }
        bool on = SafeShown(s);
        Settle(s);
        Log($"surface {name}: shown ({why})" + (on ? "" : "; it says it is not on screen"));
        return new(true, name, on, on ? $"{name} is shown" : $"{name} was asked to show but says it is not on screen");
    }

    /// <summary>During a rest: make <paramref name="name"/> for a press on the bar, not shown yet, because its own feature
    /// shows it (Mantle Settings). <see cref="Gone"/> puts it back to rest. Outside a rest it is only made.</summary>
    public SurfaceAnswer Ready(string name, string why)
    {
        if (Refusal(name, "made", out var s) is { } no) { Log($"surface {name}: not made ({why}): {no}"); return new(false, name, false, no); }
        if (s!.Phase != SurfacePhase.Made && !Make(s, $"for a press ({why})")) return new(false, name, false, s.Reason);
        // marked even when the rest has not reached the surfaces yet (the features rest first): it must be let go of either way
        if (!s.Spec.KeepOnRest) Mark(s, true);
        return new(true, name, SafeShown(s), $"{name} is made");
    }

    /// The rest's own hide of the launcher. One that a press opened and that is on screen is left alone.
    public void HideForRest(string name, string why)
    {
        if (_byName.TryGetValue(name, out var s) && RestRule.Spared(false, s.Pressed, SafeShown(s))) { Log($"surface {name}: left open ({why}): a press on the bar opened it"); return; }
        Hide(name, why);
    }

    void Mark(Slot s, bool pressed)
    {
        if (s.Pressed == pressed) return;
        s.Pressed = pressed;
        try { _o.Pressed?.Invoke(s.Spec.Name, pressed); } catch (Exception e) { Log($"surface {s.Spec.Name}: telling that it {(pressed ? "opens" : "closed")} threw: {PlatformWords.Kind(e)}"); }
    }

    public SurfaceAnswer Hide(string name, string why)
    {
        if (Refusal(name, "hidden", out var s) is { } no) {
            // quitting or a stand-in: nothing is on screen, which is what a hide wants
            bool fine = s != null;
            if (!fine) Log($"surface {name}: not hidden ({why}): {no}");
            return new(fine, name, false, no);
        }
        if (s!.Phase != SurfacePhase.Made) return new(true, name, false, $"{name} is not made, so it is already hidden");
        try {
            s.It!.Hide(why);
        } catch (Exception e) {
            string r = $"{name} could not be hidden ({why}): {PlatformWords.Why(e)}";
            Log($"surface {name}: {r}");
            return new(false, name, SafeShown(s), r);
        }
        bool on = SafeShown(s);
        if (s.It?.SaysGone != true) Settle(s);   // one that says when it is gone is let finish its way out
        Log($"surface {name}: hidden ({why})" + (on ? "; it says it is still on screen" : ""));
        return new(!on, name, on, on ? $"{name} was asked to hide but says it is still on screen" : $"{name} is hidden");
    }

    /// A surface says it has left the screen, however it was closed (Escape, a click elsewhere, its own X).
    public void Gone(string name) { if (_byName.TryGetValue(name, out var s)) Settle(s); }

    /// One that a press woke and that is closed again goes back to resting; with no rest on, it just stays parked.
    void Settle(Slot s)
    {
        if (!s.Pressed || s.Phase != SurfacePhase.Made || SafeShown(s)) return;
        Mark(s, false);
        if (RestRule.RestsAgain(_rest != null, true, false)) Destroy(s, $"it was closed and the rest goes on ({_rest})", SurfacePhase.NotMade, "destroyed for a rest: " + _rest);
    }

    public SurfaceAnswer Toggle(string name, string why, SurfaceAsk ask = SurfaceAsk.Other)
        => _byName.TryGetValue(name, out var s) && s.Phase == SurfacePhase.Made && SafeShown(s) ? Hide(name, why) : Show(name, why, ask);

    public SurfaceAnswer Run(string verb, string name, string why, SurfaceAsk ask = SurfaceAsk.Other) => verb switch {
        "show" => Show(name, why, ask),
        "hide" => Hide(name, why),
        "toggle" => Toggle(name, why, ask),
        _ => new(false, name, false, $"\"{verb}\" is not something a surface does (show, hide, toggle)"),
    };

    /// A rest while a game runs (main.js restNow): every surface destroyed but the KeepOnRest ones, which stay as they are
    /// and can be shown; the AtStart ones come back on the wake. One that a press opened during a rest and that is still on
    /// screen stays too: a second game, or a new reason for the same rest, closes nothing the user is using.
    /// The names of the surfaces it destroyed.
    public IReadOnlyList<string> Rest(string why)
    {
        _rest = why;
        return DestroyAll($"a rest ({why})", SurfacePhase.NotMade, "destroyed for a rest: " + why, rest: true);
    }

    /// The rest is over: the AtStart surfaces are made again (hidden); the others wait for their next use.
    public IReadOnlyList<string> Wake(string why)
    {
        if (_rest == null) return Array.Empty<string>();
        _rest = null;
        var made = new List<string>();
        if (Closed || !_started) return made;
        foreach (var s in _slots)
            if (s.Spec.AtStart && (s.Phase is SurfacePhase.NotMade or SurfacePhase.Failed) && Make(s, $"again after the rest ({why}), hidden and parked")) made.Add(s.Spec.Name);
        return made;
    }

    /// Quit: every surface destroyed, and none is made again.
    public IReadOnlyList<string> Close(string why)
    {
        Closed = true;
        return DestroyAll(why, SurfacePhase.Closed, "destroyed at quit: " + why);
    }

    IReadOnlyList<string> DestroyAll(string why, SurfacePhase to, string reason, bool rest = false)
    {
        var gone = new List<string>();
        foreach (var s in _slots) {
            if (s.Phase == SurfacePhase.Skipped || (rest && RestRule.Spared(s.Spec.KeepOnRest, s.Pressed, SafeShown(s)))) continue;
            if (Destroy(s, why, to, reason)) gone.Add(s.Spec.Name);
        }
        return gone;
    }

    /// True when there was something to destroy.
    bool Destroy(Slot s, string why, SurfacePhase to, string reason)
    {
        var it = s.It;
        s.It = null;
        Mark(s, false);
        s.Phase = to; s.Reason = reason;
        if (it == null) return false;
        try { it.Destroy(why); Log($"surface {s.Spec.Name}: destroyed ({why})"); }
        catch (Exception e) { Log($"surface {s.Spec.Name}: destroying it threw ({why}): {PlatformWords.Kind(e)}"); }
        return true;
    }
}
