using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.GameMode;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>
/// The real Spotify.exe (_spotify-app.js realProc). Memory, trims, sound and games come from Mantle's helper; the plain
/// process reads come straight from Windows, with no PowerShell and no tasklist. Only Launch, ClosePid, KillPid and
/// TrimTree change anything.
/// </summary>
public sealed class SpotifyProcs : ISpotifyProc
{
    const string Name = "Spotify";
    readonly IPlatform _platform;
    readonly string _exe;
    // How a watched Spotify ended, as a trim learnt it: the next memory check hands it over, once.
    (int Root, SpotifyExit Exit)? _ended;

    public SpotifyProcs(IPlatform platform, string exe) { _platform = platform; _exe = exe; }

    /// The process list; a test puts its own here.
    internal Func<List<SpotifyRow>> Rows { get; init; } = SpotifyNative.All;

    public bool Exists(string exe) => File.Exists(exe);

    // ---------------------------------------------------------------- plain reads

    static bool IsSpotify(SpotifyRow r) => string.Equals(r.Name, Name + ".exe", StringComparison.OrdinalIgnoreCase);

    static async Task<T> Read<T>(Func<T> read, Func<string, string> words)
    {
        try { return await Task.Run(read).ConfigureAwait(false); }
        catch (Exception e) { throw new SpotifyException(words(PlatformWords.Why(e))); }
    }

    static string NotListed(string why) => $"Spotify’s processes could not be listed ({why})";

    public Task<IReadOnlyList<int>> Running() =>
        Read<IReadOnlyList<int>>(() => Rows().Where(IsSpotify).Select(r => r.Pid).ToList(), NotListed);

    public Task<IReadOnlyList<SpotifyProc>> List() =>
        Read<IReadOnlyList<SpotifyProc>>(() => Rows().Where(IsSpotify).Select(SpotifyNative.Detail).ToList(), NotListed);

    static T Each<T>(Func<Process[], T> read)
    {
        var all = Process.GetProcessesByName(Name);
        try { return read(all); }
        finally { foreach (var p in all) p.Dispose(); }
    }

    /// A process that ended while it was read shows no window.
    static bool Shows(Process p)
    {
        try { return p.MainWindowHandle != IntPtr.Zero; }
        catch (InvalidOperationException) { return false; }
    }

    public Task<bool> Visible() =>
        Read(() => Each(all => all.Any(Shows)), why => $"could not tell whether Spotify's window is showing ({why})");

    public Task<SpotifySnapshot> Snapshot() => Read(() => Each(all =>
    {
        double ws = 0, priv = 0;
        double? pws = 0;
        int count = 0, visible = 0;
        foreach (var p in all)
        {
            try
            {
                double w = p.WorkingSet64, v = p.PrivateMemorySize64;
                ws += w; priv += v; count++;
            }
            catch (InvalidOperationException) { continue; }   // it ended meanwhile
            if (Shows(p)) visible++;
            pws += SpotifyNative.PrivateWs(p.Id);   // one unknown makes the total unknown, never too small
        }
        return new SpotifySnapshot(count, Mb(ws), pws is { } n ? Mb(n) : null, Mb(priv), visible);
    }), why => $"could not read Spotify's memory ({why})");

    static double Mb(double? bytes) => bytes is { } b && b > 0 ? Math.Floor(b / 1048576 + 0.5) : 0;

    // ---------------------------------------------------------------- Mantle's helper

    async Task<JsonObject> Ask(string verb, JsonObject args, double seconds)
    {
        var r = await _platform.CallAsync(verb, args, TimeSpan.FromSeconds(seconds)).ConfigureAwait(true);
        if (r.Ok && r.Result.ValueKind == JsonValueKind.Object) return JsonObject.Create(r.Result)!;
        if (r.Outcome == PlatformOutcome.Refused) throw new SpotifyException("Mantle’s helper (the sidecar) is not connected here", "nosidecar");
        var why = string.IsNullOrEmpty(r.Error) ? $"{verb} gave no answer" : r.Error;
        throw new SpotifyException(why, why.Contains("unknown command", StringComparison.OrdinalIgnoreCase) ? "old" : null);
    }

