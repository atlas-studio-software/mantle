using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Mantle.Core.Platform;

/// <summary>
/// Starts a program that goes on when Mantle ends, the way a restart does (<see cref="RestartProcess"/>): it inherits no handle
/// of Mantle's, is asked to leave a job Mantle sits in (a scheduled task puts it in one), and shows no console window. Mantle
/// keeps nothing of it.
/// </summary>
public static class DetachedStart
{
    const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
    const int STARTF_FORCEOFFFEEDBACK = 0x80, ERROR_ACCESS_DENIED = 5;

    /// <summary>Starts it with <paramref name="folder"/> as its current folder. Why it did not start, in words, or null.</summary>
    /// <param name="arguments">What follows the program's name, as it is.</param>
    public static string? Start(string file, string arguments, string folder, Action<string> log)
    {
        var si = new Win32Job.STARTUPINFOEXW();
        si.StartupInfo.cb = Marshal.SizeOf<Win32Job.STARTUPINFOW>();
        si.StartupInfo.dwFlags = STARTF_FORCEOFFFEEDBACK;
        for (int turn = 0; ; turn++)
        {
            IntPtr cmd = Marshal.StringToHGlobalUni(CommandLine.Quote(file) + " " + arguments);   // CreateProcess may write into it: a fresh one each time
            int error;
            try
            {
                if (Win32Job.CreateProcessW(file, cmd, IntPtr.Zero, IntPtr.Zero, false, Win32Job.CREATE_NO_WINDOW | (turn == 0 ? CREATE_BREAKAWAY_FROM_JOB : 0),
                        IntPtr.Zero, folder, ref si, out var pi))
                {
                    Win32Job.CloseHandle(pi.hThread);
                    Win32Job.CloseHandle(pi.hProcess);
                    if (turn > 0) log("the program was started, but Windows keeps it in the same job as Mantle");
                    return null;
                }
                error = Marshal.GetLastPInvokeError();
            }
            finally { Marshal.FreeHGlobal(cmd); }
            if (turn == 0 && error == ERROR_ACCESS_DENIED) continue;
            log($"a program was not started (error {error})");
            return PlatformWords.Windows(error);
        }
    }
}
