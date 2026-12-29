using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;

namespace Mantle.Core.Features.Player;

/// <summary>
/// Mantle Player (lib/features/player.js): its switch, its two options, its health, the player.* commands and the ways in. The
/// window is the surface's (<see cref="IPlayerShell"/>). While this copy has none, the feature is down and says so, every way in
/// answers <see cref="NoWindow"/>, and the callers open what they opened before.
/// </summary>
[Feature("player", "Mantle Player", true, Rest = false)]
public sealed partial class PlayerFeature : IFeature
{
    public const string NoWindow = "Mantle's player window is not in the native build yet", OffWords = "Mantle Player is switched off (Settings > Mantle)",
        StoppedWords = "Mantle Player is stopped", NotOpen = "Mantle Player is not open", ListGone = "that playlist is gone", TestOnly = "that is only for a test run",
        NotStarted = "The player window closed before it started, so the file did not open. Open it again",
        BadList = "that is not a playlist", Label = "Mantle Player";
    public static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(2);

    public static IReadOnlyList<FeatureOption> Options { get; } =
    [
        new("folderQueue", "Opening one file queues the rest of its folder", FeatureOptionKind.Bool, true) { Help = "Next plays the next episode or song in the same folder" },
        new("resume", "Resume videos where you left off", FeatureOptionKind.Bool, true) { Help = "Per file; music always starts at the beginning" },
    ];

    /// <summary>What the app gives the player.</summary>
    /// <param name="Shell">The window. Null = this copy of Mantle has none.</param>
    /// <param name="DataRoot">Where the library, the covers and the thumbnails are kept. Null = no library and no thumbnails.</param>
    /// <param name="Files">The one writer for that folder.</param>
    /// <param name="Roots">The folders the library reads.</param>
    /// <param name="ShowInFiles">Shows a file in Mantle Files. Null answer = done, else why not (then File Explorer does it).</param>
    /// <param name="Explorer">Shows a file in File Explorer. Null answer = done.</param>
    /// <param name="Owner">The player window's handle, for Windows' Open with dialog.</param>
    /// <param name="Defaults">What the default-apps step needs (this copy's exe). Null = there is no such step.</param>
    /// <param name="Registry">The user's registry, for the default-apps step: a live run only. Null = every step only says what it would do.</param>
    /// <param name="OpenPage">Opens a page of Windows' Settings. Null answer = done, else why not.</param>
    public sealed record Host(IPlayerShell? Shell = null, HostClock? Clock = null, string? DataRoot = null, SafeFile? Files = null, IReadOnlyList<LibraryRoot>? Roots = null,
        IPlayerWindows? Codecs = null, Func<string, ValueTask<string?>>? ShowInFiles = null, Func<string, ValueTask<string?>>? Explorer = null, Func<string>? Owner = null,
        PlayerDefaults? Defaults = null, IPlayerRegistry? Registry = null, Func<string, string?>? OpenPage = null);

    static Host? _configured;
    public static void Configure(Host host) => _configured = host;
    internal static void ResetModule() { _configured = null; Current = null; }
    /// <summary>The running one: the window, the launcher, Mantle Files and the command line come in through it. Host thread.</summary>
    public static PlayerFeature? Current { get; private set; }
    /// <summary>This build has a player window, so Mantle Player may stand in for a pin of Windows' Media Player.</summary>
    public static bool HasWindow => Current?._h.Shell is not null;

    readonly Host _h;
    readonly HostClock _clock;
    IFeatureContext _ctx = null!;
    PlayerBackend _back = null!;
    bool _stopped;
    int _opens;

    public PlayerFeature() : this(_configured ?? new Host()) { }
    public PlayerFeature(Host host) { _h = host; _clock = host.Clock ?? new HostClock(); }

