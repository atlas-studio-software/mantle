using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Wallpapers;

/// <summary>
/// A --test Mantle with a made-up wallpaper library in its own profile, seen through its log, its pixels and its files. The desktop
/// layer is an ordinary window here (never under the icons), and Windows' own wallpaper is never touched. Commands go in as files
/// (WallpaperTestRoad.cs: only a --test run with MANTLE_TEST_WALLS reads them). Nothing here is a file of anybody's: the pictures and
/// the GIF are made in this file, the video by the sidecar's own maker of test movies.
/// </summary>
internal sealed class Walls : IDisposable
{
    const string Title = "Mantle desktop";
    readonly string _dir, _road;
    int _n;

    public Process Proc { get; private set; } = null!;
    public string Ud { get; }
    public string Library => Path.Combine(Ud, "wallpapers");
    public string Log { get { try { using var fs = new FileStream(Path.Combine(Ud, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); } catch (IOException) { return ""; } } }

    readonly string _profile, _theme;
    bool _plain;
    readonly IReadOnlyDictionary<string, string>? _env;

    Walls(string name, string theme, IReadOnlyDictionary<string, string>? env)
    {
        (_profile, _theme, _env) = ("uitest-walls-" + name, theme, env);
        _dir = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-walls-" + name + "-" + Guid.NewGuid().ToString("N")[..6]);
        (Ud, _road) = (Path.Combine(_dir, "ud"), Path.Combine(_dir, "road"));
        Directory.CreateDirectory(_road);
        Directory.CreateDirectory(Library);
    }

    /// <summary>Starts Mantle with these wallpapers in its library (id, type, the file's bytes and its name); none is picked.</summary>
    public static Walls Up(string name, params (string Id, string Type, string Entry, byte[] Bytes)[] items) => Up(name, "light", null, items);

    public static Walls Up(string name, string theme, IReadOnlyDictionary<string, string>? env, params (string Id, string Type, string Entry, byte[] Bytes)[] items) => Up(name, theme, env, null, items);

    /// <param name="more">adds to the library before Mantle starts: its folder and the items of library.json</param>
    public static Walls Up(string name, string theme, IReadOnlyDictionary<string, string>? env, Action<string, JsonArray>? more, params (string Id, string Type, string Entry, byte[] Bytes)[] items) => Up(name, theme, env, more, false, items);

    /// <param name="plain">without administrator rights, as a person runs it: Windows gives an elevated window no drag and drop</param>
    public static Walls Up(string name, string theme, IReadOnlyDictionary<string, string>? env, Action<string, JsonArray>? more, bool plain, params (string Id, string Type, string Entry, byte[] Bytes)[] items)
    {
        Host.Guard();
        if (!File.Exists(Host.ExePath)) Assert.Fail($"no app at {Host.ExePath}: publish it first (native/tools/ci.ps1 -Stages build) or set MANTLE_NATIVE_EXE");
        Win32.DpiAware();
        var w = new Walls(name, theme, env) { _plain = plain };
        var list = new JsonArray();
        foreach (var (id, type, entry, bytes) in items) {
            string? thumb = type is "picture" or "gif" ? entry : null;            // as WallpaperAdd writes it: a picture is its own thumbnail
            Directory.CreateDirectory(Path.Combine(w.Library, id));
            File.WriteAllBytes(Path.Combine(w.Library, id, entry), bytes);
            list.Add((JsonNode)new JsonObject { ["id"] = id, ["title"] = "Made up " + id, ["type"] = type, ["entry"] = entry, ["thumb"] = thumb, ["addedAt"] = "2026-03-04T12:00:00.000Z" });
        }
        more?.Invoke(w.Library, list);
        File.WriteAllText(Path.Combine(w.Library, "library.json"), new JsonObject { ["version"] = 1, ["selected"] = null, ["items"] = list, ["removed"] = new JsonArray(),
            ["lively"] = new JsonObject { ["importedAt"] = "2026-03-04T12:00:00.000Z" } }.ToJsonString());
        w.Proc = Host.Track(plain ? Files.FilesPlainStart.Start(w.Psi(false)) : Process.Start(w.Psi(false))!);
        object? h = Host.Until(() => w.Proc.HasExited ? "exited" : w.Layer() is var l && l != IntPtr.Zero ? (object)l : null, 30000);
        if (h is not IntPtr layer) { Assert.Fail(h is string ? $"the app exited (code {w.Proc.ExitCode}) before its desktop layer appeared" : "no desktop layer window in 30 s"); return w; }
        Host.Started(() => w.Log);
        Host.LogContains(() => w.Log, "wallpapers: the test road is open", "the road for this test", 15000);
        Host.LogContains(() => w.Log, "desktop: panes (physical px on screen): clock=", "the panes are up", 15000);
        SetWindowPos(layer, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // over whatever the runner has open; not activated
        return w;
    }

    ProcessStartInfo Psi(bool second, params string[] extra)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false, RedirectStandardOutput = second, RedirectStandardError = second };
        foreach (string a in new[] { "--test", "--profile-name=" + _profile, "--user-data=" + Ud, "--theme=" + _theme }.Concat(extra)) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        psi.Environment["MANTLE_TEST_DESKTOP"] = Desktop.DesktopSurfaceTests.Fixture;
        psi.Environment["MANTLE_TEST_WALLS"] = _road;
        if (_env != null) foreach (var (k, v) in _env) psi.Environment[k] = v;
        return psi;
    }

