using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.TaskManager.Pages;

public enum ProcKind { App, Child, Window }

/// One open window, as Windows listed it.
internal sealed record ProcWindow(string Hwnd, string Title, string? State);

/// What <c>taskmgr.procextra</c> says about one process.
internal sealed record ProcExtra(bool? Efficiency, string? Publisher, string? Cmdline);

/// <summary>One line of the Processes page: an app, one of its processes, or one of its windows. Made again each sample.</summary>
public sealed class ProcRow
{
    public required ProcKind Kind { get; init; }
    /// The row's own part of its key: <see cref="TaskGroup.Key"/>, <c>p[pid]|[created]</c> or <c>w[pid]:[window]</c>.
    public required string Key { get; init; }
    /// The app it belongs to (itself, at the top).
    public required TaskGroup App { get; init; }
    public ProcRow? Parent { get; init; }
    /// The process: an app's main one, a window's own.
    public required int Pid { get; init; }
    public required string Created { get; init; }
    public required string Name { get; init; }
    public string File { get; init; } = "";
    public string? Title { get; init; }
    public string? Path { get; init; }
    public int Windows { get; init; }
    /// A window's handle; null when Windows has not listed it.
    internal ProcWindow? Window { get; init; }

    public double? Mem { get; init; }
    public double? Cpu { get; init; }
    /// Bytes a second. Null = not known (yet).
    public double? Disk { get; init; }
    public double? Net { get; init; }
    public double? Gpu { get; init; }
    public string? Engine { get; init; }
    public bool Hung { get; init; }
    public bool Suspended { get; init; }
    /// Null = Windows did not let Mantle see it.
    public bool? Efficiency { get; init; }
    public string? Publisher { get; init; }
    public string? Cmdline { get; init; }

    internal IReadOnlyList<ProcRow>? Kids;
    /// An app that was closed: it stays a moment with what came of it, and nothing can be done with it any more.
    internal bool Closed { get; set; }

    public bool Top => Kind == ProcKind.App;
    /// An app of more than one process.
    public bool Several => Top && App.Count > 1;
    public bool CanOpen => !Closed && Kind switch { ProcKind.App => App.Count > 1 || Windows > 0, ProcKind.Child => Windows > 0, _ => false };
    public bool IsMantle => App.Kind == "mantle";
    public bool IsWindows => App.Kind == "windows";
    /// Explorer without a window of its own is shown with Windows' processes, as Windows does.
    public string Group => IsExplorer && Windows == 0 ? "windows" : App.Kind;
    /// The row that is Windows Explorer itself, in whichever group its open windows put it: it is restarted, not ended.
    public bool IsExplorer => Top && File.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
    public string Label => Several ? $"{Name} ({App.Count})" : Name;
    /// Where a note about this row is written: a window has none of its own.
    internal ProcRow Said => Kind == ProcKind.Window ? AppRow : this;
    internal ProcRow AppRow => Parent?.AppRow ?? this;
}

/// The Processes page's pictures: SVG path data on a 16 x 16 grid.
public static class ProcIcons
{
    public const string
        Page = "M3.7 2.5h2.1a1.2 1.2 0 0 1 1.2 1.2v2.1A1.2 1.2 0 0 1 5.8 7H3.7a1.2 1.2 0 0 1-1.2-1.2V3.7a1.2 1.2 0 0 1 1.2-1.2z"
            + " M10.2 2.5h2.1a1.2 1.2 0 0 1 1.2 1.2v2.1A1.2 1.2 0 0 1 12.3 7h-2.1A1.2 1.2 0 0 1 9 5.8V3.7a1.2 1.2 0 0 1 1.2-1.2z"
            + " M3.7 9h2.1A1.2 1.2 0 0 1 7 10.2v2.1a1.2 1.2 0 0 1-1.2 1.2H3.7a1.2 1.2 0 0 1-1.2-1.2v-2.1A1.2 1.2 0 0 1 3.7 9z"
            + " M10.2 9h2.1a1.2 1.2 0 0 1 1.2 1.2v2.1a1.2 1.2 0 0 1-1.2 1.2h-2.1A1.2 1.2 0 0 1 9 12.3v-2.1A1.2 1.2 0 0 1 10.2 9z",
        End = "M8 2.4a5.6 5.6 0 1 1 0 11.2A5.6 5.6 0 0 1 8 2.4z M4.1 11.9 11.9 4.1",
        Leaf = "M3 13c0-6 3.6-9.6 10-10-.4 6.4-4 10-10 10z M3 13 9 7",
        View = "M8 5.8a2.2 2.2 0 1 1 0 4.4A2.2 2.2 0 0 1 8 5.8z M1.6 8C3 5.2 5.3 3.8 8 3.8S13 5.2 14.4 8C13 10.8 10.7 12.2 8 12.2S3 10.8 1.6 8z",
        Restart = "M12.8 8A4.8 4.8 0 1 1 11.3 4.5 M12.6 2.4v2.8H9.8",
        Pause = "M6 4v8M10 4v8",
        Lock = "M4.5 7.5h7a1 1 0 0 1 1 1v3a1 1 0 0 1-1 1h-7a1 1 0 0 1-1-1v-3a1 1 0 0 1 1-1z M6 7.5V6a2 2 0 0 1 4 0v1.5";
}
