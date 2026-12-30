using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using Mantle.UiTests.Desktop;
using Microsoft.Win32;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.HostTests;

/// <summary>The three pictures of the public page: Mantle as the shell of the throwaway cloud PC, dark, on one of its own photos,
/// with nothing of anybody's in sight. A picture is saved only when what it shows is up, drawn and free of the PC's names.</summary>
[TestClass]
public class ReadmePicturesTests
{
    const string Photo = "builtin:night-fjord", Launcher = "Mantle launcher", TaskMgr = "Mantle Task Manager", Toasts = "Mantle notifications";
    static readonly Size Screen = new(1920, 1080);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? cls, string? title);

    [TestMethod]
    [Timeout(480000)]
    public void The_three_pictures_of_the_public_page()
    {
        LiveShell.CloudOnly();          // before anything of the PC is touched
        Win32.DpiAware();
        bool icons = DesktopLiveTests.IconsShown();
        var hidden = new List<IntPtr>();
        var apps = new List<Process>();
        string? listen = null;
        var helper = new List<string>();
        (int Start, bool Late)? search = null;
        try
        {
            HelperBeside(helper);
            search = SearchOn();
            listen = NotificationAccess("Allow");
            Assert.AreEqual(0, ScreenSize.Set(Screen), "the screen does not take " + Screen);
            Assert.IsTrue(Host.Until(() => FrameProbe.ScreenW == Screen.Width && FrameProbe.ScreenH == Screen.Height, 5000), "the screen did not become " + Screen);
            DesktopLiveTests.ShowIcons(false);
            foreach (var h in Others()) { hidden.Add(h); ShowWindow(h, 0 /* SW_HIDE */); }
            foreach (string exe in new[] { "notepad.exe", "mspaint.exe" }) OpenSmall(exe, apps);

            using var m = new LiveShell("readme", profile: Profile);
            Host.LogContains(() => m.Log, "desktop: under the icons", "the layer never went under the icons", 30000);
            Host.LogContains(() => m.Log, "desktop: panes (physical px on screen)", "the widgets were never laid out", 15000);
            Host.LogContains(() => m.Log, $"wallpaper {Photo}: a picture of", "Mantle's photo was never drawn", 30000);
            var parts = new Parts();
            // Windows' desktop in front, as after a click on it: the top bar says so, and none of the apps on the bar is the active one
            Hand.Click(1000, 500);
            Host.Until(() => Win32.PidOf(Win32.GetForegroundWindow()) == Win32.PidOf(GetShellWindow()), 5000);
            IntPtr mark = WithoutMark(m);
            try
            {
                parts.Do("desktop", () => Desktop(m));
                parts.Do("launcher", () => LauncherOverIt(m));
                parts.Do("task manager", () => Performance(m));
            }
            finally { if (mark != IntPtr.Zero) ShowWindow(mark, 8 /* SW_SHOWNA */); }
            parts.Judge();
        }
        finally
        {
            foreach (var p in apps) Host.Kill(p);
            foreach (var h in hidden) ShowWindow(h, 8 /* SW_SHOWNA */);
            ScreenSize.Back();
            if (listen != null) NotificationAccess(listen);
            if (search is { } was) SearchBack(was);
            // the helper ends with Mantle, a moment after it
            foreach (string f in helper)
                if (!Host.Until(() => { try { File.Delete(f); return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } }, 10000))
                    Console.WriteLine("the copied " + Path.GetFileName(f) + " could not be deleted");
            try { DesktopLiveTests.ShowIcons(icons); } catch (AssertFailedException e) { Console.WriteLine(e.Message); }
        }
    }

    /// An installed Mantle has its helper beside it; a checkout has it in sidecar\bin, where Mantle takes it for another Mantle's.
    /// Copies what isn't there, and lists it as it goes.
    static void HelperBeside(List<string> copied)
    {
        string own = Path.GetDirectoryName(Host.ExePath)!, bin = Path.Combine(Host.RepoRoot, "sidecar", "bin");
        if (File.Exists(Path.Combine(own, "Mantle.Sidecar.exe"))) return;
        Assert.IsTrue(File.Exists(Path.Combine(bin, "Mantle.Sidecar.exe")), "this checkout has no helper in sidecar\\bin");
        foreach (string f in Directory.GetFiles(bin))
        {
            string to = Path.Combine(own, Path.GetFileName(f));
            if (File.Exists(to)) continue;
            copied.Add(to);
            File.Copy(f, to);
        }
        Console.WriteLine("beside MantleNative.exe for this test: " + string.Join(", ", copied.Select(Path.GetFileName)));
    }

    /// Windows Search runs on most PCs and is off on the cloud PC: on for the pictures. What it was, or null when it was left alone.
    static (int Start, bool Late)? SearchOn()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WSearch");
        if (k?.GetValue("Start") is not int start) { Console.WriteLine("this PC has no Windows Search"); return null; }
        if (SearchState() == 4 /* running */) return null;
        bool late = k.GetValue("DelayedAutostart") is 1;
        string said = Sc("config", "WSearch", "start=", "demand") + Sc("start", "WSearch");
        if (!Host.Until(() => SearchState() == 4, 30000, 500)) Console.WriteLine("Windows Search did not start: " + Regex.Replace(said, @"\s+", " "));
        return (start, late);
    }

    static void SearchBack((int Start, bool Late) was)
    {
        string said = Sc("stop", "WSearch");
        bool down = Host.Until(() => SearchState() == 1 /* stopped */, 30000, 500);
        said += Sc("config", "WSearch", "start=", was.Start switch { 2 => was.Late ? "delayed-auto" : "auto", 4 => "disabled", _ => "demand" });
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WSearch");
        if (!down || k?.GetValue("Start") is not int now || now != was.Start) Console.WriteLine("Windows Search is not as it was: " + Regex.Replace(said, @"\s+", " "));
    }

    static int SearchState() => Regex.Match(Sc("query", "WSearch"), @"STATE\s*:\s*(\d)") is { Success: true } s ? int.Parse(s.Groups[1].Value) : 0;

    static string Sc(params string[] args)
    {
        LiveShell.CloudOnly();          // never a service of a PC somebody uses
        var psi = new ProcessStartInfo("sc.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string said = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return said;
    }

    /// Windows writes "Test Mode" and its edition into the window of its desktop icons, over Mantle's layer. That window goes down
    /// for the pictures; it stays up (zero) when Mantle's layer does not stay on the screen without it.
    static IntPtr WithoutMark(LiveShell m)
    {
        IntPtr view = FindWindowExW(GetShellWindow(), IntPtr.Zero, "SHELLDLL_DefView", null);
        if (view == IntPtr.Zero) { Console.WriteLine("the window of Windows' icons was not found: its words stay in the pictures"); return view; }
        static byte[] Sky() => Win32.Grab(600, 100, 1200, 700);
        var before = Sky();
        ShowWindow(view, 0 /* SW_HIDE */);
        Thread.Sleep(1500);
        var after = Sky();
        long sum = 0;
        for (int i = 0; i < before.Length; i += 4) sum += Math.Abs(before[i + 1] - after[i + 1]);
        double moved = sum / (before.Length / 4.0);
        bool stays = moved < 3 && DesktopLiveTests.Layer(m) is var l && l != IntPtr.Zero && Win32.IsWindowVisible(l);
        Console.WriteLine($"the window of Windows' icons is hidden; the photo changed by {moved:0.0}: Mantle's layer {(stays ? "stays" : "goes with it, so that window is shown again")}");
        if (stays) return view;
        ShowWindow(view, 8 /* SW_SHOWNA */);
        return IntPtr.Zero;
    }

    static void Desktop(LiveShell m)
    {
        IntPtr layer = IntPtr.Zero, bar = IntPtr.Zero, top = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => (layer = DesktopLiveTests.Layer(m)) != IntPtr.Zero && Win32.IsWindowVisible(layer), 10000), "the desktop layer is not shown");
        // the bottom bar hides at rest and stays up while the pointer is at the edge: here, left of the dock, no button lights up
        FrameProbe.MoveTo(500, Screen.Height - 1);
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(bar = FrameProbe.Find(m.Proc.Id, BarApp.WindowTitle)), 15000), "the bar is not shown");
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(top = FrameProbe.Find(m.Proc.Id, "Mantle top bar")), 15000), "the top bar is not shown");
        Assert.IsTrue(Host.Until(() => Host.AppButtons(Host.Uia.FromHandle(bar)).Any(), 15000), "the bar has no apps");
        Assert.IsTrue(Host.Until(() => Texts(layer).Any(t => Regex.IsMatch(t, @"^\d{1,2}:\d\d")), 15000), "the desktop has no clock");
        Assert.IsTrue(Host.Until(() => Host.Uia.FromHandle(top).FindFirstDescendant(cf => cf.ByAutomationId("topbar.stat.cpu")) != null, 20000), "the top bar has no numbers");
        // what is still starting leaves the desktop's list of troubles by itself; what stays on it is said, and is in the picture
        string Strip() => Regex.Matches(m.Log, @"desktop: strip: [^\r\n]*").LastOrDefault()?.Value ?? "none";
        Host.Until(() => Strip().Contains("strip: hidden"), 30000);
        Console.WriteLine("the desktop's list of troubles: " + Strip());
        // a note of the start goes away by itself; the picture waits for it
        Assert.IsTrue(Host.Until(() => Win32.WindowsOf(m.Proc.Id, Toasts).All(h => FrameProbe.Cloaked(h) || Texts(h).Count == 0), 30000), "a notification stays on the screen");
        var over = Others().Where(h => !Win32.IsIconic(h)).Select(h => Win32.ClassOf(h) + " \"" + Win32.Title(h) + "\"").ToList();
        Assert.AreEqual(0, over.Count, "over the desktop: " + string.Join(", ", over));
        if (!Host.Until(() => Texts(top).Contains("Desktop"), 5000)) Console.WriteLine("the top bar does not say Desktop: " + string.Join(" | ", Texts(top)));
        if (!Host.Until(() => Texts(top).Any(t => Regex.IsMatch(t, @"\d ms\b")), 30000)) Console.WriteLine("no ping: " + string.Join(" | ", Texts(top)));
        foreach (var h in new[] { layer, bar, top }) Drawn(h);
        Host.Until(() => Texts(layer).Any(t => Regex.Match(t, @"(\d+) ?%") is { Success: true } p && int.Parse(p.Groups[1].Value) > 0), 30000);
        Console.WriteLine($"desktop: {string.Join(" | ", Texts(layer))} // {string.Join(" | ", Texts(top))}");
        Shot(m, "readme-desktop");
        Park();
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(bar), 10000), "the bar does not hide again");
    }

    static void LauncherOverIt(LiveShell m)
    {
        IntPtr h = IntPtr.Zero;
        Hand.Keys(Hand.Alt, 0x20 /* Space */);
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(m.Proc.Id, Launcher)), 10000), "Alt+Space did not open the launcher: " + Host.InFront(m.Proc));
        var win = Host.Uia.FromHandle(h);
        var q = Host.Until(() => win.FindFirstDescendant(cf => cf.ByAutomationId("q")), 5000);
        Assert.IsNotNull(q, "the launcher has no search line");
        bool Keys() => Host.Until(() => q!.Properties.HasKeyboardFocus.ValueOrDefault, 3000);
        if (!Keys())
        {
            var r = q!.BoundingRectangle;
            Hand.Click(r.X + r.Width / 2, r.Y + r.Height / 2);
            Assert.IsTrue(Keys(), "the search line does not have the keyboard: " + Host.InFront(m.Proc));
            Park();
        }
        List<string> Rows() => win.FindFirstDescendant(cf => cf.ByAutomationId("results"))?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)).Select(e => e.Properties.Name.ValueOrDefault ?? "").ToList() ?? [];
        // the list grows while the sources answer: a picture is of the one that has stopped changing. True when it did.
        string shown = "";
        bool Search(string word)
        {
            string old = shown, last = "";
            int same = 0;
            Hand.Keys(Hand.Ctrl, 0x41 /* A */);
            Keyboard.Type(word);
            Assert.IsTrue(Host.Until(() => q!.AsTextBox().Text == word, 5000), $"the search line holds \"{q!.AsTextBox().Text}\", not \"{word}\"");
            bool good = Host.Until(() => {
                var rows = Rows();
                string now = string.Join(" / ", rows);
                same = now == last ? same + 1 : 0;
                last = now;
                return same >= 5 && rows.Count > 0 && now != old;
            }, 15000, 200);
            shown = last;
            Console.WriteLine($"launcher \"{word}\"{(good ? "" : " (did not come to rest)")}: {last}");
            return good;
        }
        var bad = new List<string>();
        foreach (string word in new[] { "display", "sound", "power" })
        {
            // a word without a picture leaves the others theirs
            try
            {
                if (!Search(word)) bad.Add(word);
                Drawn(h);
                Shot(m, "readme-launcher-" + word);
            }
            catch (AssertFailedException e) { bad.Add($"{word} ({e.Message})"); }
        }
        // the Task Manager is opened the way the picture of the launcher suggests: by its name and Enter
        Assert.IsTrue(Search("task manager"), "no list for \"task manager\": " + shown);
        Assert.IsTrue(Rows()[0].StartsWith(TaskMgr, StringComparison.Ordinal), "the first row is not Mantle's Task Manager: " + shown);
        FrameProbe.Tap(0x0D /* Enter */);
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(h), 5000), "Enter did not close the launcher");
        Assert.AreEqual(0, bad.Count, "no good list for: " + string.Join(", ", bad));
    }

    static void Performance(LiveShell m)
    {
        IntPtr h = IntPtr.Zero;
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(h = FrameProbe.Find(m.Proc.Id, TaskMgr)), 15000), "the launcher's row did not open Mantle's Task Manager: " + Host.InFront(m.Proc));
        var win = Host.Uia.FromHandle(h);
        AutomationElement? El(string id) => win.FindFirstDescendant(cf => cf.ByAutomationId(id));
        string Text(string id) => El(id)?.Properties.Name.ValueOrDefault ?? "";
        string Status(string id) => El(id)?.Properties.ItemStatus.ValueOrDefault ?? "";
        var page = Host.Until(() => El("taskmgr.rail.performance"), 15000);
        Assert.IsNotNull(page, "the Task Manager has no Performance page");
        Drawn(h);                       // it has stopped moving, so the button is where it says it is
        var at = page!.BoundingRectangle;
        Hand.Click(at.X + at.Width / 2, at.Y + at.Height / 2);
        Assert.IsTrue(Host.Until(() => Status("taskmgr.rail.performance") == "open" && Text("taskmgr.perf.title").StartsWith("CPU"), 10000), "the Performance page did not open on the CPU");
        Park();
        Assert.AreNotEqual("open", Status("taskmgr.rail.users"), "the page with people's names is shown");
        Assert.IsTrue(Host.Until(() => Win32.GetForegroundWindow() == h, 3000), "the Task Manager is not in front: " + Host.InFront(m.Proc));
        Assert.IsTrue(win.FindAllDescendants().Any(e => (e.Properties.AutomationId.ValueOrDefault ?? "").StartsWith("taskmgr.perf.graph.")), "the page has no graph");
        // a minute of numbers, or what comes in 40 seconds, so that the graph has a line to show
        var seen = new HashSet<string>();
        Host.Until(() => { if (Text("taskmgr.perf.big.Up time") is { Length: > 0 } t) seen.Add(t); return seen.Count >= 60; }, 40000, 250);
        Assert.IsTrue(seen.Count >= 10, $"the numbers moved {seen.Count} times only");
        Drawn(h);
        var words = Texts(h);
        Console.WriteLine($"task manager, after {seen.Count} new numbers: {string.Join(" | ", words)}");
        Assert.IsNull(words.FirstOrDefault(t => t.StartsWith("not saved:", StringComparison.OrdinalIgnoreCase)), "the Task Manager says that something is not saved");
        Shot(m, "readme-task-manager");
    }

    /// Dark (in the shared look too: a missing one starts Mantle on Match Windows), on Mantle's own photo, nothing brought over
    /// from another wallpaper program.
    static void Profile(string dir)
    {
        File.WriteAllText(Path.Combine(dir, "theme.json"), "{\"mode\":\"dark\"}");
        string look = Path.Combine(Path.GetDirectoryName(dir)!, "look-sync");
        Directory.CreateDirectory(look);
        const string Glass = "{\"blurPx\":0,\"dim\":0.2,\"panel\":0}";
        File.WriteAllText(Path.Combine(look, "look.json"),
            "{\"schema\":1,\"rev\":3,\"writer\":{\"app\":\"mantle\",\"instance\":\"uitest-seed\",\"pid\":1,\"at\":\"2026-01-02T03:04:05.000Z\"},\"look\":{"
            + "\"theme\":{\"v\":\"dark\",\"rev\":3,\"by\":\"mantle\"},\"accent\":{\"v\":{\"hue\":null},\"rev\":2,\"by\":\"mantle\"},"
            + "\"glass\":{\"v\":{\"dark\":" + Glass + ",\"light\":" + Glass + ",\"render\":\"picture\"},\"rev\":1,\"by\":\"mantle\"}}}");
        Directory.CreateDirectory(Path.Combine(dir, "wallpapers"));
        File.WriteAllText(Path.Combine(dir, "wallpapers", "library.json"),
            "{\"version\":1,\"selected\":\"" + Photo + "\",\"items\":[],\"removed\":[],\"lively\":{\"importedAt\":\"2026-03-04T12:00:00.000Z\"}}");
    }

    /// Windows' "Let apps access your notifications": on for most people, off on the cloud PC. Gives back what it was.
    static string NotificationAccess(string to)
    {
        using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\userNotificationListener");
        string was = k.GetValue("Value") as string ?? "";
        if (to == "") k.DeleteValue("Value", false); else k.SetValue("Value", to);
        return was;
    }

    /// Near the left edge at mid-height: no widget and no window of these pictures is there, and the bottom bar hides again.
    static void Park() => FrameProbe.MoveTo(24, Screen.Height / 2);

    /// Windows that a person would see, but Mantle's and those of Windows' own desktop and taskbar.
    static List<IntPtr> Others()
    {
        int shell = Win32.PidOf(GetShellWindow());
        return Win32.VisibleTitled().Where(h => !FrameProbe.Cloaked(h) && Win32.PidOf(h) != shell && Win32.ClassOf(h) != "Windows.UI.Core.CoreWindow" && !Win32.Title(h).StartsWith("Mantle", StringComparison.Ordinal)
            && FrameProbe.GetWindowRect(h, out var r) && (Win32.IsIconic(h) || r.Right - r.Left > 1 && r.Bottom - r.Top > 1)).ToList();
    }

    /// One of Windows' own apps with nothing in it, down on the bar. A PC without it has one app less in the picture.
    static void OpenSmall(string exe, List<Process> apps)
    {
        var before = Others().ToHashSet();
        var since = DateTime.Now;
        try { apps.Add(Host.Track(Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!)); }
        catch (System.ComponentModel.Win32Exception e) { Console.WriteLine($"{exe} is not on this PC ({e.NativeErrorCode})"); return; }
        if (!Host.Until(() => Others().Any(h => !before.Contains(h)), 20000)) { Console.WriteLine(exe + " showed no window"); return; }
        // an app that is still starting may bring its window up again: down until it has stayed down for two seconds
        int down = 0;
        Assert.IsTrue(Host.Until(() => {
            var up = Others().Where(h => !before.Contains(h) && !Win32.IsIconic(h)).ToList();
            foreach (var h in up) ShowWindow(h, 7 /* SW_SHOWMINNOACTIVE */);
            down = up.Count == 0 ? down + 1 : 0;
            return down >= 10;
        }, 20000, 200), exe + " does not stay down on the bar");
        foreach (var h in Others().Where(h => !before.Contains(h)))
        {
            // the window may be another process's than the one started
            int pid = Win32.PidOf(h);
            if (apps.Any(a => a.Id == pid)) continue;
            var p = Process.GetProcessById(pid);
            if (p.StartTime >= since) apps.Add(Host.Track(p));
        }
    }

    /// The window has something on it and has stopped moving (a number or a graph may go on changing).
    static void Drawn(IntPtr h)
    {
        FrameProbe.GetWindowRect(h, out var w);
        var r = Rectangle.Intersect(Rectangle.FromLTRB(w.Left, w.Top, w.Right, w.Bottom), new Rectangle(Point.Empty, Screen));
        Assert.IsTrue(r.Width > 0 && r.Height > 0, $"\"{Win32.Title(h)}\" is off the screen");
        byte[]? last = null;
        double moved = 0;
        int shades = 0;
        bool ok = Host.Until(() => {
            var px = Win32.Grab(r.X, r.Y, r.Width, r.Height);
            var was = last;
            last = px;
            if (was == null) return false;
            long sum = 0;
            var seen = new HashSet<int>();
            for (int i = 0; i < px.Length; i += 4) { sum += Math.Abs(px[i + 1] - was[i + 1]); seen.Add(px[i + 1]); }
            (moved, shades) = (sum / (px.Length / 4.0), seen.Count);
            return moved < 0.5 && shades > 16;
        }, 15000, 250);
        Assert.IsTrue(ok, $"\"{Win32.Title(h)}\" is not drawn or does not come to rest ({shades} shades, {moved:0.0} between two looks)");
    }

    /// Every word a window shows now.
    static List<string> Texts(IntPtr h)
    {
        var l = new List<string>();
        AutomationElement[] all;
        try { all = Host.Uia.FromHandle(h).FindAllDescendants(); } catch (COMException) { return l; }
        foreach (var e in all)
            try
            {
                if (e.Properties.IsOffscreen.ValueOrDefault) continue;
                if (e.Properties.Name.ValueOrDefault is { Length: > 0 } n) l.Add(n);
                if (e.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault is { Length: > 0 } v) l.Add(v);
            }
            catch (Exception x) when (x is COMException or FlaUI.Core.Exceptions.FlaUIException) { /* gone meanwhile */ }
        return l;
    }

    /// The whole screen, once no word on it names the PC or its user.
    static void Shot(LiveShell m, string name)
    {
        var windows = Win32.WindowsOf(m.Proc.Id).Where(FrameProbe.Showing).Append(DesktopLiveTests.Layer(m)).ToList();
        var words = windows.SelectMany(Texts).Concat(Others().Select(Win32.Title)).ToList();
        Assert.IsTrue(words.Count > 5, name + ": the words on the screen could not be read");
        foreach (string mine in new[] { Environment.UserName, Environment.MachineName })
        {
            string? bad = words.FirstOrDefault(w => w.Contains(mine, StringComparison.OrdinalIgnoreCase));
            Assert.IsNull(bad, $"{name}: a name of this PC is on the screen: \"{bad}\"");
        }
        string file = Path.Combine(Host.OutDir, name + ".png");
        File.Delete(file);
        Host.Screenshot(name);
        Assert.IsTrue(File.Exists(file), name + " was not saved");
        using var b = new Bitmap(file);
        Assert.AreEqual(Screen, b.Size, name + ": the size of the picture");
    }
}
