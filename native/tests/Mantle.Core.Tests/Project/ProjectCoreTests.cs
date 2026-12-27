using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.Project;
using Xunit;

namespace Mantle.Core.Tests.Project;

// lane n-winp-emoji: the words and rules of the Win+P pop-up (lib/features/_project-core.js; its cases in
// lib/features/qstiles.test.js), pure. Made-up reads only: no display on this PC is read.
public class ProjectCoreTests
{
    static ProjectRead R(string json) => ProjectRead.Of(JsonDocument.Parse(json).RootElement)!;
    static readonly ProjectRead Two = R("{\"current\":\"extend\",\"connected\":2,\"available\":[\"internal\",\"clone\",\"extend\",\"external\"]}");
    static readonly ProjectRead One = R("{\"current\":\"internal\",\"connected\":1,\"available\":[\"internal\"]}");
    static ProjectState S(ProjectRead? rd, string phase = "choose") => ProjectState.Start with { Read = rd, Phase = phase, Sel = ProjectCore.StartSel(rd) };

    [Fact]
    public void The_four_choices_in_Windows_order_with_their_help()
    {
        Assert.Equal(new[] { "internal", "clone", "extend", "external" }, ProjectCore.Modes.Select(m => m.Id));
        Assert.Equal(new[] { "PC screen only", "Duplicate", "Extend", "Second screen only" }, ProjectCore.Modes.Select(m => m.Label));
        Assert.Equal(new[] { "Show everything on this screen only", "Show the same thing on both screens", "Use both screens as one wide desktop", "Show everything on the second screen only" }, ProjectCore.Modes.Select(m => m.Help));
        Assert.Equal("Second screen", ProjectCore.Mode("external")!.Short);
        Assert.Null(ProjectCore.Mode("custom"));
    }

    [Fact]
    public void A_reply_becomes_a_read_and_anything_else_is_no_read()
    {
        var r = R("{\"current\":\"clone\",\"available\":[\"clone\",3],\"unavailable\":{\"external\":\"no\"},\"connected\":2,\"pending\":{\"token\":\"t1\",\"kind\":\"topology\",\"revertsInMs\":9000}}");
        Assert.Equal(new[] { "clone" }, r.Available);
        Assert.Equal(new ProjectPending("t1", "topology", 9000), r.Pending);
        Assert.Null(ProjectRead.Of(JsonDocument.Parse("[]").RootElement));
        Assert.Null(R("{\"pending\":null}").Pending);
        Assert.Null(R("{}").Connected);
    }

    [Fact]
    public void One_display_leaves_only_the_PC_screen_and_says_why()
    {
        Assert.True(ProjectCore.Single(One));
        Assert.True(ProjectCore.Single(R("{\"available\":[\"internal\"]}")));
        Assert.False(ProjectCore.Single(R("{\"available\":[\"internal\",\"extend\"]}")));
        Assert.False(ProjectCore.Single(null));
        Assert.Equal(new string?[] { null, "Only one display is connected", "Only one display is connected", "Only one display is connected" }, ProjectCore.Modes.Select(m => ProjectCore.WhyNot(One, m.Id)));
        var v = ProjectCore.View(S(One), 0);
        Assert.Equal(ProjectCore.OneDisplay, v.Note);
        Assert.False(v.NoteWarn);
        Assert.Equal(3, v.Rows.Count(r => r.Disabled));
        foreach (int step in new[] { 1, -1 }) Assert.Equal("internal", ProjectCore.Next(One, "internal", step));
    }

    [Fact]
    public void A_choice_Windows_would_not_take_is_greyed_with_its_reason()
    {
        var r = R("{\"current\":\"internal\",\"connected\":2,\"available\":[\"internal\",\"extend\"],\"unavailable\":{\"clone\":\"the screens share no size\"}}");
        Assert.Equal("The screens share no size", ProjectCore.WhyNot(r, "clone"));
        Assert.Equal("Windows would not take this layout now", ProjectCore.WhyNot(r, "external"));
        Assert.Null(ProjectCore.WhyNot(r, "extend"));
        Assert.Null(ProjectCore.WhyNot(null, "clone"));
        Assert.Equal("extend", ProjectCore.Next(r, "internal", 1));   // greyed rows are stepped over
        Assert.Equal("internal", ProjectCore.Next(r, "extend", 1));
        Assert.Equal("extend", ProjectCore.Next(r, "internal", -1));
        Assert.Equal(("internal", "extend"), (ProjectCore.End(r, false), ProjectCore.End(r, true)));
    }

    [Fact]
    public void The_selection_starts_on_the_layout_now_else_on_the_first_that_can_be_picked()
    {
        Assert.Equal("extend", ProjectCore.StartSel(Two));
        Assert.Equal("clone", ProjectCore.StartSel(R("{\"current\":\"custom\",\"connected\":2,\"available\":[\"clone\",\"extend\"]}")));
        Assert.Equal("internal", ProjectCore.StartSel(null));
        Assert.Equal("extend", ProjectCore.Next(Two, "nothing", 1));
        Assert.Equal(new[] { "external", "internal", "clone", "extend" }, Steps(Two, "extend"));
    }

