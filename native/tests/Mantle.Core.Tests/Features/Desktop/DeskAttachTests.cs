using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Desktop;
using Xunit;

// The sidecar's own sidecar/Desktop.cs (where the desktop layer goes and how its place is kept) is compiled into this
// project over the made-up window tree below, so its decisions are tested with no window made and no desktop touched.
// The names (Win32, Program, Json) are the ones that file asks for.
namespace Mantle
{
    /// A made-up desktop: windows with a class, a parent, a style and a z-order (first child = topmost).
    static class Win32
    {
        public const int GWL_STYLE = -16, WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000;
        public const uint GA_PARENT = 1, MONITOR_DEFAULTTOPRIMARY = 1;
        public const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;
        public static readonly IntPtr HWND_BOTTOM = new(1);

        public struct RECT { public int left, top, right, bottom; }
        public struct POINT { public int x, y; }
        public struct MONITORINFO { public uint cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        public sealed class W { public long Id, Parent, Style; public string Class = ""; public bool Visible = true; public int Pid = -1; public RECT Rect; public readonly List<long> Kids = new(); }

        public const long Root = 10;
        static readonly Dictionary<long, W> s_all = new();
        static long s_next;
        public static int Moves;                     // SetWindowPos calls that change the order
        public static bool RefuseParent;             // SetParent does nothing, as when Windows refuses it
        public static Action? OnSpawn;               // what the desktop does when asked for its WorkerW
        public static readonly List<string> Said = new();

        public static void Clear()
        {
            s_all.Clear(); s_next = 100; Moves = 0; RefuseParent = false; OnSpawn = null; Said.Clear();
            s_all[Root] = new W { Id = Root, Class = "#32769" };
        }
        public static long Add(string cls, long parent = Root, bool visible = true, long style = WS_VISIBLE)
        {
            long id = ++s_next;
            s_all[id] = new W { Id = id, Class = cls, Parent = parent, Visible = visible, Style = style };
            s_all[parent].Kids.Add(id);   // under everything already there
            return id;
        }
        public static W Of(long id) => s_all[id];
        public static void Kill(long id) { foreach (var k in s_all[id].Kids.ToArray()) Kill(k); s_all[s_all[id].Parent].Kids.Remove(id); s_all.Remove(id); }
        public static void ToTop(long id) { var k = s_all[s_all[id].Parent].Kids; k.Remove(id); k.Insert(0, id); }
        public static void Put(long id, long under) { var k = s_all[s_all[id].Parent].Kids; k.Remove(id); k.Insert(k.IndexOf(under) + 1, id); }
        public static string Order(long parent) => string.Join(" ", s_all[parent].Kids.Select(k => s_all[k].Class));

        static W? Get(IntPtr h) => s_all.TryGetValue(h.ToInt64(), out var w) ? w : null;
        public static bool IsWindow(IntPtr h) => Get(h) != null;
        public static bool IsWindowVisible(IntPtr h) => Get(h)?.Visible == true;
        public static string GetClassName(IntPtr h) => Get(h)?.Class ?? "";
        public static IntPtr GetDesktopWindow() => new(Root);
        public static IntPtr GetAncestor(IntPtr h, uint flags) => new(Get(h)?.Parent ?? 0);
        public static IntPtr GetParent(IntPtr h) => Get(h) is { } w && w.Parent != Root ? new(w.Parent) : IntPtr.Zero;
        public static bool IsChild(IntPtr parent, IntPtr child) { for (var w = Get(child); w != null && w.Parent != 0; w = Get(new(w.Parent))) if (w.Parent == parent.ToInt64()) return true; return false; }
        public static IntPtr FindWindowW(string cls, string? title) => FindWindowExW(new(Root), IntPtr.Zero, cls, title);
        public static IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string? title) => new(Get(parent)?.Kids.FirstOrDefault(k => s_all[k].Class == cls) ?? 0);
        public static bool EnumWindows(EnumWindowsProc cb, IntPtr lp) { foreach (var k in s_all[Root].Kids.ToArray()) if (!cb(new(k), lp)) return false; return true; }
        public static IntPtr GetWindow(IntPtr h, uint cmd)
        {
            if (cmd != 3 || Get(h) is not { } w) return IntPtr.Zero;   // GW_HWNDPREV only
            var k = s_all[w.Parent].Kids; int i = k.IndexOf(w.Id);
            return i > 0 ? new(k[i - 1]) : IntPtr.Zero;
        }
        public static int GetWindowThreadProcessId(IntPtr h, out int pid) { pid = Get(h)?.Pid ?? 0; return 1; }
        public static IntPtr SendMessageTimeoutW(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr res) { res = IntPtr.Zero; if (msg == 0x052C) { var f = OnSpawn; OnSpawn = null; f?.Invoke(); } return new(1); }
        public static IntPtr SetParent(IntPtr child, IntPtr parent)
        {
            var w = Get(child)!; long was = w.Parent;
            if (RefuseParent) return IntPtr.Zero;
            long to = parent == IntPtr.Zero ? Root : parent.ToInt64();
            s_all[was].Kids.Remove(w.Id); w.Parent = to; s_all[to].Kids.Insert(0, w.Id);   // Windows puts it on top
            return new(was);
        }
        public static IntPtr GetWindowLongPtr(IntPtr h, int i) => new(Get(h)?.Style ?? 0);
        public static IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v) { var w = Get(h)!; var was = new IntPtr(w.Style); w.Style = v.ToInt64(); return was; }
        public static bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags)
        {
            var w = Get(h)!;
            if ((flags & SWP_NOZORDER) == 0) {
                Moves++;
                if (after == HWND_BOTTOM) { var k = s_all[w.Parent].Kids; k.Remove(w.Id); k.Add(w.Id); }
                else Put(w.Id, after.ToInt64());
            }
            if ((flags & SWP_NOSIZE) == 0) w.Rect = new RECT { left = x, top = y, right = x + cx, bottom = y + cy };
            return true;
        }
        public static bool GetWindowRect(IntPtr h, out RECT r) { r = Get(h)?.Rect ?? default; return true; }
        public static IntPtr MonitorFromPoint(POINT p, uint flags) => new(1);
        public static bool GetMonitorInfoW(IntPtr m, ref MONITORINFO mi) { mi.rcMonitor = new RECT { right = 1920, bottom = 1080 }; return true; }
    }

    static class Program { public static void EmitLog(string level, string msg) => Win32.Said.Add(level + ": " + msg); }
}

