using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.LauncherIndex;

namespace Mantle.Core.Features.Run;

/// <summary>What a launch did or would do: ok, the plain-words reason, and whether it was a dry run.</summary>
public sealed record LaunchResult(bool Ok, string Reason = "", bool DryRun = false, int? Pid = null);

/// <summary>
/// lib/launcher-index.js#launch: desktop shortcuts, Store apps (shell:AppsFolder through Explorer, the AUMID checked
/// again), Settings pages (Mantle Settings at the right place, else Windows' own), Mantle's windows (else Windows' own,
/// and the row says why), profile commands (Windows Terminal, else a plain PowerShell window) and typed addresses (the
/// user's browser). A dry run returns what it WOULD do and does nothing; <c>--test</c> is always a dry run.
/// </summary>
public static class LauncherLaunch
{
    /// One way to start something: ShellExecute on a path or uri, or an exe with arguments.
    public sealed record Plan(string? Open, string? Exe, IReadOnlyList<string> Args, string Via, string Note);

    const string Via = "the launcher";
    const string BadStoreId = "that Store app has an id Mantle does not trust, so it was not opened";

    static string Quote(string s) => "\"" + s + "\"";
    static string WinDir => Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
    static LaunchResult No(string why) => new(false, why);
    static LaunchResult WouldBe(string what) => new(true, "dry run: would " + what, true);
    static Plan Shell(string target, string note) => new(target, null, [], "ShellExecute(" + Quote(target) + ")", note);

