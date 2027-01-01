using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>Mantle as the shell of the throwaway cloud PC ("--live"), for the few things a --test run never does: the desktop
/// layer under the icons, the right-click hook, "Put Windows back". Its data is the test's own folder, never a real one.
/// It ends the way a person ends it (--quit, which puts Windows back), and by force only when that did not work.</summary>
internal sealed class LiveShell : IDisposable
{
    public readonly Process Proc;
    public readonly string Data;
    readonly string _roaming, _exe;

    public string Log
    {
        get
        {
            try { using var fs = new FileStream(Path.Combine(Data, "mantle-native.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return new StreamReader(fs, Encoding.UTF8).ReadToEnd(); }
            catch (IOException) { return ""; }
        }
    }

    /// Stricter than the other tests: never on a PC somebody uses, whatever MANTLE_UITEST_LOCAL says.
    public static void CloudOnly()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"))) Assert.Inconclusive("refused: this test makes Mantle the shell, so it runs on the throwaway cloud PC only");
        Host.Guard();
    }

    /// <param name="exe">another copy of the app (MarkedKeys), else the one under test</param>
    /// <param name="profile">puts files into the data folder before Mantle starts</param>
    public LiveShell(string tag, string? exe = null, Action<string>? profile = null)
    {
        CloudOnly();
        _exe = exe ?? Host.ExePath;
        _roaming = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-live-" + tag + "-" + Guid.NewGuid().ToString("N")[..6]);
        Data = Path.Combine(_roaming, "mantle");
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "first-run.json"), "{\"state\":\"done\",\"how\":\"skipped\"}");
        profile?.Invoke(Data);
        Proc = Host.Track(Process.Start(Start("--live", "--no-supervise"))!);
        try { Host.Started(() => Log, 60000); }
        catch { Dispose(); throw; }
    }

    ProcessStartInfo Start(params string[] args)
    {
        var psi = new ProcessStartInfo(_exe) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["APPDATA"] = _roaming;
        return psi;
    }

    /// The helper programs this Mantle started (its own children only).
    public List<Process> Helpers()
    {
        var list = new List<Process>();
        foreach (var p in Process.GetProcessesByName("Mantle.Sidecar"))
        {
            var i = new PBI();
            bool ours = false;
            try { ours = NtQueryInformationProcess(p.Handle, 0, ref i, Marshal.SizeOf<PBI>(), out _) == 0 && (int)i.Parent == Proc.Id; }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            if (ours) list.Add(p);
        }
        return list;
    }

    /// The right-click menu of Mantle's icon by the clock, opened as Windows opens it, with one row picked.
    public void PickInTray(string row) => ClickInTray(OpenTray(row), row);

    /// The menu, open and left open: the row that is to be picked.
    public FlaUI.Core.AutomationElements.AutomationElement OpenTray(string row)
    {
        IntPtr tray = Win32.WindowsOf(Proc.Id, "Mantle tray", true).FirstOrDefault();
        Assert.AreNotEqual(IntPtr.Zero, tray, "Mantle has no tray icon window");
        int x = FrameProbe.ScreenW / 2, y = FrameProbe.ScreenH / 2;
        Win32.PostMessageW(tray, 0x8041, (IntPtr)(x | y << 16), (IntPtr)(0x7B | 1 << 16));
        var item = Host.Until(() => {
            var m = Win32.WindowsOf(Proc.Id).FirstOrDefault(h => Win32.ClassOf(h) == "#32768");
            return m == IntPtr.Zero ? null : Host.Uia.FromHandle(m).FindFirstDescendant(cf => cf.ByName(row));
        }, 5000);
        Assert.IsNotNull(item, $"the tray menu has no row '{row}'");
        return item!;
    }

    public void ClickInTray(FlaUI.Core.AutomationElements.AutomationElement item, string row)
    {
        // the pick is made only when the menu is gone: a menu just opened can still be without its final place, or not take the click yet
        for (int go = 1; go <= 4; go++)
        {
            var r = item.BoundingRectangle;
            int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            if (r.Width > 0 && r.Height > 0) Hand.Click(cx, cy);
            if (Host.Until(() => !Win32.WindowsOf(Proc.Id).Any(h => Win32.ClassOf(h) == "#32768"), 1500)) return;
            Console.WriteLine($"TRAY pick {go}: the menu is still open; the row was at {r}, a {Win32.ClassOf(FrameProbe.TopAt(cx, cy))} window is there, in front a {Win32.ClassOf(Win32.GetForegroundWindow())} window");
        }
        Assert.Fail($"the tray menu did not take a click on '{row}'");
    }

