// lane r10-look: native Mantle publishes the look-sync `desktop` record, so Helm and Quartz paint the same wallpaper
// (CONTRACT.md section 4 and the user's 2026-10-10 answer 2: the desktop wallpaper is the one place a picture is chosen). The picture is
// the one Mantle's wallpaper library plays (Core WallpaperSource, WallpaperShare); with none picked, or with the library off or
// broken, it is Windows' own wallpaper (SPI_GETDESKWALLPAPER). The publishing itself (still first, then the record, keep 3, the rev
// and retries; no top band on v2) is Mantle.Core's DesktopPublisher; this file is only where the wallpaper comes from and when to look
// again: when the library says something, and on WM_SETTINGCHANGE SPI_SETDESKWALLPAPER (the bar's frame, where the live glass hears
// it too). Never on a timer, never for a glass change (lane r13-desktop-record). After a share Windows' own wallpaper and the lock
// screen follow (WindowsFollow), in a live run that is the only shell.
using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mantle.App.Features.Wallpapers;
using Mantle.Core.Data;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Look;

namespace Mantle.App.Shell.Glass;

/// The desktop record's publisher for this run (one), fed by the look host.
internal static class DesktopPublish
{
    /// A --test run never reads Windows' wallpaper: it publishes only when this names a picture file (the UI tests write
    /// their own look.json desktop record and must keep it, so by default a test run leaves the record alone).
    public const string TestEnv = "MANTLE_TEST_WALLPAPER";

    static DesktopPublisher? _pub;
    static readonly Late _source = new();
    static Func<string, Task> _look = _ => Task.CompletedTask;   // how to look again: the library's road, or Windows'
    static WindowsFollow? _follow;
    static DesktopShareState? _state;   // the words Settings, Colors shows

    /// This run writes the record, so a new wallpaper reaches it a moment later.
    public static bool Shares => _pub != null;

    /// How Windows' own wallpaper and the lock screen follow Mantle's, for whoever shows it; null before the library is there.
    public static WindowsFollow? Follow => _follow;

    /// App start (host thread), after the look host started: publish once the wallpaper library is there. <paramref name="restingWhy"/>: why Mantle rests
    /// for a game now, else null (a rest keeps the last record rather than share ok:false). Never throws.
    public static void Start(LookHost look, SafeFile files, Func<string?>? restingWhy = null)
    {
        if (_pub != null) return;
        _state = new DesktopShareState(look.SetDesktop);
        try {
            string? testPicture = null;
            if (Host.Args.Test) {
                testPicture = Host.Env(TestEnv);
                if (string.IsNullOrEmpty(testPicture)) {
                    Host.Log.Line("desktop: this test run leaves look.json's desktop record as it is and never reads Windows' wallpaper (" + TestEnv + " names no picture)");
                    return;
                }
                Host.Log.Line("desktop: this test run publishes " + TestEnv + " as the desktop picture, never Windows' wallpaper");
            }
            var windows = new WindowsWallpaper(testPicture);
            _source.Now = windows;
            var pub = new DesktopPublisher(new DesktopPublisherOptions {
                Sync = look.Sync, Files = files, Source = _source,
                RestingWhy = () => restingWhy?.Invoke() ?? WallpaperHost.Now?.Owner.Walls?.RestingWhy, Log = line => Host.Log.Line(line),
            });
            _pub = pub;
            // Windows' picture is not shared first and the library's a second later: that would be two changes in every app at every start
            int joined = 0;
            void Join() { if (WallpaperHost.Now is { } h && Interlocked.Exchange(ref joined, 1) == 0) Library(h, look, files, windows, pub); }
            WallpaperHost.Made += Join;
            Join();
            if (joined == 0) _ = Task.Delay(WallpaperShare.Wait).ContinueWith(_ => {
                if (Volatile.Read(ref joined) != 0) return;
                Host.Log.Line("desktop: the wallpaper library did not come up, so Windows' own wallpaper is shared");
                Windows(pub, "start");
            }, TaskScheduler.Default);
        } catch (Exception e) {
            Host.Log.Line("desktop: the desktop record publisher did not start (" + e.GetType().Name + ": " + e.Message + ")");
            _state.NotStarted(e.Message);
        }
    }

