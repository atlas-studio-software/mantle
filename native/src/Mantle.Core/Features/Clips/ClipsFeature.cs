using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Clips;

/// <summary>lane rec-1221: Clips and Record (Win+G), port of lib/features/clips.js. Windows' own Game Bar does the recording:
/// Mantle presses Win+Alt+R once, for an ordinary window only and never for a game, and watches the Captures folder.
///
/// COMMANDS (clips.*): state, record, mic {on}, size {h}, close {why}, open {name, from}, list {filter}, thumbs {names},
/// trim {name, startMs, endMs}, copy {name}, share {name}, delete {name}, undo {token}, folder, panel {via, holdMs},
/// painted {seq, how}, win {op}; and in a test Mantle debug.
/// EVENTS: clips.state, clips.hide {why}, clips.changed, clips.focus {name}, clips.encoding {name, pct}.
/// Every failure is the command's Error, with {ok:false, why, ...} as its result. Clip names (window titles) are never logged.</summary>
[Feature("clips", "Clips and Record (Win+G)", true, Chords = new[] { "Win+G" }, Rest = false)]
public sealed class ClipsFeature : IFeature
{
    public const string Chord = "Win+G";

    public static IReadOnlyList<FeatureOption> Options { get; } = new[] {
        new FeatureOption("winG", "Win+G opens Mantle's Record panel (Windows' Game Bar otherwise)", FeatureOptionKind.Bool, true),
    };

    /// <param name="Surface">the panel and gallery windows; none = Win+G stays Windows' Game Bar</param>
    /// <param name="DataRoot">Mantle's data folder (thumbnails go to clips-thumbs in it); none = a temp folder</param>
    /// <param name="Folder">the Captures folder to use instead of Windows' own (tests)</param>
    /// <param name="FakeRecorder">in a test Mantle: act as if the dry-run press had been real</param>
    /// <param name="Open">opens a folder or an address with Windows: null, or why not</param>
    /// <param name="TestBin">in a test Mantle: the folder that stands in for the Recycle Bin (ignored in a live run)</param>
    public sealed record Host(HostClock? Clock = null, IClipsSurface? Surface = null, string? DataRoot = null, string? Folder = null, IClipsFiles? Files = null,
        bool FakeRecorder = false, Func<string, string?>? Open = null, string? TestBin = null);

    static Host? _configured;
    public static void Configure(Host host) => _configured = host;

    internal const string OffWords = "Clips is switched off in the Mantle tray menu", StoppedWords = "Mantle Clips has stopped";

    /// The live instance (the launcher's row opens the gallery through it, on the host thread).
    public static ClipsFeature? Current { get; private set; }

    /// Is a clip being recorded or cut now (host thread)? Without Clips none is; null = not known.
    public static bool? Recording => Current is { } f ? f._engine?.Busy : false;

    readonly Host? _given;
    IFeatureContext _ctx = null!;
    ClipsEngine _engine = null!;
    bool _stopped;

    public ClipsFeature() { }
    public ClipsFeature(Host host) => _given = host;

    internal ClipsEngine Engine => _engine;

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        Host h = _given ?? _configured ?? new Host();
        HostClock clock = h.Clock ?? new HostClock();
        bool test = ctx.Flags.Test;
        var more = ctx as IFeatureHostAccess;
        string temp = Path.Combine(Path.GetTempPath(), "mantle-clips-test-empty");
        // a test Mantle never lists the user's own captures: its folder is given, or an empty one
        string? folder = h.Folder ?? (test ? temp : null), bin = test ? h.TestBin : null;
        if (test && h.Files == null) {                              // the real disk
            string? asked = folder;
            (folder, bin) = TestPlaces(h.Folder, h.TestBin, Path.GetTempPath());
            if (h.Folder != null && folder != asked) ctx.Log("clips: the folder this test named is not under the temp folder, so it is not read; an empty one is used");
        }
        string thumbs = Path.Combine(h.DataRoot ?? (test ? temp : Path.Combine(Path.GetTempPath(), "mantle")), "clips-thumbs");
        _engine = new ClipsEngine(new ClipsWorld(ctx.Platform, clock, h.Files ?? new DiskClipsFiles(), h.Surface,
            (ev, o) => { if (!_stopped) ctx.Broadcast("clips." + ev, ClipsEngine.El(o)); }, ctx.Log, h.Open ?? OpenWithWindows,
            why => more?.KeysAway(why), () => more?.HasCommand("screenrec.start") == true, thumbs, folder, test, h.FakeRecorder, ctx.Stopping,
            bin));

