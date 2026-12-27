using System;
using System.IO;
using System.Runtime.InteropServices;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Lifecycle;
using Mantle.Core.Platform;
using Mantle.Core.State;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Features.Wallpapers;

/// What Windows said about sleep and the lock screen; null = nothing about that. NoNotices: why it will not say.
public sealed record PowerNote(bool? Asleep, bool? Locked, string? NoNotices = null);

/// <summary>
/// The shell's one wallpaper library, and the road from it to the desktop layer (lane n-wall-player). Everything about the library
/// is in <see cref="WallpaperOwner"/>; here is only what needs Windows: the folders, the screen's work area, and the UI thread.
/// </summary>
public sealed partial class WallpaperHost : IDisposable
{
    readonly IHostScheduler _host;
    readonly IPlatform _platform;

    public WallpaperHost(IPlatform platform, IHostScheduler host, Action<Func<ShellState, ShellState>> set, bool live, Action<string> log)
    {
        _host = host; _platform = platform;
        Owner = new WallpaperOwner(new WallpaperOwnerOptions {
            Platform = platform, Host = host, Log = log, WorkArea = WorkArea,
            State = piece => set(s => s with { Wallpaper = piece }),
            Off = Host.Args.Desktop ? null : "wallpapers are off in this run: --no-desktop, and the desktop layer is what shows them",
            Library = new WallpapersOptions {
                Dir = Path.Combine(Host.Paths.DataRoot, "wallpapers"), Files = Host.Files, Log = log, OwnPid = Environment.ProcessId, Test = Host.Args.Test,
                PresetsDir = Path.Combine(AppContext.BaseDirectory, "assets", "backgrounds"),
                LivelyRoot = live ? LivelyLibrary.DefaultRoot(Host.Env) : null,
                Remote = WallpaperPause.IsRemote(Host.Env("SESSIONNAME")),
            },
        });
        _road = WallpaperTestRoad.Open(this, log);
        Now = this;
        Made?.Invoke();
    }

    /// The running one; null before the shell has made it. <see cref="Made"/> follows it.
    public static WallpaperHost? Now { get; private set; }
    public static event Action? Made;

    public WallpaperOwner Owner { get; }

    /// Still pictures of wallpapers, for whoever shares them (WallpaperSource). Pool thread.
    public IWallpaperStills Stills => _stills ??= new WallpaperStills(() => Shown?.Invoke());
    IWallpaperStills? _stills;
    /// Windows' own wallpaper and lock screen; only WindowsFollow asks for it.
    internal IWindowsPictures Windows => new WindowsPictures(_platform, _host);
    /// What the desktop layer shows now; the layer sets it.
    internal Func<ShownNow?>? Shown { get; set; }
    /// A test's graphics reset (WallpaperTestRoad); the layer sets it.
    internal Action? Lost { get; set; }
    readonly WallpaperTestRoad? _road;

    /// <summary>Sleep and the lock screen, host thread.</summary>
    public void Power(PowerNote n)
    {
        if (n.Asleep is { } a) Owner.Asleep(a);
        if (n.Locked is { } l) Owner.Locked(l);
        if (n.NoNotices is { } why) Owner.Walls?.Pause.NoPowerEvents(why);
    }

    /// <summary>Tells <paramref name="show"/> on the UI thread what the desktop should show: now, and at every change; changes that
    /// come together are told once. Dispose to stop.</summary>
    public IDisposable Follow(DispatcherQueue ui, Action<DeskWallpaper, int> show)
    {
        int waiting = 0;
        bool off = false;
        void Tell()
        {
            if (System.Threading.Interlocked.Exchange(ref waiting, 1) == 1 || !UiExitGate.App.Pass("a wallpaper change")) return;
            ui.PostUi("the desktop's wallpaper", () => {
                System.Threading.Interlocked.Exchange(ref waiting, 0);
                if (off || !UiExitGate.App.Pass("a wallpaper change")) return;
                var (desk, pick) = Owner.Now;
                show(desk, pick);
            });
        }
        Owner.Changed += Tell;
        Tell();
        return new Off(() => { off = true; Owner.Changed -= Tell; });
    }

    sealed partial class Off(Action a) : IDisposable { public void Dispose() => a(); }

    public void Dispose()
    {
        _road?.Dispose();
        if (Now == this) Now = null;
        Owner.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint what, uint a, ref RECT r, uint b);
    static (int, int, int, int) WorkArea() { RECT r = default; return SystemParametersInfoW(0x0030 /* SPI_GETWORKAREA */, 0, ref r, 0) ? (r.L, r.T, r.R, r.B) : default; }
}
