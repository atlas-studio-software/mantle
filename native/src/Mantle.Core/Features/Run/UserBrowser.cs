using System;
using System.Collections.Generic;
using System.IO;

namespace Mantle.Core.Features.Run;

/// <summary>
/// lib/quartz-exe.js and the hand-off in the mantle-quartz-links contract: a link opens as
/// <c>"&lt;dir&gt;\node_modules\electron\dist\Quartz.exe" "&lt;dir&gt;" "&lt;url&gt;"</c>, exactly two arguments and no
/// switches, http and https only. Asked again for every open, so a browser installed (or rebuilt) since is found.
/// </summary>
public sealed record UserBrowser(string Dir, string Exe, bool Found)
{
    public const string DirEnv = "MANTLE_BROWSER_DIR";

    /// Quartz.exe when it is there, else Electron's own electron.exe beside it; neither: Quartz.exe is the one named as missing.
    public static UserBrowser Resolve(Func<string, string?>? env = null, Func<string, bool>? exists = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        exists ??= File.Exists;
        string? set = env(DirEnv);
        string dir = !string.IsNullOrEmpty(set) ? set : Path.Combine(env("USERPROFILE") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "browser");
        string dist = Path.Combine(dir, "node_modules", "electron", "dist"), quartz = Path.Combine(dist, "Quartz.exe"), electron = Path.Combine(dist, "electron.exe");
        if (exists(quartz)) return new(dir, quartz, true);
        return exists(electron) ? new(dir, electron, true) : new(dir, quartz, false);
    }

    public IReadOnlyList<string> Args(string url) => [Dir, url];

    public static bool IsWeb(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
}

/// <summary>lib/launcher-index.js webSearchUrl: Google, the query encoded the way Electron's encodeURIComponent does, spaces as +.</summary>
public static class WebSearch
{
    public const string Engine = "https://www.google.com/search?q=";
    public const int Max = 500;

    public static string Url(string q) => Engine + Uri.EscapeDataString(q)
        .Replace("%21", "!").Replace("%2A", "*").Replace("%27", "'").Replace("%28", "(").Replace("%29", ")").Replace("%20", "+");
}
