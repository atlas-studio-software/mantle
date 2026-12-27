#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Mantle.Core.Features.Files;

/// <summary>Does this surely go into the Recycle Bin? When something does not fit, Windows asks "delete it permanently?" in
/// a box of its own, the operation waits for the answer, and nothing can stop it (seen in FilesBinEngineTests). So Core
/// looks first and sends only what is known to fit; the rest is refused with nothing changed, and only the person can
/// choose a permanent delete. Looks only. The rules here are held against the real Bin in FilesBinEngineTests.</summary>
public static class FilesBin
{
    public enum Why { Fits, TooBig, TooBigTogether, NoBin, Off, TooLong, Online, Unknown }

    /// <summary>The answer for all of them at once: the first item that does not go, and why.</summary>
    public readonly record struct Verdict(Why Why, string? Item = null) { public bool Fits => Why == Why.Fits; }

    /// <summary>The Bin of the drive a folder is on. <paramref name="Why"/> is Fits when it has one that is on.</summary>
    public readonly record struct Bin(Why Why, string Id = "", long Room = 0);

    /// Windows' own limit is 259 characters; a folder is listed as itself plus "\*.*".
    public const int LongestPath = 255;
    const long Mb = 1 << 20;
    /// Kept free: the Bin's own notes beside each item, and what a drive rounds up.
    const long Spare = Mb;
    const FileAttributes OnlineOnly = (FileAttributes)(0x40000 | 0x400000) | FileAttributes.Offline;   // RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS

    /// <summary>May take long (it walks every folder) and never throws. A link counts as itself: only the link goes.</summary>
    public static Verdict Check(IReadOnlyList<string> items, Func<string, Bin> binOf, CancellationToken stop)
    {
        var used = new Dictionary<string, (long Bytes, int Items)>(StringComparer.OrdinalIgnoreCase);
        string? at = null;
        try
        {
            foreach (string item in items)
            {
                at = item;
                stop.ThrowIfCancellationRequested();
                FileAttributes a;
                try { a = File.GetAttributes(item); }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { continue; }     // gone: the engine says so
                if (item.Length > LongestPath) return new(Why.TooLong, item);       // Windows could not even say which drive
                var bin = binOf(Path.GetDirectoryName(item) ?? item);
                if (bin.Why != Why.Fits) return new(bin.Why, item);
                var (bytes, bad) = Measure(item, a, stop);
                if (bad != Why.Fits) return new(bad, item);
                if (bytes > bin.Room - Spare) return new(Why.TooBig, item);
                var u = used.GetValueOrDefault(bin.Id);
                used[bin.Id] = u = (u.Bytes + bytes, u.Items + 1);
                // each would fit alone; the later ones would push the earlier ones out for good
                if (u.Bytes > bin.Room - Spare) return new(Why.TooBigTogether, item);
            }
            return new(Why.Fits);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or System.Security.SecurityException or ArgumentException or NotSupportedException)
        { return new(Why.Unknown, at); }
    }

    static (long Bytes, Why Bad) Measure(string item, FileAttributes a, CancellationToken stop)
    {
        long bytes = 0;
        var todo = new Stack<FileSystemInfo>();
        todo.Push((a & FileAttributes.Directory) != 0 ? new DirectoryInfo(item) : new FileInfo(item));
        while (todo.TryPop(out var e))
        {
            stop.ThrowIfCancellationRequested();
            if (e.FullName.Length > LongestPath) return (bytes, Why.TooLong);
            if ((e.Attributes & OnlineOnly) != 0) return (bytes, Why.Online);
            bytes += 1024;
            bool points = (e.Attributes & FileAttributes.ReparsePoint) != 0;
            if (points && e is DirectoryInfo && VolumeId(e.FullName) != null) return (bytes, Why.Unknown);       // another drive is mounted here
            if (points && e.LinkTarget != null) continue;
            if (e is FileInfo f) bytes += (f.Length + 4095) / 4096 * 4096;
            else if (e is DirectoryInfo d)
                foreach (var x in d.EnumerateFileSystemInfos()) { stop.ThrowIfCancellationRequested(); todo.Push(x); }
        }
        return (bytes, Why.Fits);
    }

    /// <summary>Whether the path's letter is a fixed drive's. Reads only what Windows knows of the letter.</summary>
    internal static bool OnThisPc(string path) => path.Length > 2 && path[1] == ':' && path[2] == '\\' && GetDriveTypeW(path[..3]) == 3;

