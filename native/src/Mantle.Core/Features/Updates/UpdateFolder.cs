using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Updates;

/// <summary>
/// The folder Mantle and its installer share while an update runs: the installer, what is under way (pending.json), "the new
/// Mantle is up" (up-id) and what came of it (result-id.txt). Every call reads or writes the disk: never from the host
/// or a UI thread. A call that cannot do its work throws IOException or UnauthorizedAccessException.
/// </summary>
public interface IUpdateFolder
{
    string Dir { get; }
    /// Free bytes on its drive; null = Windows does not say.
    long? Free();
    /// A new, empty Mantle-Setup.exe.part, the old one gone.
    Stream NewPart();
    /// The part becomes Mantle-Setup.exe.
    void KeepPart();
    void DropPart();
    /// <summary>Is Mantle-Setup.exe there with exactly this size and sum? Then a hold on it: nobody can change the file until it is let go.</summary>
    Task<IDisposable?> HoldSetupAsync(long size, string sha256, CancellationToken stop);
    void DropSetup();
    /// A small text file, or null when there is none.
    string? Read(string name);
    void Write(string name, string text);
    void Remove(string name);
    /// <summary>Everything an update left behind goes. False: a file is still in use and stays; see <see cref="UpdateFolder.Clear"/> for when it goes.</summary>
    bool Clear();
}

/// <summary>The real one: <c>%LOCALAPPDATA%\Mantle Update</c>, or a test run's own folder. Only the names an update uses are
/// ever touched, and a folder that is a link to somewhere else is not used at all.</summary>
public sealed partial class UpdateFolder(string dir) : IUpdateFolder
{
    public const string Name = "Mantle Update", Part = UpdateSource.Installer + ".part", Pending = "pending.json";
    const int MaxText = 4096;

    public static string UpOf(string id) => "up-" + id;
    public static string ResultOf(string id) => "result-" + id + ".txt";

    [GeneratedRegex(@"^(pending\.json(\.tmp)?|up-[0-9a-f]{16}|result-[0-9a-f]{16}\.(txt|part)|Mantle-Setup\.exe(\.part)?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Ours();

    public string Dir { get; } = Path.GetFullPath(dir);

    string At(string name) => Ours().IsMatch(name) ? Path.Combine(Dir, name) : throw new IOException("not a file of an update");

    void Make()
    {
        var d = Directory.CreateDirectory(Dir);
        if ((d.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("the update folder is a link to another folder");
    }

    public long? Free()
    {
        try { return Path.GetPathRoot(Dir) is { Length: > 0 } root ? new DriveInfo(root).AvailableFreeSpace : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public Stream NewPart()
    {
        Make();
        return new FileStream(At(Part), FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024);
    }

    public void KeepPart() => File.Move(At(Part), At(UpdateSource.Installer), overwrite: true);
    public void DropPart() => File.Delete(At(Part));
    public void DropSetup() => File.Delete(At(UpdateSource.Installer));

    public async Task<IDisposable?> HoldSetupAsync(long size, string sha256, CancellationToken stop)
    {
        if (!File.Exists(At(UpdateSource.Installer))) return null;
        Make();
        var file = new FileStream(At(UpdateSource.Installer), FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (file.Length == size && Convert.ToHexStringLower(await SHA256.HashDataAsync(file, stop).ConfigureAwait(false)) == sha256)
            {
                var held = file;
                file = null;
                return held;
            }
            return null;
        }
        finally { if (file is not null) await file.DisposeAsync().ConfigureAwait(false); }
    }

    public string? Read(string name)
    {
        try
        {
            using var file = new FileStream(At(name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[MaxText];
            return Encoding.UTF8.GetString(bytes, 0, file.ReadAtLeast(bytes, MaxText, throwOnEndOfStream: false)).TrimStart('\uFEFF');
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    public void Write(string name, string text)
    {
        Make();
        string to = At(name);
        if (name != Pending) { File.WriteAllText(to, text); return; }
        string tmp = At(Pending + ".tmp");   // read by the installer and the next start: whole or not at all
        using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(Encoding.UTF8.GetBytes(text));
            file.Flush(true);
        }
        File.Move(tmp, to, overwrite: true);
    }

    public void Remove(string name) => File.Delete(At(name));

    public bool Clear()
    {
        if (!Directory.Exists(Dir)) return true;
        bool all = true;
        // pending.json last: a clearing that is cut off is done again by the next start. It goes even when another file is in use,
        // so the next start does not come back for that one: an installer goes at the next look that finds nothing to install, or the
        // next download replaces it, and a small file (named after its own update) goes when the next update is cleared up.
        foreach (string file in Directory.EnumerateFiles(Dir).Where(f => Ours().IsMatch(Path.GetFileName(f))).OrderBy(f => Path.GetFileName(f) == Pending).ToArray())
            try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { all = false; }
        return all;
    }
}
