using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Mantle.Core.Features.Spotify;
using Mantle.Core.Lifecycle;
using Microsoft.Win32.SafeHandles;

namespace Mantle.Core.Platform;

/// <summary>
/// Windows' half of the sweep for left-over supervisors (SC-100, <see cref="Supervisor"/> decides). In this process, not in a
/// hidden PowerShell that outlives it as in supervisor.js: once this process is gone its number can belong to the next Mantle.
/// </summary>
public sealed partial class SupervisorProcs : ISidecarProcs
{
    const uint Terminate = 0x0001, QueryLimited = 0x1000;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, int inherit, uint pid);

    public IReadOnlyList<int> Named(string fileName)
        => SpotifyNative.All().Where(p => string.Equals(p.Name, fileName, StringComparison.OrdinalIgnoreCase)).Select(p => p.Pid).ToArray();

    public ISidecarProc? Open(int pid)
    {
        var h = OpenProcess(Terminate | QueryLimited, 0, (uint)pid);
        if (!h.IsInvalid) return new Held(h);
        h.Dispose();
        return null;
    }

    sealed class Held(SafeProcessHandle h) : ISidecarProc
    {
        public string? Exe => SpotifyNative.Exe(h.DangerousGetHandle());
        public string? CommandLine => SpotifyNative.Cmd(h.DangerousGetHandle());
        public bool End() => Win32Job.TerminateProcess(h, 0);
        public void Dispose() => h.Dispose();
    }
}
