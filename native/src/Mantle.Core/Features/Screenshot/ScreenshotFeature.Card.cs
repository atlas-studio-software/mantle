using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Ocr;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Screenshot;

// The commit and the card. THE COPY GOES FIRST: shot.copy cuts the frozen frame straight onto the clipboard (no PNG), and
// an automatic save queues right behind it, so the clipboard never waits for the file. THE FRAME IS HELD while the card is
// up, because its Save cuts the same frame for the same box; it is released when the card goes, whoever sends it away.
public sealed partial class ScreenshotFeature
{
    /// <summary>The card on screen. Grab 0 = a card with no picture (text, a note).</summary>
    sealed class Held
    {
        public required int Seq;
        public int Grab;
        public PxRect Box;
        public string Name = "";
        public ShotCardFacts Facts = null!;
        public Task<CommandResult>? Saving;
        public IDisposable? Backstop;
    }

    Held? _held;

    int TestCardMs => int.TryParse(Env(TestCardVar), out var v) && v > 0 ? v : 0;

    ShotSaveDir SaveTarget()
    {
        string? set = _ctx.Settings.TryGet(Shot.SaveDirKey, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return ShotWords.SaveDir(_test, Env(TestDirVar), set, _folder, _folderKnown, _folderReason, _tmp);
    }

    bool AutoSave => _ctx.Settings.TryGet(Shot.AutoSaveKey, out var v) && v.ValueKind == JsonValueKind.True;

    async Task<CommandResult> CommitAsync(CommandCall c)
    {
        var a = c.Args;
        if (For(c) is not { Grab: { } g } s || ShotReplies.Int(a, "grab") != g.Id) return Fail(ShotWords.NotOpen);
        var box = new PxRect(ShotReplies.Int(a, "x"), ShotReplies.Int(a, "y"), ShotReplies.Int(a, "w"), ShotReplies.Int(a, "h"));
        if (!RegionGeometry.IsCapture(box)) return Fail(ShotWords.Empty);
        string mode = ShotReplies.Str(a, "mode") ?? Shot.Rect, via = ShotReplies.Str(a, "via") ?? "pointer";

        if (mode == Shot.Text)
        {
            End("captured (Copy text)");
            var o = await _ocr.CopyTextAsync(s.Seq, g.Id, new OcrRect(box.X, box.Y, box.W, box.H), via, () => new ValueTask(ReleaseAsync(s.Seq, g.Id))).ConfigureAwait(true);
            var card = ShotCards.Text(s.Seq, o, TestCardMs);
            if (!_stopped && !Passed(s.Seq)) ShowCard(new Held { Seq = s.Seq }, WithOwed(card));
            else if (card.Warn != null) Owe(s.Seq, "not copied");
            return CommandResult.Success();
        }
        if (ShotReplies.Bool(a, "record")) return await RecordAsync(s, g, box, a, via).ConfigureAwait(true);

        long t0 = _clock.Time.GetTimestamp();
        End("captured");
        var h = new Held { Seq = s.Seq, Grab = g.Id, Box = box, Name = RegionGeometry.ScreenshotName(LocalNow) + ".png" };
        var to = AutoSave ? SaveTarget() : null;
        var copyArgs = ShotReplies.Area(g.Id, box);
        if (_test) copyArgs["dryRun"] = true;
        var copying = _ctx.Platform.CallAsync("shot.copy", copyArgs, CopyTimeout);
        var saving = to?.Dir != null ? SendSave(h, to.Dir) : default(ValueTask<PlatformReply>?);
        _ = RememberAsync(mode);   // a file write: after the two that the user waits for

        var cp = await copying.ConfigureAwait(true);
        double copyMs = Since(t0);
        string? copyError = cp.Ok ? null : OcrWords.MissingCommand(cp.Error) ? ShotWords.CopyMissing : cp.Error;
        ShotSaved? saved = null;
        string? saveError = to is { Dir: null } ? to.Why : null;
        if (saving is { } sv)
        {
            var r = await sv.ConfigureAwait(true);
            if (r.Ok) saved = ShotReplies.Saved(r.Result); else saveError = r.Error;
        }
        var copied = cp.Ok ? ShotReplies.Copied(cp.Result) : null;
        int w = saved?.W ?? copied?.W ?? box.W, ht = saved?.H ?? copied?.H ?? box.H;
        h.Facts = new ShotCardFacts(s.Seq, w, ht, ShotCards.Pieces(g.Monitors, box), copyError, saveError, saved);

        _ctx.Log($"#{s.Seq}: "
            + (saved != null ? ShotWords.SavedPart(saved, OcrWords.NoPaths(to!.Why)) : to != null ? $"NOT saved ({OcrWords.NoPaths(saveError)})" : "not saved (only copied; the card offers Save)")
            + $"; {(copyError == null ? "copied" : $"NOT copied ({OcrWords.NoPaths(copyError)})")}; {copyMs:0} ms after the selection ({mode}, {via}); card {Since(t0):0} ms "
            + $"(copy {(copied != null ? $"{copied.TotalMs:0}" : "-")} ms in the sidecar{(saved != null ? $", save {saved.TotalMs:0}" : "")})");

        // A new press (or the switch) while the file was written: this capture has no card, so nothing holds its frame.
        // What failed is said all the same, on the next capture's card or when that one is cancelled.
        if (_stopped || Passed(s.Seq) || !_ctx.Enabled) {
            if (copyError != null || saveError != null) Owe(h.Seq, copyError == null ? "not saved" : saveError == null ? "not copied" : "not copied or saved");
            if (!_stopped) await ReleaseAsync(h.Seq, h.Grab).ConfigureAwait(true);
            return CommandResult.Success();
        }
        ShowCard(h, WithOwed(ShotCards.Picture(h.Facts, TestCardMs)));
        return CommandResult.Success();
    }

    /// A failure whose capture had no card of its own: a newer one was open, or on its card, when it came.
    string? _owed;

    /// A newer capture is open or has its card up already.
    bool Passed(int seq) => _s != null || _held is { } h && h.Seq > seq;

    static string OwedWords(string what) => $"The capture before this was {what}.";

    void Owe(int seq, string what)
    {
        if (_stopped) return;
        _owed = what;
        if (_s == null) PayOwed(seq);
    }

    void PayOwed(int seq)
    {
        if (_owed is not { } o) return;
        _owed = null;
        ShowNote(seq, "Capture " + o, OwedWords(o) + " Take it again.");
    }

    ShotCard WithOwed(ShotCard c)
    {
        if (_owed is not { } o) return c;
        _owed = null;
        return c with { Warn = c.Warn == null ? OwedWords(o) : $"{c.Warn} {OwedWords(o)}" };
    }

    async Task RememberAsync(string mode)
    {
        if (!ShotWords.Remembered(mode) || Mode() == mode) return;
        var r = await _ctx.Settings.SetAsync(Shot.ModeKey, JsonValue.Create(mode)).ConfigureAwait(true);
        if (!r.Ok) _ctx.Log($"the mode could not be remembered: {OcrWords.NoPaths(r.Reason)}");
    }

    async Task<CommandResult> RecordAsync(Session s, ShotGrab g, PxRect box, JsonElement a, string via)
    {
        // The overlay goes first: the recording must not start with it in the picture.
        await GoneAsync(s).ConfigureAwait(true);
        await ReleaseAsync(s.Seq, g.Id).ConfigureAwait(true);
        if (_stopped || _s != null)
        {
            const string over = "a new capture was opened first";
            _ctx.Log($"#{s.Seq}: not recorded: {(_stopped ? "Screenshots stopped" : over)}");
            return Fail(over);
        }
        var why = RecordState() is { Available: false } r ? r.Why : null;
        if (why == null)
        {
            try { why = await _h.Recorder!.StartAsync(new PickResult(box, ShotReplies.Str(a, "kind") ?? "area", ShotReplies.Handle(a, "hwnd"), via)).ConfigureAwait(true); }
            catch (Exception e) { why = "that did not work: " + PlatformWords.Why(e); }
        }
        if (why == null) { _ctx.Log($"#{s.Seq}: handed {box.W}x{box.H} to the screen recorder"); return CommandResult.Success(); }
        why = OcrWords.PlainError(why);
        _ctx.Log($"#{s.Seq}: the recording did not start ({OcrWords.NoPaths(why)})");
        if (!_stopped && _s == null) ShowNote(s.Seq, "Recording not started", ShotWords.Cap(why));
        return Fail(why);
    }

    /// <summary>Ends the capture and waits until the overlay says it is off the screen. An overlay that does not say so in time is
    /// not waited for: a recording that starts with a moment of the overlay in it is better than none.</summary>
    async Task GoneAsync(Session s)
    {
        var gone = new TaskCompletionSource<bool>();
        _leaving = (s.Seq, gone);
        long t0 = _clock.Time.GetTimestamp();
        using (_clock.Later(GoneTimeout, () => gone.TrySetResult(false)))
        {
            End(Shot.Recording);
            if (await gone.Task.ConfigureAwait(true)) _ctx.Log($"#{s.Seq}: the overlay was off the screen after {Since(t0):0} ms");
            else _ctx.Log($"#{s.Seq}: the overlay did not say it was gone within {GoneTimeout.TotalSeconds:0} s; recording without its word");
        }
        if (_leaving is { } l && l.Seq == s.Seq) _leaving = null;
    }

    // ---- the card ----------------------------------------------------------------------------------------------------

    void ShowNote(int seq, string title, string note) => ShowCard(new Held { Seq = seq }, ShotCards.Note(seq, title, note, TestCardMs));

    void ShowCard(Held h, ShotCard card)
    {
        if (_stopped) return;
        if (_held != h && Unheld() is { Grab: not 0 } old) _ = ReleaseAsync(old.Seq, old.Grab);
        _held = h;
        Arm(h, card.LifeMs + ShotCards.BackstopGraceMs);
        Send(Shot.CardEvent, card);
    }

    /// <summary>The card surface times its own card out and says so. This only makes sure a frame is never held for good.</summary>
    void Arm(Held h, int ms)
    {
        h.Backstop?.Dispose();
        h.Backstop = _clock.Later(TimeSpan.FromMilliseconds(ms), () => { if (_held == h) { _ctx.Log($"#{h.Seq}: {ShotWords.Backstop}"); Park(ShotWords.Backstop); } });
    }

    Held? Unheld()
    {
        var h = _held;
        _held = null;
        h?.Backstop?.Dispose();
        return h;
    }

    void Park(string why)
    {
        if (Unheld() is not { } h) return;
        Send(Shot.CardClearEvent, new ShotCardClear(h.Seq, why));
        if (h.Grab != 0) _ = ReleaseAsync(h.Seq, h.Grab);
    }

    ValueTask<PlatformReply> SendSave(Held h, string dir)
    {
        var args = ShotReplies.Area(h.Grab, h.Box);
        args["dir"] = dir;
        args["name"] = h.Name;
        return _ctx.Platform.CallAsync("shot.save", args, SaveTimeout);
    }

    async Task<CommandResult> SaveAsync(Held h)
    {
        long t0 = _clock.Time.GetTimestamp();
        if (h.Facts.SaveError != null)
        {
            // tried again: the last try's "Not saved" is not true of this one, so it does not stand next to "Saving…"
            h.Facts = h.Facts with { SaveError = null, OpenError = null };
            if (_held == h) ShowCard(h, Extended(h, ShotCards.AfterFailMs));
        }
        var to = SaveTarget();
        string? why = to.Dir == null ? to.Why : null;
        ShotSaved? saved = null;
        if (to.Dir != null)
        {
            var r = await SendSave(h, to.Dir).ConfigureAwait(true);
            if (r.Ok) saved = ShotReplies.Saved(r.Result); else why = r.Error;
        }
        _ctx.Log($"#{h.Seq}: Save (card): " + (saved != null ? $"{ShotWords.SavedPart(saved, OcrWords.NoPaths(to.Why))}, {Since(t0):0} ms" : $"NOT saved ({OcrWords.NoPaths(why)})"));
        h.Facts = h.Facts with { File = saved ?? h.Facts.File, JustSaved = saved != null, SaveError = saved != null ? null : why ?? OcrWords.NoReason, OpenError = null };
        if (_held == h) ShowCard(h, Extended(h, saved != null ? ShotCards.AfterSaveMs : ShotCards.AfterFailMs));
        return saved != null ? CommandResult.Success(El(new JsonObject { ["saved"] = true })) : Fail(OcrWords.PlainError(why));
    }

    ShotCard Extended(Held h, int ms) => ShotCards.Picture(h.Facts) with { LifeMs = TestCardMs > 0 ? TestCardMs : ms };

    static JsonElement El(JsonObject o) => JsonDocument.Parse(o.ToJsonString()).RootElement.Clone();

    Held? HeldFor(CommandCall c) => _held is { } h && ShotReplies.Int(c.Args, "seq") == h.Seq ? h : null;

    void CardCommands()
    {
        _ctx.Command(Shot.CardSaveCmd, async c => {
            if (HeldFor(c) is not { } h) return Fail(ShotWords.NotOnCard);
            if (h.Grab == 0) return Fail(ShotWords.FrameGone);
            if (h.Facts.File != null) return CommandResult.Success(El(new JsonObject { ["saved"] = true, ["already"] = true }));
            var t = h.Saving ??= SaveAsync(h);   // a double click shares the one save
            try { return await t.ConfigureAwait(true); }
            finally { if (h.Saving == t) h.Saving = null; }
        });
        _ctx.Command(Shot.CardOpenCmd, c => FromFile(c, (h, path) => OpenFor(h, _h.OpenFile, path, "the picture")));
        _ctx.Command(Shot.CardFolderCmd, c => FromFile(c, (h, path) => OpenFor(h, _h.ShowInFolder, path, "the folder")));
        _ctx.Command(Shot.CardCopyPathCmd, c => FromFile(c, async (h, path) => {
            if (_test) { _ctx.Log($"#{h.Seq}: --test: the path was not put on the clipboard"); return null; }
            try { await _text.WriteTextAsync(path).ConfigureAwait(true); return null; }
            catch (Exception e) { return PlatformWords.Why(e); }
        }));
        _ctx.Command(Shot.CardDismissCmd, c => {
            if (HeldFor(c) == null) return Ok(false, ShotWords.NotOnCard);
            Park("dismissed");
            return Ok(true, "");
        });
        _ctx.Command(Shot.CardHoldCmd, c => {
            if (HeldFor(c) is not { } h) return Ok(false, ShotWords.NotOnCard);
            Arm(h, ShotReplies.Bool(c.Args, "held") ? ShotCards.HoldMs : Math.Clamp(ShotReplies.Int(c.Args, "left"), 0, ShotCards.HoldMs) + ShotCards.BackstopGraceMs);
            return Ok(true, "");
        });
    }

    async ValueTask<CommandResult> FromFile(CommandCall c, Func<Held, string, Task<string?>> act)
    {
        if (HeldFor(c) is not { } h || h.Facts?.File is not { Path.Length: > 0 } f) return Fail(ShotWords.NothingSaved);
        var err = await act(h, f.Path).ConfigureAwait(true);
        return err == null ? CommandResult.Success() : Fail(OcrWords.PlainError(err));
    }

    async Task<string?> OpenFor(Held h, Func<string, ValueTask<string?>>? open, string path, string what)
    {
        if (_test) { _ctx.Log($"#{h.Seq}: --test: {what} was not opened"); return null; }
        var err = !File.Exists(path) ? "the file is not there any more" : await OpenAsync(open, path).ConfigureAwait(true);
        if (err == null) return null;
        _ctx.Log($"#{h.Seq}: {what} did not open ({OcrWords.NoPaths(err)})");
        h.Facts = h.Facts with { OpenError = err };
        if (_held == h) ShowCard(h, Extended(h, ShotCards.AfterFailMs));
        return err;
    }
}
