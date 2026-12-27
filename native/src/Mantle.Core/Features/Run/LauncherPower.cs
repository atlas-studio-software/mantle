using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Run;

/// <summary>How a power program went: its exit code (null = still running when the wait ended), what it printed, and why it never started.</summary>
public readonly record struct PowerExit(int? Code, string Output = "", string? StartError = null);

/// <summary>
/// lib/launcher-index.js power(): the one place a lock, sleep, hibernate, restart, shut down or sign out starts. A dry run
/// (every <c>--test</c> run, and MANTLE_POWER_DRYRUN=1) says what it would do and starts nothing; Restart, Shut down and Sign
/// out also need <c>confirmed: true</c>, checked here and not only on the page.
/// </summary>
public sealed class LauncherPower
{
    public const string DryEnv = "MANTLE_POWER_DRYRUN";
    public static readonly TimeSpan ExitWait = TimeSpan.FromMilliseconds(1500), SleepTimeout = TimeSpan.FromSeconds(4);

    public required bool DryRun { get; init; }
    public required Action<string> Log { get; init; }
    /// The platform's <c>session</c> verb puts the PC to sleep; null = nothing to ask.
    public IPlatform? Platform { get; init; }
    /// What powercfg last said (Shut down keeps Fast Startup only when Windows has it on).
    public Func<ValueTask<SleepStates?>> ReadSleep { get; init; } = static () => new((SleepStates?)null);
    public string System32 { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.System);
    public Func<string, bool> Exists { get; init; } = File.Exists;
    public Func<string, string?> Env { get; init; } = Environment.GetEnvironmentVariable;
    /// Starts it (exe, args). The default waits <see cref="ExitWait"/> for it to fail.
    public Func<string, IReadOnlyList<string>, ValueTask<PowerExit>> Start { get; init; } = StartExe;

    static (string Exe, string[] Args) ExeFor(string action) => action switch
    {
        "lock" => ("rundll32.exe", ["user32.dll,LockWorkStation"]),
        "hibernate" => ("shutdown.exe", ["/h"]),
        "restart" => ("shutdown.exe", ["/r", "/t", "0"]),
        "signout" => ("shutdown.exe", ["/l"]),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    public async ValueTask<LaunchResult> RunAsync(string? action, bool confirmed)
    {
        var def = PowerRows.Power.FirstOrDefault(p => p.Action == action);
        if (def == null) return new(false, "there is no power action called \"" + action + "\"");
        if (def.Confirm != null && !confirmed) return new(false, def.Name + " asks first: press Enter on it twice");
        bool dry = DryRun || Env(DryEnv) == "1";
        if (def.Action == "sleep") return await SleepAsync(def, dry).ConfigureAwait(true);

        var (file, args) = def.Action == "shutdown" ? ("shutdown.exe", PowerRows.ShutdownArgs(await ReadSleep().ConfigureAwait(true))) : ExeFor(def.Action);
        string exe = Path.Combine(System32, file), line = "\"" + exe + "\" " + string.Join(" ", args);
        if (dry)
        {
            Log("mantle: power dry run: would run: " + line);
            return new(true, "dry run: would run " + line, true);
        }
        if (!Exists(exe)) return new(false, def.Name + " did not happen: " + exe + " is missing");
        var r = await Start(exe, args).ConfigureAwait(true);
        if (r.StartError != null) return new(false, def.Name + " did not happen: " + r.StartError);
        if (r.Code is null or 0) return new(true, "");
        string said = r.Output.Trim().Split('\n')[0].Trim();
        return new(false, def.Name + " did not happen: " + file + " exited " + r.Code + (said.Length > 0 ? " — " + said : ""));
    }

    async ValueTask<LaunchResult> SleepAsync(PowerRows.Def def, bool dry)
    {
        if (Platform is not { } p || !p.Status.Ready) return new(false, def.Name + " is unavailable right now: the Mantle helper is not connected");
        var r = await p.CallAsync("session", new JsonObject { ["action"] = "sleep", ["dryRun"] = dry }, SleepTimeout).ConfigureAwait(true);
        if (!r.Ok)
        {
            string why = r.Error ?? "";
            if (why.Contains("unknown command", StringComparison.OrdinalIgnoreCase)) return new(false, def.Name + " needs a newer Mantle helper: restart Mantle to update it");
            return new(false, def.Name + " did not happen: " + (why.Length > 0 ? why : "Windows said no and gave no reason"));
        }
        var res = r.Result;
        if (res.ValueKind != JsonValueKind.Object || !res.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            return new(false, def.Name + " did not happen: " + (Text(res, "reason") is { Length: > 0 } no ? no : "Windows said no and gave no reason"));
        if (!dry) return new(true, "");
        string after = res.TryGetProperty("afterMs", out var ms) && ms.ValueKind == JsonValueKind.Number ? ms.GetRawText() : "0";
        string line = "would call " + (Text(res, "wouldCall") is { Length: > 0 } call ? call : "?") + " in the sidecar after " + after + " ms (" +
            (Text(res, "mode") is { Length: > 0 } mode ? mode : "unknown sleep mode") + ")";
        Log("mantle: power dry run: " + line);
        return new(true, "dry run: " + line, true);
    }

    static string? Text(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// runPowerExe(): shutdown.exe exits within about 100 ms with a code and a sentence when it refuses; one still running
    /// when the wait ends (/h returns only after the PC wakes) has not failed.
    /// </summary>
    internal static async ValueTask<PowerExit> StartExe(string exe, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var said = new StringBuilder();
        void Take(object _, DataReceivedEventArgs e) { if (e.Data != null) lock (said) said.Append(e.Data).Append('\n'); }
        Process? p = null;
        try
        {
            p = Process.Start(psi);
            if (p == null) return new(null, "", "Windows did not start it");
            p.OutputDataReceived += Take; p.ErrorDataReceived += Take;
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            using var wait = new CancellationTokenSource(ExitWait);
            try { await p.WaitForExitAsync(wait.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return new(null); }
            lock (said) return new(p.ExitCode, said.ToString());
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException) { return new(null, "", PlatformWords.Why(e)); }
        finally { p?.Dispose(); }
    }
}
