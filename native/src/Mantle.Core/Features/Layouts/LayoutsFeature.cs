using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Features.OnTop;
using Mantle.Core.Features.Run;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Layouts;

/// <summary>
/// Saved window layouts (lib/features/layouts.js): the top bar's Mantle menu saves how the open windows are arranged
/// under a name and puts it back, the launcher lists each one, and a pop-up says what happened, with an Undo.
/// The rules are <see cref="LayoutsCore"/>, the steps <see cref="LayoutsRun"/>, the Windows half sidecar/Layouts.cs.
/// Stored in features\layouts.json in Electron's shape: exe paths, app ids, rects, and title words as short hashes,
/// never a title. The log keeps counts and reasons, never an app name, a title or a path.
/// A --test run saves only the test's own windows, and a restore of any other window is a dry run.
/// </summary>
[Feature("layouts", "Window layouts (Mantle menu > Layouts)", true, Rest = true)]
public sealed class LayoutsFeature : IFeature
{
    public const string StateEvent = "layouts.state", ToastEvent = "layouts.toast";
    public const int UndoForMs = 10 * 60 * 1000;
    const string Healthy = "Mantle menu > Layouts saves and puts back how your windows are arranged";
    const string OffWords = "window layouts are switched off in the tray";
    const string HelperDown = "Mantle’s window helper isn’t running right now (it restarts by itself): try again in a moment";
    const string StoppedWords = "window layouts stopped (a game started, or Mantle is closing)";
    const string Unknown = "there is no layout with that name (it may have been renamed or deleted)";
    static readonly TimeSpan ReadFor = TimeSpan.FromSeconds(6);

    /// <summary>What the feature is given (tests: a manual clock, made-up programs).</summary>
    /// <param name="Launcher">the launcher's layout rows; none = no rows</param>
    /// <param name="KeepCopy">copies layouts.json aside before a save drops part of it: its name, or why not</param>
    public sealed record Host(HostClock? Clock = null, LauncherLayouts? Launcher = null, Func<string, bool>? Exists = null,
        Func<string, IReadOnlyList<string>, ValueTask<(bool Ok, string? Reason)>>? Start = null, QuartzExe? Quartz = null,
        Func<(string? Kept, string? Error)>? KeepCopy = null);

    static Host? _configured;
    public static void Configure(Host h) => _configured = h;
    readonly Host? _given;
    public LayoutsFeature() { }
    public LayoutsFeature(Host h) => _given = h;

    sealed record UndoOf(string Name, IReadOnlyList<LayoutUndoItem> Items, long At);

