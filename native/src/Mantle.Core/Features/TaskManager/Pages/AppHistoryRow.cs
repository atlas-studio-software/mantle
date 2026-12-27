using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>One app of App history. Bytes and seconds; null = not known, and the column says why.</summary>
public sealed record AppHistoryRow(string Name, string Identity)
{
    public string Key => "a:" + (Identity.Length > 0 ? Identity : Name);
    public double? Cpu { get; init; }
    public double? Net { get; init; }
    public double? Metered { get; init; }
    public double? NonMetered { get; init; }
    public double? Down { get; init; }
    public double? Up { get; init; }
    public double? Tiles { get; init; }
    /// It came as a package (the Store, or Windows' own apps): the ones Windows lists.
    public bool Packaged { get; init; }
    public string? Path { get; init; }
    /// Why there is no path, in the reader's own words.
    public string? PathWhy { get; init; }
}

/// <summary>What Windows' own history calls an app: a package, a file by its device path, or an entry of Windows itself.
/// Port of srumRows in Electron's lib/features/taskmgr.js.</summary>
public sealed partial class AppPaths
{
    public const string
        TwoDrives = "that file is on more than one drive, so Mantle cannot tell which one Windows counted",
        NoFile = "that file is not on this PC now (moved, deleted, or on a drive that is not connected)",
        InPackage = "a Store app: Windows keeps its files in a protected folder, so there is no one file to show",
        NotAFile = "a Windows entry, not a file";

    private readonly Func<IReadOnlyList<string>> _drives;
    private readonly Func<string, bool> _exists;

    /// <param name="drives">The drives that can be asked now, as "C:".</param>
    public AppPaths(Func<IReadOnlyList<string>>? drives = null, Func<string, bool>? exists = null) { _drives = drives ?? Fixed; _exists = exists ?? File.Exists; }

    // network drives are left out: one that is gone holds the answer up for many seconds
    private static IReadOnlyList<string> Fixed()
    {
        try { return DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady).Select(d => d.Name[..2]).ToArray(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    [GeneratedRegex(@"^([^\\/:*?""<>|\s_]+)_(?:[^_\\]*_){0,3}([a-z0-9]{13})(?:!.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Package();
    [GeneratedRegex(@"^\\device\\[^\\]+(\\.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Device();

    /// The same for a package's full name, its family name and its app id. Null = not a package.
    public static string? PackageKey(string? id) => id is not null && Package().Match(id) is { Success: true } m ? $"{m.Groups[1].Value}_{m.Groups[2].Value}".ToLowerInvariant() : null;
    /// The package a file under \WindowsApps\ came with: such a program's window can belong to Windows' own frame, not to its file.
    public static string? PackageOf(string path)
    {
        const string folder = @"\windowsapps\";
        var at = path.IndexOf(folder, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : PackageKey(path[(at + folder.Length)..].Split('\\')[0]);
    }
    /// The file without its drive ("\apps\x.exe"), or null.
    public static string? Tail(string id) => Device().Match(id) is { Success: true } m ? m.Groups[1].Value : AppRecord.IsPath(id) ? id[2..] : null;

    /// <summary>Finds each row's file. It asks the disk, so not on the window's thread.</summary>
    /// <param name="running">Paths of processes that run now: they settle which drive it is.</param>
    public IReadOnlyList<AppHistoryRow> Find(IReadOnlyList<AppHistoryRow> rows, IReadOnlyCollection<string> running)
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in running) if (AppRecord.IsPath(p)) known[p[2..]] = p;
        var drives = _drives();
        return rows.Select(r =>
        {
            var package = PackageKey(r.Identity) is not null;
            var tail = Tail(r.Identity);
            if (tail is null) return r with { Packaged = package, PathWhy = package ? InPackage : NotAFile };
            if (known.TryGetValue(tail, out var seen)) return r with { Packaged = package, Path = seen };
            var hits = drives.Select(d => d + tail).Where(_exists).Take(2).ToArray();
            return hits.Length == 1 ? r with { Packaged = package, Path = hits[0] } : r with { Packaged = package, PathWhy = hits.Length > 1 ? TwoDrives : NoFile };
        }).ToArray();
    }
}
