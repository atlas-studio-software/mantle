using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>A refused press on the notes button says why on every press (TOP-174). Nothing on screen.</summary>
public sealed class NotesRefusalNoteTests
{
    [Fact]
    public void Every_refused_press_says_why_not_only_the_first()
    {
        for (int press = 1; press <= 3; press++)
            Assert.Equal("Quick notes: the notes file could not be read", NotesRefusalNote.For(false, "the notes file could not be read"));
        Assert.Equal("Quick notes: another reason", NotesRefusalNote.For(false, "another reason"));
    }

    [Fact]
    public void A_refusal_without_a_reason_says_that_every_time_too()
    {
        foreach (string? why in new[] { null, "", null })
            Assert.Equal("Quick notes: the pad did not open, and no reason came back", NotesRefusalNote.For(false, why));
    }

    [Fact]
    public void A_press_that_worked_says_nothing_even_right_after_a_refusal()
    {
        Assert.NotNull(NotesRefusalNote.For(false, null));
        Assert.Null(NotesRefusalNote.For(true, null));
        Assert.Null(NotesRefusalNote.For(true, "already closed by the click that pressed the icon"));
    }
}
