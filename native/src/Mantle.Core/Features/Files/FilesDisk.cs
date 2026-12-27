using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Files;

/// <summary>The few direct disk reads the Files feature makes itself (everything else is the sidecar's). Tests give a fake.
/// Nothing here writes, moves or deletes.</summary>
public interface IFilesDisk
{
    /// What is at the path now. Never throws. May block: the feature asks it on the host thread for known local drives only.
    FilesPaths.Kind Kind(string path);
    /// Watch one folder (not its subfolders). <paramref name="changed"/> and <paramref name="failed"/> may arrive on any thread.
    /// Throws when the folder cannot be watched.
    IDisposable Watch(string path, Action changed, Action failed);
    /// Whether this is on a drive of this PC, which answers at once. Asks no drive; never throws.
    bool Local(string path) => false;
    /// Where the path really is once every link and junction on the way is followed; null when nothing is there.
    string? Resolve(string path) => Kind(path) == FilesPaths.Kind.Gone ? null : path;
    /// Whether these items have room where they go, replacing what is there. May take long; never throws.
    FilesRoom.Answer Room(IReadOnlyList<(string Src, string To)> items, bool move, CancellationToken stop) => FilesRoom.Answer.Fits;
    /// Whether all of these surely go into their drives' Recycle Bins. May take long; never throws. Not known is a no.
    FilesBin.Verdict Bin(IReadOnlyList<string> items, CancellationToken stop) => new(FilesBin.Why.Unknown);
}

public sealed class FilesDisk : IFilesDisk
{
    public FilesRoom.Answer Room(IReadOnlyList<(string Src, string To)> items, bool move, CancellationToken stop) =>
        FilesRoom.Check(items, move, FilesRoom.Volume, FilesRoom.Free, stop);
    public FilesBin.Verdict Bin(IReadOnlyList<string> items, CancellationToken stop) => FilesBin.Check(items, FilesBin.Of, stop);

    public FilesPaths.Kind Kind(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.Directory) != 0 ? FilesPaths.Kind.Dir : FilesPaths.Kind.File; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return FilesPaths.Kind.Gone; }
        catch (Exception) { return FilesPaths.Kind.Unreachable; }
    }

    public string? Resolve(string path)
    {
        if (Kind(path) == FilesPaths.Kind.Gone) return null;
        string at = path;
        // each link found is replaced by where it points, and the walk starts over; a loop of links ends at 64
        for (int hops = 0; hops < 64; hops++)
        {
            string? next = null;
            for (string? p = at; p != null && next == null; p = Path.GetDirectoryName(p))
            {
                FileAttributes a;
                try { a = File.GetAttributes(p); } catch (Exception) { return @"\\?\unknown"; }
                if ((a & FileAttributes.ReparsePoint) == 0) continue;
                string? to;
                try { to = Directory.ResolveLinkTarget(p, false)?.FullName; } catch (Exception) { return @"\\?\unknown"; }
                if (to != null) next = at.Length > p.Length ? Path.Combine(to, at[p.Length..].TrimStart('\\')) : to;
            }
            if (next == null) return at;
            at = next;
        }
        return @"\\?\unknown";     // inside no folder: a guard refuses it
    }

    public bool Local(string path) => FilesBin.OnThisPc(path);

    public IDisposable Watch(string path, Action changed, Action failed)
    {
        var w = new FileSystemWatcher(path)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                | NotifyFilters.Attributes | NotifyFilters.CreationTime,
        };
        try
        {
            w.Changed += (_, _) => changed();
            w.Created += (_, _) => changed();
            w.Deleted += (_, _) => changed();
            w.Renamed += (_, _) => changed();
            // More changes than the buffer holds is still "something changed", not a watcher that stopped.
            w.Error += (_, e) => { if (e.GetException() is InternalBufferOverflowException) changed(); else failed(); };
            w.EnableRaisingEvents = true;
            return w;
        }
        catch { w.Dispose(); throw; }
    }
}
