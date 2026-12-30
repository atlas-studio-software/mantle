// THROWAWAY (lane flash2): one window, many variants, what each leaves on the screen. Never shipped.
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Mantle.UiTests.Screenshot;
using Mantle.UiTests.TaskManager;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.WindowClose;

[TestClass]
public class FlashLabTests
{
    static readonly (string Name, string Flags)[] Variants =
    {
        ("base", ""), ("bare", "o-bare c-bare"), ("ext", "c-ext"), ("late-m0", "c-m0"), ("late-blur", "c-blur"), ("late-m0-blur", "c-m0 c-blur"),
        ("m0-bare", "m0 o-bare c-bare"), ("m0-blur-bare", "m0 blur o-bare c-bare"), ("m1-blur-bare", "m1 blur o-bare c-bare"), ("glass-blur-bare", "blur o-bare c-bare"),
        ("m0-off", "m0"), ("m0-blur-off", "m0 blur"), ("redraw", "c-redraw"), ("late-redraw", "late-redraw"), ("popup", "popup"),
        ("erase", "erase"), ("erase-m0-bare", "erase m0 o-bare c-bare"), ("caption", "cap"), ("caption-bare", "cap o-bare c-bare"), ("kids", "kids"),
        ("fade", "fade"), ("fade-layered", "layered fade"), ("fade-m0-blur", "m0 blur o-bare c-bare fade"), ("cloak", "cloak"),
    };
    const int Out = 24;

