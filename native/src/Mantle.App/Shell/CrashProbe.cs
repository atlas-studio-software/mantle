using System;
using System.Runtime.InteropServices;

namespace Mantle.App.Shell;

/// <summary>
/// Lane quit-stowed (EM t_65616e): proof that the crash capture works, on a CI runner, before it is trusted with a real
/// crash. Only a --test run with MANTLE_TEST_CRASH_PROBE=stowed does anything: it arms ExitTrace, throws and catches one
/// managed error (ExitTrace writes it), stows an error with combase's RoOriginateError and then ends the process the way
/// WinUI does, RoFailFastWithErrorContext, so the exit code is 0xC000027B (STATUS_STOWED_EXCEPTION) and Windows Error
/// Reporting gets the same kind of crash as run 46723713771's. CrashProbeTests starts it; ci.ps1 looks for its dump.
/// </summary>
internal static class CrashProbe
{
    public const string Env = "MANTLE_TEST_CRASH_PROBE";
    const int EFail = unchecked((int)0x80004005);

    [DllImport("combase.dll")] static extern int RoOriginateError(int error, IntPtr message);
    [DllImport("combase.dll")] static extern void RoFailFastWithErrorContext(int error);

    public static void RunIfAsked()
    {
        if (!Host.Args.Test || Host.Env(Env) != "stowed") return;
        Host.Log.Line("crash probe: --test asked for a stowed-error fail-fast (" + Env + "=stowed); the process ends now with 0xC000027B");
        Mantle.Core.Lifecycle.ExitTrace.Arm("the crash probe");
        try { throw new InvalidOperationException("crash probe: the managed error before the fail-fast"); }
        catch (InvalidOperationException) { /* ExitTrace has written it */ }
        RoOriginateError(EFail, IntPtr.Zero);
        RoFailFastWithErrorContext(EFail);
    }
}
