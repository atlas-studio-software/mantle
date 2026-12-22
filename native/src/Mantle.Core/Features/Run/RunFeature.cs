using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Run;

/// <summary>
/// [Feature("run")] (lib/features/run.js): Win+R opens the launcher in Run mode, in place of Windows' Run box.
/// <c>run.history</c>, <c>run.complete {typed}</c>, <c>run.exec {line, admin}</c>. <see cref="RunLine"/> plans a line: a
/// folder goes to Mantle Files (File Explorer while that is missing), an address to the browser, a Settings page to Mantle
/// Settings where it has it, anything else to <see cref="RunExec"/>. A line is remembered once it ran.
///
/// Private: what is typed here and its history never reach the log, only what kind of thing it was and how it ended.
/// Win+R is only taken from Windows while this is healthy: with a helper from before Run, or no launcher, Windows' box opens.
/// </summary>
[Feature("run", "Run (Win+R)", true, Chords = new[] { Chord }, Rest = true)]
public sealed partial class RunFeature : IFeature
{
    public const string Chord = "Win+R", Mode = "run", HistoryKey = "history";
    public const string Ready = "Win+R opens the launcher in Run mode";
    public const string FolderAdmin = "A folder opens the same way as administrator or not.";
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4), StatTimeout = TimeSpan.FromMilliseconds(1500), ListTimeout = TimeSpan.FromMilliseconds(800);

    /// <summary>Set by the launcher surface: open in this mode, given why. Null = it is opening, else why it cannot. Host thread.</summary>
    public static Func<string, string, string?>? OpenLauncher { get; set; }

    public LaunchSeams Seams { get; init; } = LaunchSeams.Real;
    public TimeProvider Time { get; init; } = TimeProvider.System;
    /// <summary>The variables a line may name, asked for each line.</summary>
    public Func<IReadOnlyDictionary<string, string>> Env { get; init; } = Variables;
    public Func<IReadOnlyDictionary<string, string>> Known { get; init; } = KnownFolders;
    /// <summary>true = a folder, false = a file, null = nothing there. Off the host thread: a sleeping network share is slow.</summary>
    public Func<string, bool?> Stat { get; init; } = OnDisk;
    /// <summary>What a folder holds; throws when it cannot be read. Off the host thread.</summary>
    public Func<string, IReadOnlyList<RunEntry>> List { get; init; } = Entries;
    public Action<int> Grant { get; init; } = static pid => AllowSetForegroundWindow(pid);

    IFeatureContext _ctx = null!;
    RunExec _exec = null!;
    IDisposable? _onReady;
    IReadOnlyList<string> _own = [], _windows = [];
    bool Dry => _ctx.Flags.Test;

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _own = RunLine.Merge(ctx.Settings.TryGet(HistoryKey, out var saved) ? Strings(saved) : [], []);
        _exec = new RunExec(ctx.Platform, Dry, Grant, Time, ctx.Stopping);

        ctx.Command("history", _ => new(Answer(new JsonObject { ["items"] = Array(RunLine.Merge(_own, _windows)) })));
        ctx.Command("complete", async c =>
        {
            string typed = Str(c.Args, "typed") ?? "";
            var items = new JsonArray();
            foreach (var p in await RunLine.CompletePathAsync(typed, Env(), dir => Task.Run(() => List(dir)).WaitAsync(ListTimeout, Time)).ConfigureAwait(true))
                items.Add((JsonNode)new JsonObject { ["text"] = p.Text, ["dir"] = p.Dir });
            return Answer(new JsonObject { ["typed"] = typed, ["items"] = items });
        });
        ctx.Command("exec", async c => Answer(await ExecAsync(Str(c.Args, "line") ?? "", True(c.Args, "admin")).ConfigureAwait(true)));

        ctx.OnChord(Chord, _ =>
        {
            string? no;
            try { no = OpenLauncher is { } open ? open(Mode, Chord) : "there is no launcher to open"; }
            catch (Exception e) { no = "it threw (" + e.GetType().Name + ")"; }
            if (no != null) ctx.Health(false, "Win+R cannot open the launcher: " + no);
        });
        ctx.Health(true, Ready);
        _onReady = ctx.Platform.OnReady(() => _ = ProbeAsync());
        return ValueTask.CompletedTask;
    }

    public ValueTask StopAsync(FeatureStop stop) { _onReady?.Dispose(); _exec?.Dispose(); return ValueTask.CompletedTask; }

    /// On every start of the helper: an exe that does not know run.exec hands Win+R back to Windows, with the reason.
    async Task ProbeAsync()
    {
        var r = await _ctx.Platform.CallAsync("run.resolve", new JsonObject { ["file"] = "cmd.exe" }, ProbeTimeout).ConfigureAwait(true);
        if (_ctx.Stopping.IsCancellationRequested) return;
        if (r.Ok) _ctx.Health(true, Ready);
        else if (RunExec.IsOld(r.Error)) { _ctx.Health(false, RunExec.HelperOld); return; }
        else _ctx.Log("run.resolve probe failed (" + r.Outcome + ")");   // passing trouble: Win+R stays
        if (Dry) return;                                                 // a --test run never reads the user's own Run history
        r = await _ctx.Platform.CallAsync("run.mru", new JsonObject(), ProbeTimeout).ConfigureAwait(true);
        if (r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("items", out var items)) _windows = Strings(items);
        else if (!_ctx.Stopping.IsCancellationRequested) _ctx.Log("Windows' Run history could not be read (" + r.Outcome + ")");
    }

    async Task<JsonObject> ExecAsync(string line, bool admin)
    {
        var plan = await RunLine.PlanAsync(line, new RunLine.Deps(Env(), Profile(), StatAsync, Known())).ConfigureAwait(true);
        RunOutcome r;
        switch (plan.Kind)
        {
            case RunLineKind.Empty: return Said(new RunOutcome(false, RunLine.Nothing));
            case RunLineKind.Bad: return Said(new RunOutcome(false, plan.Reason));
            case RunLineKind.Folder:
                r = Open("setting", "Mantle Files", "mantle:files:" + plan.Target, "files");
                if (r.Ok && admin && string.IsNullOrEmpty(r.Reason)) r = r with { Reason = FolderAdmin };
                break;
            case RunLineKind.Url: r = Open("url", plan.Target, plan.Target); break;
            case RunLineKind.Settings: r = Open("setting", plan.Target, plan.Target); break;
            default: r = await _exec.ExecAsync(plan.Target, plan.Params, admin).ConfigureAwait(true); break;
        }
        string how = plan.Kind.ToString().ToLowerInvariant();
        if (r.Ok)
        {
            _own = RunLine.Remember(_own, line);
            var w = await _ctx.Settings.SetAsync(HistoryKey, Array(_own)).ConfigureAwait(true);
            if (!w.Ok) _ctx.Log("history could not be saved");
        }
        _ctx.Log((admin ? "admin " : "") + how + ": " + (r.Ok ? r.DryRun ? "dry run" : "started" : "refused"));   // never the line itself
        var o = Said(r);
        o["how"] = how;
        return o;
    }

    RunOutcome Open(string kind, string name, string path, string? mantleApp = null)
    {
        try
        {
            var r = LauncherLaunch.Launch(new LauncherItem { Id = "run", Kind = kind, Name = name, Subtitle = "", Path = path, MantleApp = mantleApp }, Dry, Seams);
            return new RunOutcome(r.Ok, r.Reason, r.DryRun, r.Pid);
        }
        catch (Exception e) { return new RunOutcome(false, "It didn't open (" + e.GetType().Name + ")."); }
    }

    async Task<bool?> StatAsync(string path)
    {
        try { return await Task.Run(() => Stat(path)).WaitAsync(StatTimeout, Time).ConfigureAwait(true); }
        catch (TimeoutException) { return null; }
    }

    string? Profile() => Env().TryGetValue("USERPROFILE", out var p) ? p : null;

    static JsonObject Said(RunOutcome r)
    {
        var o = new JsonObject { ["ok"] = r.Ok };
        if (!string.IsNullOrEmpty(r.Reason)) o["reason"] = r.Reason;
        if (r.DryRun) o["dryRun"] = true;
        if (r.Pid is { } pid) o["pid"] = pid;
        if (r.Code is { } code) o["code"] = code;
        return o;
    }

    static JsonArray Array(IEnumerable<string> items) => new(items.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
    static string[] Strings(JsonElement a) => a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : [];
    static string? Str(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool True(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    static CommandResult Answer(JsonObject o) => CommandResult.Success(JsonDocument.Parse(o.ToJsonString()).RootElement.Clone());

    // ---------------------------------------------------------------- the machine

    static IReadOnlyDictionary<string, string> Variables()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables()) d[(string)e.Key] = (string?)e.Value ?? "";
        return d;
    }

    static bool? OnDisk(string path) => Directory.Exists(path) ? true : File.Exists(path) ? false : null;

    static IReadOnlyList<RunEntry> Entries(string dir) =>
        new DirectoryInfo(dir).EnumerateFileSystemInfos().Select(e => new RunEntry(e.Name, (e.Attributes & FileAttributes.Directory) != 0)).ToArray();

    static IReadOnlyDictionary<string, string> KnownFolders()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string? path) { if (!string.IsNullOrEmpty(path)) d[name] = path; }
        Add("downloads", Downloads());
        Add("documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add("desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add("pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        Add("music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        Add("videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        return d;
    }

    /// FOLDERID_Downloads: .NET has no name for it.
    static string? Downloads()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        IntPtr p = IntPtr.Zero;
        try { return SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out p) == 0 && p != IntPtr.Zero ? Marshal.PtrToStringUni(p) : null; }
        catch (Exception) { return null; }
        finally { if (p != IntPtr.Zero) CoTaskMemFree(p); }
    }

    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid rfid, uint flags, IntPtr token, out IntPtr path);
    [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
}
