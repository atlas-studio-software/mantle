using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Launcher;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Platform;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// What Enter or a click does to a row (launcher.js activate*): one launch per decision, ask-first power rows, and every
/// answer that is not a plain success said under its row. A dry run (--test) says so and, for all but an app, stays up.
/// </summary>
internal sealed partial class LauncherSurface
{
    /// --test only: a JSON file {"command": {"ok": bool, "error": "", "delay": ms, "result": {}}} whose answers stand in for
    /// the host's, read again at each call, so a test can put any answer (a failure, a slow one) on the real surface.
    public const string AnswersEnv = "MANTLE_TEST_LAUNCHER_ANSWERS";
    string? _answers;

    readonly record struct Reply(bool Ok, JsonElement Result, string? Error, bool RequestFailed);

    async Task<Reply> Call(string name, JsonObject? args = null)
    {
        try
        {
            if (_answers != null && Faked(name) is { } f)
            {
                _ctx.Log.Line("asked " + name + " " + (args?.ToJsonString() ?? "{}"));
                if (f.TryGetProperty("delay", out var d)) await Task.Delay(d.GetInt32());
                bool ok = !f.TryGetProperty("ok", out var o) || o.GetBoolean();
                return new(ok, f.TryGetProperty("result", out var r) ? r : default, Str(f, "error"), Bool(f, "thrown"));
            }
            var a = await _ctx.CallAsync(name, args);
            return new(a.Ok, a.Result, a.Error, false);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return new(false, default, PlatformWords.Why(e), true); }
    }

    JsonElement? Faked(string name)
    {
        try { return JsonDocument.Parse(File.ReadAllText(_answers!)).RootElement.TryGetProperty(name, out var v) ? v : null; }
        catch (Exception e) when (e is IOException or JsonException) { _ctx.Log.Line("the test's answers could not be read: " + PlatformWords.Kind(e)); return null; }
    }

    static bool Bool(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
    static string? Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    readonly FireOnce _fire = new();
    readonly ArmState _arm = new();

    /// A row in a log line: its name only in --test with made-up rows; never a file's, and never in a live run.
    string Say(LauncherItem it) => _ctx.Test && (it.Kind != "file" || _answers != null) ? "\"" + it.Name + "\"" : "a " + it.Kind + " row";

    void Activate(bool reveal = false)
    {
        if (QuickActivate() || RunActivate(admin: false)) return;
        _hideTimer?.Stop(); _hideTimer = null;
        if (_view.Flat.Count <= _sel) return;
        var it = _view.Flat[_sel].Item;
        switch (it.Kind)
        {
            case "power": Power(it); break;
            case "file": Fire(it, reveal ? "reveal" : "open", "search.openFile", new JsonObject { ["path"] = it.Path, ["reveal"] = reveal }); break;
            case "web": Fire(it, "web", "search.web", new JsonObject { ["q"] = _q.Text.Trim() }); break;
            case "calc":
                if (_calcBad) SetNote(it.Id, "there is no answer to copy: " + it.Name, false);
                else Fire(it, "copy", "search.copy", new JsonObject { ["expr"] = it.Path });
                break;
            default: Fire(it, "launch", "apps.launch", new JsonObject { ["id"] = it.Id }); break;
        }
    }

    /// LAU-097..100: Shut down, Restart and Sign out ask first; the second Enter, 250 ms to 5 s later, is the answer.
    void Power(LauncherItem it)
    {
        bool confirmed = false;
        if (it.Confirm != null)
        {
            switch (_arm.Enter(it.Id, NowMs))
            {
                case ArmState.Press.TooSoon: return;
                case ArmState.Press.Armed:
                    _note = null;
                    if (_ctx.Test) _ctx.Log.Line("armed: " + it.Name);
                    _armTimer?.Stop();
                    _armTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, (int)ArmState.ArmMs, () =>
                    {
                        _armTimer = null;
                        if (!_arm.Expire(NowMs) && !_arm.Disarm()) return;
                        _ctx.Log.Line("the ask ran out");
                        Render();
                    });
                    Render();
                    return;
            }
            confirmed = true;
            _armTimer?.Stop(); _armTimer = null;
            Render();
        }
        Fire(it, "power", "launcher.power", new JsonObject { ["id"] = it.Id, ["action"] = it.Path, ["confirmed"] = confirmed });
    }

    /// Takes the ask back (another key, another row, a new query, a close). True when there was one.
    bool Disarm()
    {
        if (!_arm.Disarm()) return false;
        _armTimer?.Stop(); _armTimer = null;
        return true;
    }

    async void Fire(LauncherItem it, string action, string cmd, JsonObject args)
    {
        if (!_fire.Take(it.Id, action, NowMs)) { if (_ctx.Test) _ctx.Log.Line("Enter on " + Say(it) + ": held back, it is already going"); return; }
        long open = _openTs;
        var r = await Call(cmd, args);
        _fire.Done(it.Id, action);
        bool said = r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("ok", out _);
        bool ok = r.Ok && (!said || Bool(r.Result, "ok"));
        bool dry = ok && Bool(r.Result, "dryRun");
        string? why = r.Ok ? Str(r.Result, "reason") : r.Error;
        if (string.IsNullOrWhiteSpace(why)) why = null;
        _ctx.Log.Line($"Enter on {Say(it)}: {(ok ? "ok" : "FAILED")}{(_ctx.Test && why != null && (it.Kind != "file" || _answers != null) ? " (" + why + ")" : "")}");
        if (ok) _memory.Acted();
        if (!_shown || open != _openTs || Special) return;        // closed, or another open, since: nowhere to say it
        if (!ok) { SetNote(it.Id, LauncherWords.Failed(it.Kind, it.Name, why, r.RequestFailed), false); return; }
        int leave = 0;
        if (it.Kind == "calc" && !dry) { why = "Copied " + (Str(r.Result, "copied") ?? it.Name); leave = 700; }
        else if (why != null || dry)
        {
            why ??= "a dry run: nothing was opened";
            // a rehearsal stays up to be read; an app's goes on to close, as the real launch does
            leave = it.Kind == "power" || (dry && !IsApp(it)) ? -1 : 1400;
        }
        if (why != null) SetNote(it.Id, why, true);
        if (leave < 0) return;
        if (leave == 0) { Hide("launched"); return; }
        _hideTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, leave, () => { _hideTimer = null; if (open == _openTs) Hide("launched"); });
    }

    static bool IsApp(LauncherItem it) => it.Kind is not ("power" or "file" or "web" or "calc");
}
