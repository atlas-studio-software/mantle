using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Switcher;

/// <summary>
/// The sidecar's Alt+Tab with keys pressed through Windows, real windows and real switches. The hook ignores every injected
/// key on purpose, and a runner has no hand on a keyboard, so the tests build a COPY of the sidecar in a temp folder whose
/// one changed condition also takes an injected key that carries this test's own mark; an unmarked key is still ignored.
/// <para>What this proves: the hook, its key rules, the window list and the switch. What it does not: the shipped file with
/// a physical key, and the hook together with Mantle's window (SwitcherSurfaceTests plays the hook's events into that).</para>
/// <para>CI ONLY: MANTLE_UITEST_LOCAL does not open this one. It presses Alt+Tab and puts up a keyboard hook.</para>
/// </summary>
[TestClass]
public class SwitcherRealKeysTests
{
    const ushort Tab = 0x09, Shift = 0x10, Ctrl = 0x11, Escape = 0x1B, K = 0x4B, D = 0x44, F4 = 0x73, LWin = 0x5B, Alt = 0xA4 /* left */;
    const long Mark = 0x4D4E5431;
    const string Condition = "if ((flags & (Win32.LLKHF_INJECTED | Win32.LLKHF_LOWER_IL_INJECTED)) == 0) {";
    const string Marked = "if ((flags & (Win32.LLKHF_INJECTED | Win32.LLKHF_LOWER_IL_INJECTED)) == 0 || Marshal.ReadIntPtr(lParam, 16).ToInt64() == 0x4D4E5431L) {";

    [StructLayout(LayoutKind.Sequential)] struct KeyIn { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; public uint Pad1, Pad2; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public KeyIn Key; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, Input[] inputs, int size);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SetWindowTextW")] static extern bool SetWindowText(IntPtr h, string text);

    static bool Held(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// One key event. A marked one is seen by the test's hook as if a hand had pressed it.
    static void Key(ushort vk, bool down, bool marked = true)
    {
        var i = new Input[] { new() { Type = 1, Key = new KeyIn { Vk = vk, Flags = down ? 0u : 2u, Extra = new IntPtr(marked ? Mark : 0) } } };
        Assert.AreEqual(1u, SendInput(1, i, Marshal.SizeOf<Input>()), "Windows took no key event");
    }

    static void Tap(ushort vk, bool marked = true) { Key(vk, true, marked); Key(vk, false, marked); }

    static void LetGo()
    {
        foreach (var vk in new[] { Tab, Shift, Ctrl, Alt, LWin }) if (Held(vk)) Key(vk, false, marked: false);
    }

    static void OnlyOnARunner()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")))
            Assert.Inconclusive("refused: this test presses the real Alt+Tab and puts up a keyboard hook, so it runs only on a CI runner");
        Host.Guard();
    }

    static string? _exe, _dir;