        Current = this;

        ctx.Command("state", c => Run(() => _engine.StateAsync()));
        ctx.Command("record", c => Run(() => _engine.RecordAsync()));
        ctx.Command("mic", c => Run(() => ClipsEngine.Flag(c.Args, "on") is { } on ? _engine.MicAsync(on) : Say("say on: true or false")));
        ctx.Command("size", c => Run(() => _engine.Size(ClipsEngine.Num(c.Args, "h"))));
        ctx.Command("close", c => Run(() => _engine.HidePanel(ClipsEngine.Str(c.Args, "why") ?? "closed")));
        ctx.Command("open", c => Run(() => _engine.OpenGallery(ClipsEngine.Str(c.Args, "name"), ClipsEngine.Str(c.Args, "from") == "panel")));
        ctx.Command("list", c => Run(() => _engine.ListCommandAsync(ClipsEngine.Str(c.Args, "filter"))));
        ctx.Command("thumbs", c => Run(() => _engine.ThumbsAsync(Names(c.Args))));
        ctx.Command("trim", c => Run(() => _engine.TrimAsync(Name(c), ClipsEngine.Num(c.Args, "startMs"), ClipsEngine.Num(c.Args, "endMs"))));
        ctx.Command("copy", c => Run(() => _engine.CopyAsync(Name(c))));
        ctx.Command("share", c => Run(() => _engine.ShareAsync(Name(c))));
        ctx.Command("delete", c => Run(() => _engine.DeleteAsync(Name(c))));
        ctx.Command("undo", c => Run(() => _engine.UndoAsync(ClipsEngine.Str(c.Args, "token"))));
        ctx.Command("folder", c => Run(() => _engine.OpenFolder()));
        ctx.Command("panel", c => Run(async () => {
            CommandResult r = await _engine.PressAsync(ClipsEngine.Str(c.Args, "via") ?? "a command").ConfigureAwait(true);
            if (test && r.Ok && ClipsEngine.Num(c.Args, "holdMs") is { } hold && hold > 0 && _engine.PanelShown) _engine.HoldPanel(hold);
            return r;
        }));
        ctx.Command("painted", c => Run(() => _engine.Painted(ClipsEngine.Num(c.Args, "seq"), ClipsEngine.Str(c.Args, "how"))));
        ctx.Command("win", c => Run(() => _engine.Window(ClipsEngine.Str(c.Args, "op"))));
        if (test) ctx.Command("debug", c => Run(() => ClipsEngine.Good(new JsonObject {
            ["opens"] = _engine.Opens, ["made"] = _engine.PanelMakes, ["openMs"] = _engine.LastOpenMs, ["awayChecks"] = _engine.AwayChecks,
            ["ok"] = true, ["panel"] = _engine.PanelShown, ["recording"] = _engine.Recording, ["polling"] = _engine.Polling, ["watching"] = _engine.Watching, ["away"] = _engine.AwayWhy,
        })));

        ctx.OnEnabled(on => { if (!_stopped) _engine.Switch(on); });
        ctx.OnChord(Chord, chord => { _ = PressedAsync(); });
        more?.OnRest(s => { if (!_stopped) _engine.OnRest(s.On, s.Why); });
        ctx.OnOption("winG", (v, _) => { if (!_stopped) _engine.SetWinG(v.ValueKind != JsonValueKind.False); });
        ctx.Platform.OnReady(() => { if (!_stopped) _ = ReadyAsync(); });

