using System;
using System.IO;
using System.Threading;

namespace Mantle.Core.Data;

/// <summary>
/// The ONLY code in Mantle.Core.Data and Mantle.Core.Look that changes a file. Every method asks the
/// <see cref="WriteGate"/> first and does nothing at all when it refuses, so the read-only promise (native
/// never writes the user's Electron data before the switch-over) has exactly one place to hold.
/// ReadOnlyTests fails when a writing call appears in any other file of those two folders.
///
/// Every method answers null on success, else plain words; none throws.
/// </summary>
public sealed class SafeFile
{
    public WriteGate Gate { get; }

    public SafeFile(WriteGate gate) => Gate = gate ?? throw new ArgumentNullException(nameof(gate));

    /// <summary>Mantle's own writes flush the new copy to disk (FlushFileBuffers) before the rename, so a power cut leaves
    /// the old file or the new one, never a torn one (Electron's writeFileSync never does). Only a test's stand-in for an
    /// Electron app (Helm, Quartz) turns it off, to write as that app does.</summary>
    public SafeFile(WriteGate gate, bool flushToDisk) : this(gate) => FlushToDisk = flushToDisk;

    public bool FlushToDisk { get; } = true;

    /// <summary>Tests only: called on the writing thread each time the rename over <c>path</c> was refused and is about
    /// to be tried again (path, the attempt that failed from 0, the code), while the tmp copy waits beside it. It lets a test
    /// release a file it holds at a known moment instead of racing the retry delays. A throw from it is ignored.</summary>
    public Action<string, int, string>? OnRenameRefused { get; init; }

    /// Node's error code for an exception (ENOENT, EPERM, EBUSY, ...), for messages that must read like Electron's.
    internal static string Code(Exception e) => e switch {
        FileNotFoundException => "ENOENT",
        DirectoryNotFoundException => "ENOENT",
        UnauthorizedAccessException => "EPERM",
        PathTooLongException => "ENAMETOOLONG",
        IOException io when (io.HResult & 0xFFFF) == 32 => "EBUSY",    // ERROR_SHARING_VIOLATION
        IOException io when (io.HResult & 0xFFFF) == 33 => "EBUSY",    // ERROR_LOCK_VIOLATION
        IOException io when (io.HResult & 0xFFFF) == 80 || (io.HResult & 0xFFFF) == 183 => "EEXIST",
        IOException io when (io.HResult & 0xFFFF) == 112 => "ENOSPC",
        IOException => "EIO",
        _ => e.GetType().Name,
    };

    static bool Retryable(string code) => code is "EBUSY" or "EPERM" or "EACCES";

    /// <summary>
    /// Write <paramref name="bytes"/> to <paramref name="tmpPath"/>, then rename it over <paramref name="path"/>
    /// (Electron's tmp-and-rename). The folder is made when missing. A rename refused as busy is tried again
    /// after each delay in <paramref name="retryMs"/>. On failure the tmp file is removed and the old file is untouched.
    /// <paramref name="before"/> is asked right before EACH rename try: a word back means "not any more", and that word is
    /// the answer (the tmp file removed, the old file untouched).
    /// </summary>
    public string? WriteAtomic(string path, byte[] bytes, string tmpPath, ReadOnlySpan<int> retryMs = default, Func<string?>? before = null)
    {
        string? no = Gate.Refusal(path) ?? Gate.Refusal(tmpPath);
        if (no != null) return no;
        try {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None)) {
                fs.Write(bytes);
                if (FlushToDisk) fs.Flush(true);   // durable before the rename (see FlushToDisk)
            }
        } catch (Exception e) {
            TryRemove(tmpPath);
            return "the new copy could not be written (" + Code(e) + ")";
        }
        for (int attempt = 0; ; attempt++) {
            try {
                if (before?.Invoke() is string stop) { TryRemove(tmpPath); return stop; }
                File.Move(tmpPath, path, overwrite: true);
                return null;
            } catch (Exception e) {
                string code = Code(e);
                if (attempt < retryMs.Length && Retryable(code)) {
                    try { OnRenameRefused?.Invoke(path, attempt, code); } catch (Exception) { /* a test hook never breaks a write */ }
                    Thread.Sleep(retryMs[attempt]);
                    continue;
                }
                TryRemove(tmpPath);
                return code + (attempt > 0 ? " (after " + (attempt + 1) + " tries)" : "");
            }
        }
    }

    /// <summary>Add <paramref name="text"/> (UTF-8, no mark in front) to the end of a file; the file and its folder are made when
    /// missing. For a history of short lines (power use): never for a file that is replaced whole.</summary>
    public string? AppendText(string path, string text)
    {
        string? no = Gate.Refusal(path);
        if (no != null) return no;
        try {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            fs.Write(System.Text.Encoding.UTF8.GetBytes(text));
            if (FlushToDisk) fs.Flush(true);
            return null;
        } catch (Exception e) { return Code(e); }
    }

    /// Rename <paramref name="path"/> to <paramref name="aside"/>: the <c>.unreadable</c> rule and look.json's
    /// <c>.bad-&lt;time&gt;</c> copies. Never over an existing file, unless <paramref name="over"/> (the one <c>.bad</c> copy usage/ keeps).
    public string? MoveAside(string path, string aside, bool over = false)
    {
        string? no = Gate.Refusal(path) ?? Gate.Refusal(aside);
        if (no != null) return no;
        try { File.Move(path, aside, overwrite: over); return null; }
        catch (Exception e) { return Code(e); }
    }

    /// <summary>Make a folder (and its parents) when it is missing: the look-sync folder before it is watched
    /// (look-sync.js <c>mkdirSync(dir, {recursive: true})</c>). An existing folder is success and asks nothing.</summary>
    public string? EnsureFolder(string dir)
    {
        if (Directory.Exists(dir)) return null;
        string? no = Gate.FolderRefusal(dir);   // lane r11-notes-gate: never a subfolder of Mantle Notes
        if (no != null) return no;
        try { Directory.CreateDirectory(dir); return null; }
        catch (Exception e) { return Code(e); }
    }

    /// Remove one file this code made (a tmp left by a crash, an old still). Missing is success.
    public string? Remove(string path)
    {
        string? no = Gate.Refusal(path);
        if (no != null) return no;
        return TryRemove(path);
    }

    /// <summary>Remove a folder with everything in it (a link to one: only the link). Missing is success. Only for a folder that
    /// stands where one of our own files belongs, so the caller names it; never a data folder itself.</summary>
    public string? RemoveFolder(string dir)
    {
        string? no = Gate.Refusal(dir);
        if (no != null) return no;
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); return null; }
        catch (Exception e) { return Code(e); }
    }

    string? TryRemove(string path)
    {
        if (Gate.Refusal(path) != null) return "refused";
        try { if (File.Exists(path)) File.Delete(path); return null; }
        catch (Exception e) { return Code(e); }
    }
}
