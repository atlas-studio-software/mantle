using System;
using System.IO;
using System.Text;
using Mantle.Core.Data;
using Xunit;

namespace Mantle.Core.Tests.Data;

// The question asked right before the rename (SafeFile.WriteAtomic's "before"): the last look at the file about to be replaced.
public sealed class SafeFileTests
{
    static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void A_word_from_before_comes_back_the_old_file_is_untouched_and_no_tmp_file_stays()
    {
        using var d = new TestDir();
        string file = Path.Combine(d.Path, "a.md"), tmp = file + ".tmp-1";
        File.WriteAllText(file, "old");
        var safe = new SafeFile(WriteGate.Scratch(d.Path));
        bool tmpWasThere = false;
        Assert.Equal("moved on", safe.WriteAtomic(file, B("new"), tmp, before: () => { tmpWasThere = File.Exists(tmp); return "moved on"; }));
        Assert.True(tmpWasThere, "it must be asked after the new copy is written, not before");
        Assert.Equal("old", File.ReadAllText(file));
        Assert.False(File.Exists(tmp));
    }

    [Fact]
    public void With_null_from_before_the_file_is_written()
    {
        using var d = new TestDir();
        string file = Path.Combine(d.Path, "a.md"), tmp = file + ".tmp-1";
        File.WriteAllText(file, "old");
        int asked = 0;
        Assert.Null(new SafeFile(WriteGate.Scratch(d.Path)).WriteAtomic(file, B("new"), tmp, before: () => { asked++; return null; }));
        Assert.Equal(1, asked);
        Assert.Equal("new", File.ReadAllText(file));
        Assert.False(File.Exists(tmp));
    }

    [Fact]
    public void Before_is_asked_again_for_every_try_and_a_change_during_the_wait_stops_the_write()
    {
        using var d = new TestDir();
        string file = Path.Combine(d.Path, "a.md"), tmp = file + ".tmp-1";
        File.WriteAllText(file, "old");
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);   // the first rename is refused
        var safe = new SafeFile(WriteGate.Scratch(d.Path)) { OnRenameRefused = (_, _, _) => { held.Dispose(); File.WriteAllText(file, "someone else's"); } };
        int asked = 0;
        string? said = safe.WriteAtomic(file, B("new"), tmp, new[] { 1, 1, 1 }, () => { asked++; return asked > 1 ? "moved on" : null; });
        held.Dispose();
        Assert.Equal(("moved on", 2), (said, asked));
        Assert.Equal("someone else's", File.ReadAllText(file));
        Assert.False(File.Exists(tmp));
    }

    [Fact]
    public void A_throw_from_before_is_answered_as_words_and_writes_nothing()
    {
        using var d = new TestDir();
        string file = Path.Combine(d.Path, "a.md"), tmp = file + ".tmp-1";
        File.WriteAllText(file, "old");
        Assert.NotNull(new SafeFile(WriteGate.Scratch(d.Path)).WriteAtomic(file, B("new"), tmp, before: () => throw new InvalidOperationException()));
        Assert.Equal("old", File.ReadAllText(file));
        Assert.False(File.Exists(tmp));
    }

    // Added for the power and screen-time history: append, a folder in a file's place, and one .bad copy that is replaced.
    static SafeFile Closed => new(WriteGate.Never("closed for the test"));
    static SafeFile Open(TestDir d) => new(WriteGate.Scratch(d.Path));

    [Fact]
    public void AppendText_adds_to_the_end_and_makes_the_folder_and_the_file()
    {
        using var d = new TestDir();
        string file = Path.Combine(d.Path, "made", "a.jsonl");
        Assert.Null(Open(d).AppendText(file, "one\n"));
        Assert.Null(Open(d).AppendText(file, "tw\u00f6\n"));
        Assert.Equal(B("one\ntw\u00f6\n"), File.ReadAllBytes(file));          // no mark in front, nothing replaced
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.Equal("EBUSY", Open(d).AppendText(file, "three\n"));
        Assert.Equal(B("one\ntw\u00f6\n"), File.ReadAllBytes(file));
    }

    [Fact]
    public void AppendText_with_a_refusing_gate_leaves_the_disk_untouched()
    {
        using var d = new TestDir();
        string file = d.Write("a.jsonl", "one\n");
        Assert.Equal("closed for the test", Closed.AppendText(file, "two\n"));
        Assert.Equal("closed for the test", Closed.AppendText(Path.Combine(d.Path, "made", "a.jsonl"), "two\n"));
        Assert.Equal("one\n", File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFileSystemEntries(d.Path));
    }

    [Fact]
    public void RemoveFolder_removes_it_with_what_is_in_it_and_missing_is_success()
    {
        using var d = new TestDir();
        d.Write(Path.Combine("power-x.jsonl", "in", "a.txt"), "a");
        string keep = d.Write("keep.txt", "k"), dir = Path.Combine(d.Path, "power-x.jsonl");
        Assert.Null(Open(d).RemoveFolder(dir));
        Assert.Equal([keep], Directory.GetFileSystemEntries(d.Path));
        Assert.Null(Open(d).RemoveFolder(dir));
    }

    [Fact]
    public void RemoveFolder_with_a_refusing_gate_leaves_the_disk_untouched()
    {
        using var d = new TestDir();
        string file = d.Write(Path.Combine("power-x.jsonl", "a.txt"), "a");
        Assert.Equal("closed for the test", Closed.RemoveFolder(Path.Combine(d.Path, "power-x.jsonl")));
        using var other = new TestDir();
        Assert.NotNull(Open(other).RemoveFolder(Path.Combine(d.Path, "power-x.jsonl")));   // open, but not for this folder
        Assert.Equal("a", File.ReadAllText(file));
    }

    [Fact]
    public void MoveAside_goes_over_an_older_copy_only_when_asked_to()
    {
        using var d = new TestDir();
        string file = d.Write("a.json", "new"), bad = d.Write("a.json.bad", "old");
        Assert.Equal("EEXIST", Open(d).MoveAside(file, bad));
        Assert.Equal(("new", "old"), (File.ReadAllText(file), File.ReadAllText(bad)));
        Assert.Null(Open(d).MoveAside(file, bad, over: true));
        Assert.Equal("new", File.ReadAllText(bad));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void MoveAside_over_an_older_copy_with_a_refusing_gate_leaves_the_disk_untouched()
    {
        using var d = new TestDir();
        string file = d.Write("a.json", "new"), bad = d.Write("a.json.bad", "old");
        Assert.Equal("closed for the test", Closed.MoveAside(file, bad, over: true));
        Assert.Equal(("new", "old"), (File.ReadAllText(file), File.ReadAllText(bad)));
    }
}
