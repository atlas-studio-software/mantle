using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using FlaUI.Core.Input;
using Mantle.UiTests.Files;
using Mantle.UiTests.Screenshot;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>What really happens at a window's edges on each of the roads behind MANTLE_EDGE_PROBE. Not to stay.</summary>
[TestClass]
public class EdgeProbeTests
{
    [StructLayout(LayoutKind.Sequential)] struct CursorInfo { public int size, flags; public IntPtr cursor; public int x, y; }
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo i);
    [DllImport("user32.dll", EntryPoint = "LoadCursorW")] static extern IntPtr LoadCursor(IntPtr inst, IntPtr id);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int c, uint flags);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] static extern IntPtr Ask(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr said);

    static string Cursor()
    {
        var i = new CursorInfo { size = Marshal.SizeOf<CursorInfo>() };
        GetCursorInfo(ref i);
        foreach (var (id, n) in new[] { (32512, "arrow"), (32642, "NWSE"), (32643, "NESW"), (32644, "WE"), (32645, "NS"), (32513, "ibeam") })
            if (i.cursor == LoadCursor(IntPtr.Zero, id)) return n;
        return "0x" + i.cursor.ToInt64().ToString("X");
    }

    static string Under(Point p)
    {
        IntPtr h = WindowFromPoint(p);
        var s = new StringBuilder(128); GetClassName(h, s, 128);
        uint t = GetWindowThreadProcessId(h, out uint pid);
        bool ok = Ask(h, 0x84, IntPtr.Zero, new IntPtr((p.Y << 16) | (p.X & 0xFFFF)), 2, 1000, out var said) != IntPtr.Zero;
        return $"{s} 0x{h.ToInt64():X} thread {t} pid {pid} hit {(ok ? said.ToInt64().ToString() : "no answer")}";
    }

    static void Road(string road)
    {
        var bad = new List<string>();
        Environment.SetEnvironmentVariable("MANTLE_EDGE_PROBE", road);
        try
        {
            using var r = new FilesRun("probe-" + road.ToLowerInvariant());
            IntPtr h = r.Hwnd;
            Rectangle At() => ShotApp.RectOf(h);
            void Put() { SetWindowPos(h, IntPtr.Zero, 160, 110, 720, 500, 0x0014); Thread.Sleep(600); }
            Thread.Sleep(1500);
            Put();
            Console.WriteLine($"road {road}: app pid {r.App.Proc.Id}, window 0x{h.ToInt64():X} {At()}");
            var a = At();
            int mx = a.X + a.Width / 2, my = a.Y + a.Height / 2, R = a.Right - 1, B = a.Bottom - 1;
            foreach (var (name, p, want) in new[] {
                ("left", new Point(a.X + 2, my), "WE"), ("right", new Point(R - 2, my), "WE"), ("top", new Point(mx, a.Y + 2), "NS"), ("bottom", new Point(mx, B - 2), "NS"),
                ("top left", new Point(a.X + 2, a.Y + 2), "NWSE"), ("top right", new Point(R - 2, a.Y + 2), "NESW"), ("bottom left", new Point(a.X + 2, B - 2), "NESW"), ("bottom right", new Point(R - 2, B - 2), "NWSE"),
                ("bottom right along", new Point(R - 11, B - 2), "NWSE"), ("bottom right up", new Point(R - 2, B - 11), "NWSE"), ("top left 3", new Point(a.X + 3, a.Y + 3), "NWSE"),
                ("inside", new Point(mx, my), "arrow"), ("8 in from the left", new Point(a.X + 8, my), "arrow"), ("title", new Point(a.Right - 180, a.Y + 14), "arrow") })
            {
                FilesRun.MoveTo(p); Thread.Sleep(250);
                string c = Cursor();
                Console.WriteLine($"road {road}: at {name} {p}: cursor {c}, under it {Under(p)}");
                if (c != want) bad.Add($"{name}: {c}, not {want}");
            }
            foreach (var (name, p, dx, dy, want) in new[] {
                ("right", new Point(R - 2, my), 60, 20, Rectangle.FromLTRB(a.Left, a.Top, a.Right + 60, a.Bottom)),
                ("bottom", new Point(mx, B - 2), 20, 50, Rectangle.FromLTRB(a.Left, a.Top, a.Right, a.Bottom + 50)),
                ("left", new Point(a.X + 2, my), 50, 20, Rectangle.FromLTRB(a.Left + 50, a.Top, a.Right, a.Bottom)),
                ("top", new Point(mx, a.Y + 2), 20, 40, Rectangle.FromLTRB(a.Left, a.Top + 40, a.Right, a.Bottom)),
                ("top left", new Point(a.X + 3, a.Y + 3), 40, 30, Rectangle.FromLTRB(a.Left + 40, a.Top + 30, a.Right, a.Bottom)),
                ("top right", new Point(R - 3, a.Y + 3), 40, 30, Rectangle.FromLTRB(a.Left, a.Top + 30, a.Right + 40, a.Bottom)),
                ("bottom left", new Point(a.X + 3, B - 3), 40, 30, Rectangle.FromLTRB(a.Left + 40, a.Top, a.Right, a.Bottom + 30)),
                ("bottom right", new Point(R - 3, B - 3), 40, 30, Rectangle.FromLTRB(a.Left, a.Top, a.Right + 40, a.Bottom + 30)),
                ("bottom right, far in", new Point(R - 3, B - 3), -600, -420, new Rectangle(a.X, a.Y, 560, 380)) })
            {
                Put();
                FilesRun.MoveTo(p); Thread.Sleep(200);
                string during;
                Mouse.Down(MouseButton.Left);
                try { FilesRun.MoveTo(new Point(p.X + dx, p.Y + dy), 14); Thread.Sleep(150); during = $"{At()} cursor {Cursor()}"; } finally { Mouse.Up(MouseButton.Left); }
                Thread.Sleep(300);
                var got = At();
                bool ok = Math.Abs(got.Left - want.Left) <= 2 && Math.Abs(got.Top - want.Top) <= 2 && Math.Abs(got.Right - want.Right) <= 2 && Math.Abs(got.Bottom - want.Bottom) <= 2;
                Console.WriteLine($"road {road}: drag {name}: during {during}; after {got}, wanted {want}: {(ok ? "right" : "WRONG")}");
                if (!ok) bad.Add($"drag {name}: {got}");
            }
            // after all that the title still drags and the first click on Close still counts
            Put();
            FilesRun.MoveTo(new Point(a.Right - 180, a.Y + 14)); Mouse.Down(MouseButton.Left);
            try { FilesRun.MoveTo(new Point(a.Right - 140, a.Y + 44), 14); Thread.Sleep(100); } finally { Mouse.Up(MouseButton.Left); }
            Thread.Sleep(300);
            Console.WriteLine($"road {road}: the title dragged: {At()}");
            if (At().X != a.X + 40) bad.Add("the title: " + At());
            var c2 = r.El("files-close").BoundingRectangle;
            Mouse.Click(new Point(c2.X + c2.Width / 2, c2.Y + c2.Height / 2));
            bool closed = Host.Until(() => !Win32.IsWindowVisible(h), 4000);
            Console.WriteLine($"road {road}: close by one click: {closed}");
            if (!closed) bad.Add("close");
            foreach (var line in r.AppLog().Split('\n').Where(x => x.Contains("edge probe")).Take(260)) Console.WriteLine(line.TrimEnd());
        }
        finally { Environment.SetEnvironmentVariable("MANTLE_EDGE_PROBE", null); Host.CopyAppLogs(); }
        Assert.AreEqual(0, bad.Count, $"road {road}: " + string.Join("; ", bad));
    }

    [TestMethod] public void Road_A_regions() => Road("A");
    [TestMethod] public void Road_B_strips_and_a_posted_press() => Road("B");
    [TestMethod] public void Road_B2_strips_and_size_command() => Road("B2");
    [TestMethod] public void Road_C_strips_and_own_sizing() => Road("C");
}
