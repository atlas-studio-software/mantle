// WebWall.cs - a web page as the desktop's wallpaper, in Windows' web view (lane n-wall-web; ui/desktop/desktop.js#mountWeb).
//
// The page is a stranger's. It lives in a frame of a page of Mantle's own, every file it gets is answered here out of its own
// folder (WebWallServe), and all it can say is what WebWallTalk knows. Nothing else is given to it; every wish is refused below.
// There is one web view environment, made for the first page and let go with the last: without a web wallpaper none of this runs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Mantle.App.Native;
using Mantle.App.Shell;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Web;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;
using Mantle.Core.Platform;

namespace Mantle.App.Features.Wallpapers;

/// <summary>Windows' web view, shared by the pages that are there at this moment (two for the length of a fade). UI thread only.</summary>
static class WebWallEnvironment
{
    static Task<CoreWebView2Environment>? _env;
    static int _users;

    /// Its own data folder: not Electron Mantle's, not Edge's, and in a test run inside the test's folder.
    public static string Folder => Path.Combine(Host.Paths.DataRoot, "wallpapers-webview");

    public static Task<CoreWebView2Environment> Take(Action<string> log)
    {
        _users++;
        return _env ??= Make(log);
    }

    public static void Give() { if (--_users == 0) _env = null; }
    /// It broke: whoever comes next starts a new one.
    public static void Forget() => _env = null;

    static async Task<CoreWebView2Environment> Make(Action<string> log)
    {
        var o = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required" };   // a wallpaper is never clicked
        // WinRT hands out a copy of this list: one that is only added to never reaches the web view, which then takes `mantle-wp:` for a
        // link of another app and ends the first page with ConnectionAborted. So the list goes back in.
        var schemes = o.CustomSchemeRegistrations;
        schemes.Add(new CoreWebView2CustomSchemeRegistration(WebWallAddress.Scheme) { TreatAsSecure = 1, HasAuthorityComponent = true });
        if (o.CustomSchemeRegistrations.Count == 0) o.CustomSchemeRegistrations = schemes;
        if (o.CustomSchemeRegistrations.Count == 0) log("wallpaper: the web view did not take Mantle's own address, so no web wallpaper can load");
        return await CoreWebView2Environment.CreateWithOptionsAsync("", Folder, o);
    }
}

/// <summary>One web wallpaper. UI thread only.</summary>
internal sealed partial class WebWall : IWebWallBed, IDisposable
{
    static readonly TimeSpan CoverSeen = TimeSpan.FromMilliseconds(100), Hidden = TimeSpan.FromMilliseconds(400), ShotWait = TimeSpan.FromSeconds(5);
    static WebWallMachine? _machine;

    readonly DispatcherQueue _ui;
    readonly Grid _box;
    readonly string _id;
    readonly Func<TimeSpan, Action, IDisposable> _after;
    readonly Action<string> _failed, _log;
    readonly WebWallServe _serve;
    readonly WebWallGuard _guard;
    readonly WebWallTalk _talk;
    readonly WebWallNap _nap;
    readonly List<WeakReference<Stream>> _open = new();
    WebView2? _view;
    CoreWebView2Environment? _env;
    CoreWebView2? _core;
    Image? _cover;
    byte[]? _still;
    bool _held, _there, _taken, _making, _gone;
    int _turn, _asked;

    /// <param name="dir">the wallpaper's own folder: all it can read</param>
    /// <param name="drawn">it is on the screen, once</param>
    /// <param name="failed">it is not, or no more, and why</param>
    /// <param name="note">the page's own complaint, for its card and never for the log</param>
    public WebWall(DispatcherQueue ui, Grid box, DeskItem item, string dir, bool held, Func<TimeSpan, Action, IDisposable> after,
        Action drawn, Action<string> failed, Action<string> note, Action<string> log)
    {
        (_ui, _box, _id, _held, _after, _failed, _log) = (ui, box, item.Id, held, after, failed, log);
        _serve = new WebWallServe(item.Id, dir, Path.GetRelativePath(dir, item.File ?? ""));
        _guard = new WebWallGuard(item.Id, log);
        _nap = new WebWallNap(this, after);
        _talk = new WebWallTalk(item, held, Post, after, () => Environment.TickCount64, new WebWallFeeds(after, () => (_machine ??= new WebWallMachine()).Read(), Pointer),
            () => { _there = true; drawn(); _nap.Rest(_held); }, failed, note, line => log($"wallpaper {_id}: {line}"), () => _guard.Refuse("leaving its page"));
    }