// The sidecar's Json, where only its own files look (Desktop.cs has "using System.Collections"): in Mantle it would hide the
// task manager kit's Json from every test under Mantle.Core.Tests
namespace System.Collections
{
    static class Json { public static IDictionary Obj(params object?[] kv) { var d = new Hashtable(); for (int i = 0; i + 1 < kv.Length; i += 2) d[kv[i]!] = kv[i + 1]; return d; } }
}

namespace Mantle.Core.Tests.Features.Desktop
{
    /// Where the desktop layer goes and how its place is kept (DESK-002, 003, 007, 008), over a made-up window tree.
    public class DeskAttachTests
    {
        const long LayerStyle = 0x16CF0000;   // an ordinary window's style, no WS_CHILD
        readonly long _app, _progman, _layer;

        public DeskAttachTests()
        {
            Win32.Clear();
            _app = Win32.Add("AppWindow");
            _layer = Win32.Add("Layer", style: LayerStyle);
            _progman = Win32.Add("Progman");
        }

        static string? Attach(long h, out string mode) => Mantle.Desktop.Attach(new IntPtr(h), out mode);
        static string? Recheck(long h, out bool moved, out string covering) => Mantle.Desktop.Recheck(new IntPtr(h), out moved, out covering);

        /// Today's Windows 11: the icons, a wallpaper player and the WorkerW are all children of Progman.
        (long Icons, long Player, long Worker) Front()
        {
            long icons = Win32.Add("SHELLDLL_DefView", _progman), player = Win32.Add("Player", _progman), worker = 0;
            Win32.OnSpawn = () => worker = Win32.Add("WorkerW", _progman);
            Assert.Null(Attach(_layer, out var mode));
            Assert.Equal("progman-front", mode);
            Assert.NotEqual(0, worker);   // Progman was asked for it first
            return (icons, player, worker);
        }

        [Fact]
        public void On_Windows_11_the_layer_goes_straight_under_the_icons_and_over_a_playing_wallpaper()
        {
            Front();
            Assert.Equal("SHELLDLL_DefView Layer Player WorkerW", Win32.Order(_progman));
            Assert.Equal("AppWindow Progman", Win32.Order(Win32.Root));   // no app window is under it or moved
            Assert.Equal(LayerStyle | Win32.WS_CHILD | Win32.WS_VISIBLE, Win32.Of(_layer).Style);
            Assert.Empty(Win32.Said);
            Assert.Contains("behind the icons and in front of the wallpaper", DesktopLayer.Attached("progman-front"));
        }

