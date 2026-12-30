using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Project;

/// <summary>
/// WIN+P (lib/features/project.js): the service half of Mantle's own Project pop-up. It reads the layout from the helper
/// (<c>sysdisplay.project</c>), switches it (<c>sysdisplay.topology</c>) and shows the keep question. The window
/// (App/Surfaces/Project) only draws <see cref="StateEvent"/> and calls the commands.
/// <para>A BLACK SCREEN UNDOES ITSELF: every switch is armed in the helper (<c>keepWithinMs</c>), which switches back by
/// itself after 15 s, also when the window, this feature or Mantle is gone. Nothing here puts a layout back on a timer of
/// its own; the clock below only counts for the eye.</para>
/// <para>WIN+P NEVER DOES NOTHING: with no window ready, the feature off, resting or failing, the chord is Windows' own;
/// and a pop-up that was asked for and could not come up presses Windows' own Win+P itself.</para>
/// </summary>
[Feature("project", "Project (Win+P)", true, Chords = new[] { "Win+P" }, Rest = true)]
public sealed class ProjectFeature : IFeature
{
    /// Replayed: everything the window and the tile draw from (see <see cref="StateOf"/>).
    public const string StateEvent = "project.state";
    /// Said once in Mantle's small result pop-up (App/Surfaces/OnTop): neither Mantle's Project pop-up nor Windows' own opened,
    /// or Windows' Cast panel did not open after the pop-up had closed for it.
    public const string NoticeEvent = "project.notice";
    public const string NothingOpened = "Project did not open";
    public const string KeysRefused = "Windows did not take the key press for its own Project panel either";
    public const string KeysNoAnswer = "Mantle's helper did not answer, so Windows' own may not have opened either";
    public const string CastNothing = "The Cast panel did not open";
    public const string CastRefused = "Windows did not take the key press. Press Win+K yourself";
    public const string CastNoAnswer = "Mantle's helper did not answer. Press Win+K yourself";
    public const string CastStarting = "Mantle's helper is starting. Press Win+K yourself";
    public const string ReadyWords = "Win+P opens Mantle's Project pop-up";
    public const string NoPopup = "the Project pop-up has not started, so Win+P stays Windows' own";
    public const string OffWords = "Mantle's Project pop-up is switched off in the tray, so Win+P is Windows' own";
    public const string StoppedWords = "the Project pop-up is stopped";
    public const string CouldNotOpen = "the Project pop-up could not open";
    public const string Starting = "Mantle's helper is starting";
    public const int FirstReadMs = 2500, TickMs = 1000, DoneMs = 1600, PaintMs = 1000, TestPaintMs = 8000, SlowBackMs = 5000, SettleMs = 4000, HandoverMs = 250;

    /// <param name="TestDisplays">--test only: a made-up <c>sysdisplay.project</c> answer (else MANTLE_TEST_PROJECT), so the
    /// whole pop-up can be tested on a machine with one display. With it, nothing here asks the helper anything.</param>
    public sealed record Host(HostClock? Clock = null, string? TestDisplays = null);
    public const string TestDisplaysEnv = "MANTLE_TEST_PROJECT";
    /// --test only: the pop-up cannot make its window (App/Surfaces/Project) and Windows "refuses" its own; no key is pressed.
    public const string TestFailEnv = "MANTLE_TEST_PROJECT_FAIL";
    static Host? _configured;
    public static void Configure(Host h) => _configured = h;
    readonly Host? _given;
    public ProjectFeature() { }
    public ProjectFeature(Host h) { _given = h; }

    IFeatureContext _ctx = null!;
    HostClock _clock = null!;
    JsonElement? _madeUp;
    bool _test, _stopped, _painted, _primary, _up;
    string? _popupWhy = NoPopup, _lastBefore;
    ProjectState _st = ProjectState.Start;
    double _readAt;
    int _id;
    string _via = "";
    long _openedAt;
    Task? _reading;
    IDisposable? _tick, _closer, _paint, _settle;

