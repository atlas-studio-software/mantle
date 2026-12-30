using System.Diagnostics;
using System.Drawing;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Player;

/// <summary>
/// One test's Mantle Player: the real app over tones and pictures this test makes in its own folder. A test copy is muted by the
/// app itself, reads only the folders named here, and opens a file the way Windows does it: a second start with --open=player.
/// </summary>
internal sealed class PlayerRun : IDisposable
{
    public const string Title = "Mantle Player";
    public BarApp App { get; }
    public string Dir { get; }
    public string Music => Path.Combine(Dir, "music");
    public string Videos => Path.Combine(Dir, "videos");
    public IntPtr Hwnd { get; private set; }
    public AutomationElement Win { get; private set; } = null!;
    readonly string _top;

    readonly bool _plain;                                                      // started without administrator rights, as a drag needs (FilesPlainStart)
    Process Start(ProcessStartInfo psi) => Host.Track(_plain ? FilesPlainStart.Start(psi) : Process.Start(psi)!);

    public PlayerRun(string name, Action<PlayerRun>? make = null, string theme = "dark", bool hover = false, string? features = null, bool early = false, bool plain = false)
    {
        _plain = plain;
        Host.Guard();
        _top = Path.Combine(Path.GetTempPath(), "mantle-player-uitest-" + Guid.NewGuid().ToString("N")[..8]);
        Dir = Path.Combine(_top, "sandbox");
        Directory.CreateDirectory(Music); Directory.CreateDirectory(Videos);
        make?.Invoke(this);
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-player-" + name);
        if (Directory.Exists(ud)) Directory.Delete(ud, true);                 // the last run's playlists are not this run's
        if (features != null) { Directory.CreateDirectory(ud); File.WriteAllText(Path.Combine(ud, "features.json"), features); }
        var env = new Dictionary<string, string> { ["MANTLE_FILES_SANDBOX"] = Dir, ["MANTLE_PLAYER_TEST_ROOTS"] = $"music={Music};videos={Videos}" };
        // hover: the bar as a live run has it, hidden until the pointer is on the bottom edge. A test run's bar is up for good.
        if (hover) { env["MANTLE_TEST_HOVER"] = "1"; FrameProbe.CursorAway(); }
        long before = BarApp.LogLength("player-" + name);
        App = BarApp.Launch("player-" + name, theme, wait: !hover && !early, env: env, plain: plain);
        // early: back as soon as it is the one Mantle of this profile, so a second start reaches it in the middle of its own start
        if (early && !Host.Until(() => BarApp.LogSince("player-" + name, before).Contains("single instance: "), 20000, 10)) { App.Dispose(); Assert.Fail("Mantle never took its profile"); }
        if (hover) Host.Started(() => BarApp.LogSince("player-" + name, before));
    }

    // ---- made-up media ----

    /// <summary>A quiet tone as a plain WAV file. It needs a sound device to play, so only the test about that uses it.</summary>
    public string Tone(string name, double seconds = 20, int hz = 330)
    {
        const int rate = 8000;
        int n = (int)(rate * seconds);
        string path = Path.Combine(Music, name);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
        for (int i = 0; i < n; i++) w.Write((short)(Math.Sin(2 * Math.PI * hz * i / rate) * 800));
        return path;
    }

    /// <summary>
    /// A film with no sound track: the walls' stand-in movie, blue for its first half and sand for its second. It is half a second over
    /// twenty, so its length reads 0:20 whether or not the encoder writes the last picture.
    /// </summary>
    public string Film(string name) => Put(Videos, name);
    /// <summary>The same film under a song's ending: a song to the player, and the test runner, which has no sound device, can play it.</summary>
    public string Song(string name) => Put(Music, name);
    static string Put(string dir, string name) { string p = Path.Combine(dir, name); File.WriteAllBytes(p, Wallpapers.Walls.Movie(20500)); return p; }

