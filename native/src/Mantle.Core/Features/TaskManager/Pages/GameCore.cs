using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Pages;

/// <summary>One app's choice: close it before games, and start it again after.</summary>
public sealed record GameTick(bool On, bool Reopen, string Name);

/// <summary>How an app starts again: its exe and what it was started with, or <paramref name="Why"/> it cannot. The arguments can hold
/// anything, so they stay in memory: never in a file, never in the log.</summary>
public sealed record ReopenPlan(string? Exe, IReadOnlyList<string> Args, string? Note, string? Why)
{
    internal static ReopenPlan No(string why) => new(null, Array.Empty<string>(), null, why);
}

/// <summary>A ticked app that runs now.</summary>
public sealed record FreeApp(string Key, string Identity, string Name, int Root, string Created, int Procs, long Mem, bool Reopen);

/// <summary>What came of asking one app to close. <paramref name="Back"/> only when it is to start again.</summary>
public sealed record FreeResult(FreeApp App, bool Ok, string? Why, bool Dry, ReopenPlan? Back);

/// <summary>
/// "Get ready to game", the decisions: which apps can be ticked, what is closed, and how an app is started again. Ported from
/// Electron's lib/features/_taskmgr-core.js. Closing goes through <see cref="TaskMgrActs"/>, which asks each app to close the way
/// its own close button does and refuses Windows' own processes and games a second time. No administrator road, no force.
/// </summary>
public static class GameCore
{
    public const string TicksKey = "ticks", AutoKey = "autoFree", LastKey = "lastAuto";
    public const string CmdlineVerb = "taskmgr.cmdline", CarryVerb = "taskmgr.carry";
    public const int IdentityMax = 1024;
    /// How long after "Free up RAM" a game may start for the closed apps to come back after it.
    public const double ArmMs = 30 * 60_000;
    public const string NothingTicked = "Nothing ticked is running right now.";

    /// Why an app cannot be ticked, or null.
    public static string? TickWhy(TaskGroup g) =>
        g.HandledBy == "spotify" ? "Handled by the Spotify card: it closes an idle Spotify when a game starts"
        : g.Protected ?? (g.Game ? "A game" : g.Kind == "windows" ? "Part of Windows" : null);

    /// The apps the page lists, biggest first (the groups already are).
    public static IEnumerable<TaskGroup> Listed(IEnumerable<TaskGroup> groups) =>
        groups.Where(g => g.Kind is "app" or "background" || g.HandledBy == "spotify");

