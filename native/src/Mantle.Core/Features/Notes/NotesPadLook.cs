using System;
using System.Collections.Generic;
using System.Globalization;
using Mantle.Core.Look.Levitate;

namespace Mantle.Core.Features.Notes;

/// <summary>One note as the pad surface holds it (its session id and its text). The text stays in-process: it never goes
/// into a log, a UIA name or a tooltip other than the tab's own first line.</summary>
public sealed record PadNoteView(string Id, string Text);

/// <summary>
/// Round 3b, App half: a COPY of the pad, taken on the host thread (<see cref="NotesFeature.View"/>) and handed to the pad
/// surface on its UI thread, so the surface never reads <see cref="NotesPad"/> across threads. <see cref="Generation"/>
/// moves only when the file is read again, so the surface knows when to replace the text it is showing (never under the
/// caret while you type). <see cref="SaveDueAt"/> and <see cref="NowMs"/> are on the feature's own clock.
/// </summary>
public sealed record NotesPadView(
    IReadOnlyList<PadNoteView> Notes, string ActiveId, int Generation, bool Loaded, string? LoadError, bool ReadOnly,
    bool CanDelete, bool CanUndo, bool Dirty, bool SavedOk, long? SavedAt, string? SavedReason, string File,
    long? SaveDueAt, long NowMs, string? Refocus, bool Open, string? OutsideName = null, string? RescuedName = null);

/// <summary>
/// Round 3b, App half: what the quick notes pad says, PURE, from the Product Designer's native spec
/// apps-r3/native/NOTES-PAD.md (proto/designs b1854f3); FUNCTION from Electron master 6f5735bb ui/notes/notes.js
/// renderFoot (:118-140, SLOW_MS 700 at :28). The words, the foot line in its order, the slow-save rule and the tab's
/// words and tooltip.
/// </summary>
public static class NotesPadLook
{
    /// "Saving…" shows only for a save that is slow: unsaved this long past the autosave's due time (notes.js SLOW_MS).
    public const int SlowMs = 700;
    /// The pad shows "Opening notes…" when its copy has not come in this long.
    public const int LoadingMs = 300;
    /// This long after opening, the pad checks that it really has the keyboard (NOTE-018; notes.js FOCUS_CHECK).
    public const int KeyboardMs = 80;
    /// <summary>How often the text is asked again to take the keyboard, KeyboardMs apart, before the log says that it does not.</summary>
    public const int KeyboardAsks = 10;
    /// Typing in the find box is looked for once it rests this long (Electron ui/notes/notes.js findSoon): never on every key (NOTE-083).
    public const int FindWaitMs = 120;
    /// "Note deleted" and Undo stand for this long after a delete (NotesPad.UndoMs).
    public const int UndoMs = NotesPad.UndoMs;

    public const string Title = "Quick notes", TabsName = "Notes", TextName = "Note text";
    public const string NewNote = "New note (Ctrl+N)", Find = "Find in all notes (Ctrl+F)";
    public const string Placeholder = "Type a note. It saves as you type.", FindPlaceholder = "Find in all notes";
    public const string Prev = "Previous match (Shift+Enter)", Next = "Next match (Enter)", CloseFind = "Close find (Esc)";
    public const string Delete = "Delete this note", Deleted = "Note deleted", Undo = "Undo", TryAgain = "Try again";
    public const string Deleting = "Deleting…", NoAnswer = "Mantle did not answer; your text is kept here and tried again as you type";
    public const string Saving = "Saving…", Opening = "Opening notes…", EmptyTab = "New note";

    /// <summary>A phrase and its reason: "<phrase>: <reason>", or the phrase alone (no colon) when there is no reason (the
    /// same rule as Settings' status lines after the Product Designer's check).</summary>
    public static string Why(string phrase, string? reason) => string.IsNullOrWhiteSpace(reason) ? phrase : phrase + ": " + reason.Trim();

    public static string NotSaved(string? reason) => Why("Not saved", reason);
    /// A delete deleted.md could not keep (NOTE-074; notes.js renderFoot :122 "Not deleted: ..."); the note stays.
    public static string NotDeleted(string? reason) => Why("Not deleted", reason);
    public static string CantOpen(string? reason) => Why("Couldn't open your notes", reason);