    /// <summary>
    /// A song with tags and a one-colour cover: the silent film under a song's ending, with the tags in a box of their own at its end, where
    /// the player reads them. The whole file stays inside the part of a file it looks through.
    /// </summary>
    public string Song(string name, string title, string artist, string album, int track, string year, Color cover)
    {
        static byte[] L(string s) => Encoding.Latin1.GetBytes(s);
        static byte[] B32(uint n) => [(byte)(n >> 24), (byte)(n >> 16), (byte)(n >> 8), (byte)n];
        static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
        static byte[] Box(string type, params byte[][] kids) { var body = Join(kids); return Join(B32((uint)(8 + body.Length)), L(type), body); }
        static byte[] Item(string key, byte[] data, uint type = 1) => Box(key, Box("data", B32(type), B32(0), data));
        byte[] png;
        using (var pic = new Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        using (var ms = new MemoryStream())
        {
            using (var g = Graphics.FromImage(pic)) g.Clear(cover);
            pic.Save(ms, System.Drawing.Imaging.ImageFormat.Png); png = ms.ToArray();
        }
        var tags = Box("udta", Box("meta", B32(0),
            Box("hdlr", B32(0), new byte[4], L("mdir"), new byte[12]),
            Box("ilst", Item("\u00a9nam", Encoding.UTF8.GetBytes(title)), Item("\u00a9ART", Encoding.UTF8.GetBytes(artist)), Item("\u00a9alb", Encoding.UTF8.GetBytes(album)),
                Item("\u00a9day", Encoding.UTF8.GetBytes(year)), Item("trkn", [0, 0, 0, (byte)track, 0, 10, 0, 0], 0), Item("covr", png, 14))));
        var all = Join(Wallpapers.Walls.Movie(20500), tags);
        Assert.IsTrue(all.Length < 512 * 1024, $"the song has {all.Length} bytes: its tags are past the part the player reads");
        string p = Path.Combine(Music, name); File.WriteAllBytes(p, all); return p;
    }

    // ---- opening and closing ----

    /// <summary>What Windows runs when somebody opens a file with Mantle Player.</summary>
    public void Send(params string[] files)
    {
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        string ud = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile);
        foreach (var a in new[] { "--test", $"--profile-name={App.Profile}", $"--user-data={ud}", "--open=player" }.Concat(files.Select(f => "--play=" + f))) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Start(psi);
        Assert.IsTrue(p.WaitForExit(20000), "the second start did not end");
        Assert.AreEqual(0, p.ExitCode, "the running Mantle did not take it");
    }

    /// <summary>Mantle's light or dark, the way Settings changes it: a second start hands the running Mantle the call.</summary>
    public void Theme(string mode)
    {
        int before = Told(mode);
        var psi = new ProcessStartInfo(Host.ExePath) { UseShellExecute = false };
        foreach (var a in new[] { "--test", $"--profile-name={App.Profile}", $"--user-data={Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile)}", "--test-theme=" + mode }) psi.ArgumentList.Add(a);
        psi.Environment["MANTLE_TEST_VISIBLE"] = "1";
        using var p = Start(psi);
        Assert.IsTrue(p.WaitForExit(20000), "the second start did not end");
        Until(() => Told(mode) > before, "Mantle did not take the theme " + mode, 10000);
    }
    int Told(string mode) => Log().Split($"mantle: test-theme {mode}: ok").Length - 1;

    /// <summary>The player's windows. Once something is loaded its name is the title, so the names this test made count too.</summary>
    public List<IntPtr> Windows()
    {
        var names = Directory.EnumerateFiles(Dir, "*", SearchOption.AllDirectories).Select(f => Path.GetFileNameWithoutExtension(f)).Append(Title).ToHashSet(StringComparer.Ordinal);
        return Win32.WindowsOf(App.Proc.Id).Where(h => names.Contains(Win32.Title(h))).ToList();
    }

    public void Open(params string[] files)
    {
        Send(files);
        var h = Host.Until(() => Windows() is { Count: > 0 } w ? (object)w[0] : null, 25000);           // a Mantle that is still starting takes the file up to 20 s later
        if (h == null) { Host.Screenshot(App.Profile + "-did-not-open"); Assert.Fail("no window of Mantle Player; log:\n" + Tail()); }
        Hwnd = (IntPtr)h!;
        Win = Host.Uia.FromHandle(Hwnd);
        El("player.transport", 8000);
    }

    public void Close()
    {
        Click("player.close");
        Until(() => Windows().Count == 0, "the window did not close");
        Assert.IsFalse(App.Proc.HasExited, "Mantle went with its player window");
    }

