using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager;

/// <summary>A row's last outcome (taskmgr.js setState): closing, closed, still-running, failed, dry, trimming, trimmed.</summary>
public sealed record TaskRowState(string State, string? Why = null, string? How = null, long Freed = 0, double At = 0);

/// <summary>One line of the strip above the list (taskmgr.js S.recent, newest first, at most 6).</summary>
public sealed record TaskRecent(string Name, string Text, bool Ok, double At);

/// <summary>
/// Round 3c (TM-150..158, TM-162..164, Core half): the task manager's Close, Force close and Trim, ported for FUNCTION from
/// Electron master 6f5735bb lib/features/taskmgr.js act / actOn / closeGroup / checkPending (:198-229, :367-444).
/// <list type="bullet">
/// <item>Every action goes by the row's pid + creation time, through the sidecar's own taskmgr.close / taskmgr.trim /
/// taskmgr.endpid, which refuse protected and game processes a second time (sidecar/TaskMgr.cs Refuse).</item>
/// <item>A force needs <c>confirmed:true</c> (the window's confirm), checked BEFORE a dry run.</item>
/// <item>A test run is always a dry run.</item>
/// <item>A second press while one is on its way answers "Already on it".</item>
/// <item>The log gets pids, counts and MB only, never a name, path or title.</item>
/// </list>
/// No window: the screen lane draws <see cref="Recent"/> and <see cref="StateOf"/>.
/// </summary>
public sealed class TaskMgrActs
{
    public const double CloseWaitMs = 7000;
    public const string RowGone = "That row is gone (it exited or the list changed); nothing was done.";
    public const string AlreadyOnIt = "Already on it";
    public const string ConfirmFirst = "Force close needs the confirm in the window first.";
    const string Passive = "refused: sidecar is passive (test mode)";

    sealed record Pending(string Name, int Root, IReadOnlyList<(int Pid, string Created)> Procs, long Mem, string How, int Windows, double At);

    readonly Func<string, JsonObject, ValueTask<PlatformReply>> _call;
    readonly bool _test;
    readonly Func<double> _now;
    readonly Action<string> _log;
    readonly int _mantlePid;
    TaskSnapshot? _snap;
    readonly HashSet<string> _busy = new(StringComparer.Ordinal);
    readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    readonly Dictionary<string, TaskRowState> _states = new(StringComparer.Ordinal);
    readonly List<TaskRecent> _recent = new();

    /// <param name="call">the sidecar (IPlatform.CallAsync)</param>
    /// <param name="test">a --test Mantle: every action is a dry run whatever is asked (TM-019)</param>
    /// <param name="now">ms on any steady clock</param>
    /// <param name="mantlePid">Mantle's own process; 0 = the snapshot's parentPid</param>
    public TaskMgrActs(Func<string, JsonObject, ValueTask<PlatformReply>> call, bool test, Func<double> now, Action<string>? log = null, int mantlePid = 0)
    {
        _call = call ?? throw new ArgumentNullException(nameof(call));
        _test = test;
        _now = now ?? throw new ArgumentNullException(nameof(now));
        _log = log ?? (_ => { });
        _mantlePid = mantlePid;
        Built = TaskMgrCore.BuildGroups(null, null);
    }

    /// The rows of the newest snapshot.
    public TaskGroups Built { get; private set; }

    public IReadOnlyList<TaskRecent> Recent => _recent;
    public TaskRowState? StateOf(string key) => _states.TryGetValue(key, out var s) ? s : null;

    /// The next sample has nothing to compare with: the window was away, and a CPU % over that time means nothing.
    public void Forget() => _snap = null;

    /// <summary>A new sample: the rows again (CPU against the one before), then did the closes in flight end?</summary>
    public TaskGroups Update(TaskSnapshot snap)
    {
        var prev = _snap;
        _snap = snap;
        Built = TaskMgrCore.BuildGroups(snap, prev, _mantlePid);
        CheckPending();
        return Built;
    }

    void Set(string key, TaskRowState s) => _states[key] = s with { At = _now() };

