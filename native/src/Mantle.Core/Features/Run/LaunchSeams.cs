using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Commands;
using Mantle.Core.Features.Clips;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.TaskManager;

namespace Mantle.Core.Features.Run;

/// <summary>What one of Mantle's own windows said when a row asked for it.</summary>
public enum WindowState
{
    /// It opened.
    Opened,
    /// Its feature is switched off, or resting while a game runs.
    Off,
    /// The native build has no such window yet.
    NotBuilt,
    /// It was asked and did not open (the reason says why, or is empty).
    Failed,
}

public readonly record struct WindowReply(WindowState State, string Reason = "");

/// <summary>
/// Everything a launch touches outside its own rules: the disk, PATH, the browser, starting a process, and Mantle's own
/// windows. The defaults are the real ones; a test hands in its own, so nothing is ever opened by a test.
/// </summary>
public sealed record LaunchSeams
{
    public static readonly LaunchSeams Real = new();

    public Func<string, bool> Exists { get; init; } = File.Exists;
    public Func<string, string?> OnPath { get; init; } = LauncherLaunch.OnPath;
    public Func<UserBrowser> Browser { get; init; } = static () => UserBrowser.Resolve();
    /// Starts it: the process id when Windows gives one, and why it did not start (null = it did).
    public Func<ProcessStartInfo, (int? Pid, string? Error)> Start { get; init; } = StartProcess;
    /// Opens Mantle Settings at a place (null = its front page), via; null = it opened, else why not. Host thread.
    public Func<SettingsTable.Cover?, string, string?> OpenSettings { get; init; } = MantleSettings;
    /// Opens one of Mantle's windows by target (taskmgr, files, files:&lt;folder&gt;, player, clips, wallpapers), via. Host thread.
    public Func<string, string, WindowReply> OpenWindow { get; init; } = MantleWindow;

    static (int? Pid, string? Error) StartProcess(ProcessStartInfo psi)
    {
        try
        {
            using var p = Process.Start(psi);
            try { return (p?.Id, null); } catch (InvalidOperationException) { return (null, null); }   // ShellExecute handed it to a running app
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException) { return (null, e.Message); }
    }

    static string? MantleSettings(SettingsTable.Cover? to, string via)
    {
        if (SettingsFeature.Current is not { } st) return "Mantle Settings is not running";
        var o = new JsonObject();
        if (to != null) { o["section"] = to.Section; o["page"] = to.Page; o["row"] = to.Row; }
        var r = st.Open(LauncherService.El(o), via);
        return r.Ok ? null : string.IsNullOrEmpty(r.Error) ? "Mantle Settings did not open and did not say why" : r.Error;
    }

    /// A lane that builds Files, Player or the wallpaper library adds its case here.
    static WindowReply MantleWindow(string target, string via)
    {
        if (target == "clips") {
            if (ClipsFeature.Current is not { } cl) return new(WindowState.Off);
            CommandResult c = cl.Open(via);
            if (c.Ok) return new(WindowState.Opened);
            return c.Error is ClipsFeature.OffWords or ClipsFeature.StoppedWords ? new(WindowState.Off) : new(WindowState.Failed, c.Error ?? "");
        }
        if (target != "taskmgr") return new(WindowState.NotBuilt);
        if (TaskMgrFeature.Current is not { } tm) return new(WindowState.Off);
        var r = tm.Open(via);
        if (r.Ok) return new(WindowState.Opened);
        return r.Error is TaskMgrFeature.OffWords or TaskMgrFeature.StoppedWords ? new(WindowState.Off) : new(WindowState.Failed, r.Error ?? "");
    }
}
