using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using System.Text;
using Mantle.Core.Data;
using Mantle.Core.Features.Notes;
using Xunit;

namespace Mantle.Core.Tests.Features.Notes;

// lane n-timer-notes: the rules of the notes FILE that had no test of their own (docs/parity/apps.md NOTE-058, 062, 068,
// 075, 090). Same rig as NotesStoreTests: everything is under a fresh temp root, never the user's Documents.
public sealed class NotesStoreGapsTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "mantle-notesg-test-" + Guid.NewGuid().ToString("N")[..8]);
    readonly string _dir;
    Action _slept = () => { };

    public NotesStoreGapsTests()
    {
        _dir = Path.Combine(_root, "Mantle Notes");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    NotesStore Store() => new(_dir, new SafeFile(WriteGate.Scratch(_root)), () => new DateTime(2026, 11, 24, 15, 1, 2), () => 1_000_000, _ => _slept(), pid: 4242);

    string NotesMd => Path.Combine(_dir, "notes.md");
    string DeletedMd => Path.Combine(_dir, "deleted.md");
    static string One(string text) => "<!-- mantle:note -->\n" + text + "\n";
    static void Put(string path, string text) => File.WriteAllText(path, text, new UTF8Encoding(false));
    string[] Copies() => Directory.GetFiles(_dir, "notes (changed outside Mantle *").OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).ToArray();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateHardLinkW(string name, string existing, IntPtr security);

    static void HardLink(string name, string existing) => Assert.True(CreateHardLinkW(name, existing, IntPtr.Zero), "the test could not make a hard link");

    // Another program holds notes.md: it may be read and written, not renamed over.
    FileStream Hold() => new(NotesMd, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    [Fact]
    public void Safety_when_the_copy_of_an_outside_change_cannot_be_kept_the_save_is_refused_NOTE_058()
    {
        Put(NotesMd, One("mine"));
        var s = Store();
        s.Load();
        string b = Path.Combine(_dir, "notes (changed outside Mantle 2026-11-24 150102)");
        for (int n = 1; n < 50; n++) Put(b + (n == 1 ? "" : " " + n) + ".md", "kept earlier " + n);   // every name is taken
        Put(NotesMd, One("changed in another editor"));
        var r = s.Save(new[] { "mine, typed on" });
        Assert.False(r.Ok);
        Assert.Contains("a copy of that version could not be kept", r.Reason, StringComparison.Ordinal);
        Assert.Contains("so it was not overwritten", r.Reason, StringComparison.Ordinal);
        Assert.Equal(One("changed in another editor"), File.ReadAllText(NotesMd));
        Assert.Equal("kept earlier 1", File.ReadAllText(b + ".md"));                   // and never over an earlier copy
        File.Delete(b + " 7.md");
        Assert.True(s.Save(new[] { "mine, typed on" }).Ok);                            // room again: kept, then saved
        Assert.Equal(One("changed in another editor"), File.ReadAllText(b + " 7.md"));
        Assert.Equal(One("mine, typed on"), File.ReadAllText(NotesMd));
    }

    [Fact]
    public void Safety_a_version_that_lands_while_the_save_is_waiting_is_kept_as_a_copy_first_NOTE_062()
    {
        Put(NotesMd, One("old"));
        var s = Store();
        s.Load();
        var held = Hold();
        _slept = () => { held.Dispose(); Put(NotesMd, One("landed in the middle of the save")); _slept = () => { }; };
        var r = s.Save(new[] { "typed here" });
        held.Dispose();
        Assert.True(r.Ok, r.Reason);
        Assert.Equal(One("landed in the middle of the save"), File.ReadAllText(Assert.Single(Copies())));
        Assert.Equal(One("typed here"), File.ReadAllText(NotesMd));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp-*"));
    }

    // Another program saves a text of the same length within the same tick of the clock: the file's size and time say nothing.
    void PutUnseen(string text)
    {
        var (size, at) = (new FileInfo(NotesMd).Length, File.GetLastWriteTimeUtc(NotesMd));
        Put(NotesMd, text);
        File.SetLastWriteTimeUtc(NotesMd, at);
        Assert.Equal((size, at), (new FileInfo(NotesMd).Length, File.GetLastWriteTimeUtc(NotesMd)));
    }

    [Fact]
    public void Safety_an_outside_version_with_the_same_length_and_file_time_is_kept_as_a_copy_first_NOTE_058()
    {
        var s = Store();
        s.Load();
        Assert.True(s.Save(new[] { "typed here" }).Ok);
        PutUnseen(One("typed over"));
        var r = s.Save(new[] { "typed here, and on" });
        Assert.True(r.Ok, r.Reason);
        Assert.Equal(One("typed over"), File.ReadAllText(Assert.Single(Copies())));
        Assert.Equal(Copies()[0], r.Outside);
        Assert.Equal(One("typed here, and on"), File.ReadAllText(NotesMd));
        PutUnseen(One("typed over, and on"));
        r = s.Save(new[] { "typed here, and on" });          // the very text Mantle saved last: the file no longer holds it, so it is written again
        Assert.True(r.Ok, r.Reason);
        Assert.False(r.Skipped);
        Assert.Equal(One("typed over, and on"), File.ReadAllText(Copies()[1]));
        Assert.Equal(One("typed here, and on"), File.ReadAllText(NotesMd));
    }

    [Fact]
    public void Changed_on_disk_goes_by_the_text_not_by_the_length_and_the_file_time_NOTE_057()
    {
        var s = Store();
        s.Load();
        Assert.False(s.ChangedOnDisk());                      // missing before and missing now
        Assert.True(s.Save(new[] { "typed here" }).Ok);
        Assert.False(s.ChangedOnDisk());
        using (new FileStream(NotesMd, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(s.ChangedOnDisk());                  // it cannot be read for a moment, and nothing says it changed
        PutUnseen(One("typed over"));
        Assert.True(s.ChangedOnDisk());
        PutUnseen(One("typed here"));
        Assert.False(s.ChangedOnDisk());                      // Mantle's own text again
        File.Delete(NotesMd);
        Assert.True(s.ChangedOnDisk());
    }

    [Fact]
    public void Safety_a_file_that_keeps_changing_during_the_save_is_not_overwritten_after_3_tries_NOTE_062()
    {
        Put(NotesMd, One("old"));
        var s = Store();
        s.Load();
        int n = 0;
        var held = Hold();
        _slept = () => { held.Dispose(); n++; Put(NotesMd, One("version " + new string('!', n))); held = Hold(); };
        var r = s.Save(new[] { "typed here" });
        held.Dispose();
        Assert.False(r.Ok);
        Assert.Contains("it kept changing outside Mantle while saving (3 tries), so it was not overwritten", r.Reason, StringComparison.Ordinal);
        Assert.Equal(3, n);
        Assert.Equal(One("version !!!"), File.ReadAllText(NotesMd));                   // the newest one stands
        Assert.Equal(new[] { One("version !"), One("version !!") }, Copies().Select(c => File.ReadAllText(c)));   // the two before it were kept
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp-*"));
    }

    [Fact]
    public void Safety_a_link_planted_at_the_tmp_name_is_never_written_through_NOTE_068()
    {
        string other = Path.Combine(_root, "someone-elses.txt");
        Put(other, "not Mantle's");
        var s = Store();
        s.Load();
        HardLink(s.TmpFile, other);
        Assert.True(s.Save(new[] { "typed here" }).Ok);
        Assert.Equal("not Mantle's", File.ReadAllText(other));
        Assert.Equal(One("typed here"), File.ReadAllText(NotesMd));
    }

    [Fact]
    public void Safety_notes_md_that_is_a_link_never_overwrites_the_file_it_links_to_NOTE_068()
    {
        string other = Path.Combine(_root, "someone-elses.txt");
        Put(other, One("theirs"));
        HardLink(NotesMd, other);
        var s = Store();
        s.Load();
        Assert.True(s.Save(new[] { "typed here" }).Ok);
        Assert.Equal(One("theirs"), File.ReadAllText(other));
        Assert.Equal(One("typed here"), File.ReadAllText(NotesMd));
    }

    [Fact]
    public void Safety_a_deleted_md_that_is_a_link_refuses_the_delete_and_the_other_file_is_untouched_NOTE_075()
    {
        string other = Path.Combine(_root, "someone-elses.txt");
        Put(other, "theirs\n");
        HardLink(DeletedMd, other);
        var r = Store().AppendDeleted("the note");
        Assert.False(r.Ok);
        Assert.Contains("it is a link to another file, so Mantle did not write into it (move it away and delete again)", r.Reason, StringComparison.Ordinal);
        Assert.Equal("theirs\n", File.ReadAllText(other));
        File.Delete(DeletedMd);                                                         // moved away: the delete works
        Assert.True(Store().AppendDeleted("the note").Ok);
        Assert.EndsWith("\nthe note\n", File.ReadAllText(DeletedMd), StringComparison.Ordinal);
        Assert.Equal("theirs\n", File.ReadAllText(other));
    }

    [Fact]
    public void Find_over_3_8_MB_answers_in_under_250_ms_NOTE_090()
    {
        string line = "a plain line with the usual words in it, nothing to see here\n";
        string big = string.Concat(Enumerable.Repeat(line, 3_800_000 / line.Length)) + "the needle\n";
        double best = double.MaxValue;
        // The best of up to forty, done at the first that is quick enough: a busy PC slows some of them, a slow search all of them.
        for (int i = 0; i < 40 && best >= 250; i++) {
            if (i > 0) Thread.Sleep(50);
            var w = Stopwatch.StartNew();
            Assert.Single(NotesFind.All("NEEDLE", new[] { "small", big }));
            best = Math.Min(best, w.Elapsed.TotalMilliseconds);
        }
        Assert.True(best < 250, $"{best:0} ms");
    }
}
