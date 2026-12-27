using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features;
using Mantle.Core.Features.Notes;
using Xunit;

namespace Mantle.Core.Tests.Features.Notes;

// lane n-timer-notes: what the row walk of the quick notes pad found missing or wrong (docs/parity/apps.md, NOTE rows):
// the caret kept per note, find that only counts while you type, line ends as the text box gives them, a pad that keeps
// text nobody took, and a stale pad that may not write into another note.
public class NotesPadGapsTests
{
    static NotesPad Pad(params string[] texts) { var p = new NotesPad(); p.Load(texts, 0); return p; }

    static NotesPadView V(string? loadError = null, bool dirty = false, bool savedOk = true, string? reason = null) =>
        new(new[] { new PadNoteView("p1", "one"), new PadNoteView("p2", "two") }, "p1", 1, loadError == null, loadError, loadError != null, loadError == null,
            false, dirty, savedOk, 1, reason, "notes.md", null, 10_000, null, true);

    // ---- where you were in a note (NOTE-034) ----

    [Fact]
    public void Each_note_keeps_its_own_caret_and_scroll_and_a_new_note_opens_at_its_end_NOTE_034()
    {
        var c = new NotesCarets();
        c.Keep(1, "p1", 5, 3, 120);
        c.Keep(1, "p2", 0, 0, 0);
        Assert.Equal(new NotesCarets.Spot(5, 3, 120), c.For(1, "p1", 100));
        Assert.Equal(new NotesCarets.Spot(0, 0, 0), c.For(1, "p2", 100));
        Assert.Null(c.For(1, "p3", 100));                                   // never looked at: its end
    }

    [Fact]
    public void A_kept_spot_is_cut_to_the_text_the_note_has_now_NOTE_034()
    {
        var c = new NotesCarets();
        c.Keep(1, "p1", 8, 6, 40);
        Assert.Equal(new NotesCarets.Spot(8, 2, 40), c.For(1, "p1", 10));
        Assert.Equal(new NotesCarets.Spot(4, 0, 40), c.For(1, "p1", 4));
        c.Keep(1, "p1", -3, -1, -9);
        Assert.Equal(new NotesCarets.Spot(0, 0, 0), c.For(1, "p1", 4));
        c.Keep(1, "", 2, 0, 0);                                             // no note shown: nothing kept
        Assert.Null(c.For(1, "", 4));
    }

    [Fact]
    public void A_file_read_again_forgets_every_spot_NOTE_034()
    {
        var c = new NotesCarets();
        c.Keep(1, "p1", 5, 0, 0);
        Assert.Null(c.For(2, "p1", 100));
        Assert.Null(c.For(1, "p1", 100));                                   // and the old generation does not come back
    }

    [Fact]
    public void Two_pads_never_share_a_generation_so_text_typed_before_a_rest_never_lands_in_another_note()
    {
        var a = Pad("first"); var b = Pad("other");
        Assert.Equal(a.ActiveId, b.ActiveId);                               // the same id for another note
        Assert.NotEqual(a.Generation, b.Generation);
        int before = b.Generation;
        b.Load(new[] { "again" }, 0);
        Assert.NotEqual(before, b.Generation);
    }

    // ---- line ends (the WinUI text box gives \r) ----

    [Fact]
    public void Lines_ended_as_the_text_box_ends_them_are_the_same_text_NOTE_033()
    {
        var p = Pad("title\nbody");
        long rev = p.Rev;
        p.Edit(p.ActiveId, "title\rbody");
        Assert.Equal(rev, p.Rev);                                           // only shown, not changed: nothing to save
        p.Edit(p.ActiveId, "title\r\nbody\rmore");
        Assert.Equal("title\nbody\nmore", p.Active.Text);
        Assert.True(p.Dirty);
    }

    // ---- find (NOTE-083 to NOTE-087) ----