    /// Ended the way a person ends it; Windows is left exactly as Mantle left it. Dispose does the rest.
    public void Quit()
    {
        try
        {
            if (!Proc.HasExited)
            {
                using var q = Process.Start(Start("--quit"))!;
                if (!q.WaitForExit(15000)) Host.Kill(q);
                Proc.WaitForExit(25000);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        Quit();
        Host.Kill(Proc);
        Win32.TaskbarAutoHide(false);
    }

    [StructLayout(LayoutKind.Sequential)] struct PBI { public IntPtr Exit, Peb, Affinity, Priority, Id, Parent; }
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, ref PBI info, int size, out int len);
}

/// <summary>A hand on the cloud PC's mouse and keyboard: every press goes through Windows, never through a window's own ways.</summary>
internal static class Hand
{
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, int data, IntPtr extra);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);
    public const byte Shift = 0x10, Alt = 0x12, Esc = 0x1B, Win = 0x5B, Enter = 0x0D, Down = 0x28, F4 = 0x73, D = 0x44, Tab = 0x09, Ctrl = 0x11;

    public static void Click(int x, int y) { FrameProbe.MoveTo(x, y); Thread.Sleep(60); mouse_event(0x2, 0, 0, 0, 0); Thread.Sleep(30); mouse_event(0x4, 0, 0, 0, 0); }
    public static void RightClick(int x, int y) { FrameProbe.MoveTo(x, y); Thread.Sleep(60); mouse_event(0x8, 0, 0, 0, 0); Thread.Sleep(30); mouse_event(0x10, 0, 0, 0, 0); }
    public static void Drag(int x, int y, int x2, int y2)
    {
        FrameProbe.MoveTo(x, y); Thread.Sleep(80);
        mouse_event(0x2, 0, 0, 0, 0); Thread.Sleep(120);
        for (int i = 1; i <= 12; i++) { FrameProbe.MoveTo(x + (x2 - x) * i / 12, y + (y2 - y) * i / 12); Thread.Sleep(30); }
        Thread.Sleep(120);
        mouse_event(0x4, 0, 0, 0, 0);
    }
    static uint Ext(byte vk) => vk is Win or >= 0x21 and <= 0x2E ? 1u : 0u;
    public static void DownKey(byte vk) => keybd_event(vk, 0, Ext(vk), 0);
    public static void UpKey(byte vk) => keybd_event(vk, 0, Ext(vk) | 2, 0);
    /// Holds the first keys, taps the last one, lets go.
    public static void Keys(params byte[] vks)
    {
        foreach (var k in vks) { DownKey(k); Thread.Sleep(25); }
        foreach (var k in vks.Reverse()) { UpKey(k); Thread.Sleep(15); }
    }
}

/// <summary>The cloud PC's screen size, changed and put back.</summary>
internal static class ScreenSize
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string? dev, int n, byte[] mode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsW(byte[]? mode, uint flags);
    static byte[] Mode() { var b = new byte[220]; BitConverter.TryWriteBytes(b.AsSpan(68), (ushort)220); return b; }
    static Size Of(byte[] m) => new(BitConverter.ToInt32(m, 172), BitConverter.ToInt32(m, 176));

    public static Size Now() { var m = Mode(); EnumDisplaySettingsW(null, -1, m); return Of(m); }
    public static List<Size> All()
    {
        var l = new List<Size>();
        for (int i = 0; ; i++) { var m = Mode(); if (!EnumDisplaySettingsW(null, i, m)) return l.Distinct().ToList(); l.Add(Of(m)); }
    }
    /// 0 = done; for this session only (nothing is saved).
    public static int Set(Size s)
    {
        for (int i = 0; ; i++)
        {
            var m = Mode();
            if (!EnumDisplaySettingsW(null, i, m)) return -100;
            if (Of(m) == s) return ChangeDisplaySettingsW(m, 0);
        }
    }
    public static void Back() => ChangeDisplaySettingsW(null, 0);
}

/// <summary>The parts of one long test: a part that fails does not hide the parts after it, and the test fails at its end
/// with every one of them.</summary>
internal sealed class Parts
{
    readonly List<string> _bad = new();
    public void Do(string name, Action part)
    {
        var t = Stopwatch.StartNew();
        try { part(); Console.WriteLine($"PART ok   {name} ({t.ElapsedMilliseconds} ms)"); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _bad.Add($"[{name}] {e.Message}");
            Console.WriteLine($"PART FAIL {name}: {e.Message}");
            Host.Screenshot("fail-" + name);
        }
    }
    public void Judge() { if (_bad.Count > 0) Assert.Fail($"{_bad.Count} part(s) failed:\n" + string.Join("\n", _bad)); }
}