        _engine.Start(!(ctx.Settings.TryGet("winG", out JsonElement w) && w.ValueKind == JsonValueKind.False));
        ctx.Health(true, h.Surface == null ? ClipsEngine.NoSurface : "Win+G opens the Record panel");
        return ValueTask.CompletedTask;
    }

    async Task PressedAsync()
    {
        if (_stopped) return;
        try { await _engine.PressAsync(Chord).ConfigureAwait(true); }
        catch (Exception e) { _ctx.Log($"Win+G: the panel could not open ({e.GetType().Name})"); }
    }

    async Task ReadyAsync()
    {
        try { await _engine.OnReadyAsync().ConfigureAwait(true); }
        catch (Exception e) { _ctx.Log($"clips: Windows' capture settings could not be read ({e.GetType().Name}); using Videos\\Captures"); }
    }

    public ValueTask StopAsync(FeatureStop stop)
    {
        if (!_stopped) {
            _engine?.Stop();
            _stopped = true;
            if (Current == this) Current = null;
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>The folder and the stand-in Recycle Bin of a test Mantle on the real disk (CLIPS-112). A place that is not under the
    /// temp folder is never used: the folder becomes an empty one there, the bin a folder beside the clips.</summary>
    internal static (string Folder, string Bin) TestPlaces(string? folder, string? bin, string temp)
    {
        string dir = Under(folder, temp) ?? Path.Combine(Path.GetFullPath(temp), "mantle-clips-test-empty");
        return (dir, Under(bin, temp) ?? Path.Combine(dir, ".bin"));
    }

    static string? Under(string? p, string temp)
    {
        if (string.IsNullOrWhiteSpace(p) || !Path.IsPathFullyQualified(p)) return null;
        string full = Path.GetFullPath(p), root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(temp)) + Path.DirectorySeparatorChar;
        return full.Length > root.Length && full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------------------

    ValueTask<CommandResult> Run(Func<CommandResult> f) => Run(() => Task.FromResult(f()));

    /// <summary>The launcher's row (CLIPS-061): the gallery opens, or comes to the front. The same as clips.open.</summary>
    public CommandResult Open(string via)
    {
        if (_stopped) return CommandResult.Fail(StoppedWords);
        if (!_ctx.Enabled) return CommandResult.Fail(OffWords);
        CommandResult r = _engine.OpenGallery(null, false);
        _ctx.Log(r.Ok ? $"clips: opened ({via})" : $"clips: did not open ({via}): {r.Error}");
        return r;
    }

    async ValueTask<CommandResult> Run(Func<Task<CommandResult>> f)
    {
        if (_stopped) return CommandResult.Fail(StoppedWords);
        if (!_ctx.Enabled) return CommandResult.Fail(OffWords);
        try { return await f().ConfigureAwait(true); }
        catch (OperationCanceledException) { return CommandResult.Fail(StoppedWords); }
        catch (Exception e) {
            _ctx.Log($"clips: a command failed ({e.GetType().Name})");       // never the message: it may hold a clip's name
            return CommandResult.Fail("that did not work: " + PlatformWords.Why(e));
        }
    }

    static Task<CommandResult> Say(string why) => Task.FromResult(CommandResult.Fail(why));

    static string? Name(CommandCall c) => ClipsEngine.Str(c.Args, "name");

    static IReadOnlyList<string> Names(JsonElement a) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty("names", out JsonElement v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : Array.Empty<string>();

    static string? OpenWithWindows(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); return null; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) {
            return e is System.ComponentModel.Win32Exception w ? $"Windows refused it (error {w.NativeErrorCode})" : PlatformWords.Why(e);
        }
    }
}