    // ---- making it

    /// Windows is still making the web view: the page was not asked for yet.
    public bool Starting => _core == null && !_gone;

    public async Task Open(bool sysInfo)
    {
        try {
            string? version = null;
            try { version = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
            catch (Exception e) { _log($"wallpaper {_id}: Windows' web view was not found ({Kind(e)})"); }
            if (string.IsNullOrEmpty(version)) { _failed(WebWallWords.NoRuntime); return; }
            if (sysInfo && _machine == null) { var m = await Task.Run(() => new WebWallMachine()); _machine ??= m; if (_gone) return; }

            _taken = true;
            long since = Environment.TickCount64;
            _env = await WebWallEnvironment.Take(_log);
            if (_gone) return;
            Exception? why = null;
            var v = _view = new WebView2 { IsHitTestVisible = false, IsTabStop = false };
            AutomationProperties.SetAutomationId(v, "desktop.wall.web");
            AutomationProperties.SetAccessibilityView(v, AccessibilityView.Raw);
            v.CoreWebView2Initialized += (_, a) => why = a.Exception;
            _box.Children.Add(v);
            _making = true;
            try { await v.EnsureCoreWebView2Async(_env); }
            finally { _making = false; if (_gone) End(v); }  // changed again while it was being made: there is something to close only now
            if (_gone) return;
            if (v.CoreWebView2 is not { } c) throw why ?? new SaidException("no web view came");
            _core = c;
            _log($"wallpaper {_id}: making its web view took {Environment.TickCount64 - since} ms");
            Fence(c);
            _log($"wallpaper {_id}: a web view is open for it, WebView2 {version}" + (Host.Args.Test ? $", process {c.BrowserProcessId}" : ""));
            c.Navigate(WebWallAddress.Host);
        }
        catch (Exception e) {
            if (_gone) return;
            _log($"wallpaper {_id}: the web view did not start ({Kind(e)})");
            WebWallEnvironment.Forget();
            _failed(WebWallWords.Start(e.HResult));
        }
    }

    static string Kind(Exception e) => $"{e.GetType().Name} 0x{e.HResult:X8}";

    /// Everything the page may not do. What is on this list is refused whatever the web view's own default is.
    void Fence(CoreWebView2 c)
    {
        c.IsMuted = true;                                   // a wallpaper is not a speaker
        var s = c.Settings;
        s.AreHostObjectsAllowed = false;                    // nothing of Mantle's is in reach of a page
        s.IsWebMessageEnabled = true;                       // the bridge, for Mantle's own page only (Heard)
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsBuiltInErrorPageEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        // SmartScreen (IsReputationCheckingRequired) stays as Windows brings it

        c.AddWebResourceRequestedFilter(WebWallAddress.Scheme + "://*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        c.WebResourceRequested += Asked;
        c.WebMessageReceived += Heard;
        c.NavigationStarting += (_, a) => a.Cancel = !_guard.MayOpen(a.Uri);
        c.NavigationCompleted += (_, a) => { if (!a.IsSuccess && !_gone) { _log($"wallpaper {_id}: Mantle's page round it did not load ({a.WebErrorStatus}; files asked for: {_asked})"); _failed(WebWallWords.NoPage); } };
        c.FrameCreated += (_, a) => a.Frame.NavigationStarting += (_, n) => n.Cancel = !_guard.MayFrame(n.Uri);
        c.NewWindowRequested += (_, a) => { a.Handled = true; _guard.Refuse("a new window"); };
        c.PermissionRequested += (_, a) => {
            a.State = CoreWebView2PermissionState.Deny;
            a.SavesInProfile = false;
            a.Handled = true;
            _guard.Refuse("a permission (" + a.PermissionKind + ")");
        };
        c.DownloadStarting += (_, a) => { a.Cancel = true; a.Handled = true; _guard.Refuse("a download"); };
        c.ScriptDialogOpening += (_, _) => _guard.Refuse("a message box");
        c.ContextMenuRequested += (_, a) => { a.Handled = true; _guard.Refuse("a menu"); };
        c.LaunchingExternalUriScheme += (_, a) => { a.Cancel = true; _guard.Refuse("opening an app"); };
        c.ScreenCaptureStarting += (_, a) => { a.Cancel = true; a.Handled = true; _guard.Refuse("a picture of the screen"); };
        c.BasicAuthenticationRequested += (_, a) => { a.Cancel = true; _guard.Refuse("a sign-in"); };
        c.ClientCertificateRequested += (_, a) => { a.Cancel = true; a.Handled = true; _guard.Refuse("a certificate"); };
        c.ProcessFailed += Stopped;
    }

    // ---- its files

    async void Asked(CoreWebView2 c, CoreWebView2WebResourceRequestedEventArgs a)
    {
        _asked++;
        var wait = a.GetDeferral();
        try {
            string uri = a.Request.Uri;
            string? range = a.Request.Headers.Contains("Range") ? a.Request.Headers.GetHeader("Range") : null;
            var got = await Task.Run(() => _serve.Answer(uri, range));
            if (_gone || _env == null) { got.Body?.Dispose(); return; }
            if (got.Body != null) Keep(got.Body);
            a.Response = _env.CreateWebResourceResponse(got.Body?.AsRandomAccessStream(), got.Status, got.Phrase, got.HeaderLines);
        }
        catch (Exception e) { if (!_gone) _log($"wallpaper {_id}: a file of it was not given to its page ({Kind(e)})"); }
        finally { try { wait.Complete(); } catch (Exception) { } }      // the page went meanwhile: nobody waits
    }

    /// Files its page still reads are closed with it; the ones it has read close by themselves.
    void Keep(Stream s)
    {
        if (_open.Count >= 64) _open.RemoveAll(w => !w.TryGetTarget(out _));
        _open.Add(new(s));
    }

    // ---- the talk

    void Heard(CoreWebView2 c, CoreWebView2WebMessageReceivedEventArgs a)
    {
        if (_gone || !WebWallAddress.IsHost(a.Source)) return;
        string? text = null;
        try { text = a.TryGetWebMessageAsString(); } catch (Exception) { }  // not a string: the talk leaves it alone
        _talk.Heard(text);
    }

    void Post(string json)
    {
        if (_gone || _core == null) return;                 // a page that is gone hears nothing, and nobody minds
        if (_there) _nap.Touched();
        try { _core.PostWebMessageAsJson(json); }
        catch (Exception e) { _log($"wallpaper {_id}: its page did not take a message ({Kind(e)})"); }
    }

    (int X, int Y)? Pointer()
    {
        if (_box.XamlRoot is not { } r || !Surfaces.Bar.Frame.FrameNative.GetCursorPos(out var p)) return null;
        var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(r.ContentIslandEnvironment.AppWindowId);
        Win32.POINT at = default;
        if (hwnd == IntPtr.Zero || !ClientToScreen(hwnd, ref at)) return null;
        double k = r.RasterizationScale;
        return WebWallFeeds.At(p.X, p.Y, at.X, at.Y, (int)Math.Round(_box.ActualWidth * k), (int)Math.Round(_box.ActualHeight * k), k);
    }
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Win32.POINT pt);

    public void Item(DeskItem item) => _talk.Item(item);
    public void Press(string id, string name, System.Text.Json.Nodes.JsonNode? value) => _talk.Press(id, name, value);

    public void Hold(bool held)
    {
        if (_gone || _held == held) return;
        _held = held;
        if (_there && !held) _nap.Rest(false);              // awake first, or it would not hear that it goes on
        _talk.Hold(held);
        if (_there && held) _nap.Rest(true);
    }

    // ---- it breaks

    void Stopped(CoreWebView2 c, CoreWebView2ProcessFailedEventArgs a)
    {
        if (_gone) return;
        _log($"wallpaper {_id}: a process of the web view ended ({a.ProcessFailedKind}, {a.Reason})");
        if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) WebWallEnvironment.Forget();
        else if (a.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.FrameRenderProcessExited)) return;   // the web view starts the others again by itself
        _failed(WebWallWords.Stopped(a.Reason.ToString()));
    }

    // ---- a picture of it

    async Task<byte[]> Shoot()
    {
        if (_core is not { } c) throw new SaidException("no page");
        using var mem = new InMemoryRandomAccessStream();
        await c.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, mem).AsTask().WaitAsync(ShotWait);
        var png = new byte[mem.Size];
        if (png.Length == 0) throw new InvalidDataException("an empty picture");
        mem.Seek(0);
        await mem.ReadAsync(png.AsBuffer(), (uint)png.Length, InputStreamOptions.None);
        return png;
    }

    /// <summary>The page as it is seen now, a PNG; any thread.</summary>
    public Task<byte[]> Frame()
    {
        var done = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.PostUi("a picture of the web wallpaper", async () => {
            try { done.TrySetResult(_still ?? await Shoot()); } catch (Exception e) { done.TrySetException(e); }
        });
        return done.Task.WaitAsync(ShotWait * 2);
    }

    // ---- IWebWallBed

    public async void Cover(Action<bool> then)
    {
        bool ok = false;
        try {
            byte[] png = await Shoot();
            if (_gone) return;
            var bmp = new BitmapImage();
            using (var s = new MemoryStream(png, writable: false).AsRandomAccessStream()) await bmp.SetSourceAsync(s);
            if (_gone) return;
            Bare();
            _box.Children.Add(_cover = new Image { Source = bmp, Stretch = Stretch.Fill, IsHitTestVisible = false });
            _still = png;
            ok = true;
        }
        catch (Exception e) {
            if (_gone) return;
            _log($"wallpaper {_id}: no picture of its page, so it is held but does not sleep ({Kind(e)})");
        }
        then(ok);
    }

    public void Sleep()
    {
        int turn = ++_turn;
        _after(CoverSeen, () => {
            if (turn != _turn || _gone || _view == null) return;
            _view.Visibility = Visibility.Collapsed;        // a page that is seen cannot sleep
            _after(Hidden, async () => {
                if (turn != _turn || _gone || _core == null) return;
                bool ok = false;
                try { ok = await _core.TrySuspendAsync(); } catch (Exception e) { if (!_gone) _log($"wallpaper {_id}: its page is hidden but not asleep ({Kind(e)})"); return; }
                if (!_gone && turn == _turn) _log($"wallpaper {_id}: its page is " + (ok ? "asleep" : "hidden but not asleep"));
            });
        });
    }

    public void Wake()
    {
        _turn++;
        _still = null;
        if (_gone || _view == null) return;
        try { if (_core is { IsSuspended: true } c) c.Resume(); }
        catch (Exception e) { _log($"wallpaper {_id}: its page did not wake up when it was asked ({Kind(e)})"); }   // being seen wakes it too
        _view.Visibility = Visibility.Visible;
        _log($"wallpaper {_id}: its page is awake");
    }

    public void Uncover() => Bare();

    void Bare()
    {
        _still = null;
        if (_cover is not { } i) return;
        _cover = null;
        _box.Children.Remove(i);
        i.Source = null;
    }

    // ---- the end

    void Shut(WebView2 v)
    {
        _box.Children.Remove(v);
        try { v.Close(); } catch (Exception e) { _log($"wallpaper {_id}: its web view did not close cleanly ({Kind(e)})"); }
    }

    void End(WebView2? v)
    {
        if (v != null) { Shut(v); _log($"wallpaper {_id}: its web view is closed"); }
        if (_taken) WebWallEnvironment.Give();
    }

    public void Dispose()
    {
        if (_gone) return;
        _gone = true;
        _turn++;
        _talk.Dispose();
        _nap.Dispose();
        Bare();
        var v = _view;
        // closed while it is being made, the control has nothing to close yet and never looks again: its processes would stay
        if (_making) _box.Children.Remove(v);
        (_view, _core, _env) = (null, null, null);
        foreach (var w in _open) if (w.TryGetTarget(out var s)) try { s.Dispose(); } catch (Exception) { }
        _open.Clear();
        if (!_making) End(v);
    }
}