    static List<string> Steps(ProjectRead rd, string from) { var l = new List<string>(); for (int i = 0; i < 4; i++) l.Add(from = ProjectCore.Next(rd, from, 1)); return l; }

    [Fact]
    public void The_notes_reading_failed_custom_and_a_note_of_its_own()
    {
        Assert.Equal(("Reading your displays…", false), (ProjectCore.View(S(null), 0).Note, ProjectCore.View(S(null), 0).NoteWarn));
        var bad = ProjectCore.View(S(null) with { ReadError = "no answer" }, 0);
        Assert.Equal(("Mantle could not read your displays just now: no answer", true), (bad.Note, bad.NoteWarn));
        var custom = ProjectCore.View(S(R("{\"current\":\"custom\",\"connected\":2,\"available\":[\"internal\",\"clone\",\"extend\",\"external\"]}")), 0);
        Assert.Equal("Your displays use a custom layout. Pick one of these to switch to it.", custom.Note);
        Assert.DoesNotContain(custom.Rows, r => r.Current);
        var two = ProjectCore.View(S(Two), 0);
        Assert.Null(two.Note);
        Assert.Equal("Project", two.Title);
        Assert.Equal(new[] { false, false, true, false }, two.Rows.Select(r => r.Current));
        Assert.Equal("said", ProjectCore.View(S(One) with { Note = "said", NoteWarn = true }, 0).Note);
        Assert.Equal("Switching…", ProjectCore.View(S(Two, "applying"), 0).Title);
    }

    [Fact]
    public void The_keep_question_counts_down_and_names_the_old_layout()
    {
        var st = S(Two, "confirm") with { Confirm = new ProjectConfirm("t", "clone", "extend", 15000, false) };
        var v = ProjectCore.View(st, 0);
        Assert.Equal(("Keep these display settings?", 15, "Switching back to Extend in 15 s"), (v.Title, v.Left, v.Text));
        Assert.Equal(1, ProjectCore.View(st, 14001).Left);
        Assert.Equal(0, ProjectCore.View(st, 99999).Left);
        Assert.Equal("Switching back to the old layout in 15 s", ProjectCore.View(st with { Confirm = st.Confirm! with { From = "custom" } }, 0).Text);
        Assert.Equal("Test run: nothing on this PC changed. In a real run, Extend comes back in 15 s unless you keep it.",
            ProjectCore.View(st with { Confirm = st.Confirm! with { Dry = true } }, 0).Text);
    }

    [Fact]
    public void The_tile_says_the_layout_and_with_the_pop_up_off_it_is_Windows_own()
    {
        Assert.Equal(new ProjectTile("Extend", "Now: Extend. Click to choose how your screens are used (Win+P)", false), ProjectCore.Tile(true, Two, null));
        Assert.Equal(new ProjectTile("PC screen only", ProjectCore.OneDisplay + "\nClick to see the choices (Win+P)", false), ProjectCore.Tile(true, One, null));
        Assert.Equal(new ProjectTile("Choose…", "Choose how your screens are used (Win+P)", false), ProjectCore.Tile(true, null, null));
        Assert.Equal(new ProjectTile("Unknown", "Project: your displays could not be read (x). Click to choose anyway", false), ProjectCore.Tile(true, null, "x"));
        Assert.Equal("Custom layout", ProjectCore.Tile(true, Two with { Current = "custom" }, null).Sub);
        Assert.Equal("Second screen", ProjectCore.Tile(true, Two with { Current = "external" }, null).Sub);
        var off = ProjectCore.Tile(false, Two, null);
        Assert.Equal("Windows’ panel", off.Sub);
        Assert.Equal("Project: Mantle’s pop-up is switched off in the tray, so this opens Windows’ own (Win+P)", off.Tip);
        Assert.True(off.Windows);
    }

    [Fact]
    public void The_card_sits_12_in_from_the_right_and_8_under_a_bar_at_the_top()
    {
        var work = new ProjectRect(0, 0, 1536, 816);
        Assert.Equal(new ProjectRect(1536 - 12 - 340, 8, 340, 388), ProjectCore.Place(work, null));
        Assert.Equal(52 + 8, ProjectCore.Place(work, 52).Y);
        Assert.Equal(8, ProjectCore.Place(work, 860).Y);                          // the bar is at the bottom
        Assert.Equal(40 + 8, ProjectCore.Place(work with { Y = 40 }, 36).Y);      // the work area already starts under it
        Assert.Equal(-1920 + 1920 - 12 - 340, ProjectCore.Place(new ProjectRect(-1920, 0, 1920, 1040), null).X);
        var small = ProjectCore.Place(new ProjectRect(0, 0, 300, 200), null);     // never outside a small screen
        Assert.Equal((0d, 0d), (small.X, small.Y));
    }

    [Theory]
    [InlineData("the sidecar timed out", "Mantle's helper did not answer. Try again in a moment")]
    [InlineData("EPIPE while writing", "Mantle's helper did not answer. Try again in a moment")]
    [InlineData("Windows said no\nat line 4", "Windows said no")]
    [InlineData("", "Windows gave no reason")]
    public void A_failure_is_said_in_plain_words(string raw, string said) => Assert.Equal(said, ProjectCore.PlainError(raw));
}
