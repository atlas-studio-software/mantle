using System;
using Mantle.Core.Features.Notes;
using Xunit;

namespace Mantle.Core.Tests.Features.Notes;

// Round 3b, App half: what the quick notes pad says, from the Product Designer's NOTES-PAD.md; function from Electron
// master 6f5735bb ui/notes/notes.js renderFoot (:118-140) and SLOW_MS (:28).
public class NotesPadLookTests
{
    static NotesPadView V(int notes = 3, bool loaded = true, string? loadError = null, bool dirty = false, bool savedOk = true,
        long? savedAt = null, string? reason = null, long? due = null, long now = 10_000)
    {
        var ns = new PadNoteView[notes];
        for (int i = 0; i < notes; i++) ns[i] = new PadNoteView("p" + (i + 1), "note " + i);
        return new NotesPadView(ns, "p1", 1, loaded, loadError, !loaded, loaded, false, dirty, savedOk, savedAt, reason,
            @"C:\Users\someone\Documents\Mantle Notes\notes.md", due, now, null, true);
    }

    static string Clock(long _) => "9:14 PM";

    [Fact]
    public void The_foot_goes_in_its_order_first_match_wins()
    {
        Assert.Equal(NotesPadLook.Opening, NotesPadLook.FootOf(null, 0, false).Words);   // no copy yet

        var cant = NotesPadLook.FootOf(V(loaded: false, loadError: "it is a folder"), 0, false, Clock);
        Assert.Equal(("Couldn't open your notes: it is a folder", true, true), (cant.Words, cant.Warn, cant.TryAgain));
        Assert.EndsWith("notes.md", cant.Tip);

        var bad = NotesPadLook.FootOf(V(dirty: true, savedOk: false, reason: "the disk is full", due: 9_000), 10_000, true, Clock);
        Assert.Equal(("Not saved: the disk is full", true, true, false), (bad.Words, bad.Warn, bad.NotSavedLine, bad.Undo));   // over Undo and Saving
        Assert.False(bad.TryAgain);   // it retries by itself; Try again reads the file, so it is only for notes that did not open
        Assert.EndsWith("notes.md", bad.Tip);

        var undo = NotesPadLook.FootOf(V(savedAt: 1), 10_000, true, Clock);
        Assert.Equal((NotesPadLook.Deleted, true, false), (undo.Words, undo.Undo, undo.Warn));

        Assert.Equal(NotesPadLook.Saving, NotesPadLook.FootOf(V(dirty: true, due: 9_000, savedAt: 1), 9_700, false, Clock).Words);
        Assert.Equal("3 notes · Saved 9:14 PM", NotesPadLook.FootOf(V(savedAt: 1), 10_000, false, Clock).Words);
        Assert.Equal("1 note", NotesPadLook.FootOf(V(notes: 1), 10_000, false, Clock).Words);   // nothing saved this session yet
        Assert.Null(NotesPadLook.FootOf(V(savedAt: 1), 10_000, false, Clock).Tip);             // a quiet line has no path

        var refused = NotesPadLook.FootOf(V(savedAt: 1), 10_000, true, Clock, deleteRefused: "deleted.md could not be written");
        Assert.Equal(("Not deleted: deleted.md could not be written", true, false), (refused.Words, refused.Warn, refused.Undo));
    }

    [Fact]
    public void The_pad_drops_8_from_above_and_rises_8_on_close_and_reduced_motion_is_a_120_ms_fade()
    {
        Assert.Equal((-8.0, 0.0), (NotesPadLook.DropIn[1].From, NotesPadLook.DropIn[1].To));
        Assert.Equal("translateY", NotesPadLook.DropIn[1].Property);
        Assert.Equal((0.0, -8.0), (NotesPadLook.RiseOut[1].From, NotesPadLook.RiseOut[1].To));
        Assert.All(NotesPadLook.ReducedIn, t => Assert.Equal(("opacity", 120.0), (t.Property, t.DurMs)));
        Assert.All(NotesPadLook.ReducedOut, t => Assert.Equal(("opacity", 120.0), (t.Property, t.DurMs)));
    }

    [Fact]
    public void Saving_shows_only_700_ms_past_the_autosave_due_time_and_never_for_a_failed_or_clean_pad()
    {
        Assert.False(NotesPadLook.Slow(true, true, 1_000, 1_699));
        Assert.True(NotesPadLook.Slow(true, true, 1_000, 1_700));
        Assert.False(NotesPadLook.Slow(true, false, 1_000, 5_000));    // a failed save says Not saved
        Assert.False(NotesPadLook.Slow(false, true, 1_000, 5_000));    // nothing unsaved
        Assert.False(NotesPadLook.Slow(true, true, null, 5_000));      // nothing pending
        Assert.Equal(700, NotesPadLook.SlowMs);
    }

