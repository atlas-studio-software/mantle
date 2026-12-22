using System.Linq;
using Mantle.Core.Features.Launcher;
using Mantle.Core.Features.LauncherIndex;
using Xunit;

namespace Mantle.Core.Tests.Launcher;

public sealed class LauncherWordsTests
{
    static LauncherItem Item(string kind, string name = "Row") => new() { Id = kind + ":1", Kind = kind, Name = name };

    [Theory]   // LAU-081
    [InlineData("the sidecar is not running", "Mantle's helper is not running")]
    [InlineData("The running sidecar did not answer", "Mantle's helper did not answer")]
    [InlineData("spawn ENOENT: no such program", "No such program")]
    [InlineData("it could not be opened (0x80070002)", "It could not be opened")]
    [InlineData("it could not be opened 0x80070002", "It could not be opened")]
    [InlineData("it ended (code -1)", "It ended")]
    [InlineData("access was refused (EACCES)", "Access was refused")]
    [InlineData("wt.exe not found", "wt.exe not found")]
    [InlineData("the browser (Edge) is closed", "The browser (Edge) is closed")]
    [InlineData("ENOENT", "ENOENT")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Reasons_read_as_plain_words(string? raw, string said) => Assert.Equal(said, LauncherWords.Plain(raw));

    [Fact]
    public void A_line_keeps_the_raw_text_only_when_the_words_differ()
    {
        Assert.Null(LauncherWords.Line("Nothing opened").Detail);
        Assert.Equal("nothing opened (EPERM)", LauncherWords.Line("nothing opened (EPERM)").Detail);
    }

    [Fact]   // LAU-078, 079
    public void The_footer_has_one_line_per_problem_with_the_index_first()
    {
        var lines = LauncherWords.Footer("boom", [new("apps", 0, "error", "denied"), new("settings", 3, "ok", ""), new("power", 0, "error", ""), new("odd", 0, "error", "x")], "no frame");
        Assert.Equal(5, lines.Count);
        Assert.Equal(new LauncherLine(LauncherWords.IndexFailed, "boom"), lines[0]);
        Assert.Equal("apps: denied", lines[1].Detail);
        Assert.Equal("power: no reason given", lines[2].Detail);
        Assert.StartsWith("Part of the search", lines[3].Text);
        Assert.Equal(new LauncherLine(LauncherWords.NoPicture, "no frame"), lines[4]);
        Assert.Empty(LauncherWords.Footer(null, [new("apps", 3, "ok", "")], null));
    }

    [Fact]   // LAU-073, 074, 077
    public void Empty_lists_and_counts_say_which_kind_of_empty()
    {
        Assert.StartsWith("No apps to show yet.", LauncherWords.Empty(" ", false, false));
        Assert.StartsWith("Type to search", LauncherWords.Empty("", true, false));
        Assert.Equal("Nothing matches ‘zz’ yet. Searching your files…", LauncherWords.Empty("zz ", false, true));
        Assert.Equal("Nothing matches ‘zz’", LauncherWords.Empty("zz", false, false));
        Assert.Equal(["Loading", "No results", "1 result", "4 results"],
            new[] { LauncherWords.Counts(false, 0), LauncherWords.Counts(true, 0), LauncherWords.Counts(true, 1), LauncherWords.Counts(true, 4) });
    }

    static string Keys(LauncherItem? it, bool armed = false, bool bad = false, int groups = 1) =>
        string.Join("; ", LauncherWords.Hint(it, armed, bad, groups).Select(k => k.Key + " " + k.Word));

    [Fact]   // LAU-061, 062
    public void The_footer_names_what_Enter_does_on_the_selected_row()
    {
        Assert.Equal("Enter Open; Esc Close", Keys(Item("app")));
        Assert.Equal("Enter Run; Tab Next group; Esc Close", Keys(Item("command"), groups: 2));
        Assert.Equal("Enter Open; Ctrl+Enter Show in folder; Esc Close", Keys(Item("file")));
        Assert.Equal("Enter Search the web; Esc Close", Keys(Item("web")));
        Assert.Equal("Enter Restart; Esc Close", Keys(Item("power", "Restart")));
        Assert.Equal("Enter Copy answer; Esc Close", Keys(Item("calc")));
        Assert.Equal("Esc Close", Keys(Item("calc"), bad: true));
        Assert.Equal("Enter Confirm; Esc Cancel", Keys(Item("power", "Restart"), armed: true, groups: 3));
        Assert.Equal("Esc Close", Keys(null));
    }

    [Fact]   // LAU-069
    public void The_dots_of_a_search_that_runs_step_and_start_again() => Assert.Equal("|.|..|...||.", string.Join("|", Enumerable.Range(0, 6).Select(LauncherWords.Dots)));

    [Fact]   // LAU-063
    public void A_row_without_a_name_says_so() => Assert.Equal("(unnamed)", LauncherWords.RowName(Item("app", "")));

    [Theory]   // LAU-085, 090, 092, 094, 100
    [InlineData("app", "gone", false, "gone")]
    [InlineData("app", null, false, "it did not open, and no reason came back")]
    [InlineData("power", "", false, "Sleep did not happen, and no reason came back")]
    [InlineData("power", "timeout", true, "the Sleep request failed: timeout")]
    [InlineData("file", null, true, "the open request failed: no reason given")]
    [InlineData("calc", null, false, "nothing was copied, and no reason came back")]
    [InlineData("web", null, false, "the search did not open, and no reason came back")]
    public void A_failure_is_never_silent(string kind, string? reason, bool request, string said) =>
        Assert.Equal(said, LauncherWords.Failed(kind, "Sleep", reason, request));

    [Fact]
    public void A_flat_island_is_a_fault_only_when_the_picture_failed()
    {
        Assert.Equal("the desktop still is missing: x", LauncherWords.FrostFailed("fallback: the desktop still is missing: x"));
        Assert.Null(LauncherWords.FrostFailed("frost soft"));
        Assert.Null(LauncherWords.FrostFailed(null));
        Assert.Null(LauncherWords.FrostFailed("fallback: the look has not been read yet"));
        Assert.Null(LauncherWords.FrostFailed("fallback: Mantle hasn't shared a desktop wallpaper yet"));
        Assert.Null(LauncherWords.FrostFailed("fallback: Windows shows a plain colour, not a picture, so there is no wallpaper picture to share"));
    }
}
