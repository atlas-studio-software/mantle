using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.TaskManager.Kit;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>One line of the wait chain's tree.</summary>
/// <param name="Depth">0 the process, 1 its threads, 2 what each waits for.</param>
/// <param name="Pid">The process a tick would end; null = no box.</param>
public sealed record WaitLine(int Depth, string Text, int? Pid = null, string? Tip = null, bool Bad = false);

/// <summary>Windows' "Analyze wait chain": what each thread of a process waits for, and a box for each other process in
/// it. Nothing is ended here; the page does that once the dialog is gone.</summary>
public sealed class WaitBody : AskBody
{
    public const string Heading = "Analyze wait chain";

    private static readonly Dictionary<string, string> WaitsFor = new(StringComparer.Ordinal)
    {
        ["criticalSection"] = "a critical section", ["sendMessage"] = "a window message (SendMessage)", ["mutex"] = "a mutex", ["alpc"] = "an ALPC call",
        ["com"] = "a COM call", ["threadWait"] = "a thread to end", ["processWait"] = "a process to end", ["comActivation"] = "a COM activation",
        ["socketIo"] = "network I/O", ["smbIo"] = "file share (SMB) I/O", ["unknown"] = "an object Windows did not identify",
    };
    private static readonly Dictionary<string, string> LockState = new(StringComparer.Ordinal)
    {
        ["owned"] = "owned", ["notOwned"] = "not owned", ["abandoned"] = "abandoned", ["noAccess"] = "access denied", ["error"] = "Windows reported an error",
    };
    private static readonly Dictionary<string, string> ThreadState = new(StringComparer.Ordinal)
    {
        ["blocked"] = "waiting", ["running"] = "running", ["noAccess"] = "access denied: Windows shows nothing past it", ["pidOnly"] = "Windows names only its process",
        ["pidOnlyRpcss"] = "Windows names only its process (RPC)", ["error"] = "Windows reported an error",
    };

    private readonly DetailsRow _row;
    private readonly Func<int, (string Name, string Created)?> _nameOf;
    private readonly string? _setUp;
    private readonly Dictionary<int, string> _created = new();
    private readonly HashSet<int> _ticked = new();
    private bool _admin;

    /// <param name="nameOf">A process of the list by its number.</param>
    /// <param name="setUp">The words of the button that sets up administrator access; null = there is nothing to set up.</param>
    internal WaitBody(DetailsRow row, Func<int, (string Name, string Created)?> nameOf, string? setUp) { _row = row; _nameOf = nameOf; _setUp = setUp; }