    /// <summary>taskmgr.js checkPending (:198-229): a close whose processes are all gone is "Closed · freed about N MB"; one still
    /// running 7 s later says why, in the row's words.</summary>
    void CheckPending()
    {
        if (_snap == null) return;
        var live = new HashSet<string>(_snap.Procs.Select(p => p.Key), StringComparer.Ordinal);
        var now = _now();
        foreach (var (key, p) in _pending.ToArray())
        {
            var left = p.Procs.Where(q => live.Contains($"{q.Pid}|{q.Created}")).ToArray();
            if (left.Length == 0)
            {
                _pending.Remove(key);
                Set(key, new TaskRowState("closed", Freed: p.Mem));
                _recent.Insert(0, new TaskRecent(p.Name, TaskMgrLook.Closed(p.Mem), true, now));   // spec over Electron: no "about"
                _log($"closed: pid {p.Root} and its {p.Procs.Count - 1} other processes ended ({TaskMgrCore.MbNum(p.Mem)} MB)");
                continue;
            }
            if (now - p.At < CloseWaitMs) continue;
            _pending.Remove(key);
            var winsNow = Built.ByKey.TryGetValue(key, out var g) ? g.Windows : 0;
            string why = p.How switch
            {
                "wm_close" => p.Windows > 0 && winsNow == 0
                    ? "Its window closed but it kept running in the background (probably in the tray). Force close ends it."
                    : "It did not close: it ignored the close request or is asking to save something. Check its window, or Force close.",
                "taskkill" => "Still running after Windows asked it to close. Force close ends it.",
                _ => "Still running after Force close: Windows did not end it (it may be protected or elevated).",
            };
            if (left.Length < p.Procs.Count) why += $" ({p.Procs.Count - left.Length} of its {p.Procs.Count} processes did end)";
            Set(key, new TaskRowState("still-running", why));
            _recent.Insert(0, new TaskRecent(p.Name, why, false, now));
            _log($"close of pid {p.Root}: {left.Length} of {p.Procs.Count} processes still running after {CloseWaitMs} ms ({p.How})");
        }
        if (_recent.Count > 6) _recent.RemoveRange(6, _recent.Count - 6);
    }

