using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mantle.Core.Data;
using Mantle.Core.Features.Notes;
using Xunit;

namespace Mantle.Core.Tests.Features.Notes;

// What an update does with the pad before the installer closes Mantle: the text is saved at once, through the same gate.
public sealed partial class NotesFeatureTests
{
    [Fact]
    public void Loss_an_update_saves_the_pad_at_once() => T(async k =>
    {
        Assert.False(NotesFeature.Unsaved);
        await Call(k, "open");
        Type(k, "typed as the update came");
        Assert.True(NotesFeature.Unsaved);
        Assert.Equal("", OnDisk());
        k.F.SaveNow();
        Assert.Equal("<!-- mantle:note -->\ntyped as the update came\n", OnDisk());
        Assert.False(NotesFeature.Unsaved);
        var at = File.GetLastWriteTimeUtc(NotesMd);
        k.F.SaveNow();                       // nothing to save: nothing is written
        k.R.Time.AdvanceMs(5000);            // and the save that was waiting does not come on top
        Assert.Equal(at, File.GetLastWriteTimeUtc(NotesMd));
        Assert.DoesNotContain(k.R.Lines, l => l.Contains("typed as", StringComparison.Ordinal));
    });

    [Fact]
    public void Loss_typing_after_an_updates_save_is_still_saved() => T(async k =>
    {
        await Call(k, "open");
        Type(k, "before");
        k.F.SaveNow();
        Type(k, "before and after");         // the update did not come after all
        k.R.Time.AdvanceMs(450);
        Assert.Equal("<!-- mantle:note -->\nbefore and after\n", OnDisk());
    });

    [Fact]
    public void An_update_writes_no_note_past_a_shut_gate_and_the_text_stays_in_the_pad() => T(async k =>
    {
        await Call(k, "open");
        Type(k, Secret);
        k.F.SaveNow();
        Assert.False(Directory.Exists(Dir));
        Assert.Empty(Directory.GetFiles(Data, "*", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains(Secret, StringComparison.Ordinal)));
        Assert.True(NotesFeature.Unsaved);
        Assert.Equal(Secret, Assert.Single(k.F.View().Notes).Text);
        Assert.DoesNotContain(k.R.Lines, l => l.Contains(Secret, StringComparison.Ordinal));
    }, safe: new SafeFile(WriteGate.Never("another Mantle is the shell")));

    [Fact]
    public void Text_that_waits_for_a_rest_to_end_counts_as_unsaved() => T(async k =>
    {
        await Call(k, "open");
        File.WriteAllText(Dir, "a file in the way of the folder");
        Type(k, "typed as the game started");
        await k.R.Host.RestAllAsync("a game runs");
        Assert.True(NotesFeature.Unsaved);
        File.Delete(Dir);
        await k.R.Host.WakeAllAsync("the game exited");
        Assert.False(NotesFeature.Unsaved);
    });
}