    [Fact]
    public void The_first_Enter_goes_to_the_match_at_or_after_the_caret_and_wraps_NOTE_086()
    {
        var hits = NotesFind.All("milk", new[] { "milk", "a milk milk", "milk" });   // notes 0, 1, 1, 2
        Assert.Equal(4, hits.Count);
        Assert.Equal(0, NotesFind.First(hits, 0, 0, back: false));
        Assert.Equal(1, NotesFind.First(hits, 1, 0, back: false));
        Assert.Equal(2, NotesFind.First(hits, 1, 3, back: false));
        Assert.Equal(3, NotesFind.First(hits, 1, 9, back: false));          // past the note's last match: the next note
        Assert.Equal(0, NotesFind.First(hits, 2, 4, back: false));          // past the last match: round to the first
        Assert.Equal(-1, NotesFind.First(Array.Empty<NotesFind.Hit>(), 0, 0, back: false));
    }

    [Fact]
    public void The_first_Shift_Enter_goes_to_the_match_before_the_caret_and_wraps_NOTE_087()
    {
        var hits = NotesFind.All("milk", new[] { "milk", "a milk milk", "milk" });
        Assert.Equal(3, NotesFind.First(hits, 0, 0, back: true));
        Assert.Equal(0, NotesFind.First(hits, 1, 0, back: true));
        Assert.Equal(1, NotesFind.First(hits, 1, 3, back: true));
        Assert.Equal(3, NotesFind.First(hits, 2, 4, back: true));
    }

    [Fact]
    public void Next_and_previous_go_round_both_ends_NOTE_087()
    {
        var hits = NotesFind.All("a", new[] { "a a a" });
        Assert.Equal(new[] { 1, 2, 0 }, new[] { 0, 1, 2 }.Select(i => NotesFind.Step(hits, i, 1)));
        Assert.Equal(new[] { 2, 0, 1 }, new[] { 0, 1, 2 }.Select(i => NotesFind.Step(hits, i, -1)));
        Assert.Equal(-1, NotesFind.Step(Array.Empty<NotesFind.Hit>(), 0, 1));
    }

    [Fact]
    public void Tabs_without_a_match_dim_only_while_a_query_is_set_NOTE_085()
    {
        var hits = NotesFind.All("milk", new[] { "milk", "tea" });
        Assert.False(NotesFind.Dimmed("milk", hits, 0));
        Assert.True(NotesFind.Dimmed("milk", hits, 1));
        Assert.False(NotesFind.Dimmed("", Array.Empty<NotesFind.Hit>(), 0));
        Assert.False(NotesFind.Dimmed(null, Array.Empty<NotesFind.Hit>(), 0));
        Assert.True(NotesFind.Dimmed("zebra", Array.Empty<NotesFind.Hit>(), 0));
    }

    [Fact]
    public void A_selection_over_two_lines_is_no_query_whichever_line_end_it_has_NOTE_082()
    {
        Assert.Null(NotesFind.QueryFrom("two\rlines"));
        Assert.Null(NotesFind.QueryFrom(""));
        Assert.Equal("one line", NotesFind.QueryFrom("one line"));
    }

    [Fact]
    public void Typing_a_query_counts_and_stepping_says_which_one_NOTE_084()
    {
        var hits = NotesFind.All("milk", new[] { "milk milk", "milk" });
        Assert.Equal("3 in 2 notes", NotesPadLook.FindCount(hits, -1));
        Assert.Equal("1 of 3", NotesPadLook.FindCount(hits, 0));
        Assert.Equal("3 of 3", NotesPadLook.FindCount(hits, 9));            // the list got shorter under it
        Assert.Equal("No matches", NotesPadLook.FindCount(Array.Empty<NotesFind.Hit>(), -1));
    }

    // ---- scrolling ----

    [Fact]
    public void A_match_scrolls_to_a_third_of_the_way_down_inside_the_ends_NOTE_086()
    {
        Assert.Equal(400, NotesPadLook.ScrollToThird(100, 400, 300, 1000));
        Assert.Equal(0, NotesPadLook.ScrollToThird(0, 50, 300, 1000));
        Assert.Equal(1000, NotesPadLook.ScrollToThird(900, 290, 300, 1000));
        Assert.Equal(0, NotesPadLook.ScrollToThird(0, 200, 300, -5));       // text shorter than the box
    }