    IntPtr Layer() => Win32.WindowsOf(Proc.Id, Title).FirstOrDefault();

    public void Second(string arg)
    {
        if (_plain)                                                         // what it writes cannot be read then
        {
            using var q = Files.FilesPlainStart.Start(Psi(false, arg));
            Assert.IsTrue(q.WaitForExit(15000), $"the second start ({arg}) did not exit in 15 s");
            Assert.AreEqual(0, q.ExitCode, $"the second start ({arg})");
            return;
        }
        using var p = Process.Start(Psi(true, arg))!;
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        Assert.IsTrue(p.WaitForExit(15000), $"the second start ({arg}) did not exit in 15 s");
        Assert.AreEqual(0, p.ExitCode, $"the second start ({arg}): {o.Result}{e.Result}");
    }

    /// One command; the answer has to be ok. Answers its name (a still is the file of that name).
    public string Do(string command, int ms = 15000)
    {
        string name = "c" + ++_n, whole = Path.Combine(_road, name + ".cmd");
        File.WriteAllText(whole + ".new", command);
        File.Move(whole + ".new", whole);
        string? line = Host.Until(() => Regex.Match(Log, $@"wallpaper test {name}: ([^\r\n]*)") is { Success: true } m ? m.Groups[1].Value : null, ms);
        Assert.IsNotNull(line, $"\"{command}\" had no answer in {ms} ms:\n{Tail()}");
        StringAssert.StartsWith(line, "ok", $"\"{command}\":\n{Tail()}");
        return name;
    }

    public string RoadFile(string name) => Path.Combine(_road, name);

    /// What the player last said it is: "video running v1 loaded 1".
    public string State => Regex.Matches(Log, @"wallpaper state: ([^\r\n]*)").LastOrDefault()?.Groups[1].Value ?? "";

    public void Is(string state, string why, int ms = 25000) =>
        Assert.IsTrue(Host.Until(() => State == state, ms), $"{why}: expected \"{state}\", it says \"{State}\":\n{Tail()}");

    public string Tail() => string.Join('\n', Log.Split('\n').Where(l => l.Contains("wallpaper", StringComparison.OrdinalIgnoreCase) || l.Contains("NOT ok")).TakeLast(25));

    // ---- pixels

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    /// The primary display's width in physical px.
    public static int ScreenW => GetSystemMetrics(0);

    /// Where the layer is on the screen, in physical px.
    public Rectangle LayerAt() { Assert.IsTrue(GetWindowRect(Layer(), out var w), "the layer's place"); return Rectangle.FromLTRB(w.Left, w.Top, w.Right, w.Bottom); }

    /// The layer is taken off the screen. A desktop belongs behind every window, but a test's stands among them and Up raises it, so
    /// it would be between a window and the colour a test puts behind that window; and Windows does not move another program's
    /// window down for a program that isn't in front (it says it did). Who stands where is still for the test to read back.
    public void LayerAway()
    {
        IntPtr layer = Layer();
        Assert.AreNotEqual(IntPtr.Zero, layer, "the desktop layer is not there to be taken away");
        ShowWindow(layer, 0 /* SW_HIDE */);
        Assert.IsTrue(Host.Until(() => !Win32.IsWindowVisible(layer), 3000), "the desktop layer stayed on the screen");
    }

