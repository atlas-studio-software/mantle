using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Mantle.Core.Platform;

namespace Mantle.Core.Logging;

/// <summary>
/// Lane log-append (EM t_891472): the ONE way the app log file is opened for writing, by every writer of it (MantleLog,
/// LastChance and so ExitTrace, in this process and in any other native process on the same data root).
///
/// The handle has append rights only (FILE_APPEND_DATA, never FILE_WRITE_DATA), so Windows puts every WriteFile at the
/// file's end at the moment of the write, whoever else is writing; a FileStream in Append mode only seeks to the end and
/// then writes at the offset it saw, so two writers in the same instant used the same offset and one line covered the
/// other (run 47277616930: a second instance's last-chance line on top of the app's "test-theme dark: ok" line).
/// One line is ONE WriteFile: no buffer in between, so a line is never split across two writes.
/// FILE_READ_ATTRIBUTES is there only for GetFileSizeEx (the log's size for rotation).
/// </summary>
public static class AppendFile
{
    const uint FILE_APPEND_DATA = 0x0004, FILE_READ_ATTRIBUTES = 0x0080, SYNCHRONIZE = 0x00100000;
    const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, FILE_SHARE_DELETE = 4;
    const uint OPEN_ALWAYS = 4, FILE_ATTRIBUTE_NORMAL = 0x80, FILE_FLAG_WRITE_THROUGH = 0x80000000;

    /// <summary>Open (or create) <paramref name="file"/> for appending only, shared with every other reader and writer
    /// (and with rotation's rename). Throws IOException when it cannot be opened.</summary>
    public static SafeFileHandle Open(string file, bool writeThrough = false)
    {
        var h = CreateFileW(file, FILE_APPEND_DATA | FILE_READ_ATTRIBUTES | SYNCHRONIZE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            IntPtr.Zero, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL | (writeThrough ? FILE_FLAG_WRITE_THROUGH : 0), IntPtr.Zero);
        if (h.IsInvalid) { int e = Marshal.GetLastPInvokeError(); h.Dispose(); throw Fail("opening the log for appending", e); }
        return h;
    }

    /// <summary>Append <paramref name="bytes"/> in ONE WriteFile at the file's end. Throws IOException on a failed or short
    /// write.</summary>
    public static unsafe void Write(SafeFileHandle h, byte[] bytes)
    {
        if (bytes.Length == 0) return;
        int done = 0;
        bool ok = false;
        fixed (byte* p = bytes) ok = WriteFile(h, p, bytes.Length, out done, IntPtr.Zero);
        if (!ok) throw Fail("appending to the log", Marshal.GetLastPInvokeError());
        if (done != bytes.Length) throw new SaidIOException($"appending to the log wrote {done} of {bytes.Length} bytes");
    }

    /// <summary>The file's length now (every writer's bytes included).</summary>
    public static long Size(SafeFileHandle h)
    {
        if (!GetFileSizeEx(h, out long size)) throw Fail("reading the log's size", Marshal.GetLastPInvokeError());
        return size;
    }

    static IOException Fail(string what, int error) => new($"{what} failed (Win32 error {error})", unchecked((int)0x80070000) | (error & 0xFFFF));

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern unsafe bool WriteFile(SafeFileHandle h, byte* buffer, int count, out int written, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileSizeEx(SafeFileHandle h, out long size);
}
