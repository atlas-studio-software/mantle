using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TopBar;

// lib/features/topbar.js's TOP-ROW HINTS (TOP-362..371, 374): TopRowHints listens on \\.\pipe\look-sync-toprow (a --test
// run on look-sync-toprow-test-<pid>, never the live one; LOOK_SYNC_TOPROW_PIPE overrides), checks each sender's window
// with the sidecar's `winproc` and keeps hints in dark only. Native Mantle paints its bar on the islands look, not from
// hints (look-sync CONTRACT "Top-row hints (v1)", "v2 Mantle (native, 2026-11-27)"): it runs no colour layer, so a kept
// hint goes NOWHERE (no `underhint`: the sidecar would queue it for a layer that never drains it) and the log says
// "kept ... (not painted ...)", rate-limited by HintKeptLog. Only a colour layer that runs (HintsConfig.Layer) turns
// forwarding to the sidecar's `underhint` back on; then a refusal is said once per reason, and a new sidecar gets every
// kept hint again (TOP-374).
public sealed partial class TopBarFeature
{
    public const string HintsPipeEnv = "LOOK_SYNC_TOPROW_PIPE";
    /// App: is the shell dark now (the look's resolved theme)? Unset (unit tests): the hints never listen.
    /// Layer: does a colour layer that paints hints run now? Null (native today): none, so nothing is forwarded.
    public sealed record HintsConfig(Func<bool> Dark, Func<bool>? Layer = null);
    static HintsConfig? _hintsConfig;
    public static void ConfigureHints(HintsConfig c) => _hintsConfig = c;

    TopRowHints? _hints;
    readonly HashSet<string> _hintRefused = new();
    readonly HintKeptLog _hintKept = new();
    /// Tests: stands in for HintsConfig.Layer on this instance (the config is static and shared).
    internal Func<bool>? HintLayerForTest;
    public JsonObject? HintsView => _hints?.View();

    /// Is a colour layer painting hints now? Native has none (CONTRACT "v2 Mantle (native, 2026-11-27)").
    bool HintLayerRuns() { var f = HintLayerForTest ?? _hintsConfig?.Layer; try { return f != null && f(); } catch (Exception) { return false; } }

    /// The pipe this run listens on: the env override, else a --test run's own, else the live one. A --test run never
    /// takes the live pipe, even when the override names it.
    public static (string Pipe, string? Note) HintsPipe(bool test, string? over, int pid)
    {
        string? note = null;
        if (test && !string.IsNullOrEmpty(over) && string.Equals(TopRowHints.PipePath(over), TopRowHints.DefaultPipe, StringComparison.OrdinalIgnoreCase))
        { note = $"{HintsPipeEnv} names the live pipe, which a --test run never takes"; over = null; }
        return (TopRowHints.PipePath(!string.IsNullOrEmpty(over) ? over : test ? $"look-sync-toprow-test-{pid}" : null), note);
    }

