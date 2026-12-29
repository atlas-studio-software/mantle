using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;
using Mantle.Core.State;

namespace Mantle.Core.Features.Wallpapers;

public sealed record WallpaperOwnerOptions
{
    public required WallpapersOptions Library { get; init; }
    public required IPlatform Platform { get; init; }
    public required IHostScheduler Host { get; init; }
    /// Shell state's wallpaper piece, on the host thread.
    public required Action<WallpaperPiece> State { get; init; }
    public required Action<string> Log { get; init; }
    /// The primary screen without the taskbar.
    public Func<(int L, int T, int R, int B)> WorkArea { get; init; } = () => default;
    /// Why there are no wallpapers in this run, or null.
    public string? Off { get; init; }
    /// Runs something away from the host and UI threads (tests: at once).
    public Action<Action>? Worker { get; init; }
}

/// <summary>
/// The one owner of the wallpaper library in the shell (lane n-wall-player). It makes the library, does the slow work one thing at
/// a time off the UI thread, gives the pauser what the shell already knows, and keeps the status piece. When the library cannot be
/// made or is off, nothing runs and the piece says why: the desktop stays Windows' own.
/// </summary>
public sealed class WallpaperOwner : IDisposable
{
    readonly WallpaperOwnerOptions _o;
    readonly object _lock = new();
    readonly FrontWatch? _front;
    DeskWallpaper _desk = new(false, true, "the wallpaper library has not loaded yet", false, false, "", null);
    Task _tail = Task.CompletedTask;
    int _pick;
    bool _saying;
    volatile bool _gone;

    public WallpaperOwner(WallpaperOwnerOptions o)
    {
        _o = o;
        Reason = o.Off ?? "";
        if (o.Off != null) return;
        try {
            Walls = new Wallpapers(o.Library with { Later = o.Library.Later ?? Later });
            _front = new FrontWatch(o.Platform, o.Host, Walls.Pause, o.WorkArea);
        } catch (Exception e) { Broke("could not be read", e); return; }
        Walls.DesktopChanged += d => Take(d, true);
        Walls.PauseChanged += p => { DeskWallpaper d; lock (_lock) d = _desk; Take(d with { Paused = p.Paused, Unload = p.Unload, PauseReason = p.Reason }, false); };
        Walls.PropChanged += (id, name, value) => {
            if (Now.Desk.Item?.Id != id || Walls.Desktop() is not { Item: { } now } d || now.Id != id) return;
            if (now.Props is { } all && !all.Any(p => p.Key == name)) { if (!_gone) Pressed?.Invoke(id, name, value); return; }
            Take(d, false);
        };
        Walls.LibraryChanged += Say;
    }

    /// The library, or null and <see cref="Reason"/> says why.
    public Wallpapers? Walls { get; private set; }
    /// <summary>The folder a wallpaper's own files are in, as the library keeps it; null while there is no library.
    /// Whoever needs that folder asks here, so there is one place that knows how the library is laid out.</summary>
    public string? FolderOf(string id) => Walls?.Library.ItemDir(id);
    /// "" or why there are no wallpapers.
    public string Reason { get; private set; }

    /// <summary>What the desktop should show now. <c>Pick</c> goes up when he picks (also the same one again), not when it pauses.</summary>
    public (DeskWallpaper Desk, int Pick) Now { get { lock (_lock) return (_desk, _pick); } }

    /// <see cref="Now"/> changed; on the thread that caused it.
    public event Action? Changed;

    /// <summary>He pressed a button among the settings of the web wallpaper shown now: id, name, value. Nothing is saved, so
    /// <see cref="Now"/> does not say it. On the thread that caused it.</summary>
    public event Action<string, string, JsonNode?>? Pressed;

    void Take(DeskWallpaper d, bool pick)
    {
        lock (_lock) { _desk = d; if (pick) _pick++; }
        if (!_gone) Changed?.Invoke();
    }

    /// <summary>Loads the library, and brings his Lively library over the first time.</summary>
    public void Start()
    {
        if (Walls is not { } w) { Say(); if (Reason != "") _o.Log(Reason); return; }
        _ = RunAsync(_ => {
            try {
                bool import = w.Start();
                if (import && _o.Library.LivelyRoot != null && !_gone) w.Import(stop: () => _gone);
            } catch (Exception e) { Broke("could not be loaded", e); }
            return true;
        });
    }

    void Broke(string what, Exception e)
    {
        Walls = null;
        _front?.Dispose();
        Reason = $"wallpapers are off: the library {what} ({PlatformWords.Why(e)})";
        _o.Log(Reason);
        Take(new(false, true, Reason, false, false, "", null), false);
        Say();
    }

    /// <summary>One thing for the library to do (add, remove, import, pick), after what is already asked for, never on the UI
    /// thread. When there is no library, or the work breaks, the answer is <paramref name="none"/> of the reason.</summary>
    public Task<T> RunAsync<T>(Func<Wallpapers, T> work, Func<string, T>? none = null)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Do()
        {
            string why = Reason;
            try {
                if (_gone) why = "Mantle is closing";
                else if (Walls is { } w) { done.TrySetResult(work(w)); return; }
            } catch (Exception e) { why = "that did not work: " + PlatformWords.Why(e); _o.Log(why); }
            if (none != null) done.TrySetResult(none(why)); else done.TrySetException(new SaidException(why));
        }
        if (_o.Worker is { } now) now(Do);
        else lock (_lock) _tail = _tail.ContinueWith(_ => Do(), TaskScheduler.Default);
        return done.Task;
    }

    /// Short waits (gathering changes) end on the host thread; what waits longer deletes files, so it goes to the worker.
    void Later(TimeSpan wait, Action run) => _o.Host.Post(() => _o.Host.Delay(wait, () => {
        if (_gone) return;
        if (wait < TimeSpan.FromSeconds(1)) run(); else _ = RunAsync(_ => { run(); return true; }, _ => false);
    }));

    /// <summary>What came of playing it, from the player; any thread.</summary>
    public void Played(string id, string state, string reason) { if (!_gone) Walls?.Status(id, state, reason); }

    // ---- what the shell already knows ----

    public void Locked(bool on) => Walls?.Pause.Locked(on);
    public void Asleep(bool on) => Walls?.Pause.Asleep(on);
    public void Battery(JsonObject? reading) { if (FrontWatch.OnBattery(reading) is { } on) Walls?.Pause.OnBattery(on); }

    /// <summary>Game mode holds it (a reason) or lets go (null). True = there was one to hold.</summary>
    public bool Game(string? why)
    {
        if (Walls is not { } w) return false;
        w.Pause.Game(why);
        return w.Pause.HasPick;
    }

    /// <summary>Mantle rests (what runs) or is back (null). True = one was let go.</summary>
    public bool Rest(string? what) => Walls?.Pause.Rest(what) is { Had: true };

    void Say()
    {
        lock (_lock) { if (_saying) return; _saying = true; }
        _o.Host.Post(() => {
            lock (_lock) _saying = false;
            if (_gone) return;
            _o.State(Walls?.State() is { } s ? new(s.Ok, s.Id, s.Title, s.Paused, s.Reason, s.RulesOk, s.RulesReason)
                : new(_o.Off != null, null, null, false, Reason, true, ""));
        });
    }

    public void Dispose()
    {
        _gone = true;
        _front?.Dispose();
        Changed = null;
        Pressed = null;
    }
}
