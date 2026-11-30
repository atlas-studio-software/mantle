using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace Mantle.App.Shell;

/// <summary>
/// --test only, a diagnosis (r3-all run 46513358930, TopBarMenuTests:83: injected keys never reached the bar): one log line
/// per keyboard event a Mantle low-level keyboard hook in this process sees (the pop-up watch, the desktop menu keys), with
/// the vkCode, the flags (LLKHF_INJECTED 0x10, LLKHF_LOWER_IL_INJECTED 0x02), whether the proc passed it on or ate it, and
/// how long the proc took. Windows drops a hook whose proc runs past LowLevelHooksTimeout. The line is built on the hook
/// thread and written from the UI thread. Live runs log none of it.
/// </summary>
internal static class HookTrace
{
    public static bool On => Mantle.App.Host.Args?.Test == true;

    /// The proc's start (0 = not tracing).
    public static long Start() => On ? Stopwatch.GetTimestamp() : 0;

    /// "vk 0x28 down, flags 0x10 (LLKHF_INJECTED)", from KBDLLHOOKSTRUCT {vkCode, scanCode, flags, time, dwExtraInfo}.
    public static string Key(IntPtr wp, IntPtr lp)
    {
        int msg = (int)wp.ToInt64();
        int vk = Marshal.ReadInt32(lp, 0);
        uint flags = (uint)Marshal.ReadInt32(lp, 8);
        string kind = msg switch { 0x0100 => "down", 0x0101 => "up", 0x0104 => "sysdown", 0x0105 => "sysup", _ => "msg 0x" + msg.ToString("X", CultureInfo.InvariantCulture) };
        var bits = new List<string>();
        if ((flags & 0x10) != 0) bits.Add("LLKHF_INJECTED");
        if ((flags & 0x02) != 0) bits.Add("LLKHF_LOWER_IL_INJECTED");
        if ((flags & 0x20) != 0) bits.Add("LLKHF_ALTDOWN");
        if ((flags & 0x80) != 0) bits.Add("LLKHF_UP");
        if ((flags & 0x01) != 0) bits.Add("LLKHF_EXTENDED");
        return $"vk 0x{vk:X2} {kind}, flags 0x{flags:X2} ({(bits.Count == 0 ? "none" : string.Join("|", bits))})";
    }

    /// One line for one event: passed on or eaten, the proc's time in ms, the hook thread.
    public static void Say(DispatcherQueue q, Action<string> log, string hook, string key, bool ate, long t0)
    {
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        uint tid = GetCurrentThreadId();
        string line = $"{hook}: hook {key}: {(ate ? "EATEN (the proc returned 1)" : "passed on (CallNextHookEx)")}, " +
                      $"{ms.ToString("0.000", CultureInfo.InvariantCulture)} ms in the proc, hook thread {tid}";
        q.TryEnqueue(() => log(line));
    }

    /// The install, once per arm: which hook, whether Windows took it, on which thread.
    public static void Installed(DispatcherQueue q, Action<string> log, string hook, string which, IntPtr handle, string thread)
    {
        if (!On) return;
        uint tid = GetCurrentThreadId();
        string line = $"{hook}: hook {which} {(handle != IntPtr.Zero ? "installed" : "REFUSED")} (handle 0x{handle.ToInt64():X}) on thread {tid} '{thread}'";
        q.TryEnqueue(() => log(line));
    }

    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
}
