using System;
using System.Collections.Generic;
using System.IO;
using Mantle.Core.Features.Pinned;
using Mantle.Core.State;

namespace Mantle.Core.Features.WindowList;

/// <summary>One of Mantle's own app windows (lib/mantle-apps.js APPS).</summary>
/// <param name="Key">Its feature's name, for <see cref="StandIns.Unavailable"/>.</param>
/// <param name="Title">Its window's exact title, and the name on the bar.</param>
/// <param name="Aumid">The id its windows and its own pin carry.</param>
/// <param name="WindowsName">Windows' own app it stands in for, as the menus name it.</param>
/// <param name="WindowsTarget">How Windows' own is opened when there is no pin to open it from.</param>
/// <param name="Command">The command that opens Mantle's.</param>
public sealed record MantleApp(string Key, string Title, string Aumid, string WindowsName, string WindowsTarget, string Command, string Icon);

/// <summary>
/// Mantle Settings and Mantle Task Manager as apps on the bar (lib/mantle-apps.js, BAR-291..294): which window is one, which
/// pin of Windows' own app one stands in for, its icon, and whether it can open right now. Windows' pins are never
/// changed: a pin of Windows' Settings keeps its place and its shortcut, and opens Mantle's. Files and the Player have no
/// native window yet, so they are not here.
/// </summary>
public static class StandIns
{
    public static readonly MantleApp Settings = new("settings", "Mantle Settings", "Mantle.Settings", "Windows Settings", "ms-settings:", "settings.open", "mantle-settings-64.png");
    public static readonly MantleApp TaskManager = new("taskmgr", "Mantle Task Manager", "Mantle.TaskManager", "Windows Task Manager",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Taskmgr.exe"), "taskmgr.open", "mantle-taskmgr-64.png");
    public static readonly IReadOnlyList<MantleApp> All = new[] { Settings, TaskManager };

    const string WinSettingsAumid = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
    public const string IconResource = "Mantle.Core.AppIcons.";

    static bool Same(string? a, string b) => a != null && a.Equals(b, StringComparison.OrdinalIgnoreCase);
    static string Base(string? p) => string.IsNullOrEmpty(p) ? "" : Path.GetFileName(p.Trim());

    /// A running window: by its own id, else by Mantle's exe (or no exe read) and the exact title.
    public static MantleApp? ForWindow(string? aumid, string? exe, string? title)
    {
        foreach (var a in All) if (Same(aumid, a.Aumid)) return a;
        string b = Base(exe);
        if (b.Length > 0 && !Same(b, "electron.exe") && !Same(b, "mantlenative.exe")) return null;
        foreach (var a in All) if (title == a.Title) return a;
        return null;
    }

    /// Mantle's own pin of one of its apps: by id alone, since the exe is every Mantle window's.
    public static MantleApp? ForPin(Pin p)
    {
        foreach (var a in All) if (Same(p.Aumid, a.Aumid)) return a;
        return null;
    }

    /// A pin of Windows' own Settings or Task Manager.
    public static MantleApp? StandInFor(Pin p)
    {
        if (Same(p.Aumid, WinSettingsAumid) || Same(Base(p.Exe), "systemsettings.exe") || Same(Base(p.Target), "systemsettings.exe")
            || (p.Target?.Trim().StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) ?? false)) return Settings;
        if (Same(Base(p.Exe), "taskmgr.exe") || Same(Base(p.Target), "taskmgr.exe")) return TaskManager;
        return null;
    }

    /// <summary>Why Mantle's cannot open right now, in words; null when it can, or while no state has been read yet (a click
    /// finds out for itself, and still opens Windows' own when Mantle's does not come).</summary>
    public static string? Unavailable(MantleApp a, IReadOnlyDictionary<string, FeaturePiece>? features)
    {
        if (features == null || features.Count == 0) return null;
        if (!features.TryGetValue(a.Key, out var f)) return a.Title + " is not loaded";
        if (!f.On) return a.Title + " is switched off in the tray";
        if (f.Resting) return a.Title + " is resting while a game runs";
        if (f.Stopped) return a.Title + " was stopped when Mantle put Windows back";
        return f.Ok ? null : a.Title + " is down: " + (string.IsNullOrEmpty(f.Reason) ? "it did not say why" : f.Reason);
    }

    static readonly Dictionary<string, (string? Icon, string? Reason)> Icons = new(StringComparer.Ordinal);

    /// Mantle's picture of it (assets/icons/png, 64 px as every other app's), or no icon with the reason.
    public static (string? Icon, string? Reason) IconOf(MantleApp a)
    {
        lock (Icons) {
            if (Icons.TryGetValue(a.Icon, out var hit)) return hit;
            (string?, string?) got;
            using (var s = typeof(StandIns).Assembly.GetManifestResourceStream(IconResource + a.Icon)) {
                if (s == null) got = (null, $"Mantle's {a.Title} icon is missing ({a.Icon}: not in this build; run node tools/make-icons.js)");
                else { using var m = new MemoryStream(); s.CopyTo(m); got = ("data:image/png;base64," + Convert.ToBase64String(m.ToArray()), null); }
            }
            return Icons[a.Icon] = got;
        }
    }
}