    sealed record Shot(double T, byte[] Px, bool Up);
    Rectangle _r, _g;
    readonly List<(string Name, Bitmap Still, Bitmap Held)> _sheet = new();
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);

    string At(byte[] px, int x, int y, int n)
    {
        double r = 0, g = 0, b = 0;
        for (int j = y; j < y + n; j++) for (int i = x; i < x + n; i++) { int o = (j * _g.Width + i) * 4; b += px[o]; g += px[o + 1]; r += px[o + 2]; }
        return $"{r / (n * n):0},{g / (n * n):0},{b / (n * n):0}";
    }
    string Five(byte[] p)
    {
        int l = Out, t = Out, w = _r.Width, h = _r.Height, cx = l + w / 2 - 4, cy = t + h / 2 - 4;
        var a = new[] { At(p, cx, cy, 8), At(p, l + 14, cy, 8), At(p, l + w - 22, cy, 8), At(p, cx, t + 14, 8), At(p, cx, t + h - 22, 8) };
        return a.Distinct().Count() == 1 ? "all " + a[0] : string.Join(" ", a);
    }
    string Shares(byte[] p)
    {
        int white = 0, black = 0, back = 0, mag = 0, n = 0;
        for (int y = Out; y < Out + _r.Height; y += 3)
            for (int x = Out; x < Out + _r.Width; x += 3)
            {
                int o = (y * _g.Width + x) * 4; int b = p[o], g = p[o + 1], r = p[o + 2]; n++;
                if (r >= 250 && g >= 250 && b >= 250) white++; else if (r <= 3 && g <= 3 && b <= 3) black++;
                else if (Math.Abs(r - 24) < 9 && Math.Abs(g - 146) < 9 && Math.Abs(b - 92) < 9) back++; else if (r > 200 && b > 200 && g < 60) mag++;
            }
        return $"white {100.0 * white / n:0}% black {100.0 * black / n:0}% behind {100.0 * back / n:0}% magenta {100.0 * mag / n:0}%";
    }
    string Edge(byte[] p)
    {
        int l = Out, t = Out, w = _r.Width, h = _r.Height;
        return $"corners {At(p, l, t, 2)} {At(p, l + w - 2, t, 2)} {At(p, l, t + h - 2, 2)} {At(p, l + w - 2, t + h - 2, 2)}; edge row top {At(p, l + w / 2, t, 1)} left {At(p, l, t + h / 2, 1)} bottom {At(p, l + w / 2, t + h - 1, 1)}; outside below {At(p, l + w / 2, t + h + 3, 2)} right {At(p, l + w + 3, t + h / 2, 2)} above {At(p, l + w / 2, t - 6, 2)}";
    }
    Bitmap Small(byte[] p)
    {
        using var b = new Bitmap(_g.Width, _g.Height, PixelFormat.Format32bppRgb);
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(p, 0, d.Scan0, p.Length);
        b.UnlockBits(d);
        return new Bitmap(b, new Size(260, 260 * _g.Height / _g.Width));
    }
    List<Shot> While(Action act, Func<bool> up)
    {
        var l = new List<Shot>();
        bool stop = false;
        long tick0 = Environment.TickCount64; var sw = Stopwatch.StartNew();
        var t = new Thread(() =>
        {
            while (!Volatile.Read(ref stop)) { double a = sw.Elapsed.TotalMilliseconds; var p = Win32.Grab(_g.X, _g.Y, _g.Width, _g.Height); double b = sw.Elapsed.TotalMilliseconds; if (l.Count < 400) l.Add(new(tick0 + (a + b) / 2, p, up())); Thread.Sleep(1); }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        t.Start();
        try { act(); } finally { Volatile.Write(ref stop, true); t.Join(3000); }
        return l;
    }
    void Series(string what, List<Shot> l, double zero, double from, double to)
    {
        string last = ""; double a = 0, b = 0; int n = 0; string tail = "";
        void Flush() { if (n > 0) Console.WriteLine($"FLASH {what} {a - zero,6:0}..{b - zero:0} ms x{n}: {last}; {tail}"); }
        foreach (var s in l.Where(s => s.T >= zero + from && s.T <= zero + to))
        {
            string now = Five(s.Px) + (s.Up ? "" : " (gone)");
            if (now != last) { Flush(); n = 0; a = s.T; last = now; tail = Shares(s.Px); }
            n++; b = s.T;
        }
        Flush();
    }

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    public void Lab(string theme)
    {
        Host.Guard();
        timeBeginPeriod(1);
        string file = Path.Combine(Path.GetTempPath(), "mantle-flash-lab-" + theme + ".txt");
        File.WriteAllText(file, "");
        Environment.SetEnvironmentVariable("MANTLE_FLASH_LAB", file);
        try
        {
            using var moving = new WindowsAnimations(true);
            using var r = new TaskRun("lab-" + theme, theme);
            _r = ShotApp.RectOf(r.Hwnd); _g = Rectangle.Inflate(_r, Out, Out);
            using var behind = new PlainWindow(CloseProbe.Backdrop, Rectangle.Inflate(_r, 60, 60));
            behind.Show();
            Thread.Sleep(700);
            int seen = 0;
            List<string> Lines() { var all = r.Log().Split('\n').Where(x => x.Contains("flashlab")).Select(x => x.Trim()).ToList(); var fresh = all.Skip(seen).ToList(); seen = all.Count; return fresh; }
            Lines();
            r.Click("taskmgr.close"); Host.Until(() => !r.Up(), 6000); Thread.Sleep(300);
            foreach (var (name, flags) in Variants)
            {
                string what = theme + "/" + name;
                try
                {
                    File.WriteAllText(file, flags);
                    Lines();
                    var open = While(() => { r.Open(); Thread.Sleep(200); }, () => r.Up());
                    double up = open.FirstOrDefault(s => s.Up)?.T ?? 0;
                    Console.WriteLine($"FLASH {what} [{flags}] rect {ShotApp.RectOf(r.Hwnd)}");
                    Series(what + " open", open, up, -80, 700);
                    Thread.Sleep(600);
                    var rest = Win32.Grab(_g.X, _g.Y, _g.Width, _g.Height);
                    Console.WriteLine($"FLASH {what} rest: {Five(rest)}; {Shares(rest)}; {Edge(rest)}");
                    double pressed = 0;
                    var close = While(() => { Thread.Sleep(60); pressed = Environment.TickCount64; r.Click("taskmgr.close"); Host.Until(() => !r.Up(), 6000); Thread.Sleep(250); }, () => r.Up());
                    var log = Lines();
                    double Tick(string w) => log.LastOrDefault(x => x.Contains(" " + w)) is { } s && Regex.Match(s, @"flashlab (\d+)") is { Success: true } m ? double.Parse(m.Groups[1].Value) : 0;
                    double zero = Tick("closing:"), going = Tick("going:");
                    Series(what + " close", close, zero, -60, going - zero + 200);
                    var held = close.LastOrDefault(s => s.T < going) ?? close[^1];
                    Console.WriteLine($"FLASH {what} held {held.T - zero:0} ms: {Five(held.Px)}; {Shares(held.Px)}; {Edge(held.Px)}");
                    foreach (var x in log) Console.WriteLine("FLASH-APP " + what + " " + Regex.Replace(x[x.IndexOf("flashlab", StringComparison.Ordinal)..], @"flashlab (\d+)", m => $"{double.Parse(m.Groups[1].Value) - zero:0} ms"));
                    _sheet.Add((name, Small(rest), Small(held.Px)));
                }
                catch (Exception e) { Console.WriteLine($"FLASH {what} FAILED: {e.GetType().Name} {e.Message.Split('\n')[0]}"); if (!r.Up()) { } else { try { r.Click("taskmgr.close"); Host.Until(() => !r.Up(), 6000); } catch (Exception) { } } }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("MANTLE_FLASH_LAB", null);
            Sheet("flash-lab-" + theme);
        }
    }

    void Sheet(string name)
    {
        if (_sheet.Count == 0) return;
        int w = _sheet[0].Still.Width, h = _sheet[0].Still.Height + 16, cols = 3;
        using var b = new Bitmap(cols * (2 * w + 12), (_sheet.Count + cols - 1) / cols * h);
        using (var g = Graphics.FromImage(b))
        {
            g.Clear(Color.Gray);
            using var f = new Font("Segoe UI", 8);
            for (int i = 0; i < _sheet.Count; i++)
            {
                int x = i % cols * (2 * w + 12), y = i / cols * h;
                g.DrawString(_sheet[i].Name + " (rest | just before it goes)", f, Brushes.White, x, y);
                g.DrawImageUnscaled(_sheet[i].Still, x, y + 15); g.DrawImageUnscaled(_sheet[i].Held, x + w + 2, y + 15);
            }
        }
        b.Save(Path.Combine(Host.OutDir, name + ".png"), ImageFormat.Png);
    }
}