    /// <summary>Is the save slow? Unsaved text, the last save did not fail, and <see cref="SlowMs"/> or more past the time
    /// the autosave was due. A failed save says "Not saved" instead; a pad with nothing unsaved says nothing.</summary>
    public static bool Slow(bool dirty, bool savedOk, long? dueAt, long nowMs) => dirty && savedOk && dueAt is long d && nowMs - d >= SlowMs;

    /// <summary>The foot's left side. <paramref name="Tip"/> is the notes file's path (on a warn line only);
    /// <paramref name="TryAgain"/> shows the foot's Try again; <paramref name="Undo"/> puts Undo where Delete was;
    /// <paramref name="NotSavedLine"/> is what the polite live region follows (it speaks only when this flips).</summary>
    public sealed record Foot(string Words, bool Warn, string? Tip, bool TryAgain, bool Undo, bool NotSavedLine);

    /// <summary>
    /// The foot for <paramref name="v"/> at <paramref name="nowMs"/> (the feature's clock), first match wins: no copy yet
    /// ("Opening notes…"), the file could not be read, a refused delete (<paramref name="deleteRefused"/>, until the next
    /// change), a save failed, a delete within its 8 s, a slow save, saved this session ("3 notes · Saved 9:14 PM"), else
    /// the count alone. <paramref name="clock"/> writes a save's time (null = the user's short time). Two states are the
    /// window's own, from before an answer: <paramref name="lost"/>, why the last keystroke did not reach the notes (it stands
    /// over everything but a file that was not read: that text is nowhere but on the screen), and <paramref name="deleting"/>.
    /// </summary>
    public static Foot FootOf(NotesPadView? v, long nowMs, bool undoShown, Func<long, string>? clock = null, string? deleteRefused = null, string? lost = null, bool deleting = false)
    {
        if (lost != null && v?.LoadError == null) return new(NotSaved(lost), true, v?.File, false, false, true);
        if (v == null) return new(Opening, false, null, false, false, false);
        if (v.LoadError != null) return new(CantOpen(v.LoadError), true, v.File, true, false, false);
        if (deleteRefused != null) return new(NotDeleted(deleteRefused), true, v.File, false, false, !v.SavedOk);
        if (!v.SavedOk) return new(NotSaved(v.SavedReason), true, v.File, false, false, true);
        if (deleting) return new(Deleting, false, null, false, false, false);
        if (undoShown) return new(Deleted, false, null, false, true, false);
        if (Slow(v.Dirty, v.SavedOk, v.SaveDueAt, nowMs)) return new(Saving, false, null, false, false, false);
        string n = NotesPad.Plural(v.Notes.Count, "note");
        if (v.SavedAt is long at) return new(n + " · Saved " + (clock ?? ShortTime)(at), false, null, false, false, false);
        return new(n, false, null, false, false, false);
    }

    /// A save's time in the user's short time ("9:14 PM").
    public static string ShortTime(long unixMs) =>
        DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().DateTime.ToString("t", CultureInfo.CurrentCulture);

    /// <summary>A tab: its words (the first line, at most 18 characters with the ellipsis; NotesFormat.Label), its tooltip
    /// (the whole first line, up to 120; the words themselves when not cut; none for an empty note) and whether it is the
    /// "New note" of an empty one.</summary>
    public static (string Words, string? Tip, bool Empty) TabOf(string text)
    {
        var (words, empty) = NotesPad.Tab(text);
        if (empty) return (EmptyTab, null, true);
        string full = NotesFormat.FullTitle(text, words);
        return (words, full.Length > 0 ? full : words, false);
    }

    /// A tab is never wider than this, however wide its letters are (Electron ui/notes/notes.css .tab; NOTE-033).
    public const double TabMaxDip = 150;

    /// The token a tab's words are drawn with: only the open tab has the full ink, and "New note" of a blank note stays
    /// quiet even when it is the open one (notes.css .tab.on.empty; NOTE-025).
    public static string TabInk(bool open, bool empty) => open && !empty ? "LvBarInk" : "LvBarInk2";

    /// No typing: before the first copy, over notes that were not read, and while a delete is on its way (NOTE-071).
    public static bool TypingOff(NotesPadView? v, bool deleting) => v == null || v.ReadOnly || deleting;