    static double? Num(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out double d) && double.IsFinite(d) ? d : null;
    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null;
    static bool True(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.True;
    static IEnumerable<JsonObject> Objects(JsonObject r, string key) => r[key] is JsonArray a ? a.OfType<JsonObject>() : Array.Empty<JsonObject>();
    static int Pid(JsonNode? n) => Num(n) is { } d && d > 0 && d <= int.MaxValue ? (int)d : 0;
    /// The private working set where Windows gives it, else the whole one.
    static double? Bytes(JsonObject o) => Num(o["pws"]) is { } p && p >= 0 ? p : Num(o["ws"]);
    static SpotifyExit? Exit(JsonObject r) => Num(r["exitCode"]) is { } code ? new SpotifyExit((long)code, SpotifyRules.FileTimeMs(Str(r["exitedAt"]))) : null;

    public async Task<SpotifyMem> Mem(int root, string? created)
    {
        var r = await Ask("spotify.mem", new JsonObject { ["root"] = root, ["created"] = created ?? "", ["exe"] = _exe }, 5);
        var running = True(r["running"]);
        SpotifyExit? exit = null;
        if (!running)
        {
            exit = Exit(r) ?? (_ended is { } e && e.Root == root ? e.Exit : null);
            if (exit != null) _ended = null;
        }
        var procs = Objects(r, "procs").Select(p => new SpotifyPart(Pid(p["pid"]), Mb(Bytes(p)))).ToList();
        return new SpotifyMem(running, Str(r["why"]), Str(r["created"]), (int)(Num(r["visible"]) ?? 0), Mb(Bytes(r)), procs, exit);
    }

    public async Task<SpotifyTrimmed> TrimTree(int root, string? created, IReadOnlyList<int> skip)
    {
        var r = await Ask("spotify.trim", new JsonObject
        {
            ["root"] = root, ["created"] = created ?? "", ["exe"] = _exe,
            ["skip"] = new JsonArray(skip.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()),
        }, 15);
        if (!True(r["running"]))
        {
            if (Exit(r) is { } exit) _ended = (root, exit);
            return new SpotifyTrimmed(0, Refused: new[] { (root, Str(r["why"]) ?? "Spotify is not running") });
        }
        var refused = Objects(r, "results").Where(x => !True(x["ok"]) && !True(x["skipped"]))
            .Select(x => (Pid(x["pid"]), Str(x["why"]) ?? "Windows refused")).ToList();
        return new SpotifyTrimmed((int)(Num(r["trimmed"]) ?? 0), Mb(Num(r["before"])), Mb(Num(r["after"])), refused);
    }

    public async Task<SpotifyAudio> Audio()
    {
        var r = await Ask("audio", new JsonObject { ["op"] = "sessions" }, 4);
        if (r["ok"] is JsonValue v && v.GetValueKind() == JsonValueKind.False)
            return new SpotifyAudio(null, Str(r["reason"]) ?? "the audio sessions could not be read");
        return new SpotifyAudio(Objects(r, "sessions").Where(s => True(s["active"])).Select(s => Pid(s["pid"])).Where(p => p > 0).ToList());
    }

    /// The games that run, as the game mode tile names them. Without the helper: by program name alone.
    public async Task<IReadOnlyList<GameProc>> Games()
    {
        try
        {
            var r = await Ask("gamemode.scan", new JsonObject { ["procs"] = true }, 10);
            if (r["procs"] is JsonArray list)
                return GameModePlan.RunningGames(GameModeJson.Fg(r["fg"]), GameModeJson.Procs(list), Num(r["ownSession"]) is { } own ? (int)own : null);
        }
        catch (SpotifyException) { }   // the plain list below still tells a game by its name
        return await Read<IReadOnlyList<GameProc>>(
            () => GameModePlan.RunningGames(null, Rows().Select(p => new GameProc(p.Pid, p.Name, p.Ppid)).ToList(), null),
            why => $"the process list could not be read ({why})").ConfigureAwait(true);
    }

    // ---------------------------------------------------------------- the calls that act

    public Task<(int Pid, string? Reason)> Launch(string exe, IReadOnlyList<string> args) => Task.Run<(int, string?)>(() =>
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
            foreach (var a in args) psi.ArgumentList.Add(a);
            foreach (var k in psi.Environment.Keys.Where(NotForSpotify).ToList()) psi.Environment.Remove(k);
            using var p = Process.Start(psi);
            if (p == null) return (0, "Windows did not start it");
            return (p.Id, null);
        }
        catch (Exception e) { return (0, PlatformWords.Why(e)); }
    });

    /// Spotify is a Chromium program too: another program's switches must not reach it.
    internal static bool NotForSpotify(string key) =>
        key.StartsWith("ELECTRON_", StringComparison.OrdinalIgnoreCase) || string.Equals(key, "NODE_OPTIONS", StringComparison.OrdinalIgnoreCase);

    public Task<string?> ClosePid(int pid) => TaskKill(pid, false);
    public Task<string?> KillPid(int pid) => TaskKill(pid, true);

    static async Task<string?> TaskKill(int pid, bool force)
    {
        if (pid <= 0) return $"not a process id ({pid.ToString(CultureInfo.InvariantCulture)})";
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            psi.ArgumentList.Add("/PID"); psi.ArgumentList.Add(pid.ToString(CultureInfo.InvariantCulture)); psi.ArgumentList.Add("/T");
            if (force) psi.ArgumentList.Add("/F");
            using var p = Process.Start(psi);
            if (p == null) return "taskkill did not start";
            var said = p.StandardOutput.ReadToEndAsync();
            var err = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(8000);
            try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { p.Kill(); } catch (Exception) { }
                return "taskkill did not answer in 8 s";
            }
            await said.ConfigureAwait(false);
            var words = (await err.ConfigureAwait(false)).Trim();
            return p.ExitCode == 0 ? null : words.Length > 0 ? words : $"taskkill answered {p.ExitCode}";
        }
        catch (Exception e) { return PlatformWords.Why(e); }
    }
}