    /// The library is there: share what it plays, and Windows' picture once it is off or broken.
    static void Library(WallpaperHost host, LookHost look, SafeFile files, WindowsWallpaper windows, DesktopPublisher pub)
    {
        try {
            var owner = host.Owner;
            if (owner.Walls is not { } walls) { Host.Log.Line("desktop: Windows' own wallpaper is shared: " + WallpaperPaths.Scrub(owner.Reason)); Windows(pub, "start"); return; }
            var source = new WallpaperSource(walls, host.Stills, windows);
            _follow = new WindowsFollow(host.Windows,
                () => WindowsFollow.LeftAlone(Host.Args, Host.Paths, files.Gate.Refusal(look.Sync.File)),
                () => true,   // Electron has no switch for the lock screen: it always follows
                Mantle.App.Surfaces.Desktop.DesktopSurface.RecheckSoon, l => Host.Log.Line("desktop: " + l));
            var follow = _follow;
            string waits = "";
            var share = new WallpaperShare(source, async why => {
                var pick = source.Current().Pick;
                var o = await pub.CheckAsync(why).ConfigureAwait(false);
                // another wallpaper by now: its own check is on its way
                if (Equals(pick, source.Current().Pick)) {
                    _state?.Shared(pick, o, source.Note);
                    await follow.After(pick, o).ConfigureAwait(false);
                    _state?.Windows(follow.Wallpaper, follow.LockScreen);
                }
                return o;
            }, (after, work) => _ = Task.Delay(after).ContinueWith(_ => work(), TaskScheduler.Default));
            _source.Now = source;
            // what a look that shares nothing says: it waits for the wallpaper to play, or a game rests it (the last record stays)
            void Said()
            {
                if (share.Waiting != "") _state?.Waiting(share.Waiting);
                else if (walls.RestingWhy != null) _state?.Rest(true);
                string now = share.Waiting == "" ? "" : "waiting for the wallpaper to start playing before sharing it";
                if (Interlocked.Exchange(ref waits, now) != now && now != "") Host.Log.Line("desktop: " + now);
            }
            _look = why => { var check = share.Moved(why); Said(); return check ?? Task.CompletedTask; };
            var stop = share.Follow(walls, a => _ = Task.Run(() => { a(); Said(); }));
            owner.Changed += () => {
                if (owner.Walls != null || !ReferenceEquals(_source.Now, source)) return;
                stop.Dispose();
                Host.Log.Line("desktop: the wallpaper library stopped, so Windows' own wallpaper is shared: " + WallpaperPaths.Scrub(owner.Reason));
                _source.Now = windows;
                Windows(pub, "the wallpaper library stopped");
            };
            Check("start");   // a library that loaded before this has said so already; else its first word is the first share
        } catch (Exception e) {
            Host.Log.Line("desktop: the wallpaper library could not be followed (" + e.GetType().Name + "), so Windows' own wallpaper is shared");
            _source.Now = windows;
            Windows(pub, "start");
        }
    }

    static void Windows(DesktopPublisher pub, string why)
    {
        _look = async w => {
            var pick = _source.Now.Current().Pick;
            var o = await pub.CheckAsync(w).ConfigureAwait(false);
            _state?.Shared(pick, o);
        };
        Check(why);
    }

    /// The publisher is made before the library is: what it shares is set later.
    sealed class Late : IDesktopSource
    {
        public volatile IDesktopSource Now = null!;
        public DesktopNow Current() => Now.Current();
        public DesktopShot Still(DesktopPick pick) => Now.Still(pick);
    }

    /// WM_SETTINGCHANGE SPI_SETDESKWALLPAPER (any thread): look at Windows' wallpaper again. Several bars may say it; the
    /// publisher coalesces them, and the same wallpaper again publishes nothing.
    public static void WallpaperChanged() => Check("Windows' wallpaper changed");

