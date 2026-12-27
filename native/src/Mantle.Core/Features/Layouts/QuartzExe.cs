using System;
using System.Collections.Generic;
using System.IO;

namespace Mantle.Core.Features.Layouts;

/// <summary>
/// lib/quartz-exe.js: which program is the browser Quartz. It runs from <c>~/browser</c> with Electron's runtime, as
/// Quartz.exe or (right after an Electron update) as the bare electron.exe beside it. STARTING it takes the first that
/// exists; RECOGNISING it takes either. Only these two paths count: any other electron.exe is another app.
/// </summary>
public sealed class QuartzExe
{
    /// <c>MANTLE_BROWSER_DIR</c>, else <c>~/browser</c>.
    public static QuartzExe Default { get; } = new(Environment.GetEnvironmentVariable("MANTLE_BROWSER_DIR") is { Length: > 0 } d
        ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "browser"));

    public QuartzExe(string dir)
    {
        Dir = dir;
        string dist = Path.Combine(dir, "node_modules", "electron", "dist");
        Candidates = [Path.Combine(dist, "Quartz.exe"), Path.Combine(dist, "electron.exe")];
    }

    public string Dir { get; }

    /// Preferred first: Quartz.exe, electron.exe.
    public IReadOnlyList<string> Candidates { get; }

    /// The one to start: the first that exists, else the preferred one (so the caller's own check names a real path).
    public string ToStart(Func<string, bool> exists)
    {
        foreach (var c in Candidates) if (exists(c)) return c;
        return Candidates[0];
    }

    public bool Is(string? exe)
    {
        if (string.IsNullOrEmpty(exe)) return false;
        string e = exe.Replace('/', '\\');
        foreach (var c in Candidates) if (string.Equals(c.Replace('/', '\\'), e, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
