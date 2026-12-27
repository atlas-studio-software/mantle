using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Spotify;

/// <summary>
/// [Feature("spotify")] (lib/features/spotify.js): the Spotify half of the now-playing card. Commands spotify.*, one
/// event spotify.status (pushed when something changed, replayed to a late listener), and the switch in the tray menu.
/// In a --test instance every start, restart, quit and heart is a dry run that says what it would do.
/// </summary>
[Feature("spotify", "Spotify queue (now-playing card)", true)]
public sealed class SpotifyFeature : IFeature
{
    public const string StatusEvent = "spotify.status";
    public const string Revive = "reviveAfterGames", CloseForGames = "closeForGames", TrimAbove = "trimAboveMB";
    public const string PortEnv = "MANTLE_SPOTIFY_APP_PORT";
    public const string Off = "the Spotify queue is off in Mantle’s tray menu";
    public const string Broke = "Something went wrong inside Mantle, so that didn’t happen. Try again";

    public static readonly IReadOnlyList<FeatureOption> Options = new[]
    {
        new FeatureOption(CloseForGames, SpotifyRevive.CloseToggle, FeatureOptionKind.Bool, true)
            { Help = "Only when no music is playing; it comes back hidden when the game exits" },
        new FeatureOption(Revive, SpotifyRevive.Toggle, FeatureOptionKind.Bool, true)
            { Help = "A Spotify that closed while a game ran is started again, hidden, after it" },
        new FeatureOption(TrimAbove, "Trim the hidden Spotify above", FeatureOptionKind.Number, SpotifyTrim.AboveMb)
            { Help = "Its memory is handed back to Windows when the whole Spotify tree passes this", Min = 50, Max = 4000, Step = 50, Unit = "MB" },
    };

    /// <summary>What the feature is built on. A test hands in every part, so no test reaches the real Spotify.</summary>
    public sealed record Host(HostClock? Clock = null, ISpotifyWire? Wire = null, ISpotifyProc? Proc = null, string? Exe = null,
        Func<string, Task<(string Type, byte[] Bytes)?>>? Art = null, SpotifyBus? Bus = null, Func<JsonObject?>? Media = null, SpotifyTimes? Times = null, string? Fixture = null);

    static Func<JsonObject?>? _media;
    /// The media service's last reading, so that a song in Spotify is never closed for a game.
    public static void ConfigureMedia(Func<JsonObject?> read) => _media = read;

    readonly Host _h;
    IFeatureContext _ctx = null!;
    SpotifyApp _app = null!;
    SpotifyLauncher? _open;
    IDisposable? _bus;
    /// The made-up Spotify of a --test run. With one, nothing of the machine's Spotify is read, listened to or touched.
    SpotifyFixture? _fake;

    public SpotifyFeature() { _h = new Host(); }
    public SpotifyFeature(Host h) { _h = h; }

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        var test = ctx.Flags.Test;
        if (test && (_h.Fixture ?? Environment.GetEnvironmentVariable(SpotifyFixture.Env)) is { Length: > 0 } made) return Pretend(made);
        var exe = _h.Exe ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Spotify", "Spotify.exe");
        var proc = _h.Proc ?? new SpotifyProcs(ctx.Platform, exe);
        _open = new SpotifyLauncher(proc, exe, _h.Bus);
        _app = new SpotifyApp(new SpotifyAppParts
        {
            Wire = _h.Wire ?? new SpotifyNet(),
            Proc = proc,
            Exe = exe,
            Art = _h.Art ?? SpotifyNet.Art,
            Times = _h.Times ?? new SpotifyTimes(),
            Log = ctx.Log,
            Status = st => { if (ctx.Enabled) ctx.Broadcast(StatusEvent, El(st)); },
            ReviveOn = () => On(Revive),
            CloseOn = () => On(CloseForGames),
            TrimAboveMb = TrimAboveMb,
            MediaPlaying = () => MediaPlaying((_h.Media ?? _media)?.Invoke()),
            DryRun = test,
        }, _h.Clock ?? new HostClock());

