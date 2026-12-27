using System;
using System.Globalization;

namespace Mantle.Core.Features.TaskManager;

/// <summary>The memory reading in the header: "11.2 of 16 GB in use", the meter's fill (0..1), warn from 85 %.</summary>
public sealed record TaskMemView(string Words, double Fill, bool Warn);

/// <summary>The words of the task manager's window that no page owns: its title, the header's memory reading, the foot, and a
/// closed row's line. From the Product Designer's native spec (TASK-MANAGER.md).</summary>
public static class TaskMgrLook
{
    public const string WindowTitle = "Mantle Task Manager", Title = "Task Manager";
    public const string OpenWindows = "Open Windows Task Manager";
    public const string Minimise = "Minimise", CloseWindow = "Close";

    /// The memory reading and its meter turn LvBarWarn from this share in use.
    public const double WarnShare = 0.85;
    /// The placeholder rows show when the first reading is later than this.
    public const int Placeholders = 8, LoadingMs = 300;

    const double GiB = 1024.0 * 1024 * 1024;

    public static string Closed(long freed) => "Closed · freed " + TaskMgrCore.MbText(freed);

    /// The force confirm's line (the spec's words; Electron asked "Do you want to force close <name>?").
    public static string ForceLine(string name) => $"Force close {name}? Anything unsaved in it is lost.";

    /// <summary>"11.2 of 16 GB in use" (one decimal, a whole number without ".0"); null when the sidecar gave no total.</summary>
    public static TaskMemView? Memory(long used, long total)
    {
        if (total <= 0 || used < 0) return null;
        double share = Math.Clamp((double)used / total, 0, 1);
        return new TaskMemView($"{Gb(used)} of {Gb(total)} GB in use", share, share >= WarnShare);
    }

    static string Gb(long bytes)
    {
        double g = Math.Round(bytes / GiB, 1, MidpointRounding.AwayFromZero);
        return g.ToString(g == Math.Floor(g) ? "0" : "0.0", CultureInfo.InvariantCulture);
    }

    /// "3 of 120" while something is searched for; else nothing: the list says it all.
    public static string CountLine(int found, int count, bool finding) =>
        finding ? string.Create(CultureInfo.InvariantCulture, $"{found} of {count}") : "";

    /// <summary>The foot says the rate the shell really reads at (Shell.TickMs): "Updates every 1.5 s"; 0 = it does not.</summary>
    public static string UpdatesLine(double ms) => ms <= 0 ? "Updates paused" : "Updates every " + (ms / 1000).ToString("0.#", CultureInfo.InvariantCulture) + " s";
}
