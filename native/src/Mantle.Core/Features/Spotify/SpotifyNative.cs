using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Mantle.Core.Features.Spotify;

/// <summary>One process as Windows lists it.</summary>
public sealed record SpotifyRow(int Pid, int Ppid, string Name);

/// <summary>
/// The plain Windows reads behind <see cref="SpotifyProcs"/>: the process list, one process's program, start and command
/// line, and its private memory. Read-only rights only. Electron ran PowerShell and tasklist for these.
/// </summary>
static unsafe partial class SpotifyNative
{
    const uint SnapProcess = 0x2, QueryLimited = 0x1000;
    const int CommandLineInfo = 60, LengthMismatch = unchecked((int)0xC0000004);

#pragma warning disable CS0649   // Windows fills these in
    [StructLayout(LayoutKind.Sequential)]
    internal struct Entry
    {
        public uint Size, Usage, Pid;
        public nuint HeapId;
        public uint ModuleId, Threads, ParentPid;
        public int BasePriority;
        public uint Flags;
        public fixed ushort File[260];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Memory
    {
        public uint Size, PageFaults;
        public nuint PeakWs, Ws, PeakPaged, Paged, PeakNonPaged, NonPaged, Pagefile, PeakPagefile, Private, PrivateWs;
        public ulong SharedCommit;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Text
    {
        public ushort Bytes, Max;
        public char* Chars;
    }
#pragma warning restore CS0649

    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial int Process32FirstW(IntPtr snap, Entry* e);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial int Process32NextW(IntPtr snap, Entry* e);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial IntPtr OpenProcess(uint access, int inherit, uint pid);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(IntPtr h);
    [LibraryImport("kernel32.dll")] private static partial int QueryFullProcessImageNameW(IntPtr h, uint flags, char* name, uint* size);
    [LibraryImport("kernel32.dll")] private static partial int GetProcessTimes(IntPtr h, long* created, long* exited, long* kernel, long* user);
    [LibraryImport("kernel32.dll")] private static partial int K32GetProcessMemoryInfo(IntPtr h, Memory* m, uint size);
    [LibraryImport("ntdll.dll")] private static partial int NtQueryInformationProcess(IntPtr h, int kind, byte* data, uint size, uint* needed);

    /// <summary>Every process. Throws when Windows would not list them.</summary>
    public static List<SpotifyRow> All()
    {
        var snap = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) throw new SpotifyException($"Windows error {Marshal.GetLastPInvokeError()}");
        try
        {
            var list = new List<SpotifyRow>();
            Entry e = default;
            e.Size = (uint)sizeof(Entry);
            for (var more = Process32FirstW(snap, &e); more != 0; more = Process32NextW(snap, &e))
                list.Add(new SpotifyRow((int)e.Pid, (int)e.ParentPid, new string((char*)e.File)));
            // Windows always lists at least this process, so an empty list is a failed read.
            if (list.Count == 0) throw new SpotifyException($"Windows error {Marshal.GetLastPInvokeError()}");
            return list;
        }
        finally { _ = CloseHandle(snap); }
    }

    /// <summary>One process's program, command line and start. Each is null when Windows does not say.</summary>
    public static SpotifyProc Detail(SpotifyRow row)
    {
        var h = OpenProcess(QueryLimited, 0, (uint)row.Pid);
        if (h == IntPtr.Zero) return new SpotifyProc(row.Pid, row.Ppid, null, null, null);
        try { return new SpotifyProc(row.Pid, row.Ppid, Exe(h), Cmd(h), Created(h)); }
        finally { _ = CloseHandle(h); }
    }

    internal static string? Exe(IntPtr h)
    {
        var buf = new char[1024];
        var n = (uint)buf.Length;
        fixed (char* p = buf) return QueryFullProcessImageNameW(h, 0, p, &n) != 0 ? new string(p, 0, (int)n) : null;
    }

    static double? Created(IntPtr h)
    {
        long created, exited, kernel, user;
        if (GetProcessTimes(h, &created, &exited, &kernel, &user) == 0 || created <= 0) return null;
        return created / 10000 - 11644473600000L;
    }

    internal static string? Cmd(IntPtr h)
    {
        var size = 2048u;
        for (var i = 0; i < 4; i++)
        {
            var buf = new byte[size];
            uint needed = 0;
            fixed (byte* p = buf)
            {
                var status = NtQueryInformationProcess(h, CommandLineInfo, p, size, &needed);
                if (status == 0)
                {
                    var t = (Text*)p;   // the words follow the header in the same buffer
                    return t->Chars == null ? "" : new string(t->Chars, 0, t->Bytes / 2);
                }
                if (status != LengthMismatch || needed <= size || needed > 1024 * 1024) return null;
            }
            size = needed;
        }
        return null;
    }

    /// <summary>The private working set in bytes, or null when Windows does not say.</summary>
    public static double? PrivateWs(int pid)
    {
        var h = OpenProcess(QueryLimited, 0, (uint)pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            Memory m = default;
            m.Size = (uint)sizeof(Memory);
            return K32GetProcessMemoryInfo(h, &m, m.Size) != 0 ? m.PrivateWs : null;
        }
        finally { _ = CloseHandle(h); }
    }
}