    /// <summary>The pad drops in from the bar: Motion.LiftIn's timings and curve, but from translateY -8 (spec: "LiftIn with
    /// its origin at the top centre, translate Y -8 to 0"); the origin is the surface's (0.5, 0).</summary>
    public static readonly Track[] DropIn =
    {
        new("opacity", 0, 1, 240, 40, LevitateTokens.EaseLift),
        new("translateY", -8, 0, 460, 20, LevitateTokens.EaseLift),
        new("scale", 0.965, 1, 460, 20, LevitateTokens.EaseLift),
    };

    /// <summary>SinkOut "back up" on close: Motion.SinkOut's timings, rising 8 instead of sinking 12.</summary>
    public static readonly Track[] RiseOut =
    {
        new("opacity", 1, 0, 200, 0, LevitateTokens.Ease),
        new("translateY", 0, -8, 300, 0, LevitateTokens.Ease),
        new("scale", 1, 0.955, 300, 0, LevitateTokens.Ease),
    };

    /// Reduced motion: opacity only, 120 ms (the spec's; Motion.Reduce would allow 160).
    public const double ReducedMs = 120;
    public static readonly Track[] ReducedIn = { new("opacity", 0, 1, ReducedMs, 0, LevitateTokens.Ease) };
    public static readonly Track[] ReducedOut = { new("opacity", 1, 0, ReducedMs, 0, LevitateTokens.Ease) };

    // ---- the notice line (the Product Designer's N4, t_420e84/t_eb6cee; Electron master 6f5735bb ui/notes/notes.js:135-139)

    /// The notice row's height, and the ✕'s name ("Hide this notice", also its tooltip).
    public const double NoticeDip = 28;
    public const string HideNotice = "Hide this notice";

    /// Electron's words as they are, joined with " · ": the outside-change copy, then the newest rescue file. FILE NAMES
    /// only (a full path is cut to its last part, like Electron's base()), never note text. Null when there is nothing to say.
    public static string? Notice(string? outsideName, string? rescuedName)
    {
        var parts = new List<string>(2);
        if (Base(outsideName) is { } o) parts.Add($"notes.md was changed outside Mantle: that version was kept as “{o}”");
        if (Base(rescuedName) is { } r) parts.Add($"Notes an earlier run could not save were kept in “{r}”");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// The notice of a copy (null without one).
    public static string? Notice(NotesPadView? v) => v == null ? null : Notice(v.OutsideName, v.RescuedName);

    /// The ✕ hides the notice until its words change (this run only): shown when there are words and they are not the hidden ones.
    public static bool NoticeShown(string? words, string? hidden) => !string.IsNullOrEmpty(words) && !string.Equals(words, hidden, StringComparison.Ordinal);

    static string? Base(string? p)
    {
        if (string.IsNullOrWhiteSpace(p)) return null;
        int i = p.LastIndexOfAny(new[] { '\\', '/' });
        var b = i < 0 ? p : p[(i + 1)..];
        return b.Length == 0 ? null : b;
    }

    /// <summary>The find row's count: "k of N" for the match stepped to (spec: "2 of 5"), "N in M notes" while none has been
    /// (<paramref name="current"/> -1: typing only counts, notes.js renderFind), "No matches" when there is none.</summary>
    public static string FindCount(IReadOnlyList<NotesFind.Hit> hits, int current) =>
        hits.Count == 0 || current < 0 ? NotesFind.Count(hits) : NotesFind.Count(hits, Math.Min(current, hits.Count - 1));

    // ---- scrolling ----

    /// Where the text scrolls so a match at <paramref name="y"/> (from the top of the box) sits a third of the way down (NOTE-086).
    public static double ScrollToThird(double offset, double y, double viewport, double max) => Math.Clamp(offset + y - viewport / 3, 0, Math.Max(0, max));

    /// Where the tabs scroll for one turn of the wheel over them: down goes right, a notch (120) is 48 (NOTE-032).
    public static double WheelTo(double offset, int delta, double max) => Math.Clamp(offset - delta * 0.4, 0, Math.Max(0, max));

    /// Which sides have tabs out of sight: a thin line is drawn there. The last pixel is rounding, not a tab (NOTE-032).
    public static (bool Left, bool Right) MoreTabs(double offset, double max) => (offset > 1, max - offset > 1);
}
