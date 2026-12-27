using Mantle.Core.Platform;
using System;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;

namespace Mantle.Core.Features.Search;

/// <summary>
/// [Feature("search")] (lib/features/search.js): <c>search.files {q}</c>, <c>search.openFile {path, reveal?}</c>,
/// <c>search.web {q}</c>, <c>search.copy {expr}</c>, <c>search.status {fresh?}</c>, and Win+S, which opens the launcher in
/// search mode. Arguments are checked, not trusted. Every answer carries {ok, reason}, the reason in plain words; the log gets
/// a failure's kind and never what was typed or found. In <c>--test</c> nothing is opened, launched or copied.
///
/// Win+S is only taken from Windows while this is healthy. A stopped Windows Search or an unindexed profile is healthy (apps,
/// Settings, sums and the web row still work, and the Files group says why it is empty); a launcher that cannot open is not.
/// </summary>
[Feature("search", "Search (Win+S)", true, Chords = new[] { Chord }, Rest = true)]
public sealed partial class SearchFeature : IFeature
{
    public const string Chord = "Win+S", Mode = "search";
    public const string Ready = "Win+S opens the launcher in search mode";
    public static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Set by the launcher surface when it is made: open the launcher in this mode (<see cref="Mode"/>), given why. Null =
    /// it is opening, else why it cannot. Called on the host thread. Unset: there is no launcher.
    /// </summary>
    public static Func<string, string, string?>? OpenLauncher { get; set; }

    /// <summary>The user's profile; tests hand in their own.</summary>
    public string Home { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    /// <summary>How a file opens and what is on disk (null = the real ones); only Home, DryRun, Call and Log are this feature's.</summary>
    public Func<FileSearch.Deps, FileSearch.Deps>? Files { get; init; }
    public LaunchSeams Seams { get; init; } = LaunchSeams.Real;
    /// <summary>Puts text on the clipboard: null when it is there, else why not. Never reached in a --test run.</summary>
    public Func<string, string?> Copy { get; init; } = Mantle.Core.Features.Tray.Win32TrayIcon.CopyText;

    IFeatureContext _ctx = null!;
    FileSearch _files = null!;
    IDisposable? _onReady;
    bool Dry => _ctx.Flags.Test;

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        // a --test run never reads the user's own recent files
        RecentFiles? recent = Dry ? null : RecentFiles.ForWindows();
        var deps = new FileSearch.Deps((verb, args, timeout, cancel) => ctx.Platform.CallAsync(verb, args, timeout, cancel), Home, Dry, ctx.Log)
        {
            Recent = recent == null ? null : recent.IsRecent,
        };
        _files = new FileSearch(Files?.Invoke(deps) ?? deps);

        ctx.Command("files", async c => Answer((await _files.FilesAsync(Str(c.Args, "q"), c.Cancel).ConfigureAwait(true)).Json()));
        ctx.Command("openFile", c =>
        {
            var r = _files.OpenFile(Str(c.Args, "path"), Flag(c.Args, "reveal"));
            return new(Answer(Said(r.Ok, r.Reason, r.DryRun)));
        });
        ctx.Command("web", c => new(Answer(Web(Str(c.Args, "q")))));
        ctx.Command("copy", c => new(Answer(CopyAnswer(Str(c.Args, "expr")))));
        ctx.Command("status", async c => Answer(await StatusAsync(Flag(c.Args, "fresh")).ConfigureAwait(true)));

        ctx.OnChord(Chord, _ =>
        {
            string? no;
            try { no = OpenLauncher is { } open ? open(Mode, Chord) : "there is no launcher to open"; }
            catch (Exception e) { no = PlatformWords.Why(e); }
            if (no != null) ctx.Health(false, "Win+S cannot open the launcher: " + no);
        });
        _onReady = ctx.Platform.OnReady(() => _ = LogIndex());
        ctx.Health(true, Ready);
        return ValueTask.CompletedTask;
    }

    public ValueTask StopAsync(FeatureStop stop) { _onReady?.Dispose(); return ValueTask.CompletedTask; }

