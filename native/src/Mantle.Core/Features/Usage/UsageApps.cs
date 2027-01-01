using System;
using System.Collections.Generic;
using System.Globalization;

namespace Mantle.Core.Features.Usage;

/// <summary>The app in front. <paramref name="Path"/> is held in memory only (its icon is read from it once) and is never
/// written: nothing that saves takes this type, and its text names nothing, so a log line cannot leak it.</summary>
public sealed record UsageApp(string Key, string Name, string? File, string? Path)
{
    public override string ToString() => "an app";
}

/// <summary>One event of the sampler. There is no window title here on purpose: nothing could ever store one.
/// Kind: fg | shell | lock | unlock | suspend | resume | idle (IdleMs) | active (AgoMs). Mantle = UsageApps.MantleWindow's word.</summary>
public sealed record UsageEvent(string Kind)
{
    public string? Hwnd { get; init; }
    public int Pid { get; init; }
    public string? File { get; init; }
    public string? Path { get; init; }
    public string? Desc { get; init; }
    public string? Cls { get; init; }
    public string? Mantle { get; init; }
    public UsageApp? App { get; init; }
    public double? IdleMs { get; init; }
    public double? AgoMs { get; init; }
    public override string ToString() => "a " + Kind + " event";
}

/// <summary>One of Mantle's own windows, for <see cref="UsageApps.MantleWindow"/>.</summary>
public sealed record UsageOwnWindow(string Hwnd, bool Focusable, bool OnTop);

/// <summary>
/// Which app (lib/features/_usage-core.js exeKey .. appOf): the exe FILE name, never its folder, because a program's full path
/// holds the Windows user name. Two programs with the same exe name share one row: accepted.
/// </summary>
public static class UsageApps
{
    public const int IconMax = 24 * 1024;              // a stored icon (data URL) bigger than this is not kept
    public const string Unknown = "file:unknown";      // ':' never occurs in a Windows file name, so no exe can take it

    static readonly HashSet<string> ShellExes = new(StringComparer.Ordinal) {
        "startmenuexperiencehost.exe", "searchhost.exe", "searchapp.exe", "shellexperiencehost.exe", "shellhost.exe", "lockapp.exe",
    };

    static string? Or(string? a, string? b) => string.IsNullOrEmpty(a) ? b : a;
    internal static string BaseName(string? s) => s == null ? "" : s[(s.LastIndexOfAny(['\\', '/']) + 1)..];

    /// <summary>"123" / "0x7b" -> "123", else null.</summary>
    public static string? NormHwnd(string? h)
    {
        h = h?.Trim() ?? "";
        bool ok = h.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(h.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong v)
            : ulong.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out v);
        return ok && v > 0 ? v.ToString(CultureInfo.InvariantCulture) : null;
    }

    /// <summary>"app" = a focusable, not always-on-top Mantle window (Settings, Files: counts as the app "Mantle"); "shell" =
    /// its bar, desktop, pop-ups or any other window of its process; null = not Mantle's.</summary>
    public static string? MantleWindow(string? hwnd, int pid, IEnumerable<UsageOwnWindow> wins, int mantlePid)
    {
        if (NormHwnd(hwnd) is { } h)
            foreach (var w in wins) if (NormHwnd(w.Hwnd) == h) return w.Focusable && !w.OnTop ? "app" : "shell";
        return mantlePid != 0 && pid == mantlePid ? "shell" : null;
    }

    /// <summary>The key of a program: its exe file name, lower-cased, or "file:unknown".</summary>
    public static string ExeKey(string? file, string? path = null)
    {
        string f = BaseName(Or(file, path));
        return f.Length > 0 ? f.ToLowerInvariant() : Unknown;
    }

    /// <summary>A data:image URL no bigger than <see cref="IconMax"/>, else null.</summary>
    public static string? IconOf(string? x)
    {
        const string head = "data:image/";
        if (x == null || x.Length > IconMax || !x.StartsWith(head, StringComparison.OrdinalIgnoreCase)) return null;
        int i = head.Length;
        while (i < x.Length && (char.IsAsciiLetterOrDigit(x[i]) || x[i] is '.' or '+' or '-')) i++;
        return i > head.Length && i < x.Length && (x[i] is ';' or ',') ? x : null;
    }

    /// <summary>A key written before 2026-11-18 (the lower-cased exe PATH, or file:name) -> today's key.</summary>
    public static string Rekey(string k)
    {
        if (k is "mantle" or "windows" or Unknown) return k;
        if (k.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return ExeKey(k[5..]);
        return k.AsSpan().IndexOfAny('\\', '/') >= 0 ? ExeKey(k) : k;
    }

    /// <summary>One of Windows' shell surfaces (Start, Search, the lock screen, explorer.exe that is not a File Explorer
    /// window)? Those count as nothing in front.</summary>
    public static bool ShellApp(UsageEvent ev)
    {
        if (ev.Mantle == "app") return false;
        string k = ExeKey(ev.File, ev.Path);
        return ShellExes.Contains(k) || (k == "explorer.exe" && ev.Cls != "CabinetWClass");
    }

    public static UsageApp AppOf(UsageEvent ev)
    {
        string? live = string.IsNullOrEmpty(ev.Path) ? null : ev.Path;
        if (ev.Mantle == "app") return new("mantle", "Mantle", null, live);
        string file = BaseName(Or(ev.File, ev.Path));
        if (file.Length == 0) return new(Unknown, "Unknown app", null, null);
        string desc = ev.Desc?.Trim() ?? "";
        string bare = file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
        return new(file.ToLowerInvariant(), desc.Length > 0 ? desc : bare, file, live);
    }
}
