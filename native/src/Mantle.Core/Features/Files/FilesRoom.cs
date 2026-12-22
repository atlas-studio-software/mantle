using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Mantle.Core.Features.Files;

/// <summary>Is there room for what is about to replace something? Windows' copy engine takes the older file away BEFORE it
/// writes the new one, so on a drive that fills up the older file is gone and nothing came in its place (seen in
/// FilesEngineTests.A_replace_on_a_full_drive_loses_the_older_file_so_Core_looks_at_the_room_first). So Core looks first,
/// and a replace that does not fit is never sent.</summary>
public static class FilesRoom
{
    public enum Answer { Fits, Short, Unknown }

    const int Deepest = 64;

    /// <summary>Looks only. <paramref name="volume"/> names the drive a path is on, <paramref name="free"/> says how many
    /// bytes it still takes; either may not know (null). Links are followed, since a copy may follow them too.</summary>
    public static Answer Check(IReadOnlyList<(string Src, string To)> items, bool move, Func<string, string?> volume, Func<string, long?> free, CancellationToken stop)
    {
        var left = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        bool shortOf = false, replaces = false;
        try
        {
            foreach (var (src, to) in items)
            {
                if (volume(FilesPaths.Parent(to) ?? to) is not { } v) return Answer.Unknown;
                if (move && string.Equals(volume(src), v, StringComparison.OrdinalIgnoreCase)) continue;      // only its name moves
                if (!left.ContainsKey(v))
                {
                    if (free(v) is not { } f) return Answer.Unknown;
                    left[v] = f - (1 << 20);         // the drive's own bookkeeping
                }
                var top = new FileInfo(src);
                if (top.Exists) One(v, Size(top), new FileInfo(to) is { Exists: true } o ? o.Length : null);
                else if (Directory.Exists(src)) Folder(v, new DirectoryInfo(src), new DirectoryInfo(to), 0);
                // gone: the engine says so
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or System.Security.SecurityException or ArgumentException) { return Answer.Unknown; }
        return shortOf && replaces ? Answer.Short : Answer.Fits;

        void One(string v, long size, long? old)
        {
            if (old is { } o) { replaces = true; left[v] += o / 4096 * 4096; }
            left[v] -= (size + 4095) / 4096 * 4096 + 1024;
            if (left[v] < 0) shortOf = true;
        }

        // a link's own length is nothing; what it points at is what gets copied
        static long Size(FileInfo f) => (f.Attributes & FileAttributes.ReparsePoint) != 0 && f.ResolveLinkTarget(true) is FileInfo { Exists: true } t ? t.Length : f.Length;

        void Folder(string v, DirectoryInfo from, DirectoryInfo to, int deep)
        {
            if (deep > Deepest) throw new IOException("a loop of links");
            var there = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (to.Exists) foreach (var f in to.EnumerateFiles()) { stop.ThrowIfCancellationRequested(); there[f.Name] = f.Length; }
            foreach (var e in from.EnumerateFileSystemInfos())
            {
                stop.ThrowIfCancellationRequested();
                if (e is FileInfo f) One(v, Size(f), there.TryGetValue(f.Name, out long o) ? o : null);
                else if (e is DirectoryInfo d) Folder(v, d, new DirectoryInfo(Path.Combine(to.FullName, d.Name)), deep + 1);
            }
        }
    }

    /// The drive, share or mounted folder a path is on; null when Windows does not say.
    public static string? Volume(string path)
    {
        var b = new char[path.Length + 4];
        return GetVolumePathNameW(path, b, (uint)b.Length) ? new string(b, 0, Math.Max(0, Array.IndexOf(b, '\0'))) : null;
    }

    /// How many bytes this person may still write there; null when the drive does not say.
    public static long? Free(string volume) => GetDiskFreeSpaceExW(volume, out ulong mine, out _, out _) ? (long)Math.Min(mine, long.MaxValue) : null;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetVolumePathNameW(string path, [Out] char[] volume, uint length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetDiskFreeSpaceExW(string dir, out ulong mine, out ulong total, out ulong free);
}
