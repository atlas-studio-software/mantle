using System;
using System.Collections.Generic;
using System.Globalization;

namespace Mantle.Core.Features.Unfold;

/// <summary>What is known of one play. No picture and no name, only numbers, states and the reasons in words.</summary>
public sealed record UnfoldPlay(string Why)
{
    public bool Reduced { get; init; }
    public long? CaptureMs { get; init; }
    public long? TotalMs { get; init; }
    public int Displays { get; init; }
    public int Played { get; init; }
    /// Why nothing opened, or null.
    public string? Skipped { get; init; }
    public UnfoldStats? Stats { get; init; }
    public UnfoldPrep? Prep { get; init; }
    public bool TimedOut { get; init; }
    public int Missing { get; init; }
    public double PictureMB { get; init; }
    public string? FinishedBy { get; init; }
    public string? Technique { get; init; }
    public string? Fallback { get; init; }
    public long? LoopLagMs { get; init; }
    public bool Raised { get; init; }
}

/// <summary>The unfold's log lines.</summary>
public static class UnfoldWords
{
    public static string PlayLine(UnfoldPlay r)
    {
        string line = $"unfolded after \"{r.Why}\"{(r.Reduced ? " (a short fade: Windows animation effects are off)" : "")}: " +
            $"picture {(r.CaptureMs is { } ms ? $"{ms} ms" : "-")}, {r.Displays} display(s)";
        if (r.Stats is { } s) line += $", {s.Frames} frames{(s.Every > 1 ? $" (one for every {s.Every} of the display's)" : "")}, p95 {N(s.P95)} ms, dropped {s.Dropped}";
        if (r.FinishedBy != null) line += $", ended early by {r.FinishedBy}";
        string d = r.Stats != null || r.Prep != null ? Diagnosis(r) : "";
        return d.Length > 0 ? $"{line} | {d}" : line;
    }

    /// <summary>Where a play lost its frames, from its numbers, so one bad evening can be read in the log.</summary>
    public static string Diagnosis(UnfoldPlay r)
    {
        var said = new List<string>();
        var s = r.Stats;
        if (s is { Dropped: > 0 })
            said.Add($"{s.Early} of them in the first 200 ms{(s.Worst is { } w ? $", worst {N(w)} ms at {N(s.WorstAt ?? 0)} ms" : "")}");
        if (r.Prep is { } p) said.Add($"before the clock: decode {N(p.DecodeMs)} ms, build {N(p.BuildMs)} ms, first frame {N(p.FirstFrameMs)} ms");
        if (s?.Late is { } late)
            said.Add($"drawing: {late} frame(s) reached it late (max {N(s.LateMax)} ms), draw max {N(s.DrawMax)} ms, long tasks {s.LongTasks}{(s.LongTasks > 0 ? $" ({N(s.LongTasksMs)} ms)" : "")}");
        if (r.LoopLagMs is { } lag) said.Add($"Mantle: host-loop delay max {lag} ms");
        if (r.PictureMB > 0) said.Add($"picture {N(r.PictureMB)} MB from the sidecar");
        if (r.Raised) said.Add("priority one class up");
        if (s is { Dropped: > 0, Late: { } l })
            said.Add("so: " + (s.LongTasks > 0 ? "the drawing's own thread was busy (long tasks)"
                : l * 2 >= Math.Max(1, s.Dropped) || r.LoopLagMs >= 50 ? "Mantle was short of processor time"
                : "the frames waited on the GPU itself, not on processor time"));
        return string.Join("; ", said);
    }

    static string N(double? v) => v is { } n ? Math.Round(n, 1).ToString(CultureInfo.InvariantCulture) : "-";
}
