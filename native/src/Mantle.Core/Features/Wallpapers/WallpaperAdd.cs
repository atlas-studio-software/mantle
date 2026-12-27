using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>What happened to one thing he added. <paramref name="Path"/> is what he gave; it is his, so it never goes in the log.</summary>
public sealed record WallpaperAdded(string Path, bool Ok, string Reason, string? Id = null, string Title = "");

/// <summary>Adds pictures, videos, GIFs, folders and .zip files by copying them into the library. Slow (it copies): call it off the UI thread.</summary>
public sealed partial class WallpaperAdder
{
    public const int Max = 100;
    /// The kinds the file dialog offers.
    public static readonly IReadOnlyList<string> DialogTypes = new[] { "mp4", "m4v", "webm", "ogv", "mov", "gif", "jpg", "jpeg", "png", "webp", "bmp", "avif", "zip" };
    public const string FilesDialogTitle = "Add wallpapers", FolderDialogTitle = "Add an HTML wallpaper folder", DialogFilterName = "Wallpapers";

    readonly WallpaperLibrary _lib;
    readonly ZipLimits _limits;
    readonly Action<string> _log;

    public WallpaperAdder(WallpaperLibrary library, Action<string>? log = null, ZipLimits? limits = null)
    {
        _lib = library;
        _log = log ?? (_ => { });
        _limits = limits ?? new ZipLimits();
    }

