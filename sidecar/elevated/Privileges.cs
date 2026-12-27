// Privileges.cs - the one right Windows' own Task Manager turns on for itself (lane n-tm-rights, 12-26).
//
// An administrator's token holds SeDebugPrivilege switched off. With it on, a process of another account can be
// opened and ended; what Windows protects (System, protected processes) stays closed to everybody. Only
// mantle.elevated.exe has this file: Mantle and its sidecar never turn it on. A taskkill this helper starts
// gets it too, because a child is given a copy of this process's rights.
//
// C# 5 only (build.ps1).
using System;
using System.Runtime.InteropServices;

namespace Mantle {
  internal static class Privileges {
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct ONE_PRIVILEGE { public uint Count; public long Luid; public uint Attributes; }

    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValueW(string system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref ONE_PRIVILEGE want, uint size, IntPtr before, IntPtr beforeSize);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    const uint TOKEN_ADJUST_PRIVILEGES = 0x20, TOKEN_QUERY = 0x8, SE_PRIVILEGE_ENABLED = 0x2;

    // 0, or the Windows error. ERROR_NOT_ALL_ASSIGNED (1300) comes back with a "true", so the error decides.
    internal static int EnableDebug() {
      IntPtr token;
      if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token)) return Marshal.GetLastWin32Error();
      try {
        ONE_PRIVILEGE one = new ONE_PRIVILEGE();
        one.Count = 1; one.Attributes = SE_PRIVILEGE_ENABLED;
        if (!LookupPrivilegeValueW(null, "SeDebugPrivilege", out one.Luid)) return Marshal.GetLastWin32Error();
        bool ok = AdjustTokenPrivileges(token, false, ref one, 0, IntPtr.Zero, IntPtr.Zero);
        int err = Marshal.GetLastWin32Error();
        return ok ? err : (err == 0 ? 1 : err);
      } finally { CloseHandle(token); }
    }
  }
}