    static string? Str(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool Flag(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    static CommandResult Answer(JsonObject o) => CommandResult.Success(JsonDocument.Parse(o.ToJsonString()).RootElement.Clone());
    static JsonObject Said(bool ok, string? reason, bool dry = false)
    {
        var o = new JsonObject { ["ok"] = ok };
        if (!string.IsNullOrEmpty(reason)) o["reason"] = reason;
        if (dry) o["dryRun"] = true;
        return o;
    }

    // ---------------------------------------------------------------- the web row

    JsonObject Web(string? raw)
    {
        string q = (raw ?? "").Trim();
        if (q.Length == 0) return Said(false, SearchWords.WebNothing);
        if (q.Length > WebSearch.Max) return Said(false, SearchWords.WebLong);
        string url = WebSearch.Url(q);
        var b = Seams.Browser();
        JsonObject o;
        if (!b.Found)
        {
            if (Dry) o = Said(true, "dry run: would open " + url + " in the Windows default browser (your browser is not installed at " + b.Exe + ")", true);
            else
            {
                var (_, no) = Seams.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                if (no != null) { _ctx.Log("web search did not open"); return Said(false, SearchWords.WebFail); }
                o = Said(true, SearchWords.WebDefault);
            }
        }
        else
        {
            var r = LauncherLaunch.Launch(new LauncherItem { Id = "web", Kind = "url", Name = url, Subtitle = "", Path = url }, Dry, Seams);
            if (!r.Ok) { _ctx.Log("web search did not open"); return Said(false, SearchWords.WebFail); }
            o = Said(true, r.DryRun ? r.Reason : SearchWords.Plain(r.Reason, ""), r.DryRun);
        }
        o["url"] = url;
        return o;
    }

    // ---------------------------------------------------------------- the calculator row's Enter

    /// The answer is worked out again here: a page's number is never what lands on the clipboard.
    JsonObject CopyAnswer(string? expr)
    {
        if (string.IsNullOrWhiteSpace(expr)) return Said(false, SearchWords.CopyNothing);
        if (expr.Length > FileSearch.QueryMax) return Said(false, SearchWords.CopyLong);
        var c = LauncherCalc.Evaluate(expr);
        if (c == null) return Said(false, "\"" + expr.Trim() + "\" is not a calculation, so there is no answer to copy");
        if (c.Error != null || c.Plain == null) return Said(false, SearchWords.Plain(c.Error, SearchWords.CopyFail));
        if (Dry)
        {
            var d = Said(true, "dry run: would copy " + c.Plain, true);
            d["copied"] = c.Plain;
            return d;
        }
        string? no;
        try { no = Copy(c.Plain); } catch (Exception e) { no = PlatformWords.Why(e); }
        if (no != null)
        {
            _ctx.Log("the answer was not copied");
            return Said(false, SearchWords.Plain("Windows would not take the copy: " + no, SearchWords.CopyFail));
        }
        var o = Said(true, null);
        o["copied"] = c.Plain;
        return o;
    }

    // ---------------------------------------------------------------- the index's state

    async ValueTask<JsonObject> StatusAsync(bool fresh)
    {
        var r = await _ctx.Platform.CallAsync("search.status", new JsonObject { ["fresh"] = fresh }, StatusTimeout).ConfigureAwait(true);
        if (!r.Ok || r.Result.ValueKind != JsonValueKind.Object) return Said(false, SearchWords.StatusFail);
        var o = (JsonObject)JsonNode.Parse(r.Result.GetRawText())!;
        string? why = Str(r.Result, "reason");
        o["reason"] = SearchWords.Plain(why, string.IsNullOrEmpty(why) ? null : SearchWords.StatusFail);
        return o;
    }

    [GeneratedRegex(@"[^\w ()-]", RegexOptions.ECMAScript)] private static partial Regex NotState();

    /// Once per platform start: the service's state and whether the profile is indexed. Never the reason's text, never a path.
    async Task LogIndex()
    {
        var r = await _ctx.Platform.CallAsync("search.status", new JsonObject(), StatusTimeout).ConfigureAwait(true);
        if (_ctx.Stopping.IsCancellationRequested) return;
        if (!r.Ok) { _ctx.Log("Windows Search status unavailable"); return; }
        bool indexed = Flag(r.Result, "scopeIndexed");
        _ctx.Log("Windows Search: service " + NotState().Replace(Str(r.Result, "service") ?? "unknown", "") + ", profile indexed " + (indexed ? "true" : "false"));
    }
}