    /// <summary>Why a path is not even looked at, or null. A network path is refused by its name, so nothing asks the network.</summary>
    public string? Refuse(string? p)
    {
        if (string.IsNullOrEmpty(p) || p.Length > 1024 || p.Contains('\0')) return "that is not a file path";
        if (!(p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] is '\\' or '/'))
            return p.Length >= 2 && p[0] is '\\' or '/' && p[1] is '\\' or '/'
                ? "files on a network share cannot be added; copy them to this PC first" : "that is not a full path to a file on this PC";
        if (WallpaperPaths.Inside(_lib.Dir, p)) return "it is already inside Mantle's wallpaper folder";
        if (WallpaperPaths.Inside(p, _lib.Dir)) return "that folder holds Mantle's own wallpaper folder, so it cannot be added";
        return null;
    }

    /// <summary>Add each path in turn. The library is saved after each, so a stopped batch keeps what it has; <paramref name="each"/> is told each time.</summary>
    public IReadOnlyList<WallpaperAdded> Add(IReadOnlyList<string?> paths, Action<WallpaperAdded>? each = null, Func<bool>? stop = null)
    {
        var results = new List<WallpaperAdded>();
        if (paths.Count > Max) results.Add(new("", false, $"only {Max} can be added at once; the first {Max} were added"));
        foreach (var p in paths.Take(Max)) {
            if (stop?.Invoke() == true) break;
            var r = Refuse(p) is string no ? new WallpaperAdded(WallpaperProps.Cut(p ?? "", 260), false, no) : AddOne(p!, stop);
            if (r.Ok && _lib.Save() is string unsaved) r = r with { Reason = r.Reason + "; " + unsaved };
            results.Add(r);
            each?.Invoke(r);
        }
        int bad = results.Count(r => !r.Ok);
        if (results.Count > 0) _log($"add: {results.Count - bad} added, {bad} not added");
        return results;
    }

    WallpaperAdded AddOne(string p, Func<bool>? stop)
    {
        WallpaperAdded No(string why) => new(p, false, why);
        bool folder = Directory.Exists(p);
        if (!folder && !File.Exists(p)) return No("it does not exist (moved or deleted?)");
        if (_lib.Blocked is string gate) return No("it was not added: " + gate);
        try {
            if (folder) return AddFolder(p, p, fromZip: false, stop);
            string ext = WallpaperKinds.Ext(p);
            if (ext == ".zip") return AddZip(p, stop);
            if (WallpaperKinds.FromFile(p) is not string type)
                return No($"\"{(ext == "" ? "no extension" : ext)}\" is not a wallpaper Mantle can play: add a video (mp4, webm), a gif, a picture (jpg, png, webp), or a folder or .zip holding an HTML wallpaper");
            if (new FileInfo(p).Length == 0) return No("it is an empty file");
            string id = _lib.NewId(), name = Path.GetFileName(p);
            if (_lib.Files.CopyFile(p, Path.Combine(_lib.ItemDir(id), name), stop) is string bad) {
                _lib.Files.RemoveFolder(_lib.ItemDir(id));
                return No("copying it failed: " + _lib.Files.Why(bad, "copying a wallpaper in"));
            }
            return Keep(p, WallpaperItem.Make(id, Path.GetFileNameWithoutExtension(p), type, name, type == WallpaperKinds.Video ? null : name, null, "", "", "", null, From(p), _lib.Now()), "");
        } catch (Exception e) { return No("copying it failed: " + _lib.Files.Why(e, "copying a wallpaper in")); }
    }

    static JsonObject From(string p) => new() { ["from"] = "added", ["path"] = p };

    WallpaperAdded Keep(string p, WallpaperItem item, string more)
    {
        lock (_lib.Sync) _lib.Data.Arr("items")!.Add((JsonNode)item.Json);
        return new(p, true, $"added as a {(item.Type == WallpaperKinds.Gif ? "GIF" : WallpaperKinds.Label(item.Type).ToLowerInvariant())} wallpaper{more}", item.Id, item.Title);
    }

    WallpaperAdded AddZip(string zip, Func<bool>? stop)
    {
        string tmp = _lib.NewTempDir();
        try {
            return _lib.Files.Unzip(zip, tmp, _limits, stop) is string bad ? new(zip, false, "unzipping failed: " + bad) : AddFolder(tmp, zip, fromZip: true, stop);
        } finally { _lib.Files.RemoveFolder(tmp); }
    }

    WallpaperAdded AddFolder(string src, string given, bool fromZip, Func<bool>? stop)
    {
        WallpaperAdded No(string why) => new(given, false, why);
        var (dir, entry, why) = FindWebEntry(src);
        if (why != null) return No(why);
        string id = _lib.NewId();
        if (entry == null) {
            var (node, error) = JsonWithComments.Read(Path.Combine(dir, LivelyLibrary.InfoFile));
            if (error != null || node is not JsonObject info) return No("its LivelyInfo.json could not be read: " + (error ?? "it is not a wallpaper's record"));
            var (item, reason) = LivelyLibrary.Copy(_lib, new LivelyEntry(id, "", dir, info, null), null, From(given), outsideFile: !fromZip, stop);
            return item == null ? No(reason) : Keep(given, item, "");
        }
        string to = _lib.ItemDir(id);
        if (_lib.Files.CopyFolder(dir, to, out _, stop) is string bad) {
            _lib.Files.RemoveFolder(to);
            return No("copying it failed: " + _lib.Files.Why(bad, "copying a wallpaper in"));
        }
        string? thumb = Directory.EnumerateFiles(to).Select(f => Path.GetFileName(f)!).FirstOrDefault(f => ThumbRe().IsMatch(f));
        string title = fromZip ? Path.GetFileNameWithoutExtension(given) : Path.GetFileName(Path.TrimEndingDirectorySeparator(given));
        return Keep(given, WallpaperItem.Make(id, title, WallpaperKinds.Web, entry, thumb, null, "", "", "", null, From(given), _lib.Now()),
            thumb == null ? " (it has no thumbnail picture)" : "");
    }

    /// Where the page of an HTML wallpaper is: the folder, and the page's name (null = LivelyInfo.json says).
    static (string Dir, string? Entry, string? Why) FindWebEntry(string dir)
    {
        for (int deep = 0; ; deep++) {
            FileSystemInfo[] all;
            try { all = new DirectoryInfo(dir).GetFileSystemInfos(); } catch (Exception e) { return (dir, null, "the folder could not be read: " + WallpaperPaths.Why(e)); }
            var files = all.Where(f => f is FileInfo && !WallpaperPaths.IsLink(f)).Select(f => f.Name).ToArray();
            if (files.Any(f => f.Equals(LivelyLibrary.InfoFile, StringComparison.OrdinalIgnoreCase))) return (dir, null, null);
            if (files.FirstOrDefault(f => f.Equals("index.html", StringComparison.OrdinalIgnoreCase)) is string index) return (dir, index, null);
            var pages = files.Where(f => WallpaperKinds.Ext(f) is ".html" or ".htm").ToArray();
            if (pages.Length == 1) return (dir, pages[0], null);
            if (pages.Length > 1) return (dir, null, $"it has {pages.Length} .html files and no index.html or LivelyInfo.json, so there is no telling which one is the wallpaper");
            var subs = all.OfType<DirectoryInfo>().Where(d => !WallpaperPaths.IsLink(d)).ToArray();
            if (subs.Length != 1 || deep >= 16) return (dir, null, "it has no LivelyInfo.json, no index.html and no .html page, so it is not an HTML wallpaper");
            dir = subs[0].FullName;
        }
    }

    [GeneratedRegex(@"^(thumbnail|lively_t|preview|thumb)\.(jpe?g|png|webp|gif)$", RegexOptions.IgnoreCase)] private static partial Regex ThumbRe();
}
