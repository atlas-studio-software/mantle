using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Native;
using Mantle.App.Shell.Levitate;
using Mantle.App.Shell.Popups;
using Mantle.App.Shell.Windowing;
using Mantle.App.Surfaces.Launcher;
using Mantle.App.Surfaces.Osd;
using Mantle.Core.Features.Notes;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.QuickNotes;

/// <summary>
/// Round 3b, App half: the quick notes pad (Win+Alt+N, NOTE-001) as ONE pop-over island under the top bar, from the
/// Product Designer's native spec apps-r3/native/NOTES-PAD.md (proto/designs b1854f3). FUNCTION from Electron master 6f5735bb
/// lib/features/notes.js and ui/notes/notes.js, never their look. The store and the pad model are Core's NotesFeature.
/// <list type="bullet">
/// <item>Threading: the pad (NotesFeature.Pad) lives on the HOST thread. This surface never reads it: every edit, tab, delete
/// and Try again is posted there (<see cref="HostPost"/>, the host loop's Post) and comes back as a COPY
/// (<see cref="NotesPadView"/>) on the UI thread. Note text never goes into a command, a log line or a UIA name.</item>
/// <item>Opens on notes.open (Win+Alt+N, the top bar's notes button, notes.new) and closes when notes.state says it is
/// closed (Win+Alt+N again, the button, Esc, a click elsewhere, the switch going off, a rest).</item>
/// <item>A listener only until the first open; the window is then parked (instant next time) and dropped after 10 min
/// closed by the feature (<see cref="Drop"/>, its Host.DropPad), never while text is unsaved.</item>
/// <item>400 x 360, radius 14 (LvPopoverR), the Levitate layers and the float shadow; placed by Core NotesPadPlace under the
/// top bar's notes button (or the work area's top right with no top bar).</item>
/// </list>
/// In --test it follows TestQuiet: never activated; quiet, alpha 0 and click-through.
/// </summary>
[Mantle.App.Shell.Surface("notes", AtStart = true)]
internal sealed partial class NotesSurface : Mantle.App.Shell.ISurface
{
    public const double Radius = 14;
    static readonly Thickness Room = new(44, 12, 44, 88);   // the float shadow's room round the island (Settings', the launcher's)

    // ---- the host road ----

    /// <summary>App.xaml.cs: the host loop's Post. The pad is read and changed only through it.</summary>
    public static Action<Action>? HostPost;

    static volatile NotesSurface? _live;

    /// <summary>NotesFeature's Host.DropPad (host thread): the pad's window goes after 10 min closed; the next open makes it again.</summary>
    public static void Drop()
    {
        var s = _live;
        s?._ctx.Dispatcher.TryEnqueue(() => s.DropWindow("10 min closed"));
    }

    /// Work on the live feature on the host thread; <paramref name="copy"/> = hand its copy back to the UI thread after.
    void OnHost(Action<NotesFeature>? work, bool copy = true)
    {
        var post = HostPost;
        if (post == null) { _ctx.Log.Line("the host road is not set up (App.xaml.cs NotesSurface.HostPost); nothing was asked"); return; }
        var q = _ctx.Dispatcher;
        post(() =>
        {
            var f = NotesFeature.Current;
            if (f == null) return;
            work?.Invoke(f);
            if (!copy) return;
            var v = f.View();
            q.TryEnqueue(() => Apply(v));
        });
    }

    // ---- state ----

    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    IDisposable? _themeSub, _stateSub, _openSub, _newSub;
    Window? _win;
    IntPtr _hwnd, _back;
    Grid _root = null!, _panelGrid = null!;
    Border _panel = null!;
    Image _shadow = null!;
    LevitatePanel? _lev;
    bool _dark, _shown, _activated, _focusText, _dropping;
    int _seq;
    string _shadowKey = "";

    public bool Shown => _shown;

    /// <summary>"1" on a visible --test: this pad takes the keyboard as the live one does, so its keys can be proven (NotesKeysTests).</summary>
    public const string KeysEnv = "MANTLE_TEST_NOTES_KEYS";
    bool TakesKeys => !_ctx.Test || (!Mantle.App.Host.Quiet && Environment.GetEnvironmentVariable(KeysEnv) == "1");
    Mantle.App.Shell.Diagnostics.OpenWatch? _timing;                         // PKG-047: how long an open takes, one log line