    /// The sidecar built from a temp copy of its own sources, once for the class.
    static string Exe()
    {
        if (_exe != null) return _exe;
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "sidecar", "Hotkey.cs"))) root = root.Parent;
        Assert.IsNotNull(root, "no sidecar/Hotkey.cs above " + AppContext.BaseDirectory);
        _dir = Directory.CreateTempSubdirectory("mantle-keys-").FullName;
        string src = Path.Combine(root.FullName, "sidecar");
        foreach (var f in Directory.GetFiles(src, "*.cs").Append(Path.Combine(src, "build.ps1"))) File.Copy(f, Path.Combine(_dir, Path.GetFileName(f)));
        string hot = Path.Combine(_dir, "Hotkey.cs"), text = File.ReadAllText(hot);
        Assert.AreEqual(2, text.Split(Condition).Length, "the hook's injected-key condition is no longer in Hotkey.cs exactly once: this test has to follow it");
        File.WriteAllText(hot, text.Replace(Condition, Marked));
        string exe = Path.Combine(_dir, "out", "Mantle.KeysTest.exe");
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = _dir };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(_dir, "build.ps1"), "-NoUnion", "-Out", exe }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string said = p.StandardOutput.ReadToEnd();
        Assert.IsTrue(p.WaitForExit(120000) && p.ExitCode == 0 && File.Exists(exe), "the sidecar's copy did not build:\n" + said);
        return _exe = exe;
    }

    /// The sidecar's copy, running with its hook up.
    sealed class Hook : IDisposable
    {
        readonly Process _p;
        readonly StreamWriter _in;
        readonly List<JsonObject> _said = new();
        int _id;

        public Hook()
        {
            var psi = new ProcessStartInfo(Exe()) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            psi.ArgumentList.Add("--parent-pid=" + Environment.ProcessId);
            _p = new Process { StartInfo = psi };
            _p.OutputDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                try { if (JsonNode.Parse(e.Data) is JsonObject o) lock (_said) _said.Add(o); } catch (JsonException) { }
            };
            _p.Start();
            Host.Track(_p);
            _p.BeginOutputReadLine();
            _in = new StreamWriter(_p.StandardInput.BaseStream, new System.Text.UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            Until(0, o => (string?)o["ev"] == "ready", "the sidecar never said it was ready", 20000);
            Take(altTab: true);
        }

        public int Mark { get { lock (_said) return _said.Count; } }
        public List<JsonObject> Since(int from) { lock (_said) return _said.Skip(from).ToList(); }
        public List<JsonObject> Switcher(int from) => Since(from).Where(o => (string?)o["ev"] == "switcher" && (string?)o["op"] != "hook").ToList();

        public JsonObject Until(int from, Func<JsonObject, bool> which, string otherwise, int ms = 5000)
        {
            JsonObject? got = null;
            Host.Until(() => (got = Since(from).FirstOrDefault(which)) != null, ms, 10);
            Assert.IsNotNull(got, otherwise + "\nwhat the hook said:\n" + string.Join("\n", Switcher(from).Select(o => o.ToJsonString()).TakeLast(12)));
            return got;
        }

        public JsonObject Op(int from, string op, string otherwise) => Until(from, o => (string?)o["ev"] == "switcher" && (string?)o["op"] == op, otherwise);

        public JsonObject Call(JsonObject cmd)
        {
            int id = ++_id, from = Mark;
            cmd["id"] = id;
            _in.WriteLine(cmd.ToJsonString());
            var r = Until(from, o => o["ev"] is null && (int?)o["id"] == id, "no answer to " + cmd.ToJsonString());
            Assert.AreEqual(true, (bool?)r["ok"], "refused: " + r.ToJsonString());
            return r["result"] as JsonObject ?? new JsonObject();
        }

        public void Take(bool altTab)
        {
            Call(new JsonObject { ["cmd"] = "hotkey", ["altTab"] = altTab, ["winKeys"] = altTab });
            var s = Call(new JsonObject { ["cmd"] = "hotkey", ["op"] = "status" });
            Assert.AreEqual(altTab, (bool?)s["altTab"], "the hook's Alt+Tab: " + s.ToJsonString());
        }

        bool _ended;

        public void Dispose()
        {
            if (_ended) return;
            _ended = true;
            LetGo();
            try { _in.WriteLine("{\"id\":9999,\"cmd\":\"quit\"}"); if (!_p.WaitForExit(4000)) _p.Kill(); } catch (Exception e) when (e is IOException or InvalidOperationException) { }
            _p.Dispose();
        }
    }

    static Host.Fixture Window(string title, int x, int y) => new(title, x, y, exe: x < 400 ? Host.Fixture.Native : Host.Fixture.NativeB);

    /// A real click makes the window the active one, as a person would.
    static void Focus(Host.Fixture f)
    {
        var r = Host.Uia.FromHandle(f.Hwnd).BoundingRectangle;
        Assert.IsTrue(Host.Until(() => { if (Win32.GetForegroundWindow() == f.Hwnd) return true; ZOrder.Click(r.X + r.Width / 2, r.Y + r.Height / 2); Thread.Sleep(150); return Win32.GetForegroundWindow() == f.Hwnd; }, 5000),
            "a click did not activate " + f.Title);
        Thread.Sleep(120);
    }

    static void InFront(Host.Fixture f, string what) =>
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == f.Hwnd, 4000, 20), $"{what}: {f.Title} is not the active window");

    static List<string> Handles(JsonObject ev) => ((JsonArray)ev["list"]!).Select(w => (string)w!["hwnd"]!).ToList();
    static string Id(Host.Fixture f) => f.Hwnd.ToInt64().ToString();

    /// Alt down and one Tab: the list the hook opened with.
    static JsonObject Hold(Hook hook, out int from)
    {
        from = hook.Mark;
        Key(Alt, true);
        Tap(Tab);
        return hook.Op(from, "open", "Alt+Tab opened nothing");
    }

    /// With Alt held, Tab until that window is the chosen one.
    static void StepTo(Hook hook, JsonObject open, Host.Fixture f)
    {
        int want = Handles(open).IndexOf(Id(f)), sel = (int)open["sel"]!, n = Handles(open).Count;
        Assert.IsTrue(want >= 0, f.Title + " is not in the list");
        for (int i = 0; i < n && sel != want; i++)
        {
            int at = hook.Mark;
            Tap(Tab);
            sel = (int)hook.Op(at, "move", "Tab did not move the choice")["sel"]!;
        }
        Assert.AreEqual(want, sel, "Tab never reached " + f.Title);
    }

    static void Switched(Hook hook, int from, Host.Fixture to, string what)
    {
        var a = hook.Op(from, "activated", what + ": no switch was reported");
        Assert.AreEqual(true, (bool?)a["ok"], what + ": " + a.ToJsonString());
        InFront(to, what);
    }

    /// Alt is up for Windows too: a letter arrives as a plain letter, not as a menu key.
    static void NothingStuck(Hook hook, Host.Fixture front)
    {
        Assert.IsFalse(Held(0x12) || Held(Tab) || Held(Shift), "a key is still down");
        int had = front.Keys.Count(k => k == K), at = hook.Mark;
        Tap(K);
        Assert.IsTrue(Host.Until(() => front.Keys.Count(k => k == K) == had + 1, 3000, 20), "a plain letter did not reach " + front.Title);
        Thread.Sleep(150);
        Assert.AreEqual(0, hook.Switcher(at).Count, "the hook still thinks a switcher is up");
    }

    [TestInitialize]
    public void Setup() => OnlyOnARunner();

    [TestCleanup]
    public void Cleanup() { if (_exe != null) LetGo(); Host.KillAll(); }

    [ClassCleanup]
    public static void Done()
    {
        if (_dir != null) try { Directory.Delete(_dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [TestMethod]
    public void A_quick_tap_goes_to_the_last_window_and_a_second_one_comes_back()
    {
        using var hook = new Hook();
        using var a = Window("Alpha", 40, 60);
        using var b = Window("Bravo", 480, 60);
        Focus(a); Focus(b);
        for (int i = 0; i < 4; i++)
        {
            int from = hook.Mark;
            Key(Alt, true); Tap(Tab); Key(Alt, false);
            Switched(hook, from, i % 2 == 0 ? a : b, "tap " + (i + 1));
        }
        NothingStuck(hook, b);
    }

    [TestMethod]
    public void Holding_Alt_steps_through_the_windows_Shift_steps_back_and_letting_go_switches()
    {
        using var hook = new Hook();
        using var a = Window("Alpha", 40, 60);
        using var b = Window("Bravo", 480, 60);
        using var c = Window("Charlie", 40, 380);
        Focus(a); Focus(b); Focus(c);
        var open = Hold(hook, out int from);
        CollectionAssert.AreEqual(new[] { Id(c), Id(b), Id(a) }, Handles(open).Take(3).ToArray(), "most recent first");
        Assert.AreEqual(1, (int)open["sel"]!, "the previous window is the first choice");

        int at = hook.Mark;
        Tap(Tab);
        Assert.AreEqual(2, (int)hook.Op(at, "move", "Tab did not move")["sel"]!, "Tab");
        at = hook.Mark;
        Key(Shift, true); Tap(Tab); Key(Shift, false);
        Assert.AreEqual(1, (int)hook.Op(at, "move", "Shift+Tab did not move")["sel"]!, "Shift+Tab");
        at = hook.Mark;
        Tap(Tab);
        hook.Op(at, "move", "Tab did not move after Shift was let go");
        InFront(c, "nothing switches while Alt is held");
        Key(Alt, false);
        Switched(hook, from, a, "letting go on the third window");

        // Shift+Alt+Tab from the start begins at the far end
        from = hook.Mark;
        Key(Alt, true); Key(Shift, true); Tap(Tab); Key(Shift, false);
        open = hook.Op(from, "open", "Shift+Alt+Tab opened nothing");
        Assert.AreEqual(Handles(open).Count - 1, (int)open["sel"]!, "Shift+Alt+Tab starts at the end of the list");
        Tap(Escape); Key(Alt, false);
        hook.Op(from, "cancel", "Escape did not close it");
        NothingStuck(hook, a);
    }

    [TestMethod]
    public void Escape_leaves_you_where_you_were()
    {
        using var hook = new Hook();
        using var a = Window("Alpha", 40, 60);
        using var b = Window("Bravo", 480, 60);
        Focus(a); Focus(b);
        Hold(hook, out int from);
        Tap(Escape);
        Assert.AreEqual("Esc", (string?)hook.Op(from, "cancel", "Escape did not close it")["why"]);
        Key(Alt, false);
        Thread.Sleep(400);
        InFront(b, "after Escape");
        Assert.IsFalse(hook.Switcher(from).Any(o => (string?)o["op"] is "commit" or "activated"), "letting go after Escape switched anyway");
        Assert.IsFalse(b.Keys.Contains(Escape), "the Escape that closed the switcher also reached the window under it");
        NothingStuck(hook, b);
    }

    [TestMethod]
    public void A_minimised_window_comes_back_when_it_is_chosen()
    {
        using var hook = new Hook();
        using var a = Window("Alpha", 40, 60);
        using var b = Window("Bravo", 480, 60);
        Focus(a); Focus(b);
        ShowWindow(a.Hwnd, 6 /* SW_MINIMIZE */);
        Assert.IsTrue(Host.Until(() => Win32.IsIconic(a.Hwnd), 3000), "the window did not minimise");
        Focus(b);
        var open = Hold(hook, out int from);
        var it = ((JsonArray)open["list"]!).Single(w => (string?)w!["hwnd"] == Id(a))!;
        Assert.AreEqual(true, (bool?)it["minimized"], "the list does not say it is minimised: " + it.ToJsonString());
        StepTo(hook, open, a);
        Key(Alt, false);
        Switched(hook, from, a, "choosing a minimised window");
        Assert.IsFalse(Win32.IsIconic(a.Hwnd), "it is the active window and still minimised");
    }

    [TestMethod]
    public void A_window_that_closes_leaves_the_open_list_and_every_later_one()
    {
        using var hook = new Hook();
        using var a = Window("Alpha", 40, 60);
        using var b = Window("Bravo", 480, 60);
        using var c = Window("Charlie", 40, 380);
        Focus(a); Focus(b); Focus(c);
        var open = Hold(hook, out int from);
        CollectionAssert.Contains(Handles(open), Id(b));
        string gone = Id(b);
        b.Dispose();
        hook.Until(from, o => (string?)o["op"] == "windows" && !Handles(o).Contains(gone), "a window closed and the open list kept it");
        Tap(Escape); Key(Alt, false);
        hook.Op(from, "cancel", "Escape did not close it");

        open = Hold(hook, out from);
        CollectionAssert.DoesNotContain(Handles(open), gone, "a closed window is offered again");
        StepTo(hook, open, a);
        Key(Alt, false);
        Switched(hook, from, a, "switching past a closed window");
    }

    [TestMethod]
    public void A_window_that_opens_is_renamed_or_minimised_while_Alt_is_held_is_told_within_a_moment()
    {
        using var hook = new Hook();
        using var a = Window("Alpha", 40, 60);
        using var b = Window("Bravo", 480, 60);
        Focus(a); Focus(b);
        var open = Hold(hook, out int from);
        long seq = (long)open["seq"]!;
        JsonObject? It(JsonObject o, string id) => (string?)o["op"] == "windows" && (long?)o["seq"] == seq
            ? ((JsonArray)o["list"]!).FirstOrDefault(w => (string?)w!["hwnd"] == id) as JsonObject : null;

        int at = hook.Mark;
        Assert.IsTrue(SetWindowText(a.Hwnd, "Alpha renamed"), "Windows did not rename the test's own window");
        hook.Until(at, o => (string?)It(o, Id(a))?["title"] == "Alpha renamed", "a new name was not told to the open list", 2000);
        at = hook.Mark;
        ShowWindow(a.Hwnd, 6 /* SW_MINIMIZE */);
        hook.Until(at, o => (bool?)It(o, Id(a))?["minimized"] == true, "a window was minimised and the open list was not told", 2000);
        at = hook.Mark;
        using var c = Window("Charlie", 40, 380);
        hook.Until(at, o => It(o, Id(c)) != null, "a window opened and the open list has no tile for it", 3000);
        Assert.IsTrue(Held(Alt), "Alt did not stay down for the whole of it");

        Tap(Escape); Key(Alt, false);
        hook.Op(from, "cancel", "Escape did not close it");
        at = hook.Mark;
        SetWindowText(b.Hwnd, "Bravo renamed");
        Thread.Sleep(700);                                                 // longer than the half second an open list has
        Assert.IsFalse(hook.Since(at).Any(o => (string?)o["op"] == "windows"), "a list was still sent after the switcher closed");
    }

    [TestMethod]
    public void Alt_let_go_at_any_moment_of_the_show_never_leaves_a_key_or_a_session_behind()
    {
        using var hook = new Hook();
        using var a = Window("Alpha", 40, 60);
        using var b = Window("Bravo", 480, 60);
        Focus(a); Focus(b);
        // the show is due 100 ms after the key: before it, on it and after it, and with Tab let go last
        foreach (int hold in new[] { 0, 5, 40, 90, 100, 110, 160, 300 })
        {
            int from = hook.Mark;
            Key(Alt, true); Key(Tab, true);
            if (hold > 0) Thread.Sleep(hold);
            Key(Alt, false); Key(Tab, false);
            var c = hook.Op(from, "commit", $"Alt let go after {hold} ms ended nothing");
            hook.Until(from, o => (string?)o["op"] == "activated" && (long?)o["seq"] == (long?)c["seq"], $"no switch after {hold} ms");
            Thread.Sleep(80);
            var front = Win32.GetForegroundWindow() == a.Hwnd ? a : b;
            InFront(front, $"after {hold} ms");
            NothingStuck(hook, front);
        }
    }

    [TestMethod]
    public void Win_N_and_Win_A_are_told_to_the_bar_and_Windows_opens_nothing()
    {
        using var hook = new Hook();
        using var a = Window("Alpha", 40, 60);
        Focus(a);
        foreach (var (vk, name) in new[] { ((ushort)0x4E, "n"), ((ushort)0x41, "a") })
        {
            int from = hook.Mark;
            Key(LWin, true); Tap(vk); Key(LWin, false);
            Assert.AreEqual(name, (string?)hook.Op(from, "winkey", "Win+" + name + " was not told")["key"]);
            Thread.Sleep(600);
            InFront(a, "Win+" + name + " let Windows open something too");
        }
        NothingStuck(hook, a);
    }

    [TestMethod]
    public void With_the_hook_told_to_let_go_Alt_Tab_is_Windows_own_again()
    {
        using var a = Window("Alpha", 40, 60);
        using var b = Window("Bravo", 480, 60);
        void Own(string what)
        {
            Focus(a); Focus(b);
            Key(Alt, true); Thread.Sleep(40); Tap(Tab); Thread.Sleep(40); Key(Alt, false);
            Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == a.Hwnd, 4000, 30), what);
        }
        try { Own("x"); }
        catch (AssertFailedException) { Assert.Inconclusive("Windows' own Alt+Tab does not switch on this runner even with no hook, so there is nothing to compare with"); }

        using var hook = new Hook();
        Focus(a); Focus(b);
        int from = hook.Mark;
        Key(Alt, true); Tap(Tab); Key(Alt, false);
        Switched(hook, from, a, "with the hook on");

        hook.Take(altTab: false);
        from = hook.Mark;
        Own("Alt+Tab did nothing after Mantle gave it back");
        Assert.AreEqual(0, hook.Switcher(from).Count, "the hook still took Alt+Tab after it was told to let go");

        // and when the whole process is gone
        hook.Take(altTab: true);
        hook.Dispose();
        Own("Alt+Tab did nothing after the sidecar ended");
    }

    [TestMethod]
    public void A_window_on_another_virtual_desktop_is_not_offered()
    {
        using var hook = new Hook();
        using var a = Window("Alpha", 40, 60);
        Focus(a);
        bool made = false;
        try
        {
            // unmarked, so the hook leaves these to Windows
            Key(Ctrl, true, false); Key(LWin, true, false); Tap(D, false); Key(LWin, false, false); Key(Ctrl, false, false);
            made = Host.Until(() => FrameProbe.Cloaked(a.Hwnd), 5000);
            if (!made) Assert.Inconclusive("this runner made no second desktop for Ctrl+Win+D");
            using var b = Window("Bravo", 480, 60);
            Focus(b);
            var open = Hold(hook, out int from);
            var got = Handles(open);
            Tap(Escape); Key(Alt, false);
            hook.Op(from, "cancel", "Escape did not close it");
            CollectionAssert.Contains(got, Id(b), "this desktop's window");
            CollectionAssert.DoesNotContain(got, Id(a), "the other desktop's window is in the list");
        }
        finally
        {
            LetGo();
            if (made) { Key(Ctrl, true, false); Key(LWin, true, false); Tap(F4, false); Key(LWin, false, false); Key(Ctrl, false, false); Host.Until(() => !FrameProbe.Cloaked(a.Hwnd), 5000); }
        }
    }
}