    public bool Loaded { get; private set; }
    /// Why there is nothing to see.
    public string? Why { get; private set; }
    public IReadOnlyList<string> Lines { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<WaitLine> Tree { get; private set; } = Array.Empty<WaitLine>();
    /// What Mantle could not read.
    public IReadOnlyList<string> Notes { get; private set; } = Array.Empty<string>();
    public bool IsOn(int pid) => _ticked.Contains(pid);
    /// The ones to end, by number and start time as they were when the tree was made.
    public IReadOnlyList<(int Pid, string Created)> Chosen => _ticked.Select(p => (p, _created[p])).ToArray();

    public override string? Text => Loaded ? Why ?? string.Join("\n", Lines) : $"Analyzing {_row.Name}...";
    public override string Focus => "cancel";
    public override IReadOnlyList<AskButton> Buttons =>
        _created.Count > 0 ? new[] { new AskButton("end", "End process") { Danger = true, Off = _ticked.Count == 0 }, new AskButton("cancel", "Cancel") { Primary = true } }
        : _admin && _setUp is not null ? new[] { new AskButton(TaskShell.SetUpDo, _setUp), new AskButton("cancel", "Close") { Primary = true } }
        : new[] { new AskButton("cancel", "Close") { Primary = true } };

    /// One process can be in several chains: its boxes go together.
    public void Tick(int pid, bool on)
    {
        if (!_created.ContainsKey(pid) || !(on ? _ticked.Add(pid) : _ticked.Remove(pid))) return;
        Redraw();
    }

    private sealed record Node(string Type, string? Status, int? Pid, long? Tid, string? Name);
    private sealed record Thread(long? Tid, IReadOnlyList<Node> Chain, bool Deadlock, bool Waiting, string? Error)
    {
        public IEnumerable<Node> Rest => Chain.Skip(1);
    }

    internal void Read(OpAnswer a)
    {
        Loaded = true;
        if (!a.Ok)
        {
            _admin = a.NeedsAdmin;
            Why = a.NeedsAdmin ? a.Reason ?? "Windows needs administrator rights for this." : $"The wait chain was not read: {a.Reason}";
        }
        else if (a.Result.ValueKind != JsonValueKind.Object || !a.Result.TryGetProperty("threads", out var list) || list.ValueKind != JsonValueKind.Array)
            Why = $"Mantle got no list of the threads of {_row.Name} back, so it cannot say what it waits for.";
        else Make(a.Result, Json.Rows(a.Result, "threads").Select(ThreadOf).ToArray());
        Redraw();
    }

    private static Thread ThreadOf(JsonElement t) => new((long?)Json.Num(t, "tid"), Json.Rows(t, "chain").Select(n =>
    {
        var type = Json.Str(n, "type") ?? "unknown";
        return new Node(type, Json.Str(n, "status"), type == "thread" && Json.Num(n, "pid") is > 0 and { } p ? (int)p : null, (long?)Json.Num(n, "tid"), Json.Str(n, "name"));
    }).ToArray(), Json.Bool(t, "deadlock") == true, Json.Bool(t, "waiting") == true, Json.Str(t, "error") is { Length: > 0 } e ? e : null);

    private bool Other(Node n) => n.Pid is { } p && p != _row.Pid;

    private void Make(JsonElement answer, Thread[] threads)
    {
        var name = _row.Name;
        var others = threads.SelectMany(t => t.Rest).Where(Other).Select(n => n.Pid!.Value).Distinct().Select(p => _nameOf(p)?.Name ?? $"PID {p}").ToArray();
        // the threads with something to show: deadlocks first, then the ones that reach another process
        var shown = threads.Where(t => t.Deadlock || t.Chain.Count > 1).OrderByDescending(t => t.Deadlock).ThenByDescending(t => t.Rest.Any(Other)).ToArray();
        var tree = new List<WaitLine>();
        if (shown.Length > 0) tree.Add(new WaitLine(0, $"{name} (PID {_row.Pid})"));
        foreach (var t in shown)
        {
            var running = t.Chain.Count > 0 && t.Chain[0].Status == "running";
            tree.Add(new WaitLine(1, $"Thread {t.Tid?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"} {(running ? "is running" : "is waiting")}{(t.Deadlock ? " in a deadlock" : "")}", Bad: t.Deadlock));
            tree.AddRange(t.Rest.Select(LineOf));
        }
        Tree = tree;

        var lines = new List<string>();
        if (_row.Hung) lines.Add($"{name} is not responding.");
        lines.Add(others.Length > 0 ? $"{name} is waiting for another process ({string.Join(", ", others)})."
            : shown.Length == 0 ? $"{name} is running normally."
            : shown.All(t => t.Rest.All(n => n.Type == "socketIo")) ? $"One or more threads of {name} are waiting to finish network I/O."
            : $"{name} is not waiting for another process.");
        var dead = threads.Count(t => t.Deadlock);
        if (dead > 0) lines.Add($"{(dead == 1 ? "One of its threads is" : $"{dead} of its threads are")} in a deadlock: a loop of waits that cannot end on its own.");
        if (_created.Count > 0) lines.Add($"End processes in the tree below that are not responding to continue running {name}.");
        Lines = lines;

        var notes = new List<string>();
        var plain = threads.Count(t => t.Waiting && !t.Deadlock && t.Chain.Count <= 1);
        if (plain > 0) notes.Add($"{(plain == 1 ? "One more thread is" : $"{plain} more threads are")} waiting on something Windows' wait chain analysis does not follow, so it cannot say what.");
        var errors = threads.Where(t => t.Error is not null).GroupBy(t => t.Error!).ToArray();
        var failed = errors.Sum(e => e.Count());
        if (failed > 0)
            notes.Add($"Windows answered nothing for {(failed == 1 ? "one thread" : $"{failed} threads")}: {string.Join(", ", errors.Select(e => e.Count() > 1 ? $"{e.Key} ({e.Count()})" : e.Key))}.");
        if (Json.Bool(answer, "truncated") == true)
            notes.Add($"Mantle analyzed the first {threads.Length} of its {(Json.Num(answer, "threadCount") is { } all ? Fmt.Num(all) : "many")} threads.");
        Notes = notes;
    }

    private WaitLine LineOf(Node n)
    {
        if (n.Type != "thread")
        {
            var what = WaitsFor.GetValueOrDefault(n.Type) ?? $"an object of type {n.Type}";
            return new WaitLine(2, $"Waiting for {what}{(n.Name is { Length: > 0 } name ? $" \"{name}\"" : "")}{(LockState.GetValueOrDefault(n.Status ?? "") is { } state ? $" ({state})" : "")}");
        }
        var how = ThreadState.GetValueOrDefault(n.Status ?? "") is { } st ? $" ({st})" : "";
        if (n.Pid is not { } pid) return new WaitLine(2, $"A thread Windows did not name{how}");
        var known = _nameOf(pid);
        var words = $"{(pid == _row.Pid ? _row.Name : known?.Name ?? "A process that is not in the list")} (PID {pid}){(n.Tid is > 0 ? $", thread {n.Tid}" : "")}{how}";
        if (pid == _row.Pid) return new WaitLine(2, words);
        if (TaskShell.WhyNeverEnded(pid, known?.Name) is not null) return new WaitLine(2, words, Tip: "Windows does not let the System process be ended");
        if (known is not { } it) return new WaitLine(2, words, Tip: "It is not in the list any more, so Mantle cannot end it");
        _created[pid] = it.Created;
        return new WaitLine(2, words, pid);
    }
}