    [Fact]
    public void The_wheel_down_moves_the_tabs_right_and_stops_at_the_ends_NOTE_032()
    {
        Assert.Equal(48, NotesPadLook.WheelTo(0, -120, 200));
        Assert.Equal(2, NotesPadLook.WheelTo(50, 120, 200));
        Assert.Equal(200, NotesPadLook.WheelTo(190, -120, 200));
        Assert.Equal(0, NotesPadLook.WheelTo(10, 120, 200));
    }

    [Theory]
    [InlineData(0, 0, false, false)]        // they all fit
    [InlineData(0, 200, false, true)]
    [InlineData(90, 200, true, true)]
    [InlineData(200, 200, true, false)]
    [InlineData(0.6, 1.2, false, false)]    // rounding is no hidden tab
    public void A_thin_line_marks_the_side_that_has_more_tabs_NOTE_032(double offset, double max, bool left, bool right) =>
        Assert.Equal((left, right), NotesPadLook.MoreTabs(offset, max));

    // ---- the foot ----

    [Fact]
    public void Text_nobody_took_says_not_saved_and_keeps_Try_again_NOTE_049()
    {
        var f = NotesPadLook.FootOf(V(), 10_000, true, _ => "9:14 PM", lost: NotesPadLook.NoAnswer);
        Assert.Equal(("Not saved: " + NotesPadLook.NoAnswer, true, true), (f.Words, f.Warn, f.NotSavedLine));
        Assert.False(f.Undo);                                               // it is more urgent than Undo
        Assert.StartsWith("Not saved: ", NotesPadLook.FootOf(null, 0, false, lost: NotesPadLook.NoAnswer).Words);   // no copy yet
        Assert.StartsWith("Couldn't open your notes", NotesPadLook.FootOf(V(loadError: "it is a folder"), 0, false, lost: "x").Words);
    }

    [Fact]
    public void A_delete_on_its_way_says_so_NOTE_045()
    {
        Assert.Equal(NotesPadLook.Deleting, NotesPadLook.FootOf(V(), 10_000, false, deleting: true).Words);
        Assert.StartsWith("Not saved: ", NotesPadLook.FootOf(V(savedOk: false, dirty: true, reason: "the disk is full"), 10_000, false, deleting: true).Words);
    }
}

// The feature's own door for typed text: a pad that still shows an older file may not write over the new one.
[Collection("notes feature")]
public sealed class NotesStaleEditTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "mantle-notesg-test-" + Guid.NewGuid().ToString("N")[..8]);
    public NotesStaleEditTests() { NotesFeature.ResetModule(); Directory.CreateDirectory(_root); }
    public void Dispose() { NotesFeature.ResetModule(); try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    [Fact]
    public void Text_typed_over_an_older_reading_of_the_file_is_refused_and_the_note_keeps_its_words_NOTE_096() => HostLoop.Run(async (_, time) =>
    {
        var r = new Rig(time, test: false);
        r.HookTakesAll();
        r.Platform.Start();
        var h = new NotesFeature.Host(Dir: Path.Combine(_root, "Mantle Notes"), Safe: new SafeFile(WriteGate.Scratch(_root)), Clock: new HostClock(time),
            LocalNow: () => new DateTime(2026, 11, 24, 15, 0, 0), RescueDir: _root, Sleep: _ => { }, Surface: true, DropPad: null);
        r.Host.Load(new[] { FeatureDescriptor.Of(typeof(NotesFeature).GetCustomAttribute<FeatureAttribute>()!, () => new NotesFeature(h)) });
        await r.Host.Installed;
        await r.Host.ApplyLiveAsync();
        Assert.True((await r.Bus.CallAsync("notes.open", null)).Ok);

        var f = NotesFeature.Current!;
        int gen = f.View().Generation;
        string id = f.Pad.Active.Id;
        Assert.True(f.Edit(id, "kept words", gen));
        Assert.False(f.Edit(id, "words of another note", gen - 1));
        Assert.Equal("kept words", f.Pad.Active.Text);
        Assert.False(f.Edit("p999", "no such note", gen));
    });
}
