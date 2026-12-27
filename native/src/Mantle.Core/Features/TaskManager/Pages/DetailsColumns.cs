using System;
using System.Collections.Generic;
using System.Globalization;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// The Details page's columns: Windows' own, in Windows' order, with Windows' eight shown at first.
public sealed partial class DetailsPage
{
    private const string Memory = "Memory", Io = "Input and output", Program = "Program", Process = "Process";
    private const string NotRead = "Windows did not let Mantle read this for this process";

    /// Why a column has no value, when the row does not say it itself.
    private static readonly Dictionary<string, string> Not = new(StringComparer.Ordinal)
    {
        ["user"] = "Windows did not let Mantle read who runs it",
        ["arch"] = "Windows did not say what it is built for",
        ["desc"] = "Its file has no description, or Windows did not let Mantle read it",
        ["path"] = "Windows did not let Mantle see where its file is",
        ["cmdline"] = "Windows did not let Mantle read its command line",
        ["jobId"] = "Mantle does not read job object IDs yet (Windows gives them only to an administrator)",
        ["packageName"] = "Not a packaged (Store) app",
        ["cycles"] = "Windows did not let Mantle read its CPU cycles",
        ["pagedPool"] = "Windows did not report its pool use",
        ["npPool"] = "Windows did not report its pool use",
        ["osContext"] = "Windows did not say which Windows it was built for",
        ["enterprise"] = "Windows did not report an enterprise context",
        ["shadowStack"] = "Windows did not report its stack protection",
        ["cpu"] = World.NotYet,
        ["wsDelta"] = World.NotYet,
        ["pfDelta"] = World.NotYet,
    };

    internal string WhyNot(DetailsRow r, string column)
    {
        if (column == "mem") column = "privateWs";
        if (r.Why is { } own && Holds(r.Unread, column)) return own;
        if (_basic is { Length: > 0 } s) return char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];
        return Not.GetValueOrDefault(column, NotRead);
    }

    private static bool Holds(IReadOnlyList<string> list, string word)
    {
        foreach (var w in list) if (w == word) return true;
        return false;
    }

    private static string? Id(double v) => v.ToString("F0", CultureInfo.InvariantCulture);

    private Column<DetailsRow> Words(string id, string title, double width, Func<DetailsRow, string?> words, string? part = null) =>
        new(id, title) { Width = width, Words = words, CellTip = words, Why = r => WhyNot(r, id), Shown = part is null, Menu = part };

    private Column<DetailsRow> Count(string id, string title, double width, Func<DetailsRow, double?> value, string? part, Func<double, string?>? format = null) =>
        new(id, title) { Width = width, Value = value, Format = format ?? (v => Fmt.Num(v)), Why = r => WhyNot(r, id), Shown = part is null, Menu = part };

    private Column<DetailsRow> Size(string id, string title, double width, Func<DetailsRow, double?> value, string? part = Memory) =>
        Count(id, title, width, value, part, v => Fmt.Kb(v));

    private Column<DetailsRow>[] Columns() => new[]
    {
        new Column<DetailsRow>("name", "Name") { Width = 200, Flex = true, Fixed = true, Words = r => r.Name, CellTip = r => r.Name, Why = r => WhyNot(r, "name") },
        Words("packageName", "Package name", 160, r => r.PackageName, Program),
        Count("pid", "PID", 70, r => r.Pid, null, Id),
        Words("status", "Status", 110, r => r.Status),
        Words("user", "User name", 120, r => r.UserAs(Attached && Shell.Settings.FullAccountName)),
        Count("sessionId", "Session ID", 80, r => r.SessionId, Process, Id),
        Words("jobId", "Job object ID", 96, _ => null, Process),
        // two digits, as Windows writes it
        Count("cpu", "CPU", 56, r => r.Cpu, null, v => Math.Round(v, MidpointRounding.AwayFromZero).ToString("00", CultureInfo.InvariantCulture)),
        Count("cpuTimeSec", "CPU time", 90, r => r.CpuSeconds, Process, v => Fmt.Hms(v)),
        Count("cycles", "Cycle", 130, r => r.Cycles, Process),
        Size("ws", "Working set (memory)", 110, r => r.Ws),
        Size("wsPeak", "Peak working set (memory)", 110, r => r.WsPeak),
        Size("wsDelta", "Working set delta (memory)", 110, r => r.WsDelta),
        Size("mem", "Memory (active private working set)", 110, r => r.PrivateWs, null),
        Size("privateWs", "Memory (private working set)", 110, r => r.PrivateWs),
        Size("sharedWs", "Memory (shared working set)", 110, r => r.SharedWs),
        Size("commit", "Commit size", 100, r => r.Commit),
        Size("pagedPool", "Paged pool", 90, r => r.PagedPool),
        Size("npPool", "NP pool", 80, r => r.NpPool),
        Count("pageFaults", "Page faults", 100, r => r.PageFaults, Memory),
        Count("pfDelta", "PF delta", 80, r => r.PfDelta, Memory),
        Words("basePriority", "Base priority", 100, r => r.BasePriority, Process),
        Count("handles", "Handles", 76, r => r.Handles, Process),
        Count("threads", "Threads", 70, r => r.Threads, Process),
        Count("userObjects", "User objects", 90, r => r.UserObjects, Process),
        Count("gdiObjects", "GDI objects", 86, r => r.GdiObjects, Process),
        Count("ioReads", "I/O reads", 96, r => r.IoReads, Io),
        Count("ioWrites", "I/O writes", 96, r => r.IoWrites, Io),
        Count("ioOther", "I/O other", 96, r => r.IoOther, Io),
        Count("ioReadBytes", "I/O read bytes", 120, r => r.IoReadBytes, Io),
        Count("ioWriteBytes", "I/O write bytes", 120, r => r.IoWriteBytes, Io),
        Count("ioOtherBytes", "I/O other bytes", 120, r => r.IoOtherBytes, Io),
        Words("path", "Image path name", 260, r => r.Path, Program),
        Words("cmdline", "Command line", 260, r => r.Cmdline is { Length: > 0 } c ? c : null, Program),
        Words("osContext", "Operating system context", 140, r => r.OsContext, Program),
        Words("platform", "Platform", 80, r => r.Platform, Program),
        Words("arch", "Architecture", 96, r => r.Arch),
        Words("elevated", "Elevated", 76, r => r.Elevated switch { true => "Yes", false => "No", _ => null }, Process),
        Words("uacVirt", "UAC virtualization", 120, r => r.UacVirt, Process),
        Words("desc", "Description", 260, r => r.Desc),
        Words("dep", "Data Execution Prevention", 140, r => r.Dep, Program),
        Words("enterprise", "Enterprise Context", 120, r => r.Enterprise, Program),
        Words("powerThrottling", "Power Throttling", 120, r => r.PowerThrottling, Process),
        Words("shadowStack", "Hardware-enforced Stack Protection", 160, r => r.ShadowStack, Program),
    };
}