    Brush Lv(string key) => IslandsInk.Token(_dark, key, _ctx.Log.Line);

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _themeSub = ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark && _win != null) return;
            _dark = d;
            if (_win != null) ApplyTheme();
        });
        // notes.state is replayed, so the current state arrives at once; it is pushed after every save, open and close
        _stateSub = ctx.On<JsonElement>(NotesFeature.StateEvent, OnState);
        _timing = new(ctx.Dispatcher, ctx.Log.Line, () => _hwnd, ctx.Test);
        _openSub = ctx.On<JsonElement>(NotesFeature.OpenEvent, e => Open("notes.open", e));
        _newSub = ctx.On<JsonElement>(NotesFeature.NewEvent, _ => { _focusText = true; OnHost(null); });
        _live = this;
        ctx.Log.Line("listening for Win+Alt+N and the notes button; no window until the first open");
    }

    void OnState(JsonElement st)
    {
        if (st.ValueKind != JsonValueKind.Object) return;
        bool open = st.TryGetProperty("open", out var o) && o.ValueKind == JsonValueKind.True;
        if (open && !_shown) Open("notes.state", default);   // a replayed state carries no request: no press time, no "via"
        else if (!open && _shown) HideNow("the feature closed it");
        else if (_shown) OnHost(null);   // a save, an outside change: the foot follows
    }

    // ---- the window, made at the first open ----

    void Make()
    {
        Build();                                                           // NotesSurface.Pad.cs
        _win = new Window { Title = NotesPadLook.Title, Content = _root };
        var p = OverlappedPresenter.Create();
        p.IsResizable = false; p.IsMaximizable = false; p.IsMinimizable = false; p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(false, false);
        _win.AppWindow.SetPresenter(p);
        _win.AppWindow.IsShownInSwitchers = false;                         // not in Alt+Tab
        _win.SystemBackdrop = new TransparentBackdrop();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_win);
        int none = Win32.DWMWA_COLOR_NONE; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_BORDER_COLOR, ref none, 4);
        int round = Win32.DWMWCP_DONOTROUND; Win32.DwmSetWindowAttribute(_hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        WindowKinds.Frameless(_hwnd);
        WindowKinds.StripFrame(_hwnd);
        long ex = Win32.GetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE).ToInt64() | Win32.WS_EX_TOOLWINDOW;   // not on the bar's list
        if (!TakesKeys) ex |= Win32.WS_EX_NOACTIVATE;                      // TestQuiet: never activated
        if (Mantle.App.Host.Quiet) ex |= Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(_hwnd, Win32.GWL_EXSTYLE, new IntPtr(ex));
        if (Mantle.App.Host.Quiet) Win32.SetLayeredWindowAttributes(_hwnd, 0, 0, Win32.LWA_ALPHA);
        TransparentBackdrop.MakeSeeThrough(_hwnd);
        _win.Activated += (_, e) =>
        {
            // the keyboard went to another window: unsaved text saves at once, and a click elsewhere closes the pad with
            // no refocus (NotesFeature.Blurred; NOTE-007, NOTE-042). The window really in front decides (FrontWatch): with none
            // there the text still saves and the pad stays. A --test pad is never active.
            if (!_shown || !TakesKeys || _front == null) return;
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                _front.Look();
                if (_wantText) ToText();
            }
            else if (!_front.Deactivated()) OnHost(f => f.Blurred(closes: false), copy: false);
        };
        _win.AppWindow.Closing += (w, a) =>
        {
            // Alt+F4 closes the pad like Esc (saved, pruned, the keyboard back); the window itself is kept (NOTE-008)
            if (!_shown || _dropping || Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            a.Cancel = true;
            _ = _ctx.CallAsync("notes.close", new JsonObject { ["refocus"] = true });
        };
        Window made = _win;
        _win.Closed += (_, _) =>
        {
            // closed by something else than this file: the pad must not go on writing to a window that is gone (NOTE-021)
            if (_dropping || !ReferenceEquals(_win, made)) return;
            bool was = _shown;
            _shown = false;
            Forget();
            _ctx.Log.Line("the pad's window was closed from outside; it is made again on the next open");
            if (was && !Mantle.Core.Lifecycle.UiExitGate.App.Closed) OnHost(f => f.SurfaceBroke("the notes pad's window was closed from outside"), copy: false);
        };
        ApplyTheme();
        _ctx.Log.Line("made the pad's window (" + (!_ctx.Test ? "live" : Mantle.App.Host.Quiet ? "test: never activated, alpha 0, click-through" : TakesKeys ? "test, visible: takes the keyboard" : "test, visible: never activated") + ")");
    }

    // ---- open, place, close ----

    FrontWatch? _front;   // live only, while the pad is up

    void Away() { if (_shown) OnHost(f => f.Blurred(closes: true), copy: false); }

    void Open(string why, JsonElement ask)
    {
        if (_shown) { _focusText = true; OnHost(null); return; }          // opening again re-pushes focus (NOTE-010)
        bool making = _win == null;
        try
        {
            bool obj = ask.ValueKind == JsonValueKind.Object;
            _timing?.Start(obj && ask.TryGetProperty("at", out var at) && at.TryGetInt64(out long ticks) ? ticks : System.Diagnostics.Stopwatch.GetTimestamp(), !making,
                obj && ask.TryGetProperty("via", out var via) && via.ValueKind == JsonValueKind.String ? via.GetString()! : why);
            if (making) { Make(); making = false; }
            IntPtr fg = Win32.GetForegroundWindow();
            _back = fg != _hwnd ? fg : IntPtr.Zero;                        // NOTE-009: the app to give the keyboard back to
            Place();
            if (TakesKeys) (_front ??= new FrontWatch("the pad", _ctx.Log.Line, Away)).Open(_hwnd);
            if (!TakesKeys) _win!.AppWindow.Show(false);                   // TestQuiet: never activated
            else if (!_activated) _win!.Activate();
            else { Win32.ShowWindow(_hwnd, Win32.SW_SHOW); Win32.SetForegroundWindow(_hwnd); }
            _activated = true;
            WindowKinds.StripFrame(_hwnd);
            _shown = true;
            _front?.Asked();
            _timing?.Shown();
            int seq = ++_seq;
            WindowKinds.Raise(_hwnd, _ctx.Dispatcher, "the notes pad", _back);   // over every other window, checked (NOTE-016)
            Keyboard(seq);
            Play(true, null);
            _focusText = true;
            Loading();                                                     // "Opening notes…" if the copy is not back in 300 ms
            OnHost(null);
            _ctx.Log.Line("shown (" + why + ")");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException)
        {
            string w = $"the notes pad's window did not open ({PlatformWords.Why(e)})";
            _ctx.Log.Line(w + ": " + PlatformWords.Kind(e));
            _shown = false;
            _front?.Close();
            _timing?.Failed();
            if (making) DropWindow("it failed while it was made");        // so the next open really makes it again (NOTE-021)
            OnHost(f => f.SurfaceBroke(w), copy: false);                  // NOTE-021: unhealthy, made again on the next open
        }
    }

    /// <summary>80 ms after opening: is the keyboard really here? Windows may refuse a window that asks for it. One more ask,
    /// then a line that says so: a pad that looks open and types into another app must not be silent (NOTE-018). Never in
    /// --test, where the pad must not take the keyboard at all.</summary>
    void Keyboard(int seq)
    {
        if (!TakesKeys) return;
        var t = _ctx.Dispatcher.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(NotesPadLook.KeyboardMs);
        t.IsRepeating = false;
        t.Tick += (_, _) =>
        {
            if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
            if (seq != _seq || !_shown) return;
            if (Win32.GetForegroundWindow() == _hwnd)
            {
                if (_focusText) return;                                    // the notes are not here yet: the text is asked as they come
                // find, a tab or a button may rightly have the keyboard; nothing at all having it is a pad that hears no key
                bool nowhere = _root.XamlRoot is { } x && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(x) is null;
                if (!_wantText && !nowhere) return;
                _ctx.Log.Line("the pad is in front but its text has no keyboard; the text is asked once more");
                ToText();
                return;
            }
            string r = Focus.Raise(_hwnd);
            if (Win32.GetForegroundWindow() == _hwnd) { ToText(); _ctx.Log.Line("the pad took the keyboard on the second ask"); }
            else _ctx.Log.Line("the pad could not take the keyboard (" + r + "); click in it to type");
        };
        t.Start();
    }

    double _scale = 1;

    /// <summary>Core NotesPadPlace on the primary display (the top bar's): under the notes button when the top bar shows one,
    /// else 12 from the work area's top right. The window round the island is the shadow's room.</summary>
    void Place()
    {
        _scale = Math.Max(1, Win32.GetDpiForWindow(_hwnd)) / 96.0;
        double s = _scale;
        var a = DisplayArea.Primary;
        if (a == null || a.OuterBounds.Width <= 0) { _ctx.Log.Line("the primary display reports no size; the pad opens where it was"); return; }
        var display = new PadRect((int)Math.Round(a.OuterBounds.X / s), (int)Math.Round(a.OuterBounds.Y / s), (int)Math.Round(a.OuterBounds.Width / s), (int)Math.Round(a.OuterBounds.Height / s));
        var work = new PadRect((int)Math.Round(a.WorkArea.X / s), (int)Math.Round(a.WorkArea.Y / s), (int)Math.Round(a.WorkArea.Width / s), (int)Math.Round(a.WorkArea.Height / s));
        var anchor = Mantle.App.Surfaces.TopBar.TopBarSurface.NotesAnchor?.Invoke();
        var r = NotesPadPlace.Place(display, work, anchor?.Right, anchor?.Bottom);
        int x = (int)Math.Round((r.X - Room.Left) * s), y = (int)Math.Round((r.Y - Room.Top) * s);
        int w = (int)Math.Round((r.Width + Room.Left + Room.Right) * s), h = (int)Math.Round((r.Height + Room.Top + Room.Bottom) * s);
        Win32.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER);
        Shadow(w, h, s);
        _lev?.Place(display.Width, display.Height, r.X - display.X, r.Y - display.Y, r.Width, r.Height, _dark);
        _ctx.Log.Line(anchor == null ? "placed at the work area's top right (no top bar notes button to sit under)" : "placed under the top bar's notes button");
    }

    /// The float shadow round the island (LevitateShadow.Float), one bitmap per window size and scale, made off the UI thread.
    void Shadow(int wp, int hp, double s)
    {
        if (wp <= 0 || hp <= 0) return;
        string key = FormattableString.Invariant($"{wp}x{hp}@{s}");
        if (key == _shadowKey) return;
        _shadowKey = key;
        var boxes = new[] { new CssShadow.Box(Room.Left, Room.Top, NotesPadPlace.PadW, NotesPadPlace.PadH, Radius) };
        var dq = DispatcherQueue.GetForCurrentThread();
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            var px = new byte[Math.Max(1, wp) * Math.Max(1, hp) * 4];
            CssShadow.Into(px, wp, hp, s, boxes, LevitateShadow.Float);
            dq?.PostUi("the notes shadow", () =>
            {
                if (key != _shadowKey) return;
                _shadow.Source = CssShadow.FromPixels(px, wp, hp);
                _shadow.Width = wp / s; _shadow.Height = hp / s;
            });
        });
    }

    /// Drops in from the bar (origin top centre) or rises back up; reduced motion: a 120 ms fade only.
    void Play(bool inward, Action? done)
    {
        var tracks = LevitateMotion.Reduced()
            ? (inward ? NotesPadLook.ReducedIn : NotesPadLook.ReducedOut)
            : (inward ? NotesPadLook.DropIn : NotesPadLook.RiseOut);
        LevitateMotion.Play(_panel, tracks, done, 0.5, 0);
    }

    /// surface.show notes: through the feature, so it stays the one that knows the pad is open (Win+Alt+N then closes it).
    public void Show(string why) => _ = _ctx.CallAsync("notes.open", new JsonObject { ["via"] = why });

    /// surface.hide notes: through the feature too (it saves and prunes on close).
    public void Hide(string why) => _ = _ctx.CallAsync("notes.close", new JsonObject { ["refocus"] = false });

    /// <summary>The pad goes (the feature has closed it): it rises out, then the window hides. If the pad still has the
    /// keyboard, it goes back to the app it came from (the top bar's focused app, else the window in front at open); a click
    /// elsewhere has already moved it, so nothing is taken back then.</summary>
    void HideNow(string why)
    {
        if (!_shown) return;
        _shown = _wantText = false;
        _front?.Close();                                                   // before the keyboard goes back
        _timing?.Gone();
        int seq = ++_seq;
        KeepSpot();                                                        // NOTE-034: opened again, you are where you were
        if (_lost != null) SendText();                                     // one more try for text that did not reach the notes
        StopTimers();
        CloseFind(focusText: false);
        _ctx.Log.Line("hidden (" + why + ")");
        bool ours = Win32.GetForegroundWindow() == _hwnd;
        Play(false, () =>
        {
            if (seq != _seq || _shown) return;                             // opened again meanwhile
            _win?.AppWindow.Hide();
            _lev?.Down();
        });
        IntPtr to = Hwnd(_view?.Refocus) is { } t && Win32.IsWindow(t) ? t : _back;
        if (ours && to != IntPtr.Zero && TakesKeys) Win32.SetForegroundWindow(to);
        _back = IntPtr.Zero;
    }

    /// The top bar's "app" is the focused window's handle as text (decimal or 0x hex); "0" or anything else is none.
    static IntPtr? Hwnd(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        long v;
        bool ok = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out v)
            : long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out v);
        return ok && v != 0 ? new IntPtr(v) : null;
    }

    /// <summary>The feature's 10 min idle drop: the window goes (it is closed, its text is saved: the feature checked), the
    /// listener stays. A pad shown again meanwhile keeps its window.</summary>
    void DropWindow(string why)
    {
        if (_shown || _win == null) return;
        _dropping = true;
        try { WindowFrame.Close(_win); }
        finally { _dropping = false; }
        Forget();
        _ctx.Log.Line("dropped the pad's window (" + why + "); it is made again on the next open");
    }

    void Forget()
    {
        StopTimers();
        _front?.Close();
        _lev?.Release(); _lev = null;
        _win = null; _hwnd = IntPtr.Zero; _activated = false; _shadowKey = ""; _view = null; _lost = null; _deleting = false; _focusTab = null; _wantText = false;
    }

    public void Destroy(string why)
    {
        _dropping = true;
        if (ReferenceEquals(_live, this)) _live = null;
        _shown = false;
        _front?.Close();
        StopTimers();
        _themeSub?.Dispose(); _stateSub?.Dispose(); _openSub?.Dispose(); _newSub?.Dispose();
        WindowFrame.Close(_win);
        _lev?.Release();
        _win = null;
        _ctx?.Log.Line("destroyed (" + why + ")");
    }

    // ---- theme: every ink and fill is the theme dictionary's LvBar* (no literal colours) ----

    void ApplyTheme()
    {
        _root.RequestedTheme = _dark ? ElementTheme.Dark : ElementTheme.Light;
        _lev?.Theme(_dark);
        PadTheme();                                                        // NotesSurface.Pad.cs
        if (_shown && _view != null) Apply(_view);
    }
}

/// A note's tab: a Button that UI Automation sees as a tab item (Electron: role=tab).
internal sealed partial class NoteTab : Button
{
    /// This tab's note is the open one.
    public bool Open;
    /// Open this tab's note (what a click does).
    public Action? Pick;
    protected override AutomationPeer OnCreateAutomationPeer() => new NoteTabPeer(this);
}

internal sealed partial class NoteTabPeer : ButtonAutomationPeer, ISelectionItemProvider
{
    readonly NoteTab _tab;
    public NoteTabPeer(NoteTab owner) : base(owner) => _tab = owner;
    protected override object GetPatternCore(PatternInterface p) => p == PatternInterface.SelectionItem ? this : base.GetPatternCore(p);
    public bool IsSelected => _tab.Open;
    public IRawElementProviderSimple? SelectionContainer => null;
    public void Select() => _tab.Pick?.Invoke();
    public void AddToSelection() => Select();
    public void RemoveFromSelection() { }                                  // one note is always open
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TabItem;
    protected override string GetClassNameCore() => "NoteTab";
}