    public string Log()
    {
        var sb = new StringBuilder();
        foreach (var f in Directory.GetFiles(Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + App.Profile), "*.log").OrderBy(x => x, StringComparer.Ordinal))
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(s);
            sb.Append(r.ReadToEnd());
        }
        return sb.ToString();
    }
    public string Tail() => string.Join("\n", Log().Split('\n').TakeLast(25));

    // ---- finding and doing ----

    public AutomationElement? Try(string id, int ms = 0)
    {
        AutomationElement? F() { try { return Win.FindFirstDescendant(cf => cf.ByAutomationId(id)); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException || BarApp.Gone(e)) { return null; } }
        return ms <= 0 ? F() : Host.Until(F, ms, 50);
    }
    public AutomationElement El(string id, int ms = 5000) => Try(id, ms) ?? throw Failed($"no {id}");
    public string Text(string id) { try { return Try(id)?.Properties.Name.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }
    public string Help(string id) { try { return Try(id)?.Properties.HelpText.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }
    public double Value(string id) => El(id).Patterns.RangeValue.Pattern.Value.Value;

    AssertFailedException Failed(string why)
    {
        Host.Screenshot(App.Profile + "-failed");
        string ids = string.Join(", ", Win.FindAllDescendants().Select(e => { try { return e.Properties.AutomationId.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }).Where(i => i.StartsWith("player.")));
        return new($"{why}; playing \"{Text("player.now.title")}\" at {Text("player.position")}, ids: {ids}\nlog:\n{Tail()}");
    }
    public void Until(Func<bool> f, string why, int ms = 6000) { if (!Host.Until(f, ms, 50)) throw Failed(why); }
    /// <summary>It is loaded and it plays. The button says Pause from the moment something is asked for; a length is only there once the file opened.</summary>
    public void Plays(string title, string why = "it is not what plays") =>
        Until(() => Text("player.now.title") == title && Text("player.play") == "Pause" && Text("player.duration") is { Length: > 0 } and not "--:--", $"{why}: wanted \"{title}\"", 10000);

    static Point Mid(AutomationElement e) { var r = e.BoundingRectangle; return new(r.X + r.Width / 2, r.Y + r.Height / 2); }
    public void Click(string id)
    {
        var was = Rectangle.Empty;
        Host.Until(() => { var b = El(id).BoundingRectangle; bool still = b == was && b.Width > 0; was = b; return still; }, 2000, 60);
        Mouse.Click(Mid(El(id)));
        Thread.Sleep(120);
    }
    public void Key(VirtualKeyShort k, params VirtualKeyShort[] with)
    {
        if (Win32.GetForegroundWindow() != Hwnd) { var r = El("player.title").BoundingRectangle; Mouse.Click(new Point(r.X + 4, r.Y + r.Height / 2)); }
        Until(() => Win32.GetForegroundWindow() == Hwnd, "the player did not come to the front");
        foreach (var m in with) Keyboard.Press(m);
        try { Keyboard.Type(k); } finally { foreach (var m in with.Reverse()) Keyboard.Release(m); }
        Thread.Sleep(80);
    }
    public double Scale => Win32.GetDpiForWindow(Hwnd) / 96.0;
    /// <summary>The words written inside a button or a row, one per text.</summary>
    public string[] Words(string id) { try { return Try(id)?.FindAllDescendants().Select(e => e.Properties.Name.ValueOrDefault ?? "").Where(w => w.Length > 0).ToArray() ?? []; } catch (Exception e) when (e is System.Runtime.InteropServices.COMException || BarApp.Gone(e)) { return []; } }
    public bool On(string id) { try { return Try(id)?.Patterns.Toggle.PatternOrDefault?.ToggleState.ValueOrDefault == FlaUI.Core.Definitions.ToggleState.On; } catch (Exception e) when (e is System.Runtime.InteropServices.COMException || BarApp.Gone(e)) { return false; } }
    /// <summary>The left button held from one point to another, with real moves: a window drag follows no others.</summary>
    public static void Drag(Point from, int dx, int dy)
    {
        FrameProbe.MoveTo(from.X, from.Y);
        Mouse.Down(MouseButton.Left);
        try { FrameProbe.MoveTo(from.X + dx / 2, from.Y + dy / 2); FrameProbe.MoveTo(from.X + dx, from.Y + dy); }
        finally { Mouse.Up(MouseButton.Left); }
    }
    /// <summary>One screen pixel.</summary>
    public static Color Pixel(int x, int y) { var b = Win32.Grab(x, y, 1, 1); return Color.FromArgb(b[2], b[1], b[0]); }
    public static bool Near(Color a, Color b, int by) => Math.Abs(a.R - b.R) <= by && Math.Abs(a.G - b.G) <= by && Math.Abs(a.B - b.B) <= by;
    /// <summary>How far apart the lightest and the darkest value of one colour channel are in a part of the screen: a plain ground has nearly nothing.</summary>
    public static int Contrast(Rectangle r)
    {
        var px = Win32.Grab(r.X, r.Y, r.Width, r.Height); int most = 0;
        for (int c = 0; c < 3; c++) { int lo = 255, hi = 0; for (int i = c; i < px.Length; i += 4) { lo = Math.Min(lo, px[i]); hi = Math.Max(hi, px[i]); } most = Math.Max(most, hi - lo); }
        return most;
    }

    public Rectangle Box() => Win.BoundingRectangle;
    public void Shot(string name) { Thread.Sleep(500); Host.Screenshot("player-" + name); }

    public void Dispose()
    {
        try
        {
            string log = Log();
            Assert.IsFalse(log.Contains("UNHANDLED"), "an unhandled error in the run:\n" + Tail());
            foreach (var f in Directory.EnumerateFiles(Dir, "*", SearchOption.AllDirectories))
                Assert.IsFalse(log.Contains(Path.GetFileNameWithoutExtension(f), StringComparison.OrdinalIgnoreCase), "a file's name reached the log");
        }
        finally
        {
            App.Dispose();
            try { Directory.Delete(_top, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("the test's own folder was not removed: " + e.GetType().Name); }
        }
    }
}
