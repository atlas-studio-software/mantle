using System;
using System.Collections.Generic;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// One line of the Users page: a signed-in user, or one process of theirs.
public sealed class UserRow
{
    public required string Key { get; init; }
    /// The user this process belongs to. Null = this row is the user.
    public UserRow? Of { get; init; }
    public bool IsUser => Of is null;
    /// The user's row, whichever of the two this is.
    public UserRow Person => Of ?? this;

    public int Session { get; init; }
    public string User { get; init; } = "";
    public string? Domain { get; init; }
    public string? FullName { get; init; }
    public string? NameWhy { get; init; }
    /// When they signed in, as Windows wrote it: session numbers are used again, this is not.
    public string? Logon { get; init; }
    public string? Status { get; init; }
    public bool Self { get; init; }
    public IReadOnlyList<TaskProc> Procs { get; init; } = Array.Empty<TaskProc>();

    public int Pid { get; init; }
    public string Created { get; init; } = "";
    public string File { get; init; } = "";
    public string? Path { get; init; }
    public string Name { get; init; } = "";
    /// Its place among the user's processes: the one with the most memory is 0.
    public int Rank { get; init; }

    public double? Cpu { get; init; }
    public double? Mem { get; init; }
    public double? Disk { get; init; }
    public double? Net { get; init; }
    public double? Gpu { get; init; }
    public string? Engine { get; init; }

    internal IReadOnlyList<UserRow>? Kids;
    public bool Gone => string.Equals(Status, "Disconnected", StringComparison.OrdinalIgnoreCase);
}

/// The pictures of the Users page: SVG path data on a 16 x 16 grid.
public static class UserIcons
{
    public const string
        Page = "M6 3.4a2.3 2.3 0 1 1 0 4.6 2.3 2.3 0 0 1 0-4.6z M1.8 12.9c.4-2.4 2-3.6 4.2-3.6s3.8 1.2 4.2 3.6 M10.4 3.7a2 2 0 0 1 0 4 M11.6 9.6c1.5.4 2.4 1.5 2.7 3.3",
        User = "M8 3a2.6 2.6 0 1 1 0 5.2A2.6 2.6 0 0 1 8 3z M3 13.5c.6-2.6 2.6-4 5-4s4.4 1.4 5 4",
        Disconnect = "M6.5 9.5 4.6 11.4a2 2 0 0 1-2.8-2.8L3.7 6.7 M9.5 6.5l1.9-1.9a2 2 0 0 1 2.8 2.8l-1.9 1.9 M2.5 2.5l11 11";
}