    public IPlayerBackend Backend => _back;
    /// Where the window last stood, or null.
    public PlayerRect? WindowPlace => _back.Saved.Place;
    /// <summary>It would open a file now. False = a way in keeps opening what it opens without Mantle Player.</summary>
    public bool Ready => WhyNot() is null;
    string? WhyNot() => _stopped ? StoppedWords : !_ctx.Enabled ? OffWords : _h.Shell is null ? NoWindow : null;

    /// <summary>The user's Music and Videos folders; in a test run only the made-up ones it names, "music=dir;videos=dir".</summary>
    public static IReadOnlyList<LibraryRoot> RootsFor(bool test, string? testRoots, string? music, string? videos)
    {
        if (!test) return Of(music, videos);
        var named = (testRoots ?? "").Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0].Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Last()[1].Trim());
        return Of(named.GetValueOrDefault("music"), named.GetValueOrDefault("videos"));
        static IReadOnlyList<LibraryRoot> Of(string? m, string? v) =>
            new LibraryRoot?[] { Full(m) ? new(PlayerFormats.Audio, m!, "Music") : null, Full(v) ? new(PlayerFormats.Video, v!, "Videos") : null }.OfType<LibraryRoot>().ToArray();
        static bool Full(string? d) => !string.IsNullOrEmpty(d) && System.IO.Path.IsPathFullyQualified(d);
    }

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _back = new(_h, _clock, ctx, a => { if (!_stopped) ctx.Broadcast("player.library", El(Library(a))); });
        _back.HoldOldPlaces();
        ctx.OnOption("resume", (_, _) => _back.ResumeSwitched());
        ctx.OnEnabled(on => { if (!on && _back.WindowOpen) _ = SwitchedOff(); });
        Commands();
        Current = this;
        if (_h.Shell is null) ctx.Health(false, NoWindow); else ctx.Health(true);
        return ValueTask.CompletedTask;
    }

    public async ValueTask StopAsync(FeatureStop stop)
    {
        if (_stopped) return;
        _stopped = true;
        if (Current == this) Current = null;
        TopBar.TopBarFeature.PlayerFull(false);
        if (_h.Shell is { } w && _back.WindowOpen) {
            // the window gives its last place first; one that hangs does not hold Mantle up
            var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using IDisposable limit = _clock.Later(CloseWait, () => late.TrySetResult());
            Task close = CloseAsync(w, stop.Reason);
            if (await Task.WhenAny(close, late.Task).ConfigureAwait(true) != close) _ctx.Log("the player window did not close in time; Mantle went on without it");
        }
        await _back.StopAsync().ConfigureAwait(true);
    }
    async Task CloseAsync(IPlayerShell w, string why)
    {
        try { await w.CloseAsync(why).ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException) { _ctx.Log($"the player window did not close cleanly ({e.GetType().Name})"); }
    }

    async Task SwitchedOff()
    {
        await CloseAsync(_h.Shell!, "switched off").ConfigureAwait(true);
        await _back.WindowClosedAsync().ConfigureAwait(true);
        _back.DropPending();                                  // he switched the player off: nothing waits for the next one
    }

    /// <summary>The window has the whole screen, or gave it back: Mantle's top bar leaves the picture alone meanwhile.</summary>
    public void WindowFull(bool on) => _clock.Post(() => TopBar.TopBarFeature.PlayerFull(on && !_stopped && _back.WindowOpen));

    /// <summary>The window has gone, by any road: the places are written, and the next start of a window is a new one.</summary>
    /// <param name="left">Files it had been given and had not taken.</param>
    /// <param name="again">It was asked for once more while it was closing.</param>
    public void WindowClosed(string why, IReadOnlyList<PlayerLoad>? left = null, bool again = false) => _clock.Post(async () => {
        TopBar.TopBarFeature.PlayerFull(false);
        if (_stopped || !_back.WindowOpen) return;
        _ctx.Log("window closed: " + why);
        bool booted = _back.Booted;
        await _back.WindowClosedAsync(left).ConfigureAwait(true);
        if (_stopped || _back.WindowOpen || (_back.Pending.Count == 0 && !again)) return;
        // Files somebody opened are still waiting: a new window plays them. If two in a row die before they have asked for them,
        // they are let go of and said, never kept for a window opened for something else hours later.
        if (booted || !_again) {
            _again = !booted;
            if (Open("the window before it").Ok) return;
        }
        _again = false;
        int n = _back.DropPending();
        if (n > 0) { _ctx.Log($"{n} opened file lists were let go: the window did not start"); _ctx.Health(false, NotStarted); }
    });
    bool _again;

    // ---- the ways in --------------------------------------------------------------------------------------------------

    [GeneratedRegex("^[A-Za-z0-9 +'-]{1,32}$")] private static partial Regex ViaRule();
    static string Via(string? via) => via is not null && ViaRule().IsMatch(via) ? via : "Mantle";

    /// <summary>Opens the player's window, or brings it to the front. Host thread.</summary>
    public CommandResult Open(string via)
    {
        if (WhyNot() is { } no) return CommandResult.Fail(no);
        if (_h.Shell!.Show(Via(via)) is { } why) return CommandResult.Fail("the player window did not open: " + why);
        _back.WindowOpen = true;
        _ctx.Health(true);
        _opens++;
        _ctx.Log($"opened via {Via(via)}" + (_ctx.Flags.Test ? " (test mode: hidden, muted)" : ""));
        return CommandResult.Success(El(new JsonObject { ["ok"] = true, ["count"] = 0 }));
    }

    /// <summary>Opens files in the player: one brings the rest of its folder along (the option), more are the queue as given.</summary>
    public async ValueTask<CommandResult> OpenAsync(IReadOnlyList<string> paths, string via, bool add = false)
    {
        if (paths.Count == 0) return Open(via);
        if (WhyNot() is { } no) return CommandResult.Fail(no);
        OpenAnswer a = await _back.OpenAsync(paths, add).ConfigureAwait(true);
        if (a.Load is not { } load) return CommandResult.Fail(a.Reason ?? PlayerBackend.OneGone);
        CommandResult shown = Open(via);                       // it may have been switched off while the files were looked at
        if (!shown.Ok) return shown;
        _back.Give(load with { Via = Via(via) });
        _ctx.Log($"queue: {load.Items.Count} item(s){(add ? " added" : "")}");
        return CommandResult.Success(El(new JsonObject { ["ok"] = true, ["count"] = load.Items.Count }));
    }

    // ---- player.* -----------------------------------------------------------------------------------------------------

    static JsonElement El(JsonNode n) { using JsonDocument d = JsonDocument.Parse(n.ToJsonString()); return d.RootElement.Clone(); }
    static CommandResult Yes(JsonObject? o = null) { o ??= []; o["ok"] = true; return CommandResult.Success(El(o)); }
    static CommandResult Done(string? why, JsonObject? o = null) => why is null ? Yes(o) : CommandResult.Fail(why);
    static string? Str(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static bool Bool(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
    static double Num(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? d : double.NaN;
    static IReadOnlyList<string> List(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(PlayerSaved.MaxItems).ToArray() : [];
    static JsonArray Arr(IEnumerable<string> s) => new(s.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());

    static JsonObject Head(Playlist p) => new() { ["id"] = p.Id, ["name"] = p.Name, ["count"] = p.Count, ["at"] = p.At };
    static JsonObject Whole(Playlist p) { var o = Head(p); o["items"] = Arr(p.Items); return o; }
    static JsonArray Rows<T>(IEnumerable<T> all, Func<T, JsonObject> of) => new(all.Select(x => (JsonNode?)of(x)).ToArray());

    static JsonObject Library(LibraryAnswer a) => new() {
        ["songs"] = Rows(a.View.Songs, s => new() { ["path"] = s.Path, ["title"] = s.Title, ["artist"] = s.Artist, ["album"] = s.Album, ["track"] = s.Track, ["disc"] = s.Disc, ["year"] = s.Year, ["cover"] = s.Cover }),
        ["albums"] = Rows(a.View.Albums, s => new() { ["key"] = s.Key, ["album"] = s.Album, ["artist"] = s.Artist, ["year"] = s.Year, ["cover"] = s.Cover, ["songs"] = Arr(s.Songs) }),
        ["artists"] = Rows(a.View.Artists, s => new() { ["key"] = s.Key, ["artist"] = s.Artist, ["cover"] = s.Cover, ["albums"] = s.Albums, ["songs"] = Arr(s.Songs) }),
        ["videos"] = Rows(a.View.Videos, s => new() { ["path"] = s.Path, ["title"] = s.Title, ["folder"] = s.Folder }),
        ["at"] = a.View.At, ["reason"] = a.View.Reason, ["scanning"] = a.Scanning, ["roots"] = Arr(a.Roots),
    };

    static JsonObject Prepared(PreparedFile f) => new() {
        ["path"] = f.Path, ["name"] = f.Name, ["folder"] = f.Folder, ["kind"] = f.Kind, ["size"] = f.Size, ["duration"] = f.Probe.Duration, ["container"] = f.Probe.Container,
        ["verdict"] = new JsonObject { ["state"] = f.Verdict.State.ToString().ToLowerInvariant(), ["reason"] = f.Verdict.Reason, ["way"] = f.Verdict.Way },
        ["subs"] = Rows(f.Subtitles, s => new() { ["path"] = s.Path, ["lang"] = s.Lang, ["label"] = s.Label }), ["subsWhy"] = f.SubtitlesReason,
        ["resume"] = f.Resume is { } r ? new JsonObject { ["t"] = r.At, ["d"] = r.Duration } : null,
        ["tags"] = f.Tags is { } t ? new JsonObject { ["title"] = t.Title, ["artist"] = t.Artist, ["album"] = t.Album, ["track"] = t.Track, ["year"] = t.Year, ["genre"] = t.Genre } : null,
        ["cover"] = f.Cover,
    };

    void Cmd(string verb, Func<JsonElement, ValueTask<CommandResult>> run) => _ctx.Command(verb, c => _stopped ? new(CommandResult.Fail(StoppedWords)) : run(c.Args));

    void Commands()
    {
        Cmd("open", a => OpenAsync(Str(a, "path") is { } one ? [one] : List(a, "paths"), Str(a, "via") ?? "", Bool(a, "add")));
        Cmd("boot", async _ => {
            PlayerBoot b = await _back.BootAsync().ConfigureAwait(true);
            return Yes(new() {
                ["test"] = b.Test, ["state"] = PlayerSaved.NodeOf(b.State), ["queue"] = b.Queue is { } q ? new JsonObject { ["items"] = Arr(q.Items), ["index"] = q.Index } : null,
                ["playlists"] = Rows(b.Playlists, Head), ["pending"] = Rows(b.Pending, l => new() { ["items"] = Arr(l.Items), ["index"] = l.Index, ["add"] = l.Add, ["via"] = l.Via }),
            });
        });
        Cmd("prepare", async a => await _back.PrepareAsync(Str(a, "path") ?? "").ConfigureAwait(true) is { File: { } f } ? Yes(Prepared(f)) : CommandResult.Fail(PlayerBackend.FileGone));
        Cmd("resume", async a => Done(await _back.SavePlaceAsync(Str(a, "path") ?? "", Num(a, "t"), Num(a, "d"), Bool(a, "now")).ConfigureAwait(true)));
        Cmd("state", async a => {
            string? why = await _back.SaveStateAsync(JsonNode.Parse(a.ValueKind == JsonValueKind.Object ? a.GetRawText() : "{}")!.AsObject()).ConfigureAwait(true);
            return Done(why, new() { ["state"] = PlayerSaved.NodeOf(_back.Saved.State) });
        });
        Cmd("queue", async a => Done(await _back.SaveQueueAsync(List(a, "items"), Num(a, "index") is var i && i is >= 0 and < int.MaxValue ? (int)i : 0).ConfigureAwait(true)));
        Cmd("playlists", async _ => Yes(new() { ["playlists"] = Rows(await _back.PlaylistsAsync().ConfigureAwait(true), Head) }));
        Cmd("playlist", async a => (await _back.PlaylistsAsync().ConfigureAwait(true)).FirstOrDefault(p => p.Id == Str(a, "id")) is { } p ? Yes(new() { ["playlist"] = Whole(p) }) : CommandResult.Fail(ListGone));
        Cmd("plsave", async a => await _back.SavePlaylistAsync(Str(a, "name"), List(a, "items"), Str(a, "id")).ConfigureAwait(true) is var (p, why) && p is not null ? Yes(Head(p)) : CommandResult.Fail(why!));
        Cmd("pldelete", async a => await _back.DeletePlaylistAsync(Str(a, "id") ?? "").ConfigureAwait(true) is var (p, why) && p is not null ? Yes(new() { ["undo"] = Whole(p) }) : CommandResult.Fail(why!));
        Cmd("plrestore", async a => {
            if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("playlist", out var p) || Str(p, "id") is not { Length: > 0 and <= 64 } id) return CommandResult.Fail("nothing to put back");
            if (Str(p, "name") is not { } name || PlayerSaved.NameOf(name).Length == 0) return CommandResult.Fail(BadList);
            return Done(await _back.RestorePlaylistAsync(new(id, name, List(p, "items"), 0)).ConfigureAwait(true));
        });
        Cmd("library", async a => Yes(Library(await _back.LibraryAsync(Str(a, "q")).ConfigureAwait(true))));
        Cmd("rescan", async _ => await _back.RescanAsync().ConfigureAwait(true) is var (l, why) && l is not null ? Yes(Library(l)) : CommandResult.Fail(why!));
        Cmd("thumbs", async a => {
            ThumbsAnswer t = await _back.ThumbsAsync(List(a, "paths")).ConfigureAwait(true);
            var files = new JsonObject();
            foreach (var (k, v) in t.Files) files[k] = v;
            return Yes(new() { ["thumbs"] = files, ["reason"] = t.Reason });
        });
        Cmd("reveal", async a => Shell(await _back.RevealAsync(Str(a, "path") ?? "").ConfigureAwait(true)));
        Cmd("openwith", async a => Shell(await _back.OpenWithAsync(Str(a, "path") ?? "").ConfigureAwait(true)));
        Cmd("window", a => new(Window(Str(a, "op") ?? "")));
        // the window's own place, as Windows counts it (pixels): only a sensible one is kept
        Cmd("place", async a => {
            double? N(string k) => a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
            if (N("x") is not { } x || N("y") is not { } y || N("w") is not { } w || N("h") is not { } h) return CommandResult.Fail("the window's place was not readable");
            return await _back.Saved.SetPlaceAsync(new(x, y, w, h)).ConfigureAwait(true) ? Yes() : CommandResult.Fail("the window's place could not be saved");
        });
        Cmd("defaults", async a => await DefaultAppsAsync(Str(a, "op") ?? "status").ConfigureAwait(true));
        Cmd("teststate", _ => new(!_ctx.Flags.Test ? CommandResult.Fail(TestOnly) : Yes(new() {
            ["hasWindow"] = _h.Shell is not null, ["open"] = _back.WindowOpen, ["booted"] = _back.Booted, ["opens"] = _opens, ["pending"] = _back.Pending.Count,
            ["resumeKeys"] = _back.Saved.PlaceCount, ["libraryRoots"] = _back.RootCount })));
        Cmd("testclose", async _ => {
            if (!_ctx.Flags.Test) return CommandResult.Fail(TestOnly);
            if (_h.Shell is not { } w || !_back.WindowOpen) return CommandResult.Fail(NotOpen);
            await CloseAsync(w, "the test").ConfigureAwait(true);
            await _back.WindowClosedAsync().ConfigureAwait(true);
            return Yes();
        });
    }

    static CommandResult Shell(ShellAnswer a) => a.Ok ? Yes(new() { ["note"] = a.Reason }) : CommandResult.Fail(a.Reason ?? "Windows did not do it and did not say why");

    CommandResult Window(string op)
    {
        if (!PlayerModel.IsOp(op)) return CommandResult.Fail(PlayerModel.NoOp(op));
        if (_h.Shell is not { } w) return CommandResult.Fail(NoWindow);
        return !_back.WindowOpen ? CommandResult.Fail(NotOpen) : Done(w.Do(op));
    }

    bool _setting;

    async ValueTask<CommandResult> DefaultAppsAsync(string op)
    {
        if (op is not ("status" or "use" or "undo")) return CommandResult.Fail("no such default-apps step \"" + (op.Length > 20 ? op[..20] : op) + "\"");
        if (_h.Defaults is not { } d) return CommandResult.Fail(PlayerDefaults.NotSetUp);
        JsonArray lines = Arr(d.Plan().Select(w => w.Line));
        if (_h.Registry is not { } reg || _ctx.Flags.Test) {
            if (op == "status") return Yes(new() { ["dryRun"] = true, ["registered"] = false, ["current"] = false, ["undo"] = false, ["types"] = PlayerDefaults.Types.Count, ["lines"] = lines });
            var a = op == "use" ? d.WouldUse() : d.WouldUndo();
            return Yes(new() { ["dryRun"] = true, ["note"] = a.Note, ["reason"] = a.Note, ["lines"] = lines });
        }
        try {
            if (op == "status") {
                var s = d.Status(reg, Added());
                return Yes(new() { ["dryRun"] = false, ["registered"] = s.Registered, ["current"] = s.Current, ["undo"] = s.CanUndo, ["note"] = s.Note, ["types"] = PlayerDefaults.Types.Count, ["lines"] = lines });
            }
            if (_setting) return CommandResult.Fail("Mantle Player's entries are being changed already");
            _setting = true;
            try {
                var did = op == "use" ? await d.UseAsync(reg, Added(), KeepAdded).ConfigureAwait(true) : await d.UndoAsync(reg, Added(), KeepAdded).ConfigureAwait(true);
                _ctx.Log($"default apps: {op} {(did.Ok ? did.Already ? "changed nothing" : "done" : "failed")}");
                if (!did.Ok) return CommandResult.Fail(did.Note!);
                return Yes(new() { ["dryRun"] = false, ["already"] = did.Already, ["note"] = op == "use" ? OpenDefaults() : did.Note });
            }
            finally { _setting = false; }
        }
        catch (Exception e) when (PlayerDefaults.Refused(e)) { return CommandResult.Fail("Windows would not say what is in its list of apps (" + RamReclaim.RamWords.Of(e) + ")"); }
    }

    /// The user picks the default there; no program can do it for him.
    string OpenDefaults()
    {
        string? why = _h.OpenPage is { } open ? open(PlayerDefaults.SettingsUri) : "this copy of Mantle cannot open it";
        return why is null ? "Pick Mantle Player in the Default apps window that just opened"
            : $"Mantle Player is ready to pick, but Windows' Default apps did not open ({why.TrimEnd('.')}): open Settings > Apps > Default apps";
    }

    /// What Set up added, under the key Electron Mantle keeps it in.
    const string AddedKey = "assoc";
    DefaultsRecord? Added() => _ctx.Settings.TryGet(AddedKey, out var e) ? DefaultsRecord.Of(e) : null;
    async ValueTask<string?> KeepAdded(DefaultsRecord? r)
    {
        StoreWrite w;
        if (r is null) w = await _ctx.Settings.RemoveAsync(AddedKey).ConfigureAwait(true);
        else { var o = r.ToJson(); o["at"] = _clock.Time.GetUtcNow().ToUnixTimeMilliseconds(); w = await _ctx.Settings.SetAsync(AddedKey, o).ConfigureAwait(true); }
        return w.Ok ? null : w.Reason;
    }
}
