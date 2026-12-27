using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.Layouts;
using Xunit;

namespace Mantle.Core.Tests.Features.Layouts;

// The result pop-up's rules (ui/layouts/layouts.js): what it reads, how long it stays, what it says after Undo.
public class LayoutsToastTests
{
    [Fact]
    public void It_reads_what_the_feature_sent_and_stays_longer_for_reasons_and_for_undo()
    {
        LayoutsToast.Shown Read(string text, string[]? lines, string tone, bool undo) =>
            LayoutsToast.Read(Lay.J(LayoutsToast.Payload(text, lines, tone, undo).ToJsonString()))!;
        var plain = Read("Saved Work: 2 windows (Notes)", null, "", false);
        Assert.Equal("Saved Work: 2 windows (Notes)", plain.Text);
        Assert.Empty(plain.Lines);
        Assert.False(plain.Warn);
        Assert.Equal(LayoutsToast.HoldMs, plain.HoldMs);
        var warn = Read("Work: 1 not found", ["Notion isn't installed"], "warn", false);
        Assert.True(warn.Warn);
        Assert.Equal(LayoutsToast.HoldMs + LayoutsToast.PerLineMs, warn.HoldMs);
        var undo = Read("Work: 2 placed", null, "", true);
        Assert.True(undo.Undo);
        Assert.True(undo.HoldMs >= LayoutsToast.UndoHoldMs);
        Assert.True(undo.BackstopMs > undo.HoldMs + LayoutsToast.FadeMs);
        Assert.True(LayoutsToast.WindowH >= 2 * LayoutsToast.Margin + 18 + 2 * 18 + LayoutsToast.LinesShown * (2 * 15 + 2) + 17);   // the tallest result fits
    }

    [Fact]
    public void It_shows_four_reasons_and_counts_the_rest()
    {
        var t = LayoutsToast.Make("Work: 7 not found", Enumerable.Range(1, 7).Select(i => $"App {i} isn't installed").ToArray(), true);
        Assert.True(t.Lines.Count == LayoutsToast.LinesShown + 1);
        Assert.Contains("App 1", t.Lines[0]);
        Assert.Contains("and 3 more", t.Lines[^1]);
    }

    [Fact]
    public void It_shows_nothing_for_an_empty_or_broken_message()
    {
        Assert.Null(LayoutsToast.Read(Lay.J("{\"text\":\"\"}")));
        Assert.Null(LayoutsToast.Read(Lay.J("{}")));
        Assert.Null(LayoutsToast.Read(Lay.J("[]")));
    }

    [Fact]
    public void A_failed_undo_is_said_in_the_same_pop_up()
    {
        Assert.Null(LayoutsToast.AfterUndo(true, true, ""));   // the feature's own message follows
        Assert.True(LayoutsToast.AfterUndo(true, false, "there is nothing to undo")!.Warn);
        Assert.Contains("there is nothing to undo", LayoutsToast.AfterUndo(true, false, "there is nothing to undo")!.Lines);
        Assert.Contains(LayoutsToast.NoAnswer, LayoutsToast.AfterUndo(false, false, "")!.Lines);
    }
}
