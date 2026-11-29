using System.Threading.Tasks;
using Mantle.Core.Features.Notes;
using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// The refused-notes strip note shows once per run (TOP-174 fix, the CEO's review via the EM t_3cb9a4): the first
/// refusal hands out the words, the second and later hand out nothing (the press is only logged), and a new run (a new
/// instance) shows it again. Nothing on screen.
/// </summary>
public sealed class NotesRefusalNoteTests
{
    [Fact]
    public void The_first_refusal_shows_the_second_and_later_do_not_and_a_new_run_shows_again()
    {
        var run = new NotesRefusalNote();
        Assert.False(run.Shown);
        Assert.Equal("Quick notes: " + NotesFeature.NoSurface, run.Next(NotesFeature.NoSurface));
        Assert.True(run.Shown);
        Assert.Null(run.Next(NotesFeature.NoSurface));
        Assert.Null(run.Next(NotesFeature.NoSurface));
        Assert.Null(run.Next("a different reason"));   // once per run, whatever the reason
        Assert.Null(run.Next(null));

        var next = new NotesRefusalNote();   // a new app process
        Assert.False(next.Shown);
        Assert.Equal("Quick notes: " + NotesFeature.NoSurface, next.Next(NotesFeature.NoSurface));
        Assert.Null(next.Next(NotesFeature.NoSurface));
    }

    [Fact]
    public void No_reason_says_so_and_still_counts_as_the_one_note()
    {
        var run = new NotesRefusalNote();
        Assert.Equal("Quick notes: the pad did not open, and no reason came back", run.Next(null));
        Assert.Null(run.Next(""));
        Assert.Equal(NotesRefusalNote.Prefix + NotesRefusalNote.NoReason, NotesRefusalNote.Text(""));
    }

    [Fact]
    public void Two_refusals_at_once_hand_out_one_note()
    {
        for (int round = 0; round < 50; round++)
        {
            var run = new NotesRefusalNote();
            var got = new string?[8];
            Parallel.For(0, got.Length, i => got[i] = run.Next(NotesFeature.NoSurface));
            Assert.Single(got, g => g != null);
        }
    }
}
