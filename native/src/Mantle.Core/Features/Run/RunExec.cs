using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Run;

/// <summary>What starting a program did: Windows' error code when it said one, and the reason in plain words.</summary>
public sealed record RunOutcome(bool Ok, string? Reason = null, bool DryRun = false, int? Pid = null, int? Code = null);

/// <summary>
/// lib/features/_run-exec.js: one program through the helper's <c>run.exec</c> (file and arguments apart, never a shell).
/// Windows' administrator prompt can stay up for minutes, so the helper answers "pending" with a ticket and the outcome
/// comes as a <c>run</c> event, which may even beat that answer here. No reason this gives may be logged: it can hold what
/// was typed.
/// </summary>
public sealed partial class RunExec : IDisposable
{
    public const string HelperDown = "Mantle's helper isn't running, so this can't run right now. It restarts by itself; until then Win+R and Win+X open Windows' own.";
    public const string HelperOld = "Mantle's helper is older than Run and Quick links. Restart Mantle to update it.";
    public const string AdminTimedOut = "Mantle stopped waiting for Windows' administrator prompt. If you say yes to it, it still runs.";
    public static readonly TimeSpan DryTimeout = TimeSpan.FromSeconds(4), ExecTimeout = TimeSpan.FromSeconds(3),
        OpenWait = TimeSpan.FromSeconds(30), AdminWait = TimeSpan.FromSeconds(180), EarlyKeep = TimeSpan.FromSeconds(60);

    [GeneratedRegex("unknown command|no such command|not a command", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex OldRe();
    [GeneratedRegex("^[a-zA-Z][a-zA-Z0-9+.-]+:", RegexOptions.CultureInvariant)] private static partial Regex SchemeRe();

    readonly IPlatform _platform;
    readonly bool _dry;
    readonly Action<int>? _grant;
    readonly TimeProvider _time;
    readonly CancellationToken _stopping;
    readonly IDisposable _on;
    readonly Dictionary<string, TaskCompletionSource<JsonElement>> _waiting = new(StringComparer.Ordinal);
    readonly Dictionary<string, (JsonElement Body, long At)> _early = new(StringComparer.Ordinal);

    /// <param name="grant">Lets the helper's process put the new window in front (its pid); never a reason not to run.</param>
    public RunExec(IPlatform platform, bool dryRun, Action<int>? grant, TimeProvider time, CancellationToken stopping)
    {
        _platform = platform; _dry = dryRun; _grant = grant; _time = time; _stopping = stopping;
        _on = platform.On("run", OnRun);
    }

    public void Dispose() => _on.Dispose();

    /// The helper does not know the verb: an exe from before Run.
    public static bool IsOld(string? error) => error != null && OldRe().IsMatch(error);

    public static string HelperProblem(string? error)
    {
        string m = (error ?? "").Trim();
        if (m.Length == 0) return "Mantle's helper did not say why it refused.";
        if (IsOld(m)) return HelperOld;
        if (m.StartsWith("refused: sidecar is passive", StringComparison.Ordinal)) return "Test mode: nothing was started.";
        return char.ToUpperInvariant(m[0]) + m[1..] + (m.EndsWith('.') ? "" : ".");
    }

    void OnRun(PlatformEvent e)
    {
        if (Str(e.Body, "ticket") is not { } ticket) return;
        if (_waiting.Remove(ticket, out var w)) { w.TrySetResult(e.Body); return; }
        foreach (var old in _early.Where(x => _time.GetElapsedTime(x.Value.At) > EarlyKeep).Select(x => x.Key).ToArray()) _early.Remove(old);
        _early[ticket] = (e.Body, _time.GetTimestamp());
    }

    /// The outcome of this ticket, or null when it did not come in time (or Mantle is stopping).
    async Task<JsonElement?> Outcome(string ticket, TimeSpan within)
    {
        if (_early.Remove(ticket, out var got)) return got.Body;
        var w = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[ticket] = w;
        try { return await w.Task.WaitAsync(within, _time, _stopping).ConfigureAwait(true); }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException) { return null; }
        finally { _waiting.Remove(ticket); }
    }

    public async Task<RunOutcome> ExecAsync(string file, string pars, bool admin)
    {
        if (string.IsNullOrWhiteSpace(file)) return new(false, RunLine.Nothing);
        if (!_platform.Status.Ready) return new(false, HelperDown);
        var args = new JsonObject { ["file"] = file, ["params"] = pars, ["verb"] = admin ? "runas" : "open" };
        if (_dry)
        {
            args["dryRun"] = true;
            var d = await _platform.CallAsync("run.exec", args, DryTimeout).ConfigureAwait(true);
            if (!d.Ok) return new(false, HelperProblem(d.Error), true);
            // an address has no file to find
            string? what = SchemeRe().IsMatch(file) ? file : Prop(d.Result, "found") is { } f ? Str(f, "found") : null;
            if (string.IsNullOrEmpty(what)) return new(false, RunLine.Words(2, null, file, admin), true, null, 2);
            return new(true, "dry run: would " + (admin ? "run as administrator " : "open ") + what + (pars.Length > 0 ? " with " + pars : ""), true);
        }
        if (_grant != null && _platform.Status.Info is { Pid: > 0 } info)
        {
            try { _grant(info.Pid); } catch (Exception) { /* the window may open behind: never a reason not to run */ }
        }
        var r = await _platform.CallAsync("run.exec", args, ExecTimeout).ConfigureAwait(true);
        if (!r.Ok) return new(false, HelperProblem(r.Error));
        var o = r.Result;
        if (True(o, "pending"))
        {
            if (await Outcome(Str(o, "ticket") ?? "", admin ? AdminWait : OpenWait).ConfigureAwait(true) is not { } late)
                return new(false, admin ? AdminTimedOut : "Windows hasn't said whether \"" + file + "\" started. It may still open.");
            o = late;
        }
        if (True(o, "ok")) return new(true, null, false, Int(o, "pid") is > 0 and var pid ? pid : null);
        int code = Int(o, "code") ?? 0;
        return new(false, RunLine.Words(code, Str(o, "message"), file, admin), false, null, code);
    }

    static JsonElement? Prop(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) ? v : null;
    static string? Str(JsonElement o, string k) => Prop(o, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    static bool True(JsonElement o, string k) => Prop(o, k) is { ValueKind: JsonValueKind.True };
    static int? Int(JsonElement o, string k) => Prop(o, k) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out int n) ? n : null;
}
