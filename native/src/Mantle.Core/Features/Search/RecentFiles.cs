using System;
using System.Collections.Generic;
using System.IO;
using Mantle.Core.Features.LauncherIndex;

namespace Mantle.Core.Features.Search;

/// <summary>
/// lib/features/search.js#makeRecent: was this file opened lately? Windows keeps a shortcut per opened file in
/// <c>%APPDATA%\Microsoft\Windows\Recent</c>; one named like the row that really points at the row's path says yes. The
/// folder is listed only when a search asks and the listing is kept 60 s; a shortcut is read only when its name matches.
/// No folder, no reader or a broken shortcut: not recent, never an error.
/// </summary>
public sealed class RecentFiles
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    readonly string? _dir;
    readonly Func<string, string?>? _target;
    readonly Func<DateTimeOffset> _now;
    Dictionary<string, string>? _links;
    DateTimeOffset _at;

    public RecentFiles(string? dir, Func<string, string?>? readTarget, Func<DateTimeOffset>? now = null) { _dir = dir; _target = readTarget; _now = now ?? (static () => DateTimeOffset.UtcNow); }

    /// The user's own Recent folder, read with Mantle's .lnk reader.
    public static RecentFiles ForWindows()
    {
        string app = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return new(app.Length > 0 ? Path.Combine(app, "Microsoft", "Windows", "Recent") : null, static p => LnkFile.ReadFile(p).Target);
    }

    public bool IsRecent(string name, string path)
    {
        if (_dir == null || _target == null) return false;
        var now = _now();
        if (_links == null || now - _at >= Ttl)
        {
            var m = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                foreach (var f in Directory.EnumerateFiles(_dir, "*.lnk"))
                    if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) m[Js.Lower(Path.GetFileName(f)[..^4])] = f;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { m.Clear(); }
            _links = m; _at = now;
        }
        if (!_links.TryGetValue(Js.Lower(name), out var lnk)) return false;
        try { return _target(lnk) is { Length: > 0 } t && string.Equals(Path.GetFullPath(t), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }     // an unreadable shortcut only loses its boost
    }
}
