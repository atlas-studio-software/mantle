using System;
using System.IO;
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
}

public sealed class FilesDisk : IFilesDisk
{
    public FilesPaths.Kind Kind(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.Directory) != 0 ? FilesPaths.Kind.Dir : FilesPaths.Kind.File; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return FilesPaths.Kind.Gone; }
        catch (Exception) { return FilesPaths.Kind.Unreachable; }
    }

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
