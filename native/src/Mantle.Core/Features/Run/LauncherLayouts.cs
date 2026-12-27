using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Run;

/// <summary>One saved window layout as the launcher lists it: its name, how many windows, and the apps in it.</summary>
public sealed record LayoutRow(string Name, int Count, IReadOnlyList<string> Apps);

/// <summary>Runs a layout by name: (name, dry run, who asked) to how it went. Null = it did not say.</summary>
public delegate ValueTask<LaunchResult?> LayoutRunner(string name, bool dryRun, string via);

/// <summary>
/// lib/launcher-layouts.js: the bridge between the window layouts feature and the launcher. The feature hands in its
/// layouts and a runner (<see cref="Set"/>) and takes them away when it stops (<see cref="Clear"/>); the launcher reads
/// the rows on every search. It belongs to the service, not to an index build, so a rebuild never loses it.
/// </summary>
public sealed class LauncherLayouts
{
    public const string Prefix = "mantle:layout:";
    const string Via = "the launcher";

    // swapped whole: Search reads it on any thread
    volatile IReadOnlyList<LayoutRow> _layouts = [];
    volatile LayoutRunner? _runner;
    volatile string _why = "window layouts are not running (the feature is off, resting, or did not start)";

    /// The layouts there are now; a null runner keeps the one it has.
    public void Set(IEnumerable<LayoutRow>? list, LayoutRunner? runner = null)
    {
        _layouts = (list ?? []).Where(l => l?.Name != null).ToList();
        if (runner != null) _runner = runner;
    }

    /// No layouts and nothing to run them. A reason is kept and answered to whoever still asks.
    public void Clear(string? reason = null)
    {
        _layouts = [];
        _runner = null;
        if (!string.IsNullOrEmpty(reason)) _why = reason;
    }

    public IReadOnlyList<LauncherItem> Rows() => _layouts.Select(RowFor).ToList();

    static LauncherItem RowFor(LayoutRow l)
    {
        var names = l.Apps ?? [];
        string apps = string.Join(", ", names.Take(3)) + (names.Count > 3 ? "…" : "");
        return new LauncherItem
        {
            Id = Js.StableId("layout", l.Name), Kind = "setting", Name = "Layout: " + l.Name,
            Subtitle = "Window layout: " + l.Count + " window" + (l.Count == 1 ? "" : "s") + (apps.Length > 0 ? " (" + apps + ")" : ""),
            Path = Prefix + l.Name,
        };
    }

    public static bool IsLayoutPath(string? path) => path != null && path.StartsWith(Prefix, StringComparison.Ordinal);

    public async ValueTask<LaunchResult> RunAsync(string path, bool dryRun)
    {
        string name = IsLayoutPath(path) ? path[Prefix.Length..] : path;
        if (_runner is not { } run) return new LaunchResult(false, _why);
        try { return await run(name, dryRun, Via).ConfigureAwait(true) ?? new LaunchResult(false, "the layout did not say whether it ran"); }
        catch (Exception e) { return new LaunchResult(false, "the layout could not run: " + PlatformWords.Why(e)); }
    }
}
