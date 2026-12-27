using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Screenshot;

/// <summary>
/// A --test app with the capture overlay, driven as a person drives it: the chord (a second start's --test-chord), the real
/// mouse and the real keyboard. In --test the sidecar's grab is synthetic: every pixel's colour is a function of its place on
/// the virtual screen (sidecar/Screenshot.cs FillSynthetic), so what the overlay shows and what is saved can be checked
/// exactly, pixel for pixel, and nothing of a real screen is ever read. Copies are dry runs, so with autoSave on the PNG in
/// <see cref="Out"/> stands for the picture.
/// </summary>
internal sealed class ShotApp : IDisposable
{
    public const string Title = "Mantle Screenshot";
    public BarApp App { get; }
    /// Where this app's shots are saved (inside %TEMP%).
    public string Out { get; }
    readonly string _ud;
    int _open;

    public ShotApp(string profile, string theme = "dark", IDictionary<string, string>? env = null, bool save = true, string? off = null)
    {
        _ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile);
        Out = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile + "-shots");
        if (Directory.Exists(Out)) Directory.Delete(Out, true);
        Directory.CreateDirectory(Out);
        Directory.CreateDirectory(Path.Combine(_ud, "features"));
        File.WriteAllText(Path.Combine(_ud, "features", "screenshot.json"), "{\"autoSave\":" + (save ? "true" : "false") + "}");
        File.WriteAllText(Path.Combine(_ud, "features.json"), off == null ? "{}" : "{\"" + off + "\":false}");     // the features' own on/off switches
        var e = new Dictionary<string, string> { ["MANTLE_SHOT_TEST_DIR"] = Out };
        if (env != null) foreach (var kv in env) e[kv.Key] = kv.Value;
        Mouse.Position = new Point(5, 700);
        App = BarApp.Launch(profile, theme, env: e);
    }

    public string Log
    {
        get
        {
            try { using var fs = new FileStream(Path.Combine(_ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); }
            catch (IOException) { return ""; }
        }
    }

    public Rectangle Screen { get { var r = Win32.MonitorRect(App.Hwnd); return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom); } }

    /// The overlay window when a person can see it: visible and not cloaked (a parked one is hidden or cloaked).
    public IntPtr Shown()
    {
        foreach (var h in Win32.WindowsOf(App.Proc.Id, Title)) if (!Cloaked(h)) return h;
        return IntPtr.Zero;
    }

    /// A second start of the same profile that fires a chord in the running app.
    public void Chord(string chord = "Win+Shift+S")
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={App.Profile}", $"--user-data={_ud}", "--test-chord=" + chord }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Process.Start(psi)!;
        Assert.IsTrue(p.WaitForExit(20000), "the second start did not exit in 20 s");
    }

    /// The chord, then the overlay on the screen and proven in front by the feature's own check.
    public AutomationElement Open(string chord = "Win+Shift+S")
    {
        _open++;
        // the runner's own taskbar slides up over the overlay while it holds the foreground, which a --test overlay never takes
        Win32.TaskbarAutoHide(true);
        Chord(chord);
        var h = Host.Until(() => Shown() is var x && x != IntPtr.Zero ? (object)x : null, 15000);
        if (h == null) Assert.Fail($"no capture overlay in 15 s after {chord}; the log's end:\n{Tail()}");
        Assert.IsTrue(Host.Until(() => InFront().Count >= _open, 5000), $"the overlay was never proven in front; the log's end:\n{Tail()}");
        return Host.Uia.FromHandle((IntPtr)h!);
    }

    /// Chord-to-overlay ms of every capture so far (the feature's timing line).
    public List<int> InFront() => Regex.Matches(Log, @"in front (\d+) ms after the chord").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();

    public string Tail(int n = 1800) { var l = Log; return l.Length > n ? l[^n..] : l; }

    public void Says(string needle, string why, int ms = 4000) => Host.LogContains(() => Log, needle, why, ms);

    public void Gone(string why, int ms = 3000) => Assert.IsTrue(Host.Until(() => Shown() == IntPtr.Zero, ms), $"{why}: the overlay is still up after {ms} ms; the log's end:\n{Tail()}");

    /// The keyboard and the pointer to the overlay the way a person gives it: a click, which in the Area mode takes nothing.
    public void ClickAway(int x, int y) { MoveTo(new Point(x, y)); Mouse.Click(new Point(x, y)); Thread.Sleep(120); }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] static extern IntPtr Ask(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr res);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint affinity);

    /// What this window says a place of the screen is (WM_NCHITTEST): 1 = its content, 10-17 = an edge or corner to resize by.
    public static long HitTest(IntPtr h, int x, int y)
    {
        Assert.AreNotEqual(IntPtr.Zero, Ask(h, 0x0084, IntPtr.Zero, new IntPtr(unchecked((int)(((uint)(ushort)y << 16) | (ushort)x))), 2, 2000, out var r), "the window answered the hit test");
        return r.ToInt64();
    }

    /// 0: anyone may take a picture of this window.
    public static uint Protection(IntPtr h) { Assert.IsTrue(GetWindowDisplayAffinity(h, out uint a), "Windows named the window's capture protection"); return a; }

    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);

    /// A REAL pointer move (SendInput, absolute) in steps. WinUI hears a move, a hover or a drag only from real input: a
    /// SetCursorPos jump (FlaUI's Mouse.Position) reaches the window as no pointer event at all.
    public static void MoveTo(Point p, int steps = 8)
    {
        var from = Mouse.Position;
        int sw = FrameProbe.ScreenW, sh = FrameProbe.ScreenH;
        static int Abs(int v, int size) => (int)(((long)v * 65536 + size - 1) / size);     // the smallest value Windows turns back into v
        for (int i = 1; i <= steps; i++)
        {
            int x = from.X + (p.X - from.X) * i / steps, y = from.Y + (p.Y - from.Y) * i / steps;
            Assert.AreEqual(1u, SendInput(1, [new INPUT { mi = new MOUSEINPUT { dx = Abs(x, sw), dy = Abs(y, sh), dwFlags = 0x0001 | 0x8000 } }], Marshal.SizeOf<INPUT>()), "Windows took the pointer move");
            Thread.Sleep(12);
        }
        Assert.IsTrue(Host.Until(() => Mouse.Position == p, 1000), $"the pointer is at {Mouse.Position}, not at {p}");
    }

    public static AutomationElement El(AutomationElement w, string id) =>
        Host.Until(() => w.FindFirstDescendant(cf => cf.ByAutomationId(id)), 3000) ?? throw new AssertFailedException($"no {id} in the overlay");

    /// The one new PNG, once it is written.
    public string Saved(int count = 1)
    {
        var f = Host.Until(() => Directory.GetFiles(Out, "*.png") is var l && l.Length >= count ? l.OrderBy(File.GetCreationTimeUtc).Last() : null, 8000);
        if (f == null) Assert.Fail($"no saved picture number {count} in 8 s; the log's end:\n{Tail()}");
        return f!;
    }

    /// The synthetic frame's colour at a place on the virtual screen.
    public static (byte B, byte G, byte R) Pattern(int x, int y) =>
        ((byte)(x & 255), (byte)(y & 255), (byte)((((x >> 8) & 15) << 4) | ((y >> 8) & 15)));

    /// The saved PNG is exactly this rect of the frozen frame: its size, and every pixel of it.
    public static void SameAsFrame(string png, Rectangle r)
    {
        using var bmp = new Bitmap(png);
        Assert.AreEqual(r.Size, bmp.Size, "the picture's size");
        var d = bmp.LockBits(new Rectangle(Point.Empty, bmp.Size), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[r.Width * 4];
            for (int y = 0; y < r.Height; y++)
            {
                Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, row.Length);
                for (int x = 0; x < r.Width; x++)
                {
                    var p = Pattern(r.X + x, r.Y + y);
                    if (row[4 * x] != p.B || row[4 * x + 1] != p.G || row[4 * x + 2] != p.R || row[4 * x + 3] != 255)
                        Assert.Fail($"pixel {x},{y} of the picture is B{row[4 * x]} G{row[4 * x + 1]} R{row[4 * x + 2]} A{row[4 * x + 3]}, not B{p.B} G{p.G} R{p.R} (screen {r.X + x},{r.Y + y})");
                }
            }
        }
        finally { bmp.UnlockBits(d); }
    }

    /// On the screen now: how many of the rect's pixels differ from the frozen frame by more than tol in any channel.
    /// dim: under the overlay's dim (#0B0E1A at .42).
    public static int Off(Rectangle r, bool dim, int tol)
    {
        var px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        int off = 0;
        for (int y = 0; y < r.Height; y++)
            for (int x = 0; x < r.Width; x++)
            {
                var (b, g, rr) = Pattern(r.X + x, r.Y + y);
                int o = (y * r.Width + x) * 4;
                if (Math.Abs(px[o] - Dim(b, 0x1A)) > tol || Math.Abs(px[o + 1] - Dim(g, 0x0E)) > tol || Math.Abs(px[o + 2] - Dim(rr, 0x0B)) > tol) off++;
            }
        return off;
        double Dim(byte c, int ink) => dim ? c * .58 + ink * .42 : c;
    }

    /// The colour on the screen at one pixel.
    public static (byte B, byte G, byte R) Px(int x, int y) { var p = Win32.Grab(x, y, 1, 1); return (p[0], p[1], p[2]); }

    /// A straight line of the ring: every pixel of the rect has one colour. Which one? The white lines let a little of the
    /// picture through, so there <paramref name="tol"/> is that little.
    public static (byte B, byte G, byte R) One(Rectangle r, string what, int tol = 3)
    {
        var px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        for (int i = 4; i < px.Length; i += 4)
            if (Math.Abs(px[i] - px[0]) > tol || Math.Abs(px[i + 1] - px[1]) > tol || Math.Abs(px[i + 2] - px[2]) > tol)
                Assert.Fail($"{what}: pixel {i / 4 % r.Width},{i / 4 / r.Width} of {r} is B{px[i]} G{px[i + 1]} R{px[i + 2]}, the first is B{px[0]} G{px[1]} R{px[2]}");
        return (px[0], px[1], px[2]);
    }

    public static bool White((byte B, byte G, byte R) c) => Math.Min(c.B, Math.Min(c.G, c.R)) >= 200;

    /// The pointer Windows shows now.
    public static IntPtr Cursor() { var c = new CURSORINFO { Size = Marshal.SizeOf<CURSORINFO>() }; return GetCursorInfo(ref c) ? c.Handle : IntPtr.Zero; }
    /// Windows' own arrow (a shared handle, the same in every process).
    public static IntPtr Arrow => LoadCursorW(IntPtr.Zero, 32512);
    [DllImport("user32.dll")] static extern IntPtr LoadCursorW(IntPtr inst, IntPtr name);
    [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int Size, Flags; public IntPtr Handle; public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO c);

    /// DWM's visible frame of a window (what a person sees as the window).
    public static Rectangle FrameOf(IntPtr h)
    {
        Assert.AreEqual(0, DwmGetWindowAttribute(h, 9, out RECT r, Marshal.SizeOf<RECT>()), "DWMWA_EXTENDED_FRAME_BOUNDS");
        return Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
    }

    public static bool Cloaked(IntPtr h) => DwmGetWindowAttribute(h, 14, out int c, 4) == 0 && c != 0;
    public static long ExStyle(IntPtr h) => GetWindowLongPtrW(h, -20).ToInt64();
    public static Rectangle RectOf(IntPtr h) { GetWindowRect(h, out var r); return Rectangle.FromLTRB(r.L, r.T, r.R, r.B); }
    public static IntPtr At(int x, int y) => GetAncestor(WindowFromPoint((uint)x | ((long)y << 32)), 2);

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(long pt);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint f);

    public void Dispose() { App.Dispose(); try { Directory.Delete(Out, true); } catch (IOException) { } }
}