        [Fact]
        public void Older_desktops_are_found_in_order_and_the_mode_says_which()
        {
            // the icons live in their own top-level window and the picture's window is the one after it
            long host = Win32.Add("WorkerW"); Win32.Add("SHELLDLL_DefView", host);
            long sibling = Win32.Add("WorkerW"); Win32.Add("Player", sibling);
            Assert.Null(Attach(_layer, out var mode));
            Assert.Equal("workerw-sibling", mode);
            Assert.Equal("Player Layer", Win32.Order(sibling));   // the bottom of what it joined

            // the picture's window is inside Progman and no icons are found
            Win32.Clear();
            long progman = Win32.Add("Progman"), layer = Win32.Add("Layer", style: LayerStyle), worker = Win32.Add("WorkerW", progman);
            Assert.Null(Attach(layer, out mode));
            Assert.Equal("workerw-child", mode);
            Assert.Equal("Layer", Win32.Order(worker));

            // nothing but Progman: the last resort, still behind every app, and said
            Win32.Clear();
            progman = Win32.Add("Progman"); layer = Win32.Add("Layer", style: LayerStyle);
            Assert.Null(Attach(layer, out mode));
            Assert.Equal("progman", mode);
            Assert.Equal("Layer", Win32.Order(progman));
            Assert.Equal("the desktop layer is under the wallpaper (progman)", DesktopLayer.Attached(mode));
        }

        [Fact]
        public void An_attach_that_did_not_take_is_a_failure_with_its_reason_never_a_quiet_yes()
        {
            Win32.Add("SHELLDLL_DefView", _progman);
            Win32.RefuseParent = true;
            Assert.Contains("still top-level", Attach(_layer, out _));
            Assert.Equal(LayerStyle, Win32.Of(_layer).Style);   // left as it was found
            Assert.Equal(0, Win32.Moves);

            Win32.RefuseParent = false;
            Win32.Kill(_progman);
            Assert.Contains("the desktop is not running", Attach(_layer, out _));
            Assert.Contains("no longer exists", Attach(999999, out _));
            Assert.Equal("no hwnd given", Attach(0, out _));
        }

        [Fact]
        public void The_recheck_puts_the_layer_back_only_when_something_seen_got_in_front_and_names_it()
        {
            var (icons, player, _) = Front();
            int moves = Win32.Moves;
            Assert.Null(Recheck(_layer, out var moved, out var covering));
            Assert.False(moved); Assert.Null(covering);

            // hidden windows in between cover nothing
            long hidden = Win32.Add("Hidden", _progman, visible: false); Win32.Put(hidden, icons);
            Assert.Null(Recheck(_layer, out moved, out covering));
            Assert.False(moved); Assert.Null(covering);
            Assert.Equal(moves, Win32.Moves);   // a check with nothing wrong moves nothing

            // the wallpaper's player starts again and lands over the layer
            Win32.Put(player, icons);
            Assert.Null(Recheck(_layer, out moved, out covering));
            Assert.True(moved);
            Assert.StartsWith("Player (", covering);
            Assert.StartsWith("SHELLDLL_DefView Layer ", Win32.Order(_progman));
            Assert.Equal(moves + 1, Win32.Moves);
            Assert.Null(Recheck(_layer, out moved, out _));
            Assert.False(moved);
        }

        [Fact]
        public void After_Explorer_restarts_the_recheck_joins_the_new_desktop_or_says_why_not()
        {
            Front();
            // the old desktop dies; the layer survives with no desktop
            Win32.SetParent(new IntPtr(_layer), IntPtr.Zero);
            Win32.Kill(_progman);
            Assert.Contains("the desktop is not running", Recheck(_layer, out var moved, out _));
            Assert.False(moved);

            long fresh = Win32.Add("Progman"); Win32.Add("SHELLDLL_DefView", fresh);
            Assert.Null(Recheck(_layer, out moved, out var covering));
            Assert.True(moved);
            Assert.Equal("explorer restarted, so the layer rejoined the new desktop (progman-front)", covering);
            Assert.Equal("SHELLDLL_DefView Layer", Win32.Order(fresh));

            Win32.Kill(Win32.FindWindowExW(new IntPtr(fresh), IntPtr.Zero, "SHELLDLL_DefView", null).ToInt64());
            Assert.Contains("no icon layer to sit under", Recheck(_layer, out moved, out _));
            Assert.False(moved);
        }

        [Fact]
        public void Taking_the_layer_off_gives_back_the_exact_style_it_came_with()
        {
            Front();
            Assert.Null(Mantle.Desktop.Detach(new IntPtr(_layer)));
            Assert.Equal(LayerStyle, Win32.Of(_layer).Style);
            Assert.Equal(Win32.Root, Win32.Of(_layer).Parent);
        }

        [Fact]
        public void A_move_back_is_one_log_line_with_the_window_kind_and_no_program_name()
        {
            Assert.Equal("a window of the kind Player had got in front of the desktop layer, so the layer was put back under the icons",
                DesktopLayer.RecheckMoved("Player (somebodys-program)"));
            Assert.Equal("explorer restarted, so the layer rejoined the new desktop (progman-front)",
                DesktopLayer.RecheckMoved("explorer restarted, so the layer rejoined the new desktop (progman-front)"));
            Assert.Equal("the desktop layer was put back under the icons, and what had got in front was not reported", DesktopLayer.RecheckMoved(null));
        }
    }
}
