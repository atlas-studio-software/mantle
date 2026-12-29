using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.App.Shell;
using Mantle.Core.Features.Player;
using Mantle.Core.Look;

namespace Mantle.App.Surfaces.Player;

/// <summary>
/// Mantle Player's surface: no window until something opens it, one window at a time, nothing left of it once it closes. It stays
/// on through a rest, because people play music in a game; closed it holds no window, timer or hook.
/// </summary>
[Surface("player", AtStart = true, KeepOnRest = true)]
internal sealed class PlayerSurface : ISurface
{
    ISurfaceContext _ctx = null!;
    PlayerWindow? _w;
    bool _dark = true, _again;
    string _via = "Mantle";
    IPlayerBackend? _back;
    PlayerRect? _saved;
    IDisposable? _theme;
    readonly List<PlayerLoad> _left = new();

    public bool Shown => _w is { Closing: false };

    public void Create(ISurfaceContext ctx)
    {
        _ctx = ctx;
        _theme = ctx.On<ThemePayload>("theme", t => { _dark = t.View.Theme == "dark"; _w?.Theme(_dark); });
        PlayerShell.Up(this, ctx.Dispatcher);
    }

    public void Show(string why) => _w?.Front();                             // it is opened by the feature, which knows whether it may
    public void Hide(string why) => _w?.CloseSoon(why);
    public void Destroy(string why)
    {
        PlayerShell.Down(this);
        _theme?.Dispose();
        _w?.CloseSoon(why);
    }

    internal void Open(string via, IPlayerBackend back, PlayerRect? saved)
    {
        _via = via; _back = back; _saved = saved;
        if (_w is { Closing: true }) { _again = true; return; }              // the next one is made when this one has gone
        if (_w is { } up) { up.Front(); return; }
        _again = false;
        _w = new PlayerWindow(_ctx, _dark, back, Gone) { Unread = _left.Add };
        _w.Open(via, saved);
    }

    internal void Load(PlayerLoad load)
    {
        if (_w is { Closing: false } w) w.Load(load); else _left.Add(load);
    }
    internal void LibraryChanged() => _w?.LibraryChanged();
    internal void Do(string op) => _w?.Do(op);
    internal Task CloseAsync(string why) => _w?.CloseAsync(why) ?? Task.CompletedTask;

    /// The window has gone, by whatever road: the feature hears of it, with what it had been given and never took.
    void Gone(PlayerWindow w, string why)
    {
        if (!ReferenceEquals(w, _w)) return;
        _w = null;
        var left = _left.ToArray(); _left.Clear();
        bool again = _again; _again = false;
        PlayerFeature.Current?.WindowClosed(why, left, again);
    }
}

/// <summary>The feature's way to the window: called on the host thread, it does its work on the window's.</summary>
internal sealed class PlayerShell : IPlayerShell
{
    public static PlayerShell Instance { get; } = new();
    sealed record Seat(PlayerSurface Surface, Microsoft.UI.Dispatching.DispatcherQueue Ui);
    static volatile Seat? _seat;
    static long _hwnd;

    internal static void Up(PlayerSurface s, Microsoft.UI.Dispatching.DispatcherQueue ui) => _seat = new(s, ui);
    /// The surface is made, so a window can be opened. Any thread.
    internal static bool IsUp => _seat != null;
    internal static void Down(PlayerSurface s) { if (ReferenceEquals(_seat?.Surface, s)) _seat = null; }
    /// The window's handle, "0" when there is none, for Windows' own dialogs over it.
    internal static void Handle(IntPtr h) => System.Threading.Interlocked.Exchange(ref _hwnd, h.ToInt64());
    public static string Owner() => System.Threading.Interlocked.Read(ref _hwnd).ToString(System.Globalization.CultureInfo.InvariantCulture);

    const string NotUp = "Mantle's windows are not up yet";

    public string? Show(string via)
    {
        if (_seat is not { } s || PlayerFeature.Current is not { } f) return NotUp;
        var (back, saved) = (f.Backend, f.WindowPlace);
        return s.Ui.PostUi("player.open", () => s.Surface.Open(via, back, saved)) ? null : NotUp;
    }

    public Task CloseAsync(string why)
    {
        if (_seat is not { } s) return Task.CompletedTask;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!s.Ui.PostUi("player.close", async () => {
            try { await s.Surface.CloseAsync(why); } finally { done.TrySetResult(); }
        }, () => done.TrySetResult())) done.TrySetResult();
        return done.Task;
    }

    public void Load(PlayerLoad load) { if (_seat is { } s) s.Ui.PostUi("player.load", () => s.Surface.Load(load)); }
    public void LibraryChanged() { if (_seat is { } s) s.Ui.PostUi("player.library", s.Surface.LibraryChanged); }
    /// The window says for itself why it did not do it: nobody waits for its thread here.
    public string? Do(string op) => _seat is { } s && s.Ui.PostUi("player.op", () => s.Surface.Do(op)) ? null : NotUp;
}