    /// A square of the layer with no pane near it.
    public Rectangle Spot()
    {
        Assert.IsTrue(GetWindowRect(Layer(), out var w), "the layer's place");
        string line = Regex.Matches(Log, @"desktop: panes \(physical px on screen\):([^\r\n]*)").Last().Groups[1].Value;
        var panes = Regex.Matches(line, @"=(-?\d+),(-?\d+),(\d+),(\d+)").Select(m => new Rectangle(N(m, 1), N(m, 2), N(m, 3), N(m, 4))).ToArray();
        const int size = 40, clear = 24;
        for (int y = w.Bottom - size - clear; y > w.Top + clear; y -= size)
            for (int x = w.Right - size - clear; x > w.Left + clear; x -= size) {
                var r = new Rectangle(x, y, size, size);
                if (!panes.Any(p => p.IntersectsWith(Rectangle.Inflate(r, clear, clear)))) return r;
            }
        Assert.Fail("no free spot on the layer: " + line);
        return default;
        static int N(Match m, int i) => int.Parse(m.Groups[i].Value);
    }

    /// The mean colour there, as drawn on the screen.
    public static Color At(Rectangle r)
    {
        byte[] px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
        long b = 0, g = 0, red = 0; int n = r.Width * r.Height;
        for (int i = 0; i < n * 4; i += 4) { b += px[i]; g += px[i + 1]; red += px[i + 2]; }
        return Color.FromArgb((int)(red / n), (int)(g / n), (int)(b / n));
    }

    public static bool Near(Color a, Color b, int by = 14) => Math.Abs(a.R - b.R) <= by && Math.Abs(a.G - b.G) <= by && Math.Abs(a.B - b.B) <= by;

    public static void Sees(Rectangle at, Color want, string why, int ms = 6000) =>
        Assert.IsTrue(Host.Until(() => Near(At(at), want), ms), $"{why}: wanted {want}, the screen has {At(at)}");

    /// How many clearly different colours pass there in `ms`.
    public static int Colours(Rectangle at, int ms)
    {
        var seen = new List<Color>();
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { Color c = At(at); if (!seen.Any(s => Near(s, c, 40))) seen.Add(c); Thread.Sleep(80); }
        return seen.Count;
    }

    // ---- what it costs

    /// Mantle's CPU over `ms`, as % of one core.
    public double Cpu(int ms) => ThreadCpu.Measure(Proc.Id, ms).TickPct;

    /// After a full collection: private bytes and handles.
    public (double Mb, int Handles) Weight()
    {
        int before = Regex.Matches(Log, "mantle: test-gc: ok").Count;
        Second("--test-gc");
        Assert.IsTrue(Host.Until(() => Regex.Matches(Log, "mantle: test-gc: ok").Count > before, 15000), "the collection did not run");
        Thread.Sleep(1500);
        Proc.Refresh();
        return (Proc.PrivateMemorySize64 / 1048576.0, Proc.HandleCount);
    }