    static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();
    static string? Str(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double? Num(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    static bool Is(JsonElement o, string k, JsonValueKind kind) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) && v.ValueKind == kind;
    static CommandResult Done(bool changed = false, string? say = null) => CommandResult.Success(El(new JsonObject { ["changed"] = changed, ["say"] = say }));

    /// The window is up (an open was asked for and it has not gone).
    bool Open => _up;

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _clock = (_given ?? _configured)?.Clock ?? new HostClock();
        _test = ctx.Flags.Test;
        if (_test && ((_given ?? _configured)?.TestDisplays ?? Environment.GetEnvironmentVariable(TestDisplaysEnv)) is { Length: > 0 } made) {
            try { _madeUp = JsonDocument.Parse(made).RootElement.Clone(); ctx.Log("a --test run with made-up displays: never the helper's answer"); }
            catch (JsonException) { ctx.Log("the made-up displays could not be read; the helper is asked"); }
        }
        _st = _st with { On = ctx.Enabled };

        ctx.Replay(StateEvent, () => El(StateOf()));
        Command("ready", a => {
            bool ok = !Is(a, "ok", JsonValueKind.False);
            _popupWhy = ok ? null : $"the Project pop-up {Str(a, "why") ?? "did not load"}, so Win+P is Windows' own";
            Judge();
            return CommandResult.Success(El(StateOf()));
        });
        Command("state", _ => CommandResult.Success(El(StateOf())));
        Command("open", a => OpenPopup(Str(a, "via") is { } v ? (v == "tile" ? "the Project tile" : "a page") : "a page"));
        Command("painted", a => { Painted(a); return Done(); });
        Command("failed", a => { Failed(Str(a, "why") ?? "did not load"); return Done(); });
        Command("move", Move);
        ctx.Command("pick", async c => await PickAsync(Str(c.Args, "mode")).ConfigureAwait(true));
        ctx.Command("keep", async _ => await FinishAsync(true).ConfigureAwait(true));
        ctx.Command("revert", async _ => await FinishAsync(false).ConfigureAwait(true));
        ctx.Command("close", async c => await CloseAsync(Str(c.Args, "why")).ConfigureAwait(true));
        ctx.Command("refresh", async _ => { await ReadAsync("asked").ConfigureAwait(true); return CommandResult.Success(El(StateOf())); });
        ctx.Command("cast", async _ => await CastAsync().ConfigureAwait(true));
        // a display came, went or changed its size (the App watches)
        Command("displays", a => { _ = ReadAsync("a display changed"); return Done(); });

        ctx.Platform.OnReady(() => _clock.Later(TimeSpan.FromMilliseconds(_test ? 50 : FirstReadMs), () => _ = ReadAsync("the first read")));
        ctx.Platform.On("sysdisplay", e => Settled(e.Body));
        ctx.OnEnabled(on => {
            _st = _st with { On = on };
            if (!on) { if (_st.Phase == "confirm") _ = FinishAsync(false); else Destroy(); }
            else if (_popupWhy != null && _popupWhy != NoPopup) { _popupWhy = null; Judge(); }   // off and on again tries again
            Emit();
        });
        ctx.OnChord("Win+P", chord => { var r = OpenPopup("Win+P"); if (!r.Ok) { _ctx.Log("Win+P handed to Windows"); _ = WindowsAsync("win+p"); } });
        Judge();
        Emit();
        return ValueTask.CompletedTask;
    }

    void Command(string verb, Func<JsonElement, CommandResult> run) => _ctx.Command(verb, c => new ValueTask<CommandResult>(run(c.Args)));

    void Judge() { if (!_stopped) _ctx.Health(_popupWhy == null, _popupWhy ?? ReadyWords); }

    // ---- the state ----