    /// <summary>taskmgr.act {key, action: close|force|trim, confirmed?, dryRun?} (:390-444). Never throws; the answer is the page's.</summary>
    public async ValueTask<JsonObject> ActAsync(JsonElement a)
    {
        string? S(string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        bool B(string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        var key = S("key") ?? "";
        var action = S("action");
        if (!Built.ByKey.TryGetValue(key, out var g)) return No(RowGone);
        var can = TaskMgrCore.ActionsFor(g);
        var dry = _test || B("dryRun");
        if (_busy.Contains(key) || (_pending.ContainsKey(key) && action != "force"))
            return new JsonObject { ["ok"] = true, ["already"] = true, ["reason"] = AlreadyOnIt };
        _busy.Add(key);
        try { return await ActOn(g, can, dry, action, B("confirmed")).ConfigureAwait(true); }
        catch (Exception e) { _log($"act on pid {g.Root} threw ({e.GetType().Name})"); return No($"Not done: Mantle failed ({e.GetType().Name})"); }
        finally { _busy.Remove(key); }
    }

    async ValueTask<JsonObject> ActOn(TaskGroup g, TaskActions can, bool dry, string? action, bool confirmed)
    {
        // A Windows process: the sidecar's taskmgr.endpid gives Windows' own warning (needsConfirm, checked before dryRun) and
        // checks pid + created before it acts (:405-407).
        if ((action == "close" || action == "force") && g.Kind == "windows")
        {
            var args = new JsonObject { ["pid"] = g.Root, ["created"] = g.Created, ["tree"] = false, ["force"] = action == "force", ["confirmed"] = confirmed, ["dryRun"] = dry };
            var r = await _call("taskmgr.endpid", args).ConfigureAwait(true);
            if (!r.Ok) return No(r.Error == Passive ? "Not ended: this is a test Mantle, which never ends anything" : $"Not ended: {r.Error}");
            return (r.Result.ValueKind == JsonValueKind.Object ? JsonNode.Parse(r.Result.GetRawText()) as JsonObject : null) ?? No("Not ended: Windows gave no answer");
        }
        if (action == "trim") return await TrimAsync(g, can, dry).ConfigureAwait(true);
        if (action != "close" && action != "force") return No($"unknown action \"{action}\" (close, force or trim)");
        if (!can.Close) { Set(g.Key, new TaskRowState("failed", can.Why)); return No(can.Why!); }   // the row reads "Refused · <why>"
        var force = action == "force";
        if (force && !confirmed)
            return new JsonObject
            {
                ["ok"] = false, ["needsConfirm"] = true, ["title"] = TaskMgrLook.ForceLine(g.Name),   // spec over Electron
                ["text"] = null,
                ["check"] = null, ["button"] = "Force close", ["reason"] = ConfirmFirst, ["needsAdmin"] = false, ["dryRun"] = dry,
            };
        Set(g.Key, new TaskRowState("closing", How: force ? "taskkill_force" : null));
        var res = await CloseGroupAsync(g, force, dry).ConfigureAwait(true);
        var ok = res["ok"]?.GetValue<bool>() == true;
        var how = res["how"]?.GetValue<string>();
        _log($"{(force ? "force close" : "close")} pid {g.Root} ({g.Count} processes, {TaskMgrCore.MbNum(g.Mem)} MB): {(ok ? (res["dryRun"] != null ? "dry run" : $"sent ({how})") : "not closed")}");
        return res;
    }

    static string RefusedWords(JsonElement x)
    {
        if (!(x.ValueKind == JsonValueKind.Object && x.TryGetProperty("refused", out var l) && l.ValueKind == JsonValueKind.Array && l.GetArrayLength() > 0)) return "";
        return $"{l.GetArrayLength()} of its processes were left alone ({string.Join("; ", Whys(l))})";
    }

    /// Each reason once, in a person's words.
    static string[] Whys(JsonElement list) => list.EnumerateArray().Select(e => Plain(Str(e, "why"))).OfType<string>().Distinct().ToArray();

    /// <summary>Why nothing of it could be touched: the helper program then says only that nothing could, and gives the reason
    /// with each process. Null = it gave none.</summary>
    static string? NoneWhy(JsonElement x) =>
        x.ValueKind == JsonValueKind.Object && x.TryGetProperty("refused", out var l) && l.ValueKind == JsonValueKind.Array && Whys(l) is { Length: > 0 } w ? string.Join("; ", w) : null;

    /// <summary>The helper program's reason without the names and numbers only a programmer knows.</summary>
    static string? Plain(string? why)
    {
        if (string.IsNullOrWhiteSpace(why)) return null;
        bool Has(string s) => why.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("WM_CLOSE could not")) return Has("(error 5") ? "it runs as administrator, so Windows does not pass on the request to close. End task ends it" : "Windows did not pass on the request to close";
        if (Has("access denied") || Has("access is denied") || Has("(error 5)")) return "Windows did not allow it: it runs as administrator or as another user, or is protected";
        if (Has("now a different process")) return "it has already ended";
        if (Has("taskkill")) return Has("did not finish") ? "Windows did not finish ending it in time" : "Windows did not end it and gave no reason";
        if (Has("EmptyWorkingSet failed")) return "Windows did not take its memory back";
        if (Has("Windows would not open it")) return "Windows did not let Mantle reach it";
        return why.StartsWith("refused: ", StringComparison.Ordinal) ? why["refused: ".Length..] : why;
    }

    static string? Str(JsonElement x, string k) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    JsonArray ProcsJson(TaskGroup g) => new(g.Procs.Select(p => (JsonNode?)new JsonObject { ["pid"] = p.Pid, ["created"] = p.Created }).ToArray());

    /// taskmgr.js closeGroup (:367-388).
    async ValueTask<JsonObject> CloseGroupAsync(TaskGroup g, bool force, bool dry)
    {
        var r = await _call("taskmgr.close", new JsonObject { ["procs"] = ProcsJson(g), ["root"] = g.Root, ["force"] = force, ["dryRun"] = dry }).ConfigureAwait(true);
        JsonObject Row(bool ok, string? why) => new() { ["ok"] = ok, ["reason"] = ok ? null : why, ["key"] = g.Key, ["name"] = g.Name, ["mem"] = g.Mem, ["why"] = why };
        // round 3c: the answer keeps "Not closed: <reason>"; the row's state keeps the bare reason (it reads "Refused · <reason>")
        if (!r.Ok)
        {
            var bare = r.Error == Passive ? "this is a test Mantle, which never closes anything" : r.Error;
            Set(g.Key, new TaskRowState("failed", bare, force ? "taskkill_force" : null));
            return Row(false, string.IsNullOrWhiteSpace(bare) ? "Not closed" : $"Not closed: {bare}");
        }
        var x = r.Result;
        var how = Str(x, "how");
        var xWhy = dry ? Str(x, "why") : how == "none" ? NoneWhy(x) ?? Str(x, "why") : Plain(Str(x, "why"));
        if (dry)
        {
            var refused = RefusedWords(x);
            Set(g.Key, new TaskRowState("dry", $"Dry run: {xWhy ?? how}{(refused.Length > 0 ? "; " + refused : "")}"));
            var d = Row(true, xWhy);
            d["dryRun"] = true; d["how"] = how; d["command"] = Str(x, "command");
            return d;
        }
        if (!(x.ValueKind == JsonValueKind.Object && x.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True))
        {
            var r0 = RefusedWords(x);
            var bare = xWhy ?? (r0.Length > 0 ? r0 : "Windows gave no reason");
            Set(g.Key, new TaskRowState("failed", bare, force ? "taskkill_force" : null));
            return Row(false, $"Not closed: {bare}");
        }
        _pending[g.Key] = new Pending(g.Name, g.Root, g.Procs, g.Mem, how ?? "", g.Windows, _now());
        var note = xWhy ?? (RefusedWords(x) is { Length: > 0 } rw ? rw : null);
        Set(g.Key, new TaskRowState("closing", note, how));
        var ok = Row(true, note);
        ok["how"] = how;
        return ok;
    }

    /// taskmgr.js actOn's trim (:408-429): never a game (it would stutter) and never a protected row.
    async ValueTask<JsonObject> TrimAsync(TaskGroup g, TaskActions can, bool dry)
    {
        if (!can.Trim) { Set(g.Key, new TaskRowState("failed", $"Not trimmed: {can.Why}")); return No(can.Why!); }
        Set(g.Key, new TaskRowState("trimming"));
        var r = await _call("taskmgr.trim", new JsonObject { ["procs"] = ProcsJson(g), ["dryRun"] = dry }).ConfigureAwait(true);
        JsonObject out_;
        long before = 0, after = 0;
        if (!r.Ok || r.Result.ValueKind != JsonValueKind.Object)   // a yes with nothing in it says nothing was trimmed
        {
            var why = r.Ok ? "Not trimmed: Windows gave no answer" : r.Error == Passive ? "Not trimmed: this is a test Mantle, which never trims anything" : $"Not trimmed: {r.Error}";
            Set(g.Key, new TaskRowState("failed", why));
            out_ = No(why);
        }
        else
        {
            var x = r.Result;
            before = x.TryGetProperty("before", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt64() : 0;
            after = x.TryGetProperty("after", out var af) && af.ValueKind == JsonValueKind.Number ? af.GetInt64() : 0;
            var rest = RefusedWords(x);
            var failed = x.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array
                ? rows.EnumerateArray().Where(q => Str(q, "why") != null).ToArray() : Array.Empty<JsonElement>();
            if (!dry && x.TryGetProperty("trimmed", out var n) && n.ValueKind == JsonValueKind.Number && n.GetInt64() == 0
                && (failed.Length > 0 ? Plain(Str(failed[0], "why")) : NoneWhy(x)) is { } none)
            {   // not one of them gave anything back: that is a no, not "0 MB"
                Set(g.Key, new TaskRowState("failed", $"Not trimmed: {none}"));
                _log($"trim pid {g.Root} ({g.Count} processes): failed, none could be");
                return No($"Not trimmed: {none}");
            }
            var parts = new[] { failed.Length > 0 ? $"{failed.Length} could not be trimmed ({Plain(Str(failed[0], "why"))})" : null, rest.Length > 0 ? rest : null }.Where(s => s != null);
            var joined = string.Join("; ", parts);
            Set(g.Key, new TaskRowState(dry ? "dry" : "trimmed", dry ? $"Dry run: {Str(x, "why")}" : joined.Length > 0 ? joined : null));
            out_ = new JsonObject { ["ok"] = true, ["dryRun"] = dry, ["before"] = before, ["after"] = after,
                ["trimmed"] = x.TryGetProperty("trimmed", out var t) ? JsonNode.Parse(t.GetRawText()) : null };
        }
        var okT = out_["ok"]?.GetValue<bool>() == true;
        _log($"trim pid {g.Root} ({g.Count} processes): {(okT ? $"{TaskMgrCore.MbNum(before)} -> {TaskMgrCore.MbNum(after)} MB{(dry ? " (dry run)" : "")}" : "failed")}");
        return out_;
    }

    static JsonObject No(string reason) => new() { ["ok"] = false, ["reason"] = reason };
}