    /// Electron's onPath: is exe reachable on PATH?
    public static string? OnPath(string exe)
    {
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(s => s.Length > 0))
        {
            try { var f = Path.Join(d, exe); if (File.Exists(f)) return f; } catch (ArgumentException) { }
        }
        return null;
    }

    /// How a row that Windows opens is started, or the answer that ends it (Plan null). Mantle's own windows are not here:
    /// <see cref="Launch"/> asks them first.
    static (Plan? Plan, LaunchResult? Answer) PlanFor(LauncherItem item, bool dryRun, string note, LaunchSeams s)
    {
        switch (item.Kind)
        {
            case "app" when !string.IsNullOrEmpty(item.Aumid):
                if (!StoreApps.AumidRe.IsMatch(item.Aumid)) return (null, No(BadStoreId));
                string arg = @"shell:AppsFolder\" + item.Aumid;
                return (new Plan(null, Path.Combine(WinDir, "explorer.exe"), [arg], "explorer.exe " + arg, note), null);
            case "app":
                if (!s.Exists(item.Path))
                    return (null, dryRun ? WouldBe("open " + item.Path + " (but the file is missing)") : No("the shortcut is gone from disk: " + item.Path));
                return (Shell(item.Path, note), null);
            case "setting":
                return (Shell(item.Path, note), null);
            case "command":
                if (s.OnPath("wt.exe") is { } wt)
                    return (new Plan(null, wt, ["-w", "0", "nt", "powershell", "-NoExit", "-Command", item.Path], "wt.exe -w 0 nt powershell -NoExit -Command " + Quote(item.Path), note), null);
                return (new Plan(null, "cmd", ["/c", "start", "", "powershell", "-NoExit", "-Command", item.Path],
                    "cmd /c start \"\" powershell -NoExit -Command " + Quote(item.Path), "opened in a plain PowerShell window: wt.exe not found"), null);
            case "url":
                if (!UserBrowser.IsWeb(item.Path)) return (null, No("Mantle only opens http and https addresses"));
                var b = s.Browser();
                string via = Quote(b.Exe) + " " + Quote(b.Dir) + " " + Quote(item.Path);
                if (b.Found) return (new Plan(null, b.Exe, b.Args(item.Path), via, note), null);
                return (null, dryRun ? WouldBe("run " + via + " (but the browser is missing)") : No("your browser is not installed at " + b.Exe));
            case "power":
                return (null, No(item.Name + " runs through launcher.power (which asks first), not apps.launch"));
            default:
                return (null, No("the launcher does not know how to open a \"" + item.Kind + "\""));
        }
    }

    /// <summary>The feature whose own window this row opens, and what its "open" takes, for the two that rest during a game
    /// (Files and Clips do not rest). Null = any other row.</summary>
    public static (string Feature, JsonObject Args)? PressedOf(LauncherItem item)
    {
        if (item.Kind != "setting" && string.IsNullOrEmpty(item.MantleApp)) return null;
        if (item.Path == "mantle:taskmgr") return ("taskmgr", new JsonObject { ["via"] = Via });
        if (item.Path == "mantle:taskmgr:game") return ("taskmgr", new JsonObject { ["via"] = Via, ["view"] = "game" });
        if (item.Path == "mantle:settings") return ("settings", new JsonObject { ["via"] = Via });
        if (!item.Path.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) || SettingsTable.CoverOf(item.Path) is not { } to) return null;
        return ("settings", new JsonObject { ["via"] = Via, ["section"] = to.Section, ["page"] = to.Page, ["row"] = to.Row });
    }

    public static LaunchResult Launch(LauncherItem? item, bool dryRun, LaunchSeams? seams = null)
    {
        if (item == null || string.IsNullOrEmpty(item.Kind)) return No("that row has no item attached (a bug in the launcher)");
        var s = seams ?? LaunchSeams.Real;
        string note = "";
        bool mantleish = item.Kind == "setting" || !string.IsNullOrEmpty(item.MantleApp);
        // Mantle Settings: its own row, and the Windows pages it covers. When it does not open, Windows' page does, and says why.
        var cover = mantleish && item.Path.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) ? SettingsTable.CoverOf(item.Path) : null;
        if (mantleish && (item.Path == "mantle:settings" || cover != null))
        {
            string winUri = cover != null ? item.Path : "ms-settings:";
            if (dryRun)
                return WouldBe("open Mantle Settings" + (cover != null ? " at " + cover.Section + (string.IsNullOrEmpty(cover.Page) ? "" : "/" + cover.Page) : "") + " (Windows' " + winUri + " if Mantle Settings is off)");
            string? why;
            try { why = s.OpenSettings(cover, Via); } catch (Exception e) { why = "Mantle Settings did not open (" + PlatformWords.Why(e) + ")"; }
            if (why == null) return new LaunchResult(true);
            note = "opened Windows Settings: " + why;
            item = item with { Path = winUri, Kind = "setting", MantleApp = null };
        }
        else if (mantleish && item.Path.StartsWith("mantle:", StringComparison.Ordinal)) return OpenWindow(item, item.Path["mantle:".Length..], dryRun, s);
        else if (item.MantleApp != null) item = item with { MantleApp = null };
        var (plan, answer) = PlanFor(item, dryRun, note, s);
        return answer ?? Run(plan!, dryRun, s);
    }

    static LaunchResult Run(Plan p, bool dryRun, LaunchSeams s)
    {
        if (dryRun) return WouldBe("run " + p.Via + (p.Note.Length > 0 ? " — " + p.Note : ""));
        var (pid, error) = s.Start(StartInfo(p));
        return error == null ? new LaunchResult(true, p.Note, false, pid) : No((p.Open != null ? "Windows refused to open it: " : "could not start it: ") + error);
    }

    internal static ProcessStartInfo StartInfo(Plan p)
    {
        if (p.Open != null) return new ProcessStartInfo(p.Open) { UseShellExecute = true };
        var psi = new ProcessStartInfo(p.Exe!) { UseShellExecute = false, CreateNoWindow = p.Exe == "cmd" };
        foreach (var a in p.Args) psi.ArgumentList.Add(a);
        psi.Environment.Remove("ELECTRON_RUN_AS_NODE");   // with it set the browser would start as plain Node (the links contract)
        return psi;
    }

    /// <summary>
    /// One of Mantle's own windows. When it is not there, Windows' own opens and the row says why; where Windows has
    /// nothing like it, the row refuses with the reason.
    /// </summary>
    static LaunchResult OpenWindow(LauncherItem item, string target, bool dryRun, LaunchSeams s)
    {
        if (dryRun) return WouldBe("open Mantle's " + target + " window");
        WindowReply r;
        try { r = s.OpenWindow(target, Via); } catch (Exception e) { r = new(WindowState.Failed, PlatformWords.Why(e)); }
        if (r.State == WindowState.Opened) return new LaunchResult(true);
        string app = target.StartsWith("files:", StringComparison.Ordinal) ? "files" : target;
        string off = r.State == WindowState.NotBuilt ? "Mantle's " + app + " window is not in the native build yet" : app switch
        {
            "taskmgr" or "taskmgr:game" => "Mantle's task manager is off or resting while a game runs",
            "files" => "Mantle Files is off or resting while a game runs",
            "player" => "Mantle Player is switched off (Settings > Mantle)",
            "clips" => "Mantle Clips is off (Settings > Mantle)",
            _ => "nothing in Mantle opens \"" + target + "\"",
        };
        // it was there and would not open: its own reason, and nothing else opens unasked. The task manager is the exception:
        // a machine in trouble always gets one.
        if (r.State == WindowState.Failed)
        {
            string name = app switch { "files" => "Mantle Files", "player" => "Mantle Player", "clips" => "Mantle Clips", "taskmgr" or "taskmgr:game" => "Mantle's task manager", _ => "Mantle's " + target + " window" };
            off = r.Reason.Length > 0 ? r.Reason : name + " did not open, and gave no reason";
            if (app != "taskmgr") return No(off);
        }
        bool windowsHasIt = !string.IsNullOrEmpty(item.WindowsPath) && s.Exists(item.WindowsPath);
        switch (app)
        {
            case "taskmgr":
                return Instead("Windows Task Manager", windowsHasIt ? item.WindowsPath! : Path.Combine(WinDir, "System32", "Taskmgr.exe"), null, off, s);
            case "files":
                string folder = target.Length > 6 ? target[6..] : "";
                return Instead("File Explorer", folder.Length > 0 ? folder : windowsHasIt ? item.WindowsPath! : Path.Combine(WinDir, "explorer.exe"), "File Explorer", off, s);
            case "player" when !string.IsNullOrEmpty(item.WindowsPath):
                const string store = @"shell:AppsFolder\";
                if (item.WindowsPath.StartsWith(store, StringComparison.OrdinalIgnoreCase) && !StoreApps.AumidRe.IsMatch(item.WindowsPath[store.Length..])) return No(BadStoreId);
                return Instead("Media Player", item.WindowsPath, "it", off, s);
            default:
                return No(off);
        }
    }

    /// Windows' own app in place of Mantle's window: "opened X: why", or both reasons.
    static LaunchResult Instead(string app, string target, string? called, string off, LaunchSeams s)
    {
        var (pid, error) = s.Start(StartInfo(Shell(target, "")));
        return error == null ? new LaunchResult(true, "opened " + app + ": " + off, false, pid)
            : No(off + ", and " + app + " did not open either: Windows refused to open " + (called ?? target) + ": " + error);
    }
}