    [Fact]
    public void An_empty_reason_ends_the_line_at_the_phrase_with_no_colon()
    {
        Assert.Equal("Not saved", NotesPadLook.NotSaved(null));
        Assert.Equal("Not saved", NotesPadLook.NotSaved("  "));
        Assert.Equal("Couldn't open your notes", NotesPadLook.CantOpen(""));
        Assert.Equal("Not saved: the disk is full", NotesPadLook.NotSaved(" the disk is full "));
    }

    [Fact]
    public void A_tab_is_its_first_line_cut_at_18_with_the_whole_line_as_its_tooltip_and_an_empty_note_reads_New_note()
    {
        var (w, tip, empty) = NotesPadLook.TabOf("Shopping list for the weekend\nmilk");
        Assert.Equal(18, w.Length);
        Assert.EndsWith("…", w);
        Assert.Equal("Shopping list for the weekend", tip);
        Assert.False(empty);
        Assert.Equal(("Short", "Short", false), NotesPadLook.TabOf("Short\nmore"));
        Assert.Equal(("New note", (string?)null, true), NotesPadLook.TabOf("  \n "));
    }

    [Theory]
    [InlineData(true, false, "LvBarInk")]
    [InlineData(true, true, "LvBarInk2")]
    [InlineData(false, false, "LvBarInk2")]
    [InlineData(false, true, "LvBarInk2")]
    public void Only_an_open_tab_with_words_has_the_full_ink_NOTE_025(bool open, bool empty, string token) => Assert.Equal(token, NotesPadLook.TabInk(open, empty));

    [Fact]
    public void Nothing_can_be_typed_before_the_notes_are_there_when_they_were_not_read_and_while_a_delete_is_on_its_way_NOTE_071()
    {
        Assert.False(NotesPadLook.TypingOff(V(), deleting: false));
        Assert.True(NotesPadLook.TypingOff(V(), deleting: true));
        Assert.True(NotesPadLook.TypingOff(V(loaded: false, loadError: "it is in use"), deleting: false));
        Assert.True(NotesPadLook.TypingOff(null, deleting: false));
    }

    [Fact]
    public void The_pads_waits_are_Electrons()
    {
        Assert.Equal((700, 300, 80, 120, 8000), (NotesPadLook.SlowMs, NotesPadLook.LoadingMs, NotesPadLook.KeyboardMs, NotesPadLook.FindWaitMs, (int)NotesPadLook.UndoMs));
        Assert.Equal(150, NotesPadLook.TabMaxDip);
    }

    [Fact]
    public void The_find_count_reads_k_of_N_or_No_matches()
    {
        var hits = NotesFind.All("a", new[] { "a a", "ba" });
        Assert.Equal("1 of 3", NotesPadLook.FindCount(hits, 0));
        Assert.Equal("3 of 3", NotesPadLook.FindCount(hits, 7));      // clamped to the last
        Assert.Equal("No matches", NotesPadLook.FindCount(NotesFind.All("z", new[] { "a" }), 0));
    }

    // ---- the notice line (the Product Designer's N4, t_420e84/t_eb6cee); words from Electron master 6f5735bb ui/notes/notes.js:136-138

    [Fact]
    public void The_notice_is_Electrons_words_joined_with_a_dot_names_only_and_nothing_when_there_is_nothing()
    {
        Assert.Null(NotesPadLook.Notice(null, null));
        Assert.Null(NotesPadLook.Notice(" ", ""));
        Assert.Null(NotesPadLook.Notice((NotesPadView?)null));
        Assert.Null(NotesPadLook.Notice(V()));                                         // a copy with neither
        Assert.Equal("notes.md was changed outside Mantle: that version was kept as “notes (changed outside Mantle 2026-09-27 211403).md”",
            NotesPadLook.Notice("notes (changed outside Mantle 2026-09-27 211403).md", null));
        Assert.Equal("Notes an earlier run could not save were kept in “notes-rescue 2026-11-24 150000.md”",
            NotesPadLook.Notice(null, @"C:\Users\someone\AppData\Roaming\mantle\notes-rescue 2026-11-24 150000.md"));   // a path: its name only
        Assert.Equal("notes.md was changed outside Mantle: that version was kept as “a.md” · Notes an earlier run could not save were kept in “b.md”",
            NotesPadLook.Notice("x/a.md", "b.md"));
        Assert.Equal(NotesPadLook.Notice("a.md", null), NotesPadLook.Notice(V() with { OutsideName = "a.md" }));
        Assert.Equal(28, NotesPadLook.NoticeDip);
        Assert.Equal("Hide this notice", NotesPadLook.HideNotice);
    }

    [Fact]
    public void The_cross_hides_the_notice_until_its_words_change()
    {
        Assert.False(NotesPadLook.NoticeShown(null, null));
        Assert.False(NotesPadLook.NoticeShown("", null));
        Assert.True(NotesPadLook.NoticeShown("one", null));
        Assert.False(NotesPadLook.NoticeShown("one", "one"));                          // hidden
        Assert.True(NotesPadLook.NoticeShown("one · two", "one"));                     // new words: back
    }
}
