using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Clips;

// lane rec-1221: what the Clips engine needs from the disk and from the windows that draw it, as seams.

/// <summary>The Captures folder. Every method but Watch may block, so the engine calls them off the host thread. A missing
/// folder lists as empty; any other failure throws, and the engine turns it into words.</summary>
public interface IClipsFiles
{
    IReadOnlyList<ClipsFile> List(string dir);
    /// Null when the file is gone.
    ClipsFile? Stat(string path);
    ClipsMp4Info Info(string path);
    ClipsMp4Cut Cut(string src, string dst, long startMs, long endMs, CancellationToken stop);
    /// Null when the folder does not exist. changed / lost may come on any thread; lost = the watch ended, with a reason.
    IDisposable? Watch(string dir, Action changed, Action<string> lost);
}

/// The real disk.
public sealed class DiskClipsFiles : IClipsFiles
{
    static long Ms(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    static ClipsFile Of(FileInfo f) => new(f.Name, f.Length, Ms(f.LastWriteTimeUtc), Ms(f.CreationTimeUtc));

    public IReadOnlyList<ClipsFile> List(string dir)
    {
        var list = new List<ClipsFile>();
        if (!Directory.Exists(dir)) return list;
        foreach (FileInfo f in new DirectoryInfo(dir).EnumerateFiles()) {
            if (ClipsCore.KindOf(f.Name) == null) continue;
            try {
                // a directory entry's size and time lag while another program still writes; the open recording needs true ones
                f.Refresh();
                if (f.Exists) list.Add(Of(f));
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // gone between the listing and the look
        }
        return list;
    }

    public ClipsFile? Stat(string path)
    {
        var f = new FileInfo(path);
        return f.Exists ? Of(f) : null;
    }

    public ClipsMp4Info Info(string path) => ClipsMp4.QuickInfo(path);

    public ClipsMp4Cut Cut(string src, string dst, long startMs, long endMs, CancellationToken stop) => ClipsMp4.Cut(src, dst, startMs, endMs, stop);

    public IDisposable? Watch(string dir, Action changed, Action<string> lost)
    {
        if (!Directory.Exists(dir)) return null;
        var w = new FileSystemWatcher(dir) {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        w.Created += (_, _) => changed();
        w.Deleted += (_, _) => changed();
        w.Renamed += (_, _) => changed();
        w.Changed += (_, _) => changed();
        w.Error += (_, e) => {
            // too many changes at once only loses their names, and the watch goes on: list again. Anything else ended it.
            if (e.GetException() is InternalBufferOverflowException) changed();
            else lost(ClipsWords.Of(e.GetException()));
        };
        try { w.EnableRaisingEvents = true; } catch { w.Dispose(); throw; }
        return w;
    }
}

/// One failure as a short reason. File errors carry the path in their message, and a clip's name is a window title: never repeat it.
public static class ClipsWords
{
    public static string Of(Exception? e) => e switch {
        null => "no reason was given",
        ClipsMp4Exception => PlatformWords.Why(e),
        UnauthorizedAccessException => "Windows denied access",
        FileNotFoundException => "the file is no longer there",
        DirectoryNotFoundException => "the folder is no longer there",
        PathTooLongException => "its path is too long",
        IOException io => (io.HResult & 0xffff) switch {
            32 or 33 => "another program is using the file",
            39 or 112 => "the disk is full",
            80 or 183 => "a file with that name is already there",
            _ => $"Windows reported a file error (0x{io.HResult:x8})",
        },
        _ => "it failed: " + PlatformWords.Why(e),
    };
}

/// <summary>The cache of what the MP4 indexes say (length, picture size), one small JSON file beside the thumbnails, keyed by
/// <see cref="ClipsCore.ThumbKey"/>. Only a cache: a missing or damaged file reads as empty.</summary>
public static class ClipsMetaFile
{
    public static Dictionary<string, ClipsMeta> Read(string file)
    {
        var all = new Dictionary<string, ClipsMeta>(StringComparer.Ordinal);
        try {
            if (!File.Exists(file) || new FileInfo(file).Length > 8 * 1024 * 1024) return all;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(file));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return all;
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
                all[p.Name] = new ClipsMeta(Long(p.Value, "durationMs"), (int?)Long(p.Value, "width"), (int?)Long(p.Value, "height"));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return all;
    }

    static long? Long(JsonElement o, string k) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) && d is >= 0 and < int.MaxValue
            ? (long)d : null;

    public static void Write(string file, IReadOnlyDictionary<string, ClipsMeta> all)
    {
        var o = new JsonObject();
        foreach (var (k, m) in all) o[k] = new JsonObject { ["durationMs"] = m.DurationMs, ["width"] = m.Width, ["height"] = m.Height };
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, o.ToJsonString());
        File.Move(tmp, file, overwrite: true);
    }
}

/// What a window answered: shown or not, whether it had to be made first, and why not.
public sealed record ClipsShown(bool Ok, bool Cold = false, string? Why = null);

/// What one of the gallery's own buttons did.
public sealed record ClipsWindowReply(bool Ok, bool? Maximized = null, string? Why = null);

/// <summary>The panel and the gallery windows, drawn by the app. All calls are on the host thread and return at once.
/// While no surface is given Win+G stays Windows' Game Bar, and the commands that need a window say so.</summary>
public interface IClipsSurface
{
    /// Called once at install; galleryClosed must be called on the host thread when the gallery's window is gone.
    void Attach(Action galleryClosed);
    /// Shows the panel at this height (DIP, margins included), making its window if it has none.
    ClipsShown ShowPanel(int height);
    void ResizePanel(int height);
    /// Off screen but kept, so the next Win+G is quick.
    void HidePanel(string why);
    /// Destroyed: no window, no memory.
    void DropPanel(string why);
    /// Makes the one gallery, or restores and focuses it.
    ClipsShown OpenGallery();
    /// op: "close", "min" or "max".
    ClipsWindowReply GalleryWindow(string op);
    /// The gallery's centre on screen in DIP, or null when it is not open.
    (int X, int Y)? GalleryCentre();
}