    void InstallHints()
    {
        if (_hintsConfig is not { } cfg) { _ctx.Log("hints: not listening: this run gives the top bar no theme to judge hints by (unconfigured)"); return; }
        if (!_live && !_test) { _ctx.Log("hints: not listening: only a --live or a --test run listens for top-row hints"); return; }
        var (pipe, note) = HintsPipe(_test, Environment.GetEnvironmentVariable(HintsPipeEnv), Environment.ProcessId);
        if (note != null) _ctx.Log("hints: " + note);
        _hints = new TopRowHints(new TopRowHintsOptions
        {
            PipeName = pipe,
            ProcOf = WinProc,
            Dark = cfg.Dark,
            Forward = ForwardHint,
            Log = line => _ctx.Log("hints: " + line),
            // --test: every wake in words, so a test can show the listener costs nothing while nobody connects
            OnWake = what => { if (_test) _ctx.Log("hints: listener woke: " + what); },
        });
        _hints.StartAsync().ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) _ctx.Log("hints: not listening: " + (t.Exception == null ? "the start was cancelled" : PlatformWords.Kind(t.Exception)));
            else if (!t.Result.Ok && t.Result.Reason != "stopped") _ctx.Log("hints: not listening: " + t.Result.Reason);
        }, TaskScheduler.Default);
    }

    /// The window check through the sidecar. A call that failed (not started, refused, timed out, an error) or an answer
    /// with no object is "could not ask" (HintProc.CouldNotAsk: the window stays pending); only the sidecar's own answer
    /// (ok:false: no such window, its process could not be read; or a path) can fail the check.
    async Task<HintProc> WinProc(string hwnd)
    {
        PlatformReply r;
        try { r = await _ctx.Platform.CallAsync("winproc", new JsonObject { ["hwnd"] = hwnd }, TimeSpan.FromMilliseconds(2000)).ConfigureAwait(false); }
        catch (Exception e) { return HintProc.CouldNotAsk(PlatformWords.Why(e)); }
        return ProcFromReply(r);
    }

    /// The winproc reply -> the check's answer (pure; TopRowHintsTests pins the split).
    internal static HintProc ProcFromReply(PlatformReply r)
    {
        if (!r.Ok) return HintProc.CouldNotAsk(r.Error ?? "the Mantle helper gave no reason");
        var x = r.Result;
        if (x.ValueKind != JsonValueKind.Object) return HintProc.CouldNotAsk("the Mantle helper's answer had no window");
        bool ok = x.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        int pid = x.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pi) ? pi : 0;
        string? path = x.TryGetProperty("path", out var pa) && pa.ValueKind == JsonValueKind.String ? pa.GetString() : null;
        string? reason = x.TryGetProperty("reason", out var re) && re.ValueKind == JsonValueKind.String ? re.GetString() : null;
        return new HintProc(ok, pid, path, ok ? null : reason ?? "the Mantle helper gave no reason");
    }

    /// To the sidecar's colour layer: {hwnd, app, top} or {hwnd, top: null}, only while a layer runs; a refusal is said
    /// once per reason. With no layer (native today) nothing is sent: a kept hint is said in the log (HintKeptLog's rate
    /// limit), a forget says nothing.
    internal void ForwardHint(string hwnd, string app, JsonObject? top, HintMeta meta)
    {
        if (_stopped) return;
        if (!HintLayerRuns())
        {
            if (top == null) return;
            string kind = top["kind"] is JsonValue k && k.TryGetValue<string>(out var ks) ? ks : "unknown";
            if (_hintKept.Say(app, kind, Now)) _ctx.Log($"hints: kept a {kind} hint from {app} (not painted: native has no colour layer)");
            return;
        }
        var args = top != null ? new JsonObject { ["hwnd"] = hwnd, ["app"] = app, ["top"] = top.DeepClone() } : new JsonObject { ["hwnd"] = hwnd, ["top"] = null };
        _ = Task.Run(async () =>
        {
            try
            {
                var r = await _ctx.Platform.CallAsync("underhint", args, TimeSpan.FromMilliseconds(2000)).ConfigureAwait(false);
                string? why = !r.Ok ? r.Error ?? "no reason given"
                    : r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.False
                        ? (r.Result.TryGetProperty("reason", out var re) && re.ValueKind == JsonValueKind.String ? re.GetString() : null) ?? "no reason given"
                        : null;
                if (why != null) lock (_hintRefused) if (_hintRefused.Add(why)) _ctx.Log($"hints: the sidecar did not take {app} hint: {why}");
            }
            catch (Exception e) { _ctx.Log("hints: forwarding a hint failed: " + PlatformWords.Kind(e)); }
        });
    }

    /// A new sidecar: every window check that could not run runs again (its held message is applied if it passes), then
    /// every kept hint goes to the new sidecar again (TOP-374).
    void HintsSidecarReady()
    {
        if (_hints == null) return;
        int n = _hints.RecheckWaiting();
        if (n > 0) _ctx.Log($"hints: the Mantle helper is ready: {n} waiting window check(s) run again");
        _hints.ResendAll();
    }
    void StopHints() { _hints?.Stop(); _hints = null; }
}