        ctx.Replay(StatusEvent, () => El(Shown()));
        Commands();
        ctx.OnOption(Revive, (_, _) => _app.Toggled());
        ctx.OnOption(CloseForGames, (_, _) => _app.Toggled());
        if (ctx is IFeatureHostAccess more)
            more.OnRest(r => { if (ctx.Enabled) _ = Safe("closing Spotify for a game", () => _app.GameRest(r.On, r.Why)); });
        _bus = (_h.Bus ?? SpotifyBus.Shared).Listen(Launched, source => { if (ctx.Enabled) _app.Opening(source); });
        ctx.OnEnabled(on =>
        {
            if (on) _app.Resume(); else _app.Stop("the Spotify queue was turned off");
            ctx.Broadcast(StatusEvent, El(Shown()));
        });

        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PortEnv))) ctx.Log($"{PortEnv} is ignored");
        ctx.Health(true);
        ctx.Log($"desktop-app bridge on {SpotifyRules.Host}:{SpotifyRules.Port}{(test ? " (test: start/restart are dry runs)" : "")}");
        if (ctx.Enabled) _ = Safe("the Spotify takeover", () => _app.TakeOver("Mantle started"));
        return ValueTask.CompletedTask;
    }

    ValueTask Pretend(string made)
    {
        _fake = SpotifyFixture.Of(made, _ctx.Log);
        _ctx.Replay(StatusEvent, () => El(Shown()));
        Commands();
        _ctx.OnOption(Revive, (_, _) => Push());
        _ctx.OnOption(CloseForGames, (_, _) => Push());
        _ctx.OnEnabled(_ => _ctx.Broadcast(StatusEvent, El(Shown())));
        _ctx.Health(true);
        _ctx.Log(SpotifyFixture.Told);
        return ValueTask.CompletedTask;
    }
    void Push() { if (_ctx.Enabled) _ctx.Broadcast(StatusEvent, El(Shown())); }

    public ValueTask StopAsync(FeatureStop stop)
    {
        _bus?.Dispose();
        _bus = null;
        _app?.Stop();
        return ValueTask.CompletedTask;
    }

    void Commands()
    {
        // a pin or a launcher row on its way to Windows (SpotifyOpen): off is an ordinary answer here too
        _ctx.Command("open", async c => CommandResult.Success(El(SpotifyOpen.Answer(_open == null ? new(false, false)
            : await _open.Launch(new SpotifyItem(Text(c.Args, "exe"), Text(c.Args, "target"), Text(c.Args, "args"), Text(c.Args, "lnk"),
                Text(c.Args, "path"), Text(c.Args, "aumid")), _ctx.Enabled, _ctx.Flags.Test || Bool(c.Args, "dryRun") == true, Text(c.Args, "source") ?? "a click").ConfigureAwait(true)))));
        Verb("status", _ => _app.Status());
        Verb("queue", _ => _app.Queue());
        Verb("play", a => _app.Play(Text(a, "uri"), Text(a, "uid")));
        Verb("add", a => _app.Add(Text(a, "uri")));
        Verb("remove", a => _app.Remove(Text(a, "uri"), Text(a, "uid")));
        Verb("move", a => _app.Move(Text(a, "uri"), Text(a, "uid"), Text(a, "dir")));
        Verb("search", a => _app.Search(Text(a, "q")));
        Verb("start", _ => _app.Start());
        Verb("restart", _ => _app.Restart());
        Verb("info", _ => _app.Info());
        Verb("library", _ => _app.Library());
        Verb("searchAll", a => _app.SearchAll(Text(a, "q")));
        Verb("playUri", a => _app.PlayUri(Text(a, "uri")));
        Verb("shuffle", a => _app.Shuffle(Bool(a, "on") == true));
        Verb("repeat", a => _app.Repeat(Whole(a, "mode")));
        Verb("openWindow", _ => _app.OpenWindow());
        Verb("hideWindow", _ => _app.HideWindow());
        Verb("quit", _ => _app.Quit());
        Verb("like", a => _app.Like(Bool(a, "on"), Text(a, "uri")));
        Verb("revive", a => Switch(Revive, SpotifyRevive.Toggle, a));
        Verb("gameclose", a => Switch(CloseForGames, SpotifyRevive.CloseToggle, a));
    }

    /// Every answer is {ok, state, reason}: off, or one that broke, is an answer the card can show, never a bare error.
    void Verb(string verb, Func<JsonElement, Task<JsonObject>> run) => _ctx.Command(verb, async c =>
    {
        if (!_ctx.Enabled) return CommandResult.Success(El(OffAnswer(false)));
        try { return CommandResult.Success(El(_fake is { } f && verb is not ("revive" or "gameclose") ? Made(f, verb, c.Args) : await run(c.Args).ConfigureAwait(true))); }
        catch (Exception e)
        {
            _ctx.Log($"{verb} threw: {PlatformWords.Kind(e)}");
            return CommandResult.Success(El(new JsonObject { ["ok"] = false, ["state"] = "error", ["reason"] = Broke }));
        }
    });

    JsonObject Made(SpotifyFixture f, string verb, JsonElement a)
    {
        if (verb == "status") return Shown();
        var r = f.Answer(verb, a.ValueKind == JsonValueKind.Object ? JsonNode.Parse(a.GetRawText())!.AsObject() : new JsonObject(), out var changed);
        if (changed) Push();
        return r;
    }

    /// The card's own two switches, saved with the feature's settings; the card's words follow at once.
    async Task<JsonObject> Switch(string key, string label, JsonElement a)
    {
        var on = Bool(a, "on") != false;
        var w = await _ctx.Settings.SetAsync(key, JsonValue.Create(on)).ConfigureAwait(true);
        _ctx.Log($"{label}: {(on ? "on" : "off")} (from the card){(w.Ok ? "" : ", but it was not saved: " + w.Reason)}");
        if (_fake == null) _app.Toggled(); else Push();
        return w.Ok ? new JsonObject { ["ok"] = true, ["on"] = on }
            : new JsonObject { ["ok"] = false, ["state"] = "error", ["on"] = On(key), ["reason"] = $"“{label}” could not be saved ({w.Reason})" };
    }

    void Launched(int pid, string source)
    {
        if (!_ctx.Enabled) { _ctx.Log($"a Spotify started from {source} was not hidden: the Spotify queue is off"); return; }
        _ = Safe("hiding a launched Spotify", () => _app.Adopt(pid, source));
    }

    async Task Safe(string what, Func<Task> run)
    {
        try { await run().ConfigureAwait(true); }
        catch (Exception e) { _ctx.Log($"{what} threw: {PlatformWords.Kind(e)}"); }
    }

    JsonObject Shown() => _ctx.Enabled ? _fake?.View(On(Revive), On(CloseForGames)) ?? _app.View() : OffAnswer(true);
    static JsonObject OffAnswer(bool ok) => new() { ["ok"] = ok, ["state"] = "off", ["reason"] = Off };

    // ---------------------------------------------------------------- settings and arguments

    bool On(string key) => !(_ctx.Settings.TryGet(key, out var v) && v.ValueKind == JsonValueKind.False);

    double TrimAboveMb() =>
        _ctx.Settings.TryGet(TrimAbove, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var mb) && double.IsFinite(mb) && mb >= 50
            ? mb : SpotifyTrim.AboveMb;

    static JsonElement? Arg(JsonElement a, string key) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(key, out var v) ? v : null;
    static string? Text(JsonElement a, string key) => Arg(a, key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    static bool? Bool(JsonElement a, string key) => Arg(a, key)?.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
    static int? Whole(JsonElement a, string key) => Arg(a, key) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : null;
    static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();

    /// <summary>Whether Spotify plays, as Windows' media sessions say it. Null: there is no reading to tell it from.</summary>
    public static bool? MediaPlaying(JsonObject? read)
    {
        if (read == null || read["ok"] is JsonValue { } ok && ok.GetValueKind() == JsonValueKind.False || read["sessions"] is not JsonArray all) return null;
        return all.OfType<JsonObject>().Any(s => (Has(s["aumid"]) || Has((s["app"] as JsonObject)?["name"])) && Plays(s));

        static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        static bool Has(JsonNode? n) => Str(n)?.Contains("spotify", StringComparison.OrdinalIgnoreCase) == true;
        static bool Plays(JsonObject s) => s["playing"] is JsonValue v && v.GetValueKind() == JsonValueKind.True
            || string.Equals(Str(s["status"]), "playing", StringComparison.OrdinalIgnoreCase);
    }
}
