using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Xunit;

namespace Mantle.Core.Tests.Data;

/// The ways a person's saved settings can get lost: a file another program holds, a half-written one, two writers,
/// a full disk, a write that broke off.
public class StoreLossTests
{
    static Stores Scratch(TestDir d, ListLog? log = null) => new(d.Path, new SafeFile(WriteGate.Scratch(d.Path)), log ?? new ListLog());
    /// The store by itself, with what happens in the world while it waits a moment.
    static JsonStore Alone(TestDir d, Action<int> pause) => new(d.Path, DataFileSpecs.For("features.json")!, new SafeFile(WriteGate.Scratch(d.Path)), new ListLog(), pause: pause);
    static FileStream Hold(string file, FileShare share) => new(file, FileMode.Open, FileAccess.ReadWrite, share);

    [Theory]
    [InlineData(FileShare.None)]
    [InlineData(FileShare.Delete)]      // the holder lets it be renamed: it was moved aside and the settings were gone
    public void A_good_file_another_program_holds_is_never_thrown_away_and_is_read_when_it_is_free(FileShare share)
    {
        using var d = new TestDir("held");
        const string good = "{\n  \"clipboard\": true,\n  \"timer\": false\n}";
        d.Write("features.json", good);
        var log = new ListLog();
        using var stores = Scratch(d, log);
        IStore s;
        using (Hold(d.File("features.json"), share)) {
            s = stores.Open("features.json");
            Assert.Equal(ReadState.Unreadable, s.State);
            Assert.Contains("held by another program", s.Reason);
            var w = s.SetAsync("clipboard", JsonValue.Create(false)).Result;
            Assert.False(w.Ok);
            Assert.Contains("nothing is saved over it", w.Reason);
            stores.CheckNow();
            stores.CheckNow();
        }
        Assert.Single(log.Lines, l => l.Contains("holds it"));      // said once, not once a second
        Assert.Equal(good, File.ReadAllText(d.File("features.json")));
        Assert.Single(Directory.GetFiles(d.Path));

        int told = 0;
        using var on = s.OnChanged(_ => told++);
        stores.CheckNow();
        Assert.Equal(1, told);
        Assert.Equal(ReadState.Ok, s.State);
        Assert.Null(s.Reason);
        Assert.True(s.TryGet("clipboard", out var v) && v.GetBoolean());
        Assert.True(s.SetAsync("dnd", JsonValue.Create(true)).Result.Ok);
        Assert.Contains("\"timer\": false", File.ReadAllText(d.File("features.json")));
    }

    [Fact]
    public void A_file_held_for_a_blink_is_waited_for_and_one_held_later_keeps_what_was_read()
    {
        using var d = new TestDir("blink");
        d.Write("features.json", "{\"clipboard\":true}");
        var h = Hold(d.File("features.json"), FileShare.None);
        var waits = new List<int>();
        var once = Alone(d, ms => { waits.Add(ms); if (waits.Count == 3) h.Dispose(); });
        Assert.Equal(ReadState.Ok, once.State);
        Assert.True(once.TryGet("clipboard", out _));
        Assert.InRange(waits.Sum(), 1, 200);        // it waits, but never so long that a start is felt
        using var stores = Scratch(d);
        var s = stores.Open("features.json");

        d.Write("features.json", "{\"clipboard\":true,\"timer\":true}");
        using (Hold(d.File("features.json"), FileShare.None)) {
            stores.CheckNow();
            Assert.True(s.TryGet("clipboard", out _));      // a running Mantle does not fall back to its defaults
        }
        stores.CheckNow();
        Assert.True(s.TryGet("timer", out _));
    }

    [Fact]
    public void A_half_written_file_is_read_again_before_it_is_called_broken()
    {
        using var d = new TestDir("torn");
        d.Write("features.json", "{\"clipboard\":true");
        int waits = 0;
        var s = Alone(d, _ => { if (++waits == 1) File.AppendAllText(d.File("features.json"), ",\"timer\":true}"); });
        Assert.Equal(1, waits);
        Assert.Equal(ReadState.Ok, s.State);
        Assert.True(s.TryGet("timer", out _));
        Assert.Single(Directory.GetFiles(d.Path));
    }

    [Fact]
    public void A_change_by_another_program_is_not_wiped_by_the_next_save_and_its_listeners_are_told()
    {
        using var d = new TestDir("two");
        d.Write("features.json", "{\"clipboard\":true}");
        using var stores = Scratch(d);
        var s = stores.Open("features.json");
        int told = 0;
        using var on = s.OnChanged(_ => told++);
        d.WriteLikeElectron("features.json", "{\"clipboard\":true,\"fromOutside\":7}");
        Assert.True(s.SetAsync("timer", JsonValue.Create(true)).Result.Ok);
        string text = File.ReadAllText(d.File("features.json"));
        Assert.Contains("\"fromOutside\": 7", text);
        Assert.Contains("\"timer\": true", text);
        stores.CheckNow();
        stores.CheckNow();
        Assert.Equal(1, told);
    }

    [Fact]
    public void When_the_new_copy_cannot_be_written_the_old_file_stays_whole_and_the_next_save_brings_both_changes()
    {
        using var d = new TestDir("full");
        const string old = "{\"clipboard\":true}";
        d.Write("features.json", old);
        Directory.CreateDirectory(d.File("features.json.tmp"));     // stands in for a full disk: the new copy cannot be made
        using var stores = Scratch(d);
        var s = stores.Open("features.json");
        var w = s.SetAsync("timer", JsonValue.Create(true)).Result;
        Assert.False(w.Ok);
        Assert.Contains("features.json could not be saved", w.Reason);
        Assert.Equal(old, File.ReadAllText(d.File("features.json")));
        Assert.True(s.TryGet("timer", out _));

        Directory.Delete(d.File("features.json.tmp"));
        Assert.True(s.SetAsync("dnd", JsonValue.Create(true)).Result.Ok);
        string text = File.ReadAllText(d.File("features.json"));
        Assert.True(new[] { "clipboard", "timer", "dnd" }.All(k => text.Contains("\"" + k + "\": true")), text);
    }

    [Fact]
    public void A_copy_left_by_a_write_that_broke_off_is_never_read_and_the_next_save_goes_through()
    {
        using var d = new TestDir("left");
        d.Write("features.json", "{\"clipboard\":true}");
        d.Write("features.json.tmp", "{\"clipboard\":fal");
        using var stores = Scratch(d);
        var s = stores.Open("features.json");
        Assert.Equal(ReadState.Ok, s.State);
        Assert.True(s.TryGet("clipboard", out var v) && v.GetBoolean());
        Assert.True(s.SetAsync("timer", JsonValue.Create(true)).Result.Ok);
        Assert.Single(Directory.GetFiles(d.Path));
    }
}