    /// <summary>The Bin that takes what is in this folder, as Explorer's own settings have it.</summary>
    public static Bin Of(string folder)
    {
        try
        {
            if (VolumeRoot(folder) is not { } root) return new(Why.Unknown);
            uint kind = GetDriveTypeW(root);
            if (kind is 2 or 4 or 5 or 6) return new(Why.NoBin);                   // removable, network, disc, memory
            if (kind != 3 || VolumeId(root) is not { } id) return new(Why.Unknown);  // a "subst" letter has no volume of its own
            // a link on the way leads to another drive than the path says (Windows then names that drive): whose Bin would it be?
            if (!(folder.TrimEnd('\\') + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase)) return new(Why.Unknown);
            if (FinalPath(folder) is not { } real || !real.StartsWith(id, StringComparison.OrdinalIgnoreCase)) return new(Why.Unknown);
            if (!GetDiskFreeSpaceExW(root, out _, out ulong total, out _)) return new(Why.Unknown);

            const string Policy = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
            long? percent = null;
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                using var p = hive.OpenSubKey(Policy);
                if (Number(p, "NoRecycleFiles") is > 0) return new(Why.Off);
                if (Number(p, "RecycleBinSize") is { } n && (percent == null || n < percent)) percent = n;
            }
            using var k = Registry.CurrentUser.OpenSubKey(SettingsKey(id));
            if (Number(k, "NukeOnDelete") is > 0) return new(Why.Off);
            if (!Usable(root)) return new(Why.Unknown);
            long room = Number(k, "MaxCapacity") is { } mb ? mb * Mb : Usual((long)Math.Min(total, long.MaxValue));
            if (percent is { } c) room = Math.Min(room, (long)(total / 100.0 * c));
            return new(Why.Fits, id, room);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return new(Why.Unknown); }
    }

    /// Explorer's size for a Bin nobody changed: a tenth of the first 40 GB and a twentieth of the rest, in whole MB.
    public static long Usual(long total)
    {
        const long first = 40L * 1024 * Mb;
        return (Math.Min(total, first) / 10 + Math.Max(0, total - first) / 20) / Mb * Mb;
    }

    /// Where Explorer keeps the Bin's settings of one volume ("\\?\Volume{...}\").
    public static string SettingsKey(string id) =>
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + id[id.IndexOf('{')..].TrimEnd('\\');

    /// A Bin that cannot be opened makes Windows ask whether to empty it. No Bin yet is fine: Windows makes it.
    static bool Usable(string root)
    {
        foreach (string p in new[] { Path.Combine(root, "$Recycle.Bin"), Path.Combine(root, "$Recycle.Bin", Me()) })
        {
            FileAttributes a;
            try { a = File.GetAttributes(p); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return true; }
            if ((a & FileAttributes.Directory) == 0) return false;
            if (p.EndsWith("$Recycle.Bin", StringComparison.Ordinal)) continue;
            foreach (string _ in Directory.EnumerateFileSystemEntries(p)) break;
        }
        return true;
    }
    static string Me() { using var me = WindowsIdentity.GetCurrent(); return me.User?.Value ?? "?"; }

    static long? Number(RegistryKey? k, string name) => k?.GetValue(name) is int n ? (uint)n : null;

    /// <summary>Why nothing was deleted, and what the person can do. Null when it fits.</summary>
    public static string? Words(Verdict v)
    {
        string n = Path.GetFileName(v.Item?.TrimEnd('\\') ?? "") is { Length: > 0 } s ? $"\"{s}\"" : "one of the items";
        return v.Why switch
        {
            Why.Fits => null,
            Why.TooBig => $"nothing was deleted: {n} is too big for the Recycle Bin on its drive; it can only be deleted permanently",
            Why.TooBigTogether => "nothing was deleted: together these are too big for the Recycle Bin on their drive; delete fewer at a time, or delete them permanently",
            Why.NoBin => $"nothing was deleted: the drive {n} is on has no Recycle Bin; it can only be deleted permanently",
            Why.Off => $"nothing was deleted: the Recycle Bin is turned off for the drive {n} is on; turn it on in the Bin's properties, or delete permanently",
            Why.TooLong => $"nothing was deleted: {n}, or something in it, has a path too long for the Recycle Bin; shorten it, or delete permanently",
            Why.Online => $"nothing was deleted: {n}, or something in it, is only online and would not stay in the Recycle Bin; download it first, or delete permanently",
            _ => $"nothing was deleted: Mantle could not make sure that {n} goes into the Recycle Bin; try again, or delete permanently",
        };
    }

    static string? VolumeRoot(string path)
    {
        var b = new char[path.Length + 4];
        return GetVolumePathNameW(path, b, (uint)b.Length) ? Until0(b) : null;
    }
    /// "\\?\Volume{...}\" of a drive's root or of the folder a drive is mounted on; null for anything else.
    static string? VolumeId(string root)
    {
        var b = new char[64];
        return GetVolumeNameForVolumeMountPointW(root.TrimEnd('\\') + "\\", b, (uint)b.Length) ? Until0(b) : null;
    }
    static string? FinalPath(string folder)
    {
        using var h = CreateFileW(folder, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);      // no rights asked, any sharing, a folder too
        if (h.IsInvalid) return null;
        var b = new char[33000];
        uint n = GetFinalPathNameByHandleW(h, b, (uint)b.Length, 1);        // VOLUME_NAME_GUID
        return n == 0 || n >= b.Length ? null : new string(b, 0, (int)n) + "\\";
    }
    static string Until0(char[] b) => new(b, 0, Math.Max(0, Array.IndexOf(b, '\0')));

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetVolumePathNameW(string path, [Out] char[] volume, uint length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetVolumeNameForVolumeMountPointW(string root, [Out] char[] name, uint length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetDriveTypeW(string root);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetDiskFreeSpaceExW(string dir, out ulong mine, out ulong total, out ulong free);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