    /// What would be closed now.
    public static IReadOnlyList<FreeApp> PlanFree(IEnumerable<TaskGroup> groups, IReadOnlyDictionary<string, GameTick> ticks)
    {
        var plan = new List<FreeApp>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in groups)
            if (ticks.TryGetValue(g.Identity, out var t) && t.On && TickWhy(g) is null && seen.Add(g.Key))
                plan.Add(new FreeApp(g.Key, g.Identity, g.Name, g.Root, g.Created, g.Count, g.Mem, t.Reopen));
        return plan;
    }

    // ------------------------------------------------------------------ the saved ticks: { identity: {on, reopen, name} }

    public static Dictionary<string, GameTick> ReadTicks(JsonNode? saved)
    {
        var ticks = new Dictionary<string, GameTick>(StringComparer.Ordinal);
        if (saved is not JsonObject all) return ticks;
        foreach (var (id, n) in all)
        {
            if (n is not JsonObject o || id.Length is 0 or > IdentityMax) continue;
            bool on = IsTrue(o["on"]), reopen = IsTrue(o["reopen"]);
            if (on || reopen) ticks[id] = new GameTick(on, reopen, o["name"] is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : NameFrom(id));
        }
        return ticks;
    }

    public static JsonObject WriteTicks(IReadOnlyDictionary<string, GameTick> ticks)
    {
        var all = new JsonObject();
        foreach (var (id, t) in ticks) all[id] = new JsonObject { ["on"] = t.On, ["reopen"] = t.Reopen, ["name"] = t.Name };
        return all;
    }

    internal static bool IsTrue(JsonNode? n) => n is JsonValue v && v.TryGetValue(out bool b) && b;

    /// A name for an app that is not running and was saved without one.
    public static string NameFrom(string identity)
    {
        var file = identity[(identity.LastIndexOfAny(new[] { '\\', '/', ':' }) + 1)..];
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && file.Length > 4 ? file[..^4] : file;
    }

    // ------------------------------------------------------------------ starting an app again

    /// <summary>A command line as Windows takes it apart (CommandLineToArgvW): the exe first, with no backslash rules of its own;
    /// then 2n backslashes before a quote are n backslashes, and an odd one more makes the quote a letter.</summary>
    public static IReadOnlyList<string> SplitCmdline(string? line)
    {
        var argv = new List<string>();
        var s = line ?? "";
        int i = 0, n = s.Length;
        while (i < n && char.IsWhiteSpace(s[i])) i++;
        if (i >= n) return argv;
        if (s[i] == '"')
        {
            int end = s.IndexOf('"', i + 1);
            if (end < 0) end = n;
            argv.Add(s[(i + 1)..end]);
            i = Math.Min(n, end + 1);
        }
        else
        {
            int start = i;
            while (i < n && !char.IsWhiteSpace(s[i])) i++;
            argv.Add(s[start..i]);
        }
        while (true)
        {
            while (i < n && s[i] is ' ' or '\t') i++;
            if (i >= n) return argv;
            var arg = new StringBuilder();
            var quoted = false;
            while (i < n && (quoted || s[i] is not (' ' or '\t')))
            {
                if (s[i] == '\\')
                {
                    int slashes = 0;
                    while (i < n && s[i] == '\\') { slashes++; i++; }
                    if (i >= n || s[i] != '"') { arg.Append('\\', slashes); continue; }
                    arg.Append('\\', slashes / 2);
                    if (slashes % 2 == 1) { arg.Append('"'); i++; }
                    continue;
                }
                if (s[i] == '"')
                {
                    if (quoted && i + 1 < n && s[i + 1] == '"') { arg.Append('"'); i += 2; continue; }
                    quoted = !quoted;
                    i++;
                    continue;
                }
                arg.Append(s[i++]);
            }
            argv.Add(arg.ToString());
        }
    }

    /// <summary>From taskmgr.cmdline's answer {path, cmdline, why}.</summary>
    public static ReopenPlan ReopenPlanOf(string? path, string? cmdline, string? why, Func<string, bool> exists)
    {
        if (string.IsNullOrEmpty(path)) return ReopenPlan.No(why ?? "its exe path could not be read (it runs as administrator)");
        if (path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            return ReopenPlan.No("A Store app: Mantle cannot start it from its exe (open it from Start after the game)");
        if (!exists(path)) return ReopenPlan.No("its exe is no longer where it ran from (updated or moved)");
        if (string.IsNullOrEmpty(cmdline))
            return new(path, Array.Empty<string>(), why ?? "its command line could not be read: it reopens without arguments", null);
        // a "--type=" argument belongs to a helper process of the app (Chromium's), never to the app
        return new(path, SplitCmdline(cmdline).Skip(1).Where(a => !a.StartsWith("--type=", StringComparison.Ordinal)).ToArray(), null, null);
    }

    public static ReopenPlan ReopenPlanOf(PlatformReply r, Func<string, bool> exists) => r.Ok
        ? ReopenPlanOf(Json.Str(r.Result, "path"), Json.Str(r.Result, "cmdline"), Json.Str(r.Result, "why"), exists)
        : ReopenPlan.No($"its command line could not be read ({(string.IsNullOrWhiteSpace(r.Error) ? "Windows gave no reason" : r.Error)})");

    public static JsonObject CmdlineArgs(int pid, string created) => new() { ["pid"] = pid, ["created"] = created };

    // ------------------------------------------------------------------ closing

    /// <summary>Asks every app in the plan to close, all at once. How each starts again is read first: a closed app has no command
    /// line. <paramref name="done"/> hears each one as it is answered.</summary>
    public static async Task<IReadOnlyList<FreeResult>> FreeAsync(IReadOnlyList<FreeApp> plan, TaskMgrActs acts,
        Func<FreeApp, ValueTask<PlatformReply>> cmdline, Func<string, bool> exists, Action<FreeResult>? done = null)
    {
        async Task<FreeResult> One(FreeApp a)
        {
            var back = a.Reopen ? ReopenPlanOf(await cmdline(a).ConfigureAwait(true), exists) : null;
            using var ask = JsonDocument.Parse(new JsonObject { ["key"] = a.Key, ["action"] = "close" }.ToJsonString());
            var r = await acts.ActAsync(ask.RootElement.Clone()).ConfigureAwait(true);
            var ok = IsTrue(r["ok"]);
            var why = ok ? null : acts.StateOf(a.Key) is { State: "failed", Why: { Length: > 0 } bare } ? bare
                : r["reason"] is JsonValue v && v.TryGetValue(out string? s) ? s : "Windows gave no reason";
            var x = new FreeResult(a, ok, why, IsTrue(r["dryRun"]), back);
            done?.Invoke(x);
            return x;
        }
        return await Task.WhenAll(plan.Select(One)).ConfigureAwait(true);
    }

    // ------------------------------------------------------------------ words

    /// "Contoso Notes, Contoso Mail: Windows did not allow it", one line for each reason.
    public static IEnumerable<string> Grouped(IEnumerable<(string Name, string Why)> rows) =>
        rows.GroupBy(r => r.Why, StringComparer.Ordinal).Select(g => $"{string.Join(", ", g.Select(r => r.Name))}: {g.Key}");

    /// "Wed 9:41 PM"
    public static string At(double ms, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)ms), zone).ToString("ddd h:mm tt", CultureInfo.InvariantCulture);

    /// The game's name out of the reason Mantle rests ("resting while VALORANT runs"); "a game" when it does not name one.
    public static string GameOf(string? why)
    {
        const string resting = "resting while ", runs = " runs";
        var w = why ?? "";
        if (w.StartsWith(resting, StringComparison.Ordinal)) w = w[resting.Length..];
        return Mantle.Core.Features.GameMode.GameModePlan.RestIsGame(w) && w.Length > runs.Length ? w[..^runs.Length] : "a game";
    }
}