    static JsonNode? Read(ProjectRead? r) => r == null ? null : new JsonObject {
        ["current"] = r.Current, ["reason"] = r.Reason,
        ["available"] = r.Available == null ? null : new JsonArray(r.Available.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
        ["unavailable"] = new JsonObject(r.Unavailable.Select(p => new System.Collections.Generic.KeyValuePair<string, JsonNode?>(p.Key, p.Value))),
        ["connected"] = r.Connected, ["connectedWhy"] = r.ConnectedWhy,
    };

    JsonObject StateOf()
    {
        double now = _clock.NowMs;
        var v = ProjectCore.View(_st, now);
        return new JsonObject {
            ["on"] = _st.On, ["ready"] = _popupWhy != NoPopup, ["ok"] = _popupWhy == null, ["read"] = Read(_st.Read), ["readAt"] = _readAt, ["readError"] = _st.ReadError,
            ["phase"] = _st.Phase, ["sel"] = _st.Sel, ["open"] = Open, ["id"] = _id, ["primary"] = _primary, ["test"] = _test,
            ["confirm"] = _st.Confirm is { } c ? new JsonObject { ["token"] = c.Token, ["to"] = c.To, ["from"] = c.From, ["dry"] = c.Dry, ["leftMs"] = Math.Max(0, c.EndsAt - now) } : null,
            ["title"] = v.Title, ["note"] = v.Note, ["noteWarn"] = v.NoteWarn, ["left"] = v.Left, ["text"] = v.Text,
            ["rows"] = new JsonArray(v.Rows.Select(r => (JsonNode?)new JsonObject {
                ["id"] = r.Id, ["label"] = r.Label, ["help"] = r.Help, ["disabled"] = r.Disabled, ["why"] = r.Why, ["current"] = r.Current, ["sel"] = r.Sel }).ToArray()),
        };
    }

    void Emit()
    {
        if (_stopped) return;
        try { _ctx.Broadcast(StateEvent, El(StateOf())); }
        catch (Exception ex) { _ctx.Log($"the state did not go out ({ex.GetType().Name})"); }
    }

    // ---- the read: one at a time, never waited for by an open ----

    Task ReadAsync(string why)
    {
        if (_stopped) return Task.CompletedTask;
        if (_reading is { IsCompleted: false } r) return r;
        if (!_ctx.Platform.Status.Ready) { _st = _st with { ReadError = Starting }; Emit(); return Task.CompletedTask; }
        return _reading = ReadNowAsync(why);
    }

    async Task ReadNowAsync(string why)
    {
        PlatformReply r = _madeUp is { } made ? PlatformReply.Success(made)
            : await _ctx.Platform.CallAsync("sysdisplay.project", new JsonObject(), TimeSpan.FromMilliseconds(3000)).ConfigureAwait(true);
        if (_stopped) return;
        if (r.Ok && ProjectRead.Of(r.Result) is { } rd) {
            _readAt = _clock.NowMs;
            _st = _st with { Read = rd, ReadError = null };
            if (_st.Sel is { } s && ProjectCore.WhyNot(rd, s) != null) _st = _st with { Sel = ProjectCore.StartSel(rd) };
            Adopt(rd);
        }
        else {
            _st = _st with { ReadError = ProjectCore.PlainError(r.Error) };
            _ctx.Log($"the display read failed ({why}; {r.Outcome})");
        }
        Emit();
    }

    /// A switch whose answer was lost (the helper was slow) but which is on trial in the helper: ask the question for it,
    /// so the count the user sees is the one that is really running.
    void Adopt(ProjectRead rd)
    {
        if (_lastBefore == null || _st.Phase != "choose" || rd.Pending is not { Kind: "topology" } p) return;
        _ctx.Log("a switch whose answer was late is waiting for its answer");
        Ask(new ProjectConfirm(p.Token, rd.Current ?? "", _lastBefore, _clock.NowMs + p.RevertsInMs, false));
    }

    // ---- open and close ----

    CommandResult OpenPopup(string via)
    {
        if (_stopped) return CommandResult.Fail(StoppedWords);
        if (!_ctx.Enabled) return CommandResult.Fail(OffWords);
        if (_popupWhy != null) return CommandResult.Fail(CouldNotOpen);
        if (Open) {
            if (_st.Phase == "choose") { _st = _st with { Sel = ProjectCore.Next(_st.Read, _st.Sel, 1), Note = null, NoteWarn = false }; Emit(); }
            return Done(say: "already open");
        }
        _up = true; _painted = false; _via = via; _openedAt = _clock.NowMs; _id++; _lastBefore = null;
        // a window that died while a change was on trial: the question is still open, so it is asked again
        bool asking = _st.Confirm is { } c && c.EndsAt > _clock.NowMs;
        _primary = asking;
        _st = _st with { Phase = asking ? "confirm" : "choose", Confirm = asking ? _st.Confirm : null, Sel = ProjectCore.StartSel(_st.Read), Note = null, NoteWarn = false };
        if (asking) Tick();
        int id = _id;
        _paint = _clock.Later(TimeSpan.FromMilliseconds(_test ? TestPaintMs : PaintMs), () => { if (_up && !_painted && id == _id) Late(); });
        Emit();
        return Done();
    }

    void Painted(JsonElement a)
    {
        if (!Open || _painted) return;
        _painted = true;
        _paint?.Dispose(); _paint = null;
        string N(string k) => Num(a, k) is double d ? Math.Round(d).ToString(System.Globalization.CultureInfo.InvariantCulture) : "?";
        string kb = Is(a, "keyboard", JsonValueKind.False) ? "; it could not take the keyboard, so click a choice" : "";
        _ctx.Log($"opened (cold) via {_via}: shown {N("shownMs")}, painted {N("paintedMs")}, interactive {_clock.NowMs - _openedAt} ms{kb}");
        _ = ReadAsync("after the paint");
    }

    /// The window crashed, did not load or could not be made. A change on trial is left alone: the helper's own timer runs.
    void Failed(string why)
    {
        _ctx.Log($"the pop-up failed: {why}; Win+P goes back to Windows until it is fixed");
        bool asked = Open && !_painted;
        _popupWhy = $"the Project pop-up {why}, so Win+P is Windows' again";
        Destroy();
        Judge();
        // the press that asked for it must not end in nothing; the chord is handed back first
        if (asked) _clock.Later(TimeSpan.FromMilliseconds(HandoverMs), () => _ = WindowsAsync("win+p"));
    }

    /// <summary>Not painted within <see cref="PaintMs"/> (PKG-048): the pop-up goes and Windows' own opens, as after a failure.
    /// Being late once is no fault that lasts, so the next Win+P after <see cref="SlowBackMs"/> is Mantle's again.</summary>
    void Late()
    {
        Failed("did not come up in time");
        string? why = _popupWhy;
        _clock.Later(TimeSpan.FromMilliseconds(SlowBackMs), () => {
            if (_stopped || !ReferenceEquals(_popupWhy, why)) return;   // something else is wrong by now, or it was switched off and on
            _popupWhy = null;
            _ctx.Log("Win+P is Mantle's again");
            Judge(); Emit();
        });
    }

    /// The press goes to Windows, once. When that opens nothing either, the user is told: a press never ends in nothing.
    async Task WindowsAsync(string combo)
    {
        if (_stopped) return;
        PlatformReply r;
        if (_test) {
            _ctx.Log($"test run: would press {combo} for Windows' own");
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(TestFailEnv))) return;
            r = PlatformReply.Fail(PlatformOutcome.Failed, "a made-up refusal");
        }
        else r = await _ctx.Platform.CallAsync("keys", new JsonObject { ["combo"] = combo }, TimeSpan.FromMilliseconds(3000)).ConfigureAwait(true);
        if (_stopped) return;
        if (r.Ok) { _ctx.Log("Windows' Project panel was opened instead"); return; }
        _ctx.Log($"Windows' Project panel did not open either ({r.Outcome}: {r.Error})");
        Notice(NothingOpened, r.Outcome == PlatformOutcome.Failed ? KeysRefused : KeysNoAnswer);   // the helper's own words are for the log
    }

    void Notice(string text, string reason) => _ctx.Broadcast(NoticeEvent, El(new JsonObject {
        ["did"] = OnTop.OnTopToast.LookDid, ["tone"] = "warn", ["text"] = text, ["reason"] = reason,
    }));

    void Destroy()
    {
        _closer?.Dispose(); _closer = null;
        _tick?.Dispose(); _tick = null;
        _paint?.Dispose(); _paint = null;
        _up = false; _primary = false; _lastBefore = null;
        _st = _st with { Phase = "closed", Note = null, NoteWarn = false };
        Emit();
    }

    void CloseSoon(string say, bool warn = false)
    {
        _tick?.Dispose(); _tick = null;
        _settle?.Dispose(); _settle = null;
        _st = _st with { Confirm = null };
        if (!Open) { Destroy(); return; }
        _st = _st with { Phase = "done", Note = say, NoteWarn = warn };
        _closer?.Dispose();
        _closer = _clock.Later(TimeSpan.FromMilliseconds(DoneMs), Destroy);
        Emit();
    }

    async Task<CommandResult> CloseAsync(string? why)
    {
        if (!Open) return Done();
        // clicking away closes only a pop-up that has been seen and is still choosing
        if (why == "blur" && (!_painted || _st.Phase != "choose")) return Done(say: "left open");
        if (_st.Phase == "confirm") return await FinishAsync(false).ConfigureAwait(true);
        if (_st.Phase == "applying") return Done(say: "left open");
        Destroy();
        return Done();
    }

    // ---- choosing ----

    CommandResult Move(JsonElement a)
    {
        if (!Open || _st.Phase != "choose") return CommandResult.Fail("not choosing");
        string? to = Str(a, "to");
        string sel = to switch {
            "home" => ProjectCore.End(_st.Read, false),
            "end" => ProjectCore.End(_st.Read, true),
            null => ProjectCore.Next(_st.Read, _st.Sel, Num(a, "step") is < 0 ? -1 : 1),
            _ => ProjectCore.Mode(to) != null && ProjectCore.WhyNot(_st.Read, to) == null ? to : _st.Sel ?? "internal",
        };
        if (sel != _st.Sel || _st.Note != null) { _st = _st with { Sel = sel, Note = null, NoteWarn = false }; Emit(); }
        return Done();
    }

    async Task<CommandResult> PickAsync(string? mode)
    {
        if (ProjectCore.Mode(mode) is not { } m) return CommandResult.Fail("That is not one of the four choices");
        if (_st.Phase == "confirm") return CommandResult.Fail("Keep or put back the last change first");
        if (_st.Phase != "choose") return CommandResult.Fail(_stopped || !Open ? StoppedWords : "A change is already on its way");
        if (ProjectCore.WhyNot(_st.Read, m.Id) is { } grey) {
            _st = _st with { Note = grey, NoteWarn = true }; Emit();
            return CommandResult.Fail(grey);
        }
        if (_st.Read?.Current == m.Id) { Destroy(); return Done(); }

        string? from = _st.Read?.Current;
        _ctx.Log($"{m.Id} was picked");
        _lastBefore = null;
        _st = _st with { Phase = "applying", Sel = m.Id, Note = null, NoteWarn = false };
        Emit();
        PlatformReply r = _madeUp != null ? PlatformReply.Success(El(new JsonObject { ["dryRun"] = true })) : await _ctx.Platform.CallAsync("sysdisplay.topology",
            new JsonObject { ["mode"] = m.Id, ["keepWithinMs"] = ProjectCore.KeepMs, ["dryRun"] = _test }, TimeSpan.FromMilliseconds(10000)).ConfigureAwait(true);
        if (_stopped) return CommandResult.Fail(StoppedWords);   // the helper's own timer puts it back
        if (!r.Ok) {
            _ctx.Log($"a switch was refused ({r.Outcome})");
            string say = "The layout did not change: " + ProjectCore.PlainError(r.Error);
            BackToChoice(say);
            _lastBefore = from ?? "";
            _ = ReadAsync("after a refusal");
            return CommandResult.Fail(say);
        }
        // sidecar/SysDisplay.cs names a dry run's refusal wouldRefuse; project.js looked for refused and missed it
        string? refused = Str(r.Result, "wouldRefuse") ?? Str(r.Result, "refused") ?? (Is(r.Result, "refused", JsonValueKind.True) ? Str(r.Result, "reason") ?? "Windows gave no reason" : null);
        if (_test && refused is { Length: > 0 }) {
            string say = $"Windows would not take {m.Label}: {refused}";
            BackToChoice(say);
            return CommandResult.Fail(say);
        }
        if (Is(r.Result, "changed", JsonValueKind.False) && !_test) { Destroy(); _ = ReadAsync("nothing changed"); return Done(); }
        string? token = _test ? "dry-run" : Str(r.Result, "token");
        if (token == null) {
            // switched, but nothing to keep it by: the helper gave no way to answer, so say what is so
            _ctx.Log("a switch came back with nothing to keep it by");
            CloseSoon($"Switched to {m.Label}");
            _ = ReadAsync("after a switch");
            return Done(true);
        }
        Ask(new ProjectConfirm(token, m.Id, Str(r.Result, "before") ?? from, _clock.NowMs + (Num(r.Result, "keepWithinMs") ?? ProjectCore.KeepMs), _test));
        Emit();
        return Done(!_test);
    }

    void BackToChoice(string say)
    {
        _st = _st with { Phase = Open ? "choose" : "closed", Note = say, NoteWarn = true };
        Emit();
    }

    // ---- the keep question ----

    void Ask(ProjectConfirm c)
    {
        _lastBefore = null;
        _primary = !c.Dry;   // the screen the pop-up was on may be gone
        _st = _st with { Phase = Open ? "confirm" : "closed", Confirm = c, Note = null, NoteWarn = false };
        Tick();
    }

    /// Only the count on screen. When it is over the helper has the word (its sysdisplay event); a dry run just ends.
    void Tick()
    {
        _tick?.Dispose();
        _tick = _clock.Later(TimeSpan.FromMilliseconds(TickMs), () => {
            _tick = null;
            if (_stopped || _st.Confirm is not { } c) return;
            bool over = c.EndsAt <= _clock.NowMs;
            if (over && c.Dry) { CloseSoon("Test run: it would have switched back now"); return; }
            Emit();
            if (!over) { Tick(); return; }
            _settle ??= _clock.Later(TimeSpan.FromMilliseconds(SettleMs), () => { _settle = null; _ = NoWordAsync(c); });
        });
    }

    /// The count ended and the helper said nothing: look, and say what is so. Never a second put-back.
    async Task NoWordAsync(ProjectConfirm c)
    {
        if (_stopped || !ReferenceEquals(_st.Confirm, c)) return;
        await ReadAsync("the count ended without an answer").ConfigureAwait(true);
        if (_stopped || !ReferenceEquals(_st.Confirm, c)) return;
        bool back = _st.ReadError == null && _st.Read?.Pending == null && _st.Read?.Current == c.From;
        CloseSoon(back ? "No answer, so your display settings were put back" : "Mantle could not check that your displays switched back. Press Win+P to choose again", !back);
    }

    async Task<CommandResult> FinishAsync(bool keep)
    {
        if (_st.Confirm is not { } c || _st.Phase != "confirm") return CommandResult.Fail("No change is waiting");
        if (c.Dry) {
            string dry = keep ? "Test run: kept (nothing changed)" : "Test run: put back (nothing changed)";
            CloseSoon(dry);
            return Done(say: dry);
        }
        _tick?.Dispose(); _tick = null;
        _st = _st with { Phase = "applying" };
        Emit();
        PlatformReply r = await _ctx.Platform.CallAsync(keep ? "sysdisplay.keep" : "sysdisplay.revert", new JsonObject { ["token"] = c.Token }, TimeSpan.FromMilliseconds(10000)).ConfigureAwait(true);
        if (_stopped) return CommandResult.Fail(StoppedWords);
        _ = ReadAsync(keep ? "after keep" : "after put back");
        if (!r.Ok) {
            string why = ProjectCore.PlainError(r.Error);
            _ctx.Log($"{(keep ? "keep" : "put back")} was refused ({r.Outcome})");
            // the helper's event may have settled it (and said so) while this call was on its way
            if (ReferenceEquals(_st.Confirm, c)) CloseSoon((keep ? "It could not be kept: " : "It could not be put back: ") + why, true);
            return CommandResult.Fail(why);
        }
        string say = keep ? "Kept" : "Put back to " + ProjectCore.LabelOf(c.From);
        CloseSoon(say);
        return Done(!keep, say);
    }

    /// The helper settled a change: its own timer ran out, or it was kept or put back from somewhere else (Settings).
    void Settled(JsonElement e)
    {
        string? what = Str(e, "what");
        if (what is not ("kept" or "reverted")) return;
        if (_st.Confirm is { Dry: false } c && Str(e, "token") == c.Token && _st.Phase != "applying") {
            if (what == "kept") CloseSoon("Kept");
            else if (Is(e, "ok", JsonValueKind.False)) CloseSoon("Mantle could not switch back: " + ProjectCore.PlainError(Str(e, "reason"), "Windows refused"), true);
            else CloseSoon("No answer, so your display settings were put back");
        }
        _ = ReadAsync("a change settled");
    }

    // ---- Cast: Windows' own panel (there is no public way to start screen casting) ----

    async Task<CommandResult> CastAsync()
    {
        bool gone = Open && _st.Phase == "choose";   // nobody is left to hear the result, so a failure is said in a notice
        if (gone) Destroy();
        if (_test) {
            _ctx.Log("test run: would open Windows' Cast panel (Win+K)");
            return Done(say: "test run: would open Windows' Cast panel (Win+K)");
        }
        if (!_ctx.Platform.Status.Ready) {
            if (gone) Notice(CastNothing, CastStarting);
            return CommandResult.Fail(Starting + "; press Win+K for Windows' Cast panel");
        }
        PlatformReply r = await _ctx.Platform.CallAsync("keys", new JsonObject { ["combo"] = "win+k" }, TimeSpan.FromMilliseconds(3000)).ConfigureAwait(true);
        if (!_stopped) {
            _ctx.Log(r.Ok ? "Windows' Cast panel was opened" : $"Windows' Cast panel did not open ({r.Outcome}: {r.Error})");
            if (!r.Ok && gone) Notice(CastNothing, r.Outcome == PlatformOutcome.Failed ? CastRefused : CastNoAnswer);
        }
        return r.Ok ? Done() : CommandResult.Fail($"Windows' Cast panel did not open ({ProjectCore.PlainError(r.Error)}); press Win+K");
    }

    public async ValueTask StopAsync(FeatureStop stop)
    {
        var c = _st.Confirm;
        if (c is { Dry: false })
            await _ctx.Platform.CallAsync("sysdisplay.revert", new JsonObject { ["token"] = c.Token }, TimeSpan.FromMilliseconds(2000)).ConfigureAwait(true);
        _st = _st with { Confirm = null, On = false };
        Destroy();
        _settle?.Dispose(); _settle = null;
        _stopped = true;
        _ctx.Log($"stopped ({stop.Reason}); Win+P is Windows' own again");
    }
}
