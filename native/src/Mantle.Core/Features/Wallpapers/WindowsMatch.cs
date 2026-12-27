using System;
using System.IO;
using System.Linq;
using Mantle.Core.Look;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>What Windows shows now. <paramref name="Fit"/> is "" when it is not known (and always for the lock screen).</summary>
public sealed record WindowsPicture(bool Ok, string? Picture, string Fit = "", string Reason = "");

/// <summary>How it stands, for Settings. <paramref name="Ok"/> null = nothing was tried.</summary>
public sealed record MatchState(bool? Ok, string Text, string Reason = "");

/// <summary>
/// Windows' own wallpaper, or the lock screen, kept the same as Mantle's (lib/look-desktop.js matchWindows and matchLock). A PLAN only: it
/// never touches Windows. <see cref="Plan"/> names the file to set, the caller sets it (fit "fill") and answers with <see cref="Done"/>.
/// Only a <c>--live</c> run that is the only shell may carry it out; any other run passes <c>leftAlone</c>. Plan it only after a still was
/// shared or adopted, never while a game rests the wallpaper.
/// </summary>
public sealed class WindowsMatch(bool lockScreen)
{
    static readonly string[] Wallpaper = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".webp" }, Lock = { ".jpg", ".jpeg", ".png", ".bmp" };
    readonly string _name = lockScreen ? "the lock screen" : "Windows' wallpaper";
    string? _done;

    public MatchState State { get; private set; } = new(null, "");

    string Name => lockScreen ? "The lock screen" : _name;
    MatchState Matches(string note = "") => new(true, Name + " matches" + (note == "" ? "" : $" ({note})"));
    MatchState Unchanged(string reason) => new(false, Name + " was not changed", reason);

    /// <summary>The file this should show: a picture's own where Windows can read it, else the still.</summary>
    public string? Target(DesktopPick pick, string? still)
    {
        bool own = pick.Type is "builtin" or WallpaperKinds.Picture && Can(pick.File, Wallpaper) && (!lockScreen || Can(pick.File, Lock));
        return own ? pick.File : string.IsNullOrEmpty(still) ? null : still;
    }

    static bool Can(string? file, string[] kinds) => !string.IsNullOrEmpty(file) && kinds.Contains(Path.GetExtension(file).ToLowerInvariant());

    /// <summary>
    /// The file to set now, or null: nothing to do (<see cref="State"/> says why). <paramref name="read"/> is null when Windows cannot be
    /// reached. <paramref name="leftAlone"/>: why this run may not change Windows, such as "Test run"; then Windows is not even read.
    /// </summary>
    public string? Plan(string? target, Func<WindowsPicture>? read, string? leftAlone = null)
    {
        if (string.IsNullOrEmpty(target)) return null;
        if (leftAlone != null) { State = new(null, $"{leftAlone}: {_name} is left alone"); return null; }
        if (read == null) { State = Unchanged($"this Mantle has no way to reach {_name}"); return null; }
        if (Same(_done, target)) return null;
        WindowsPicture now;
        try { now = read(); } catch (Exception e) { now = new(false, null, "", PlatformWords.Why(e)); }
        if (!now.Ok || !Same(now.Picture, target) || !(lockScreen || now.Fit is "" or "fill")) return target;
        _done = target;
        State = Matches();
        return null;
    }

    /// Set or seen by this run already: Windows need not be read.
    internal bool IsDone(string? target) => State.Ok == true && Same(_done, target);

    /// <summary>What came of setting <paramref name="target"/>. A failure is tried again at the next plan.</summary>
    public void Done(string target, bool ok, string reason = "", string note = "")
    {
        _done = ok ? target : null;
        State = ok ? Matches(lockScreen ? "" : note) : Unchanged(reason != "" ? reason : "Windows gave no reason");
    }

    static bool Same(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); } catch (Exception) { return false; }
    }
}
