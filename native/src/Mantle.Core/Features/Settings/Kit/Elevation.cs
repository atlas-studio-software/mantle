using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>How an administrator step ended (lib/elevate.js). Kind: ok | cancelled (the person said no, not an error) |
/// timeout | refused (a check said no) | failed (Windows said no) | busy (another prompt is open) | error (it could not be asked).</summary>
public sealed record AdminStep(string Kind, string? Reason, JsonElement Result)
{
    public bool Ok => Kind == "ok";
    internal static AdminStep No(string kind, string reason) => new(kind, reason, default);
}

/// <summary>One administrator prompt for one named action, through the sidecar's broker (sidecar/ELEVATE.md, lib/elevate.js).
/// Never throws. The log gets the action, who asked, the kind and the ticket; never the arguments or the reason, which can
/// quote one. The caller keeps test runs away from it (<see cref="SettingsRoad"/> does).</summary>
public static partial class Elevation
{
    const int RunMs = 8000;      // elevate.run answers at once; this is only its reply
    const int MarginMs = 5000;   // on top of the sidecar's own limit before Mantle stops waiting
    const int DefaultMs = 90000;

    [GeneratedRegex(@"^[a-z][A-Za-z0-9]*\.[a-z][A-Za-z0-9]*\z")] private static partial Regex ActionName();
    [GeneratedRegex("already open|you said no a moment ago")] private static partial Regex Busy();
    [GeneratedRegex("^cannot run|did not answer|not running|is not ready|has exited|sidecar", RegexOptions.IgnoreCase)] private static partial Regex Down();

    /// Why this is not an action's name, or null.
    public static string? BadName(string? action) => action != null && ActionName().IsMatch(action) ? null
        : $"\"{(action ?? "").AsSpan(0, Math.Min(60, (action ?? "").Length))}\" is not an administrator action name (area.action)";

    /// The sidecar's refusal of elevate.run, as a kind.
    public static string KindOf(string words) => Busy().IsMatch(words) ? "busy" : Down().IsMatch(words) ? "error" : "refused";

    /// <param name="who">Who asked, for the log and nothing else (<c>settings.system</c>).</param>
    /// <param name="owner">The window the prompt belongs to, as a decimal HWND, or null.</param>
    public static async Task<AdminStep> AskAsync(IPlatform platform, string action, JsonObject args, string who, HostClock clock, Action<string> log, string? owner = null)
    {
        if (BadName(action) is { } bad) return AdminStep.No("refused", bad);
        void Say(string t) { try { log(t); } catch { /* a broken log never breaks the step */ } }
        var early = new Dictionary<long, JsonElement>();
        long mine = -1;
        var told = new TaskCompletionSource<JsonElement?>();
        IDisposable? on = null, limit = null;
        try
        {
            // listening starts before asking: a quick "no" can come before elevate.run's own reply
            on = platform.On("elevate", e =>
            {
                if (Long(e.Body, "ticket") is not { } t) return;
                if (t == mine) told.TrySetResult(e.Body.Clone()); else early[t] = e.Body.Clone();
            });
            Say($"elevate: {action} asked by {who}");
            var req = new JsonObject { ["action"] = action, ["args"] = args.DeepClone() };
            if (owner != null) req["owner"] = owner;
            var run = await platform.CallAsync("elevate.run", req, TimeSpan.FromMilliseconds(RunMs)).ConfigureAwait(true);
            if (!run.Ok)
            {
                var kind = KindOf(run.Error ?? "");
                Say($"elevate: {action} -> {kind}");
                return AdminStep.No(kind, run.Error ?? "unknown error");
            }
            if (Long(run.Result, "ticket") is not { } ticket)
            {
                Say($"elevate: {action} -> error: no ticket");
                return AdminStep.No("error", "the sidecar started the administrator step but gave no ticket to wait on");
            }
            var ms = (Long(run.Result, "timeoutMs") is > 0 and var own ? own : DefaultMs) + MarginMs;
            JsonElement? end;
            if (early.TryGetValue(ticket, out var had)) end = had;
            else
            {
                mine = ticket;
                limit = clock.Later(TimeSpan.FromMilliseconds(ms), () => told.TrySetResult(null));
                end = await told.Task.ConfigureAwait(true);
            }
            AdminStep r;
            if (end is { } o) r = Outcome(o);
            else
            {
                // no event: asked once in case it was lost, before Mantle says it does not know
                var st = await platform.CallAsync("elevate.status", new JsonObject { ["ticket"] = ticket }, TimeSpan.FromMilliseconds(RunMs)).ConfigureAwait(true);
                r = st.Ok && Text(st.Result, "state") == "done" ? Outcome(st.Result)
                    : AdminStep.No("timeout", string.Create(CultureInfo.InvariantCulture, $"Mantle stopped waiting for the administrator step after {Math.Round(ms / 1000.0)} s") +
                        (st.Ok ? "" : $" ({st.Error})") + $"; check whether {action} happened before trying again");
            }
            Say($"elevate: {action} (ticket {ticket}) -> {r.Kind}");
            return r;
        }
        catch (Exception e)
        {
            Say($"elevate: {action} -> error");
            return AdminStep.No("error", $"the administrator request did not go through ({PlatformWords.Why(e)})");
        }
        finally { on?.Dispose(); limit?.Dispose(); }
    }

    static AdminStep Outcome(JsonElement o)
    {
        if (Prop(o, "ok").ValueKind == JsonValueKind.True) return new("ok", null, Prop(o, "result") is { ValueKind: not JsonValueKind.Undefined } r ? r.Clone() : default);
        return AdminStep.No(Text(o, "kind") ?? "failed", Text(o, "reason") ?? "the administrator step said no without saying why");
    }

    static JsonElement Prop(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v : default;
    static string? Text(JsonElement e, string k) => Prop(e, k) is { ValueKind: JsonValueKind.String } v && v.GetString() is { Length: > 0 } s ? s : null;
    static long? Long(JsonElement e, string k) => Prop(e, k) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt64(out var n) ? n : null;
}
