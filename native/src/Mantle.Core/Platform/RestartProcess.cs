using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Lifecycle;
using Microsoft.Win32.SafeHandles;

namespace Mantle.Core.Platform;

/// <summary>
/// Windows' half of a restart. CreateProcess itself, not Process.Start: no handle is inherited (whoever reads the old
/// Mantle's output would otherwise never see its end), and it is asked to leave a job it would sit in with the old one,
/// as the sidecar's supervisor asks (sidecar/Supervisor.cs Detach). MantleNative.exe is a window program, so no console
/// flashes. MANTLE_SUPERVISOR_PID left this process's environment at its start, so the next one watches afresh.
/// </summary>
public static class RestartProcess
{
    const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
    const int STARTF_FORCEOFFFEEDBACK = 0x80, ERROR_ACCESS_DENIED = 5;

    /// This process's start time as AfterExit carries it.
    public static long StartedAt(Process p) => p.StartTime.ToUniversalTime().ToFileTimeUtc();

    public static INextMantle Start(string exe, IReadOnlyList<string> args, AfterExit after)
    {
        var ready = new EventWaitHandle(false, EventResetMode.ManualReset, after.EventName);
        IntPtr cmd = IntPtr.Zero;
        try {
            var si = new Win32Job.STARTUPINFOEXW();
            si.StartupInfo.cb = Marshal.SizeOf<Win32Job.STARTUPINFOW>();
            si.StartupInfo.dwFlags = STARTF_FORCEOFFFEEDBACK;
            for (int turn = 0; ; turn++) {
                if (cmd != IntPtr.Zero) Marshal.FreeHGlobal(cmd);
                cmd = Marshal.StringToHGlobalUni(CommandLine.Build(exe, args));   // CreateProcess may write into it: a fresh one each time
                if (Win32Job.CreateProcessW(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, turn == 0 ? CREATE_BREAKAWAY_FROM_JOB : 0, IntPtr.Zero,
                        Path.GetDirectoryName(exe), ref si, out var pi)) {
                    Win32Job.CloseHandle(pi.hThread);
                    return new Next(pi.hProcess, pi.dwProcessId, ready);
                }
                int e = Marshal.GetLastPInvokeError();
                if (turn > 0 || e != ERROR_ACCESS_DENIED) throw new Win32Exception(e);
            }
        } catch { ready.Dispose(); throw; }
        finally { if (cmd != IntPtr.Zero) Marshal.FreeHGlobal(cmd); }
    }

    /// The next Mantle's signal. False when nobody listens for it any more.
    public static bool Signal(AfterExit after)
    {
        try {
            if (!EventWaitHandle.TryOpenExisting(after.EventName, out var ready)) return false;
            using (ready) return ready.Set();
        } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return false; }
    }

    sealed class ProcessWait : WaitHandle { public ProcessWait(IntPtr h) { SafeWaitHandle = new SafeWaitHandle(h, ownsHandle: true); } }

    sealed class Next : INextMantle
    {
        readonly ProcessWait _process;
        readonly EventWaitHandle _ready;
        public Next(IntPtr process, int pid, EventWaitHandle ready) { _process = new ProcessWait(process); Pid = pid; _ready = ready; }
        public int Pid { get; }

        public Task<string?> WaitingAsync(TimeSpan limit) => Task.Run<string?>(() => WaitHandle.WaitAny(new WaitHandle[] { _process, _ready }, limit) switch {
            1 => null,
            0 => "the new Mantle stopped right after it started",
            _ => "the new Mantle did not get ready in time",
        });

        public void Stop()
        {
            // the handle, not the number: it can only be the process started above
            try { using var h = new SafeProcessHandle(_process.SafeWaitHandle.DangerousGetHandle(), ownsHandle: false); Win32Job.TerminateProcess(h, 0); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose() { _process.Dispose(); _ready.Dispose(); }
    }
}

/// <summary>The old Mantle, found by number and start time.</summary>
public sealed class OldMantleProcess : IOldMantle
{
    Process? _p;

    public OldMantle Look(AfterExit old)
    {
        try { _p = Process.GetProcessById(old.Pid); } catch (ArgumentException) { return OldMantle.Gone; }
        try {
            _ = _p.SafeHandle;   // held from here on, so the number cannot pass to another process unseen
            return RestartProcess.StartedAt(_p) == old.Started ? OldMantle.Watched : OldMantle.Gone;
        }
        catch (InvalidOperationException) { return OldMantle.Gone; }   // it ended in between
        catch (Win32Exception) { return OldMantle.Unsure; }
    }

    public bool WaitForEnd(TimeSpan limit) => _p == null || _p.WaitForExit((int)limit.TotalMilliseconds);
    public void Dispose() => _p?.Dispose();
}
