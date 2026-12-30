using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Launcher;

public partial class LauncherTests
{
    /// <summary>
    /// The launcher open with the keyboard, its commands answered from a file this test writes (MANTLE_TEST_LAUNCHER_ANSWERS,
    /// read again at each command): so a row that shuts the machine down, a search that fails and a slow answer can all be driven.
    /// </summary>
    sealed class Rig : IDisposable
    {
        public App App = null!;
        public IntPtr H;
        public AutomationElement Win = null!;
        public Dictionary<string, object> Answers = [];
        readonly string _file = Path.Combine(Path.GetTempPath(), "mantle-launcher-answers-" + Guid.NewGuid().ToString("N")[..6] + ".json");

        public string Log => App.Log;
        public void Save() => File.WriteAllText(_file, JsonSerializer.Serialize(Answers));
        public void Set(string cmd, object answer) { Answers[cmd] = answer; Save(); }
        public void Drop(string cmd) { Answers.Remove(cmd); Save(); }

        public static Rig Up(string profile, Dictionary<string, object>? answers = null, string theme = "light", bool open = true, Dictionary<string, string>? env = null)
        {
            var r = new Rig();
            if (answers != null) r.Answers = answers;
            r.Save();
            r.App = Launch(profile, keys: true, new(env ?? []) { ["MANTLE_TEST_LAUNCHER_ANSWERS"] = r._file }, theme);
            r.H = LauncherHwnd(r.App);
            r.Win = Host.Uia.FromHandle(r.H);
            if (open) r.OpenIt();
            return r;
        }

        public void OpenIt(bool click = true)
        {
            Open(App, H);
            Assert.IsNotNull(Host.Until(() => El("q"), 5000), "no search line (q)");
            if (!click) return;
            Mouse.Click(Mid(El("q")!));                                     // the runner may refuse SetForegroundWindow; a real click gives it the keyboard
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == H, 3000), "a click on the search line did not give the launcher the keyboard");
            Thread.Sleep(200);
        }

        public AutomationElement? El(string id) => Win.FindFirstDescendant(cf => cf.ByAutomationId(id));
        public string Text(string id) => El(id)?.Properties.Name.ValueOrDefault ?? "";
        public string Typed => El("q")?.AsTextBox().Text ?? "";
        public string Hint => Text("hint");
        public List<string> Names => Rows(Win).Select(e => e.Properties.Name.ValueOrDefault ?? "").ToList();
        public string Sel => Selected(Win);
        public bool Up_ => Win32.IsWindowVisible(H);

        public void Press(VirtualKeyShort k, int times = 1) { for (int i = 0; i < times; i++) { Keyboard.Type(k); Thread.Sleep(40); } }
        public void Chord(params VirtualKeyShort[] k) => Keyboard.TypeSimultaneously(k);

        /// Replaces what is typed, and waits for the rows of the whole text.
        public void Type(string text)
        {
            Chord(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
            Keyboard.Type(text);
            Assert.IsTrue(Host.Until(() => Typed == text, 5000), $"typing \"{text}\" left \"{Typed}\" in the box\n" + Tail(Log));
        }

        public void Said(string needle, int ms = 5000) => Assert.IsTrue(Host.Until(() => Log.Contains(needle), ms, 40), $"the log never said \"{needle}\":\n" + Tail(Log));
        public void Is(Func<bool> f, string what, int ms = 5000) => Assert.IsTrue(Host.Until(f, ms, 40), what + "\nrows: " + string.Join(" / ", Names) + "\n" + Tail(Log));
        public int Times(string needle) => Count(Log, needle);

        public void Dispose() { App.Dispose(); try { File.Delete(_file); } catch (IOException) { } }
    }

    static Dictionary<string, object> Item(string id, string kind, string name, string sub = "", string? confirm = null, string? icon = null, string path = "") => new()
    {
        ["id"] = id, ["kind"] = kind, ["name"] = name, ["subtitle"] = sub, ["path"] = path == "" ? id : path,
        ["glyph"] = kind, ["iconKey"] = "", ["icon"] = icon!, ["confirm"] = confirm!, ["score"] = 100,
    };

    static object Found(params Dictionary<string, object>[] items) => FoundWith([Source("apps"), Source("commands"), Source("settings"), Source("power")], items);
    static object FoundWith(object[] sources, params Dictionary<string, object>[] items) => new { ok = true, result = new { items, sources } };
    static object Source(string name, string status = "ok", string reason = "") => new { name, count = 1, status, reason };

    static readonly Dictionary<string, object> Restart = Item("power:restart", "power", "Restart", "Close everything and start again", confirm: "Restart now?", path: "restart");

    [StructLayout(LayoutKind.Sequential)] struct MouseIn { public int Dx, Dy; public uint Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct InputIn { public uint Type; public MouseIn Mi; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, InputIn[] inputs, int size);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);

    /// Which window a click at that point would go to, printed: a click that does nothing says by itself what lay over the button.
    static void SayUnder(string what, System.Drawing.Point p)
    {
        IntPtr h = FrameProbe.TopAt(p.X, p.Y);
        Console.WriteLine($"under {what} at {p.X},{p.Y}: a {Win32.ClassOf(h)} window \"{Win32.Title(h)}\"");
    }

    /// A real pointer move in small steps: WinUI hears no pointer at all from a SetCursorPos jump (FlaUI's Mouse.MoveTo).
    static void PointTo(System.Drawing.Point p)
    {
        var from = Mouse.Position;
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        for (int i = 1; i <= 10; i++)
        {
            int x = from.X + (p.X - from.X) * i / 10, y = from.Y + (p.Y - from.Y) * i / 10;
            SendInput(1, [new InputIn { Mi = new MouseIn { Dx = (x * 65535 + sw / 2) / (sw - 1), Dy = (y * 65535 + sh / 2) / (sh - 1), Flags = 0x8001 } }], Marshal.SizeOf<InputIn>());
            Thread.Sleep(15);
        }
    }

    /// Wheel notches where the pointer is. FlaUI's Mouse.Scroll sends 0 for a turn down: a negative double cast to uint is 0 since .NET 9.
    static void Wheel(int notches) =>
        SendInput(1, [new InputIn { Mi = new MouseIn { Data = unchecked((uint)(notches * 120)), Flags = 0x0800 } }], Marshal.SizeOf<InputIn>());

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RC r);
    struct RC { public int L, T, R, B; public readonly int Cx => (L + R) / 2; public readonly int Cy => (T + B) / 2; }
    static RC Rect(IntPtr h) { GetWindowRect(h, out var r); return r; }
    static bool ClickThrough(IntPtr h) => (GetWindowLongPtrW(h, -20).ToInt64() & 0x20) != 0;
    static double FirstFrame(string log) => Regex.Matches(log, @"first frame with rows ([\d.]+) ms") is { Count: > 0 } m ? double.Parse(m[^1].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : -1;
}