    static void Check(string why)
    {
        if (_pub == null) return;
        var look = _look;
        _ = Task.Run(() => look(why));
    }
}

/// Windows' own wallpaper as the desktop's picture: a full-size JPEG still (quality 90, at most the cover size of the primary
/// screen). Pool thread.
internal sealed class WindowsWallpaper : IDesktopSource
{
    readonly string? _testPicture;

    /// <param name="testPicture">a --test run's picture (MANTLE_TEST_WALLPAPER) in place of Windows' wallpaper, else null</param>
    public WindowsWallpaper(string? testPicture) => _testPicture = testPicture;

    public DesktopNow Current()
    {
        string path = _testPicture ?? WallpaperPath();
        if (path.Length == 0) return DesktopNow.None("Windows shows a plain colour, not a picture, so there is no wallpaper picture to share");
        FileInfo fi;
        try { fi = new FileInfo(path); } catch (Exception e) { return DesktopNow.None("Windows' wallpaper could not be read (" + WallpaperPaths.Scrub(e.Message) + ")"); }
        if (!fi.Exists) return DesktopNow.None("Windows' wallpaper file is missing");
        // the id follows the picture, not only its path: Windows rewrites TranscodedWallpaper in place for a new picture
        string stamp = fi.Length.ToString(CultureInfo.InvariantCulture) + ":" + fi.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        string id = "windows:" + Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(fi.FullName.ToLowerInvariant() + "|" + stamp)))[..12];
        string name = Path.GetFileNameWithoutExtension(fi.Name);
        string title = name.Length == 0 || string.Equals(name, "TranscodedWallpaper", StringComparison.OrdinalIgnoreCase) ? "Windows wallpaper" : name;
        return new DesktopNow(new DesktopPick(id, "picture", title, fi.FullName), null);
    }

    public DesktopShot Still(DesktopPick pick)
    {
        if (pick.File is not { Length: > 0 } file) return DesktopShot.Fail("the wallpaper has no file");
        try {
            var (sw, sh, scale) = Primary();
            return Task.Run(async () => {
                var sf = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(file);
                using var stream = await sf.OpenReadAsync();
                var dec = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                return await WallpaperStills.Make(dec, (int)dec.OrientedPixelWidth, (int)dec.OrientedPixelHeight, WallpaperLook.Plain, sw, sh, scale);
            }).GetAwaiter().GetResult();
        } catch (Exception e) {
            return DesktopShot.Fail("the picture could not be made into a still (" + e.GetType().Name + ": " + WallpaperPaths.Scrub(e.Message) + ")");
        }
    }

    /// The primary monitor in physical pixels and its scale (the desktop layer's monitor; the still covers it).
    internal static (int W, int H, double Scale) Primary()
    {
        IntPtr mon = Mantle.App.Native.Win32.MonitorFromPoint(new Mantle.App.Native.Win32.POINT { X = 0, Y = 0 }, 1 /* PRIMARY */);
        var mi = new Mantle.App.Native.Win32.MONITORINFO { cbSize = Marshal.SizeOf<Mantle.App.Native.Win32.MONITORINFO>() };
        if (mon == IntPtr.Zero || !Mantle.App.Native.Win32.GetMonitorInfoW(mon, ref mi)) throw new InvalidOperationException("the primary monitor could not be read");
        double scale = (Mantle.App.Native.Win32.GetDpiForMonitor(mon, 0, out uint d, out _) == 0 ? d : 96) / 96.0;
        return (mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top, scale);
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    static extern unsafe bool SystemParametersInfo(uint action, uint param, char* buf, uint winIni);

    static unsafe string WallpaperPath()
    {
        const uint SPI_GETDESKWALLPAPER = 0x0073;
        char* buf = stackalloc char[520];
        if (!SystemParametersInfo(SPI_GETDESKWALLPAPER, 520, buf, 0)) return "";
        return new string(buf).Trim();
    }
}
