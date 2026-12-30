using System;
using System.Runtime.InteropServices;

namespace Mantle.App.Shell;

/// <summary>
/// Lane quit-stowed (EM t_65616e): proof that the crash capture works, on a CI runner, before it is trusted with a real
/// crash. Only a --test run with MANTLE_TEST_CRASH_PROBE set does anything; a normal launch never reaches past the first
/// line of RunIfAsked.
/// <list type="bullet">
/// <item><c>stowed</c>: arms ExitTrace, throws and catches one managed error (ExitTrace writes it), stows an error with
/// combase's RoOriginateError and then ends the process the way WinUI does, RoFailFastWithErrorContext, so the exit code
/// is 0xC000027B (STATUS_STOWED_EXCEPTION) and Windows Error Reporting gets the same kind of crash as run 46723713771's.</item>
/// <item><c>av</c> (lane crash-capture, EM t_750085): a plain unhandled 0xC0000005 on a NATIVE thread with no managed
/// frame on it (ntdll's RtlRaiseStatus as the thread's start, the status as its one argument), so the crash goes
/// through Windows' own unhandled-exception road, not a fail-fast. If av leaves a dump and stowed does not, the gap is
/// the fail-fast; if neither does, WER is off for this process (run g_1ade1a: probe pid 9684, no dump, no event 1000).</item>
/// </list>
/// Before either, one line says what can keep WER away from this process: its error mode (SEM_NOGPFAULTERRORBOX is
/// inherited from the parent), its job's limit flags, and whether a debugger is attached.
/// CrashProbeTests starts it; ci.ps1 (crash-events.ps1) looks for its dump.
/// </summary>
internal static class CrashProbe
{
    public const string Env = "MANTLE_TEST_CRASH_PROBE";
    const int EFail = unchecked((int)0x80004005);
    const uint SemNoGpFaultErrorBox = 0x0002;
    const int JobObjectBasicLimitInformation = 2;
    const uint Infinite = 0xFFFFFFFF;

    [DllImport("combase.dll")] static extern int RoOriginateError(int error, IntPtr message);
    [DllImport("combase.dll")] static extern void RoFailFastWithErrorContext(int error);
    [DllImport("kernel32.dll")] static extern uint GetErrorMode();
    [DllImport("kernel32.dll")] static extern int IsDebuggerPresent();
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] static extern int IsProcessInJob(IntPtr process, IntPtr job, out int result);
    [DllImport("kernel32.dll")] static extern int QueryInformationJobObject(IntPtr job, int infoClass, IntPtr info, int length, IntPtr returnLength);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateThread(IntPtr attributes, UIntPtr stack, IntPtr start, IntPtr param, uint flags, IntPtr id);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint ms);

    public static void RunIfAsked()
    {
        if (!Host.Args.Test) return;
        string? kind = Host.Env(Env);
        if (string.IsNullOrEmpty(kind)) return;
        if (kind != "stowed" && kind != "av") { Host.Log.Line("crash probe: " + Env + " names no probe there is (stowed or av); nothing started"); return; }
        Host.Log.Line("crash probe: " + Readings());
        if (kind == "av") { Av(); return; }
        Host.Log.Line("crash probe: --test asked for a stowed-error fail-fast (" + Env + "=stowed); the process ends now with 0xC000027B");
        Mantle.Core.Lifecycle.ExitTrace.Arm("the crash probe");
        try { throw new InvalidOperationException("crash probe: the managed error before the fail-fast"); }
        catch (InvalidOperationException) { /* ExitTrace has written it */ }
        RoOriginateError(EFail, IntPtr.Zero);
        RoFailFastWithErrorContext(EFail);
    }

    /// "error mode 0x8001 (NOGPFAULTERRORBOX clear); job limits 0x2000 | in no job | job unreadable; debugger no"
    static string Readings()
    {
        string s;
        try { uint m = GetErrorMode(); s = "error mode 0x" + m.ToString("X4") + " (NOGPFAULTERRORBOX " + ((m & SemNoGpFaultErrorBox) != 0 ? "set" : "clear") + ")"; }
        catch (Exception e) { s = "error mode unreadable (" + Why(e) + ")"; }
        s += "; " + JobReading();
        try { s += "; debugger " + (IsDebuggerPresent() != 0 ? "yes" : "no"); } catch (Exception e) { s += "; debugger unreadable (" + Why(e) + ")"; }
        return s;
    }

    static string JobReading()
    {
        IntPtr buf = IntPtr.Zero;
        try
        {
            if (IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out int inJob) == 0) return "job unreadable (IsProcessInJob error " + Marshal.GetLastWin32Error() + ")";
            if (inJob == 0) return "in no job";
            // JOBOBJECT_BASIC_LIMIT_INFORMATION on x64 is 64 bytes; LimitFlags is the DWORD at offset 16. A null job handle
            // reads the job this process is in (the innermost one).
            buf = Marshal.AllocHGlobal(64);
            if (QueryInformationJobObject(IntPtr.Zero, JobObjectBasicLimitInformation, buf, 64, IntPtr.Zero) == 0) return "in a job, limits unreadable";
            return "job limits 0x" + ((uint)Marshal.ReadInt32(buf, 16)).ToString("X");
        }
        catch (Exception e) { return "job unreadable (" + Why(e) + ")"; }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
    }

    /// The kind and the words: the kind alone does not say what is missing.
    static string Why(Exception e) => e.GetType().Name + ": " + Mantle.Core.Platform.PlatformWords.Why(e);

    static void Av()
    {
        IntPtr raise = GetProcAddress(GetModuleHandleW("ntdll.dll"), "RtlRaiseStatus");
        if (raise == IntPtr.Zero) { Host.Log.Line("crash probe: av: ntdll has no RtlRaiseStatus; nothing raised"); return; }
        Host.Log.Line("crash probe: --test asked for an unhandled 0xC0000005 on a native thread (" + Env + "=av); the process ends now with 0xC0000005");
        IntPtr t = CreateThread(IntPtr.Zero, UIntPtr.Zero, raise, new IntPtr(0xC0000005L), 0, IntPtr.Zero);
        if (t == IntPtr.Zero) { Host.Log.Line("crash probe: av: CreateThread failed (error " + Marshal.GetLastWin32Error() + "); nothing raised"); return; }
        WaitForSingleObject(t, Infinite);   // the raise ends the process; this thread never wakes
    }
}