    IFeatureContext _ctx = null!;
    Host _h = null!;
    HostClock _clock = null!;
    IReadOnlyList<SavedLayout> _list = [];
    string? _busy, _problem;
    bool _uncopied, _stopped;
    UndoOf? _undo;
    JsonObject? _last;

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host();
        _clock = _h.Clock ?? new HostClock();
        ReadStored();
        ctx.Health(_problem == null, _problem == null ? Healthy : "window layouts work, but " + _problem);
        ctx.Replay(StateEvent, () => El(State()));
        ctx.Command("list", _ => Answer(Merge(new JsonObject { ["ok"] = true }, State())));
        ctx.Command("state", _ => Answer(Merge(new JsonObject { ["ok"] = true, ["last"] = _last?.DeepClone() }, State())));
        ctx.Command("last", _ => Answer(_last == null ? new JsonObject { ["ok"] = true, ["none"] = true } : (JsonObject)_last.DeepClone()));
        ctx.Command("save", async c => Reply(await SaveAsync(LayoutJson.Text(c.Args, "name"), LayoutJson.Is(c.Args, "replace")).ConfigureAwait(true)));
        ctx.Command("restore", async c => Reply(await RestoreAsync(LayoutJson.Text(c.Args, "name"), LayoutJson.Is(c.Args, "dryRun"),
            LayoutJson.Is(c.Args, "wait"), LayoutJson.Text(c.Args, "via")).ConfigureAwait(true)));
        ctx.Command("undo", async _ => Reply(await UndoAsync().ConfigureAwait(true)));
        ctx.Command("rename", async c => Reply(await RenameAsync(LayoutJson.Text(c.Args, "from"), LayoutJson.Text(c.Args, "to")).ConfigureAwait(true)));
        ctx.Command("delete", async c => Reply(await DeleteAsync(LayoutJson.Text(c.Args, "name")).ConfigureAwait(true)));
        ctx.OnEnabled(_ => Publish());
        Publish();
        return ValueTask.CompletedTask;
    }

    public ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        _undo = null;
        _h.Launcher?.Clear(stop.Rest ? $"window layouts are resting while {stop.Reason}" : $"window layouts stopped ({stop.Reason})");
        return ValueTask.CompletedTask;
    }

    // ---- the saved file: checked, never trusted ----

    void ReadStored()
    {
        IStore s = _ctx.Settings;
        (List<SavedLayout> list, int layouts, int entries) = LayoutsCore.Sanitize(s.TryGet("layouts", out JsonElement raw) ? raw : null);
        _list = list;
        if (s.State is not (ReadState.Ok or ReadState.Missing)) {
            // the store has already put the file aside, or refuses to save over it
            _problem = s.Reason is { Length: > 0 } why ? why : "layouts.json could not be read";
        } else if (layouts + entries > 0) {
            string what = string.Join(" and ", new[] { Count(layouts, "saved layout"), Count(entries, "saved window") }.Where(x => x.Length > 0));
            _uncopied = true;
            _problem = $"layouts.json: {what} in it could not be read and {(layouts + entries == 1 ? "is" : "are")} left out{Copy()}";
        }
        if (_problem != null) _ctx.Log("the saved layouts: " + _problem);   // counts and reasons, never a name
    }

    static string Count(int n, string what) => n == 0 ? "" : $"{n} {what}{(n == 1 ? "" : "s")}";

    /// What is dropped is kept beside the file before anything is saved over it.
    string Copy()
    {
        (string? kept, string? error) = _h.KeepCopy != null ? _h.KeepCopy() : _ctx.Settings is JsonStore js ? js.KeepCopy() : (null, null);
        if (error != null) return $"; it could not be copied aside{(error == JsonStore.NotCopied ? "" : $" ({error})")}, so nothing is saved over it until it can be";
        _uncopied = false;
        return kept == null ? "" : $"; a copy is kept as {kept}";
    }

    /// Null = saved, else why not (the list is then unchanged).
    async ValueTask<string?> PersistAsync(IReadOnlyList<SavedLayout> next)
    {
        if (_uncopied) {
            string said = Copy();
            if (_uncopied) return "layouts.json holds something Mantle could not read" + said;
        }
        StoreWrite w = await _ctx.Settings.SetAsync("layouts", new JsonArray(next.Select(l => (JsonNode)l.ToJson()).ToArray())).ConfigureAwait(true);
        if (!w.Ok) return string.IsNullOrEmpty(w.Reason) ? "the file could not be written" : w.Reason;
        _list = next;
        if (_problem != null) { _problem = null; _ctx.Health(true, Healthy); }   // the file is whole again; the copy stays
        Publish();
        return null;
    }

    // ---- state ----

    UndoOf? CanUndo()
    {
        if (_undo != null && _clock.NowMs - _undo.At > UndoForMs) _undo = null;
        return _undo;
    }

    JsonObject State() => new() {
        ["layouts"] = new JsonArray(_list.Select(l => (JsonNode)LayoutsCore.Brief(l).ToJson()).ToArray()),
        ["enabled"] = _ctx.Enabled, ["test"] = _ctx.Flags.Test, ["busy"] = _busy, ["problem"] = _problem,
        ["canUndo"] = CanUndo() is { } u ? new JsonObject { ["name"] = u.Name, ["count"] = u.Items.Count } : null,
    };

    void Publish()
    {
        if (_stopped) return;
        _ctx.Broadcast(StateEvent, El(State()));
        if (!_ctx.Enabled) { _h.Launcher?.Clear(OffWords); return; }
        _h.Launcher?.Set(_list.Select(LayoutsCore.Brief).Select(b => new LayoutRow(b.Name, b.Count, b.Apps)), async (name, dryRun, via) => {
            JsonObject r = await RestoreAsync(name, dryRun, false, via).ConfigureAwait(true);
            return new LaunchResult(IsOk(r), r["reason"]?.GetValue<string>() ?? "");
        });
    }

    void Toast(string text, IReadOnlyList<string>? lines = null, string tone = "", bool undo = false)
    {
        if (!_stopped) _ctx.Broadcast(ToastEvent, El(LayoutsToast.Payload(text, lines, tone, undo)));
    }

    string? Guard(bool helper) => _stopped ? StoppedWords : !_ctx.Enabled ? OffWords : helper && !_ctx.Platform.Status.Ready ? HelperDown : null;

    ValueTask<PlatformReply> Send(string verb, JsonObject args, TimeSpan timeout) =>
        _stopped ? ValueTask.FromResult(PlatformReply.Fail(PlatformOutcome.Failed, StoppedWords)) : _ctx.Platform.CallAsync(verb, args, timeout);

    // ---- save ----

    async ValueTask<JsonObject> SaveAsync(string? asked, bool replace)
    {
        if (Guard(true) is { } g) return No(g);
        (string? name, string? bad) = LayoutsCore.CleanName(asked);
        if (name == null) return No(bad!);
        if (Refuse() is { } no) return No(no);
        PlatformReply r = await Send("layouts.windows", new JsonObject(), ReadFor).ConfigureAwait(true);
        if (!r.Ok) return No($"could not read the open windows ({OnTopCore.Plain(string.IsNullOrEmpty(r.Error) ? LayoutsRun.NoAnswer : r.Error)})");
        (IReadOnlyList<LayoutEntry> entries, LayoutLeft gone) = LayoutsCore.Snapshot(LayoutScreen.Read(r.Result), _ctx.Flags.Test, _h.Quartz);
        IReadOnlyList<string> left = LayoutsCore.LeftWords(gone);
        if (entries.Count == 0) {
            string reason = "there are no windows on screen to save" + (left.Count > 0 ? $" ({string.Join("; ", left)})" : "");
            Toast($"{name}: not saved", [reason], "warn");
            return No(reason);
        }
        // the list may have changed while Windows answered
        if (Guard(false) is { } late) return No(late);
        if (Refuse() is { } lateNo) return No(lateNo);
        SavedLayout? old = LayoutsCore.Find(_list, name);
        var layout = new SavedLayout(old?.Name ?? name, Stamp(), entries);
        if (await PersistAsync(old == null ? [.. _list, layout] : _list.Select(l => ReferenceEquals(l, old) ? layout : l).ToList()).ConfigureAwait(true) is { } why)
            return No($"could not save it ({why})");
        LayoutBrief b = LayoutsCore.Brief(layout);
        string text = $"{(old != null ? "Replaced" : "Saved")} {layout.Name}: {b.Count} window{(b.Count == 1 ? "" : "s")}{(b.Apps.Count > 0 ? $" ({string.Join(", ", b.Apps)})" : "")}";
        IReadOnlyList<string> said = LayoutsCore.Unnamed(left, entries.Select(e => (string?)e.App).Concat(gone.Elevated));
        _ctx.Log($"{(old != null ? "replaced" : "saved")} a layout of {b.Count} windows ({b.Apps.Count} app{(b.Apps.Count == 1 ? "" : "s")}){Tail(said)}");
        Toast(text, left);
        return new JsonObject { ["ok"] = true, ["name"] = layout.Name, ["count"] = b.Count, ["text"] = text, ["lines"] = Strings(left), ["replaced"] = old != null };

        string? Refuse()
        {
            bool there = LayoutsCore.Find(_list, name) != null;
            if (there && !replace) return "there is already a layout with that name: pick it under Save layout > Replace to overwrite it";
            return !there && _list.Count >= LayoutsCore.MaxLayouts ? $"Mantle keeps {LayoutsCore.MaxLayouts} layouts: delete one first" : null;
        }
    }

    // ---- restore and undo ----

    LayoutsRunDeps Deps(bool dryRun) => new(Send, _clock, _h.Exists ?? File.Exists, _h.Start ?? StartProgram) {
        Log = _ctx.Log, IsFixture = IsFixture, Stopped = () => _stopped, Test = _ctx.Flags.Test, DryRun = dryRun, Quartz = _h.Quartz,
    };

    async ValueTask<JsonObject> RestoreAsync(string? name, bool dryRun, bool wait, string? via)
    {
        if (Guard(true) is { } g) return No(g);
        if (LayoutsCore.Find(_list, name) is not { } l) return No(Unknown);
        if (_busy != null) return No("another layout is being put back right now");
        _busy = l.Name;
        Publish();
        Task<JsonObject> run = PutBackAsync(l, dryRun, string.IsNullOrEmpty(via) ? "the menu" : via);
        // the menu and the launcher close at once; the pop-up tells the outcome (starting an app can take 10 s)
        if (!wait && !dryRun) return new JsonObject { ["ok"] = true, ["started"] = true, ["name"] = l.Name };
        JsonObject res = await run.ConfigureAwait(true);
        if (dryRun && IsOk(res)) res["reason"] = "dry run: " + res["text"]!.GetValue<string>();
        return res;
    }

    async Task<JsonObject> PutBackAsync(SavedLayout l, bool dryRun, string via)
    {
        LayoutRestored res;
        try { res = await LayoutsRun.RestoreAsync(l, Deps(dryRun)).ConfigureAwait(true); }
        catch (Exception e) { res = new LayoutRestored(false, $"it stopped with an error ({PlatformWords.Why(e)})"); }
        _busy = null;
        // a restore that moved nothing keeps the last undo
        if (!_stopped && res is { Ok: true, Undo.Count: > 0 }) _undo = new UndoOf(l.Name, res.Undo, _clock.NowMs);
        Publish();
        if (!res.Ok) {
            string title = $"{l.Name}: not put back";
            _ctx.Log("a layout was not put back: " + res.Reason);
            Toast(title, [res.Reason], "warn");
            _last = new JsonObject { ["at"] = Stamp(), ["ok"] = false, ["text"] = title, ["lines"] = Strings([res.Reason]) };
            return No(res.Reason);
        }
        LayoutCounts n = res.Counts!;
        IReadOnlyList<string> lines = res.Lines!;
        _ctx.Log($"put a layout back{(res.DryRun ? " (dry run)" : "")}: {n.ToJson().ToJsonString()}{Tail(LayoutsCore.Unnamed(lines, l.Entries.Select(e => (string?)e.App)))}");
        Toast(res.Text, lines, n.NotFound + n.Refused + n.Failed > 0 ? "warn" : "", res.Undo!.Count > 0);
        _last = new JsonObject { ["at"] = Stamp(), ["ok"] = true, ["text"] = res.Text, ["lines"] = Strings(lines), ["counts"] = n.ToJson(), ["dryRun"] = res.DryRun, ["via"] = via };
        return new JsonObject { ["ok"] = true, ["name"] = l.Name, ["dryRun"] = res.DryRun, ["text"] = res.Text, ["lines"] = Strings(lines), ["counts"] = n.ToJson() };
    }

    async ValueTask<JsonObject> UndoAsync()
    {
        if (Guard(true) is { } g) return No(g);
        if (CanUndo() is not { } u) return No("there is nothing to undo (Undo takes back the last layout put back, for 10 minutes)");
        if (_busy != null) return No("a layout is being put back right now: try again when it is done");
        _undo = null;
        _busy = u.Name;
        Publish();
        LayoutUndone res;
        try { res = await LayoutsRun.UndoAsync(u.Name, u.Items, Deps(false)).ConfigureAwait(true); }
        catch (Exception e) { res = new LayoutUndone(false, $"it stopped with an error ({PlatformWords.Why(e)})"); }
        _busy = null;
        if (!res.Ok && !_stopped) _undo = u;   // no window was touched: it can be tried again
        Publish();
        if (!res.Ok) {
            _ctx.Log("a layout restore was not undone: " + res.Reason);
            Toast($"{u.Name}: not undone", [res.Reason], "warn", !_stopped);
            JsonObject no = No(res.Reason);
            no["told"] = true;   // the pop-up already says it
            return no;
        }
        IReadOnlyList<string> lines = res.Lines!;
        _ctx.Log($"undid a layout restore: {res.Back} of {u.Items.Count} window(s) back{Tail(LayoutsCore.Unnamed(lines, u.Items.Select(i => (string?)i.App)))}");
        Toast(res.Text, lines, lines.Count > 0 ? "warn" : "");
        _last = new JsonObject { ["at"] = Stamp(), ["ok"] = true, ["text"] = res.Text, ["lines"] = Strings(lines), ["undo"] = true };
        return new JsonObject { ["ok"] = true, ["name"] = u.Name, ["back"] = res.Back, ["text"] = res.Text, ["lines"] = Strings(lines) };
    }

    // ---- rename and delete ----

    async ValueTask<JsonObject> RenameAsync(string? from, string? to)
    {
        if (Guard(false) is { } g) return No(g);
        if (LayoutsCore.Find(_list, from) is not { } l) return No(Unknown);
        (string? name, string? bad) = LayoutsCore.CleanName(to);
        if (name == null) return No(bad!);
        if (LayoutsCore.Find(_list, name) is { } clash && !ReferenceEquals(clash, l)) return No("there is already a layout with that name");
        if (await PersistAsync(_list.Select(x => ReferenceEquals(x, l) ? l with { Name = name } : x).ToList()).ConfigureAwait(true) is { } why)
            return No($"could not rename it ({why})");
        Toast($"Renamed {l.Name} to {name}");
        return new JsonObject { ["ok"] = true, ["name"] = name };
    }

    async ValueTask<JsonObject> DeleteAsync(string? name)
    {
        if (Guard(false) is { } g) return No(g);
        if (LayoutsCore.Find(_list, name) is not { } l) return No(Unknown);
        if (_busy == l.Name) return No("that layout is being put back right now");
        if (await PersistAsync(_list.Where(x => !ReferenceEquals(x, l)).ToList()).ConfigureAwait(true) is { } why) return No($"could not delete it ({why})");
        Toast($"Deleted the layout {l.Name}");
        return new JsonObject { ["ok"] = true };
    }

    // ---- starting a program ----

    static readonly string FixtureDir = Path.Combine(Path.GetTempPath(), "mantle-layouts") + Path.DirectorySeparatorChar;

    /// The one program a --test run may start: the test's own fixture.
    bool IsFixture(string exe) => _ctx.Flags.Test && exe.StartsWith(FixtureDir, StringComparison.OrdinalIgnoreCase)
        && exe.EndsWith("mantle-layouts-fixture.exe", StringComparison.OrdinalIgnoreCase);

    static async ValueTask<(bool Ok, string? Reason)> StartProgram(string exe, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" };
        foreach (string a in args) psi.ArgumentList.Add(a);
        // off the host thread: a virus scan of the exe can hold the call up
        return await Task.Run(() => {
            try { using var p = Process.Start(psi); return (true, (string?)null); }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { return (false, StartWhy(e)); }
        }).ConfigureAwait(true);
    }

    /// Why a program did not start, in plain words (never an error number).
    internal static string StartWhy(Exception e) => (e as Win32Exception)?.NativeErrorCode switch {
        2 or 3 => "the program is not there",
        5 => "Windows did not allow it",
        32 or 33 => "the program is busy (being updated?)",
        740 => "it only runs as administrator: open it yourself",
        _ => "Windows could not start it",
    };

    // ---- answers ----

    string Stamp() => _clock.Time.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
    static string Tail(IReadOnlyList<string> lines) => lines.Count > 0 ? "; " + string.Join("; ", lines) : "";
    static JsonArray Strings(IEnumerable<string> l) => new(l.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
    static bool IsOk(JsonObject o) => o["ok"]?.GetValue<bool>() == true;
    static JsonObject No(string reason) => new() { ["ok"] = false, ["reason"] = reason };
    static CommandResult Reply(JsonObject o) => CommandResult.Success(El(o));
    static ValueTask<CommandResult> Answer(JsonObject o) => ValueTask.FromResult(Reply(o));
    static JsonObject Merge(JsonObject a, JsonObject b)
    {
        foreach (var (k, v) in b.ToList()) { b.Remove(k); a[k] = v; }
        return a;
    }
    static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();
}
