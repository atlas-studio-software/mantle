using System;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Usage;

/// <summary>usage.cost's reply: Mantle's own cost of measuring. AvgCpuPct is of the whole machine, as Task Manager counts.</summary>
public sealed record UsageCostReply(long Since, int Samples, long? SampleMsAvg, long SidecarCpuMs, long NodeCpuMs, long? WatchCpuMs, int FgEvents, double AvgCpuPct);

/// <summary>What measuring has cost since <paramref name="since"/> (newCost, costReply).</summary>
public sealed class UsageCost(long since)
{
    public long Since { get; } = since;
    public int Samples { get; set; }
    public double SampleMs { get; set; }
    public double SidecarCpuMs { get; set; }
    public double NodeCpuUs { get; set; }
    public int FgEvents { get; set; }

    static double Round(double x) => Math.Floor(x + 0.5);

    /// <param name="watchCpuMs">The helper's watch thread's own CPU, null when unknown.</param>
    public UsageCostReply Reply(long now, int cpus, double? watchCpuMs)
    {
        double elapsed = Math.Max(1, now - Since), own = Round(NodeCpuUs / 1000);
        double? w = watchCpuMs is { } x && double.IsFinite(x) ? x : null;
        double used = SidecarCpuMs + own + (w ?? 0);
        return new(Since, Samples, Samples > 0 ? (long)Round(SampleMs / Samples) : null, (long)Round(SidecarCpuMs), (long)own,
            w is { } y ? (long)Round(y) : null, FgEvents, Round(used / (elapsed * Math.Max(1, cpus)) * 100 * 10000) / 10000);
    }
}

/// <summary>Every sentence the power views show (the old ones, to the letter) and the log's rule (lib/features/_usage-core.js).</summary>
public static partial class UsageWords
{
    public const string
        Caption = "Estimated from each app's processor and graphics use. Windows' own per-app energy needs administrator access.",
        OnMains = "Windows only reports total draw on battery",
        NoBattery = "This PC has no battery",
        NotYet = "Windows has not measured the battery draw yet",
        NoEnergy = "This PC does not report the processor's energy use",
        NoSplit = "Without the processor's energy reading the rest cannot be split out",
        MeterRestarted = "the energy meter restarted",
        MeterStill = "the energy meter did not move",
        NoGraphics = "Windows did not report graphics use per app",
        NoBatteryReading = "Windows did not report the battery",
        NoSource = "Windows did not say whether this PC runs on battery",
        Windows = "Windows",
        ChipRest = "Rest of the processor",
        PcRest = "Screen and the rest of the PC",
        AppsAndWindows = "Apps and Windows",
        PerAppWhy = "Per-app history is kept only while Screen time is on",
        PartOnMains = "Part of this time was on mains power, and Windows only reports total draw on battery",
        PartNotYet = "Windows had not measured the battery draw for part of this time",
        EmptyToday = "Nothing measured yet today: Mantle measures power use every 5 minutes while the PC is awake",
        EmptyDay = "Nothing measured in the last 24 hours: Mantle measures power use every 5 minutes while the PC is awake",
        PerAppPart = "Per-app rows cover only the time Screen time was on. " + PerAppWhy;

    /// <summary>The line under every power view. shareOf: pc | chip | cpu | null.</summary>
    public static string CaptionFor(string? shareOf) => shareOf switch {
        "pc" => Caption + " Shares are of the whole PC.",
        "chip" => Caption + " Shares are of the processor: Windows only reports the whole PC's draw on battery.",
        "cpu" => Caption + " This PC does not report its processor's energy, so shares are of processor time and there are no watts.",
        _ => Caption,
    };

    /// <summary>Log-safe words: no app name, exe name or path reaches Mantle's log, not even inside a helper's error.</summary>
    public static string Scrub(string? text) => Exe().Replace(AnyPath().Replace(text ?? "", "<a path>"), "<a program>");

    // JavaScript's \b counts only ASCII letters, digits and _ as a word; .NET's would let a path after an accented letter through
    [GeneratedRegex("""(?:(?<![A-Za-z0-9_])[a-z]:[\\/]|\\\\)[^"'<>|\r\n]*""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnyPath();

    [GeneratedRegex("""[^\s"'<>|\\/:*?]+\.exe(?![A-Za-z0-9_])""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Exe();
}