    /// "" when a real graphics card draws this screen, or what draws it instead.
    public static string NoCard()
    {
        var names = new List<string>();
        var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevicesW(null, i, ref d, 0); i++) {
            if ((d.StateFlags & 1) != 0) {
                names.Add(d.DeviceString);
                if (new[] { "VEN_10DE", "VEN_1002", "VEN_8086", "VEN_QCOM", "QCOM" }.Any(v => d.DeviceID.Contains(v, StringComparison.OrdinalIgnoreCase))) return "";
            }
            d.cb = Marshal.SizeOf<DISPLAY_DEVICE>();
        }
        return "no graphics card here (" + (names.Count == 0 ? "no display" : string.Join(", ", names)) + ")";
    }

    // ---- made-up files

    public static byte[] Png(Color c, int w = 320, int h = 180)
    {
        using var b = new Bitmap(w, h);
        using (var g = Graphics.FromImage(b)) g.Clear(c);
        using var m = new MemoryStream();
        b.Save(m, ImageFormat.Png);
        return m.ToArray();
    }

    /// A GIF that goes round two colours, `cs` hundredths of a second each.
    public static byte[] Gif(Color one, Color two, int cs = 40, int w = 64, int h = 36)
    {
        var o = new List<byte>(Encoding.ASCII.GetBytes("GIF89a"));
        void Short(int v) { o.Add((byte)v); o.Add((byte)(v >> 8)); }
        Short(w); Short(h);
        o.AddRange(new byte[] { 0xF6, 0, 0 });                 // a table of 128 colours
        for (int i = 0; i < 128; i++) { Color c = i == 0 ? one : two; o.AddRange(new[] { c.R, c.G, c.B }); }
        o.AddRange(new byte[] { 0x21, 0xFF, 11 }); o.AddRange(Encoding.ASCII.GetBytes("NETSCAPE2.0")); o.AddRange(new byte[] { 3, 1, 0, 0, 0 });
        for (int f = 0; f < 2; f++) {
            o.AddRange(new byte[] { 0x21, 0xF9, 4, 4 }); Short(cs); o.AddRange(new byte[] { 0, 0 });
            o.Add(0x2C); Short(0); Short(0); Short(w); Short(h); o.Add(0);
            o.Add(7);                                          // codes of 8 bits; the table is cleared before they would grow
            var data = new List<byte>();
            for (int i = 0; i < w * h; i++) { if (i % 100 == 0) data.Add(128); data.Add((byte)f); }
            data.Add(129);
            foreach (byte[] part in data.Chunk(255)) { o.Add((byte)part.Length); o.AddRange(part); }
            o.Add(0);
        }
        o.Add(0x3B);
        return o.ToArray();
    }

    static readonly object Making = new();
    static readonly Dictionary<(int, int, int), byte[]> Made = new();
    static string? _cannot;

    /// The two colours of the test movie, half of its time each (sidecar/ClipsEncode.cs, Synth).
    public static readonly Color MovieA = Color.FromArgb(70, 110, 160), MovieB = Color.FromArgb(200, 150, 90);

    /// A real H.264 movie, made once per run. A machine that cannot make one leaves the test Inconclusive.
    public static byte[] Movie(int ms = 2000, int w = 640, int h = 360)
    {
        Host.Guard();
        lock (Making) {
            if (Made.TryGetValue((ms, w, h), out byte[]? have)) return have;
            string dst = Path.Combine(Path.GetTempPath(), $"mantle-walls-uitest-{Guid.NewGuid():N}.mp4");
            _cannot ??= Synth(dst, ms, w, h);
            if (_cannot != null) Assert.Inconclusive("no test movie on this machine, so nothing was proven: " + _cannot);
            byte[] all = File.ReadAllBytes(dst);
            File.Delete(dst);
            return Made[(ms, w, h)] = all;
        }
    }

    static string? Synth(string dst, int ms, int w, int h)
    {
        var utf8 = new UTF8Encoding(false);
        var psi = new ProcessStartInfo(BuiltSidecar.Path) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = utf8, StandardOutputEncoding = utf8 };
        psi.ArgumentList.Add("--passive"); psi.ArgumentList.Add("--parent-pid=" + Environment.ProcessId);
        Process p = Host.Track(Process.Start(psi)!);
        var lines = new BlockingCollection<string>();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lines.Add(e.Data); };
        p.ErrorDataReceived += (_, _) => { };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        try {
            if (Line(lines, 20000, o => o.TryGetProperty("ev", out var v) && v.GetString() == "ready") == null) return "the sidecar did not start in 20 s";
            p.StandardInput.WriteLine(JsonSerializer.Serialize(new { id = 1, cmd = "clips.synth", dst, ms, w, h }));
            p.StandardInput.Flush();
            var r = Line(lines, 90000, o => !o.TryGetProperty("ev", out _) && o.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 1);
            if (r == null) return "the sidecar made no movie in 90 s";
            return File.Exists(dst) && new FileInfo(dst).Length > 0 ? null : r.Value.ToString();
        }
        finally { Host.Kill(p); }
    }

    static JsonElement? Line(BlockingCollection<string> lines, int ms, Func<JsonElement, bool> want)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
            if (lines.TryTake(out string? l, 200) && l.StartsWith('{')) {
                JsonElement o = JsonDocument.Parse(l).RootElement;
                if (want(o)) return o;
            }
        return null;
    }

    public void Dispose()
    {
        Host.Kill(Proc);
        try { Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string? device, uint i, ref DISPLAY_DEVICE d, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Win32.RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
}
