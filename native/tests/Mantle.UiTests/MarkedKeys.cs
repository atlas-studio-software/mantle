using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>A copy of the whole app, in a temp folder, whose helper also takes an injected key that carries this test's mark (the
/// shipped hook ignores every injected key on purpose, and a cloud PC has no hand on a keyboard). Same trick as
/// SwitcherRealKeysTests, here for the whole of Mantle: the hook, its window and the real switch together.</summary>
internal static class MarkedKeys
{
    public const ushort Tab = 0x09, Shift = 0x10, Ctrl = 0x11, Escape = 0x1B, LWin = 0x5B, Alt = 0xA4 /* left */, Delete = 0x2E, Left = 0x25, Right = 0x27, Enter = 0x0D;
    const string Condition = "if ((flags & (Win32.LLKHF_INJECTED | Win32.LLKHF_LOWER_IL_INJECTED)) == 0) {";
    const string Marked = "if ((flags & (Win32.LLKHF_INJECTED | Win32.LLKHF_LOWER_IL_INJECTED)) == 0 || Marshal.ReadIntPtr(lParam, 16).ToInt64() == 0x4D4E5431L) {";

    [StructLayout(LayoutKind.Sequential)] struct KeyIn { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; public uint Pad1, Pad2; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public KeyIn Key; }
    [DllImport("user32.dll")] static extern uint SendInput(uint n, Input[] inputs, int size);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    public static bool Held(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
    public static void Key(ushort vk, bool down)
    {
        var i = new Input[] { new() { Type = 1, Key = new KeyIn { Vk = vk, Flags = (down ? 0u : 2u) | (vk is LWin or Delete or Left or Right ? 1u : 0u), Extra = new IntPtr(0x4D4E5431) } } };
        Assert.AreEqual(1u, SendInput(1, i, Marshal.SizeOf<Input>()), "Windows took no key event");
    }
    public static void Tap(ushort vk) { Key(vk, true); Thread.Sleep(20); Key(vk, false); }
    public static void LetGo() { foreach (var vk in new[] { Tab, Shift, Ctrl, Alt, LWin }) if (Held(vk)) Key(vk, false); }

    static string? _app;

    /// The copy's MantleNative.exe; made once.
    public static string App()
    {
        if (_app != null) return _app;
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"))) Assert.Inconclusive("refused: this test presses the real Alt+Tab, so it runs on the throwaway cloud PC only");
        string dir = Directory.CreateTempSubdirectory("mantle-keys-app-").FullName, src = Path.Combine(dir, "src"), app = Path.Combine(dir, "app");
        Directory.CreateDirectory(src);
        string from = Path.Combine(Host.RepoRoot, "sidecar");
        foreach (var f in Directory.GetFiles(from, "*.cs").Append(Path.Combine(from, "build.ps1"))) File.Copy(f, Path.Combine(src, Path.GetFileName(f)));
        string hot = Path.Combine(src, "Hotkey.cs"), text = File.ReadAllText(hot);
        Assert.AreEqual(2, text.Split(Condition).Length, "the hook's injected-key condition is no longer in Hotkey.cs exactly once: this test has to follow it");
        File.WriteAllText(hot, text.Replace(Condition, Marked));
        string own = Path.GetDirectoryName(Host.ExePath)!;
        foreach (var d in Directory.GetDirectories(own, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(app, Path.GetRelativePath(own, d)));
        Directory.CreateDirectory(app);
        foreach (var f in Directory.GetFiles(own, "*", SearchOption.AllDirectories)) File.Copy(f, Path.Combine(app, Path.GetRelativePath(own, f)));
        var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = src };
        string exe = Path.Combine(dir, "built", "Mantle.Sidecar.exe");
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(src, "build.ps1"), "-Out", exe }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string said = p.StandardOutput.ReadToEnd();
        Assert.IsTrue(p.WaitForExit(120000) && p.ExitCode == 0 && File.Exists(exe), "the helper's copy did not build:\n" + said);
        File.Copy(exe, Path.Combine(app, "Mantle.Sidecar.exe"), true);
        return _app = Path.Combine(app, Path.GetFileName(Host.ExePath));
    }
}
