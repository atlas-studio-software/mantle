using System.IO;
using System.Text.Json;
using Mantle.Core.Features.Downloads;
using Xunit;

namespace Mantle.Core.Tests.Downloads;

/// <summary>The Downloads button and the shelf's headings (ui/bar/downloads.js renderBtn and paint).</summary>
public class DownloadsWordsTests
{
    static JsonElement J(string s) => JsonDocument.Parse(s).RootElement.Clone();

    [Theory]
    [InlineData("{\"ok\":true,\"state\":\"resting\",\"count\":0}", true, "Paused while you play")]   // pushed as the feature goes to rest: the open shelf says so
    [InlineData("{\"ok\":false,\"state\":\"resting\"}", true, "Paused while you play")]                // asked for during the rest
    [InlineData("{\"ok\":true,\"state\":\"stopped\"}", true, "Downloads unavailable")]
    [InlineData("{\"ok\":false,\"state\":\"missing\"}", true, "Your Downloads folder is missing")]
    [InlineData("{\"ok\":true,\"state\":\"ok\",\"items\":[]}", false, null)]                          // an empty folder is a list
    [InlineData("null", false, null)]
    public void BAR_897_a_shelf_that_rests_is_never_read_as_an_empty_folder(string view, bool noList, string? big)
    {
        Assert.Equal(noList, DownloadsWords.NoList(J(view)));
        if (big != null) Assert.Equal(big, DownloadsWords.Heading(J(view).GetProperty("state").GetString()!));
    }

    [Fact]
    public void BAR_866_the_button_is_hidden_only_while_the_feature_is_off()
    {
        Assert.False(DownloadsWords.ButtonOf(J("{\"on\":false,\"ok\":true,\"newCount\":3}")).Shown);
        Assert.True(DownloadsWords.ButtonOf(J("{\"on\":true,\"ok\":true}")).Shown);
        Assert.True(DownloadsWords.ButtonOf(J("{\"ok\":false,\"state\":\"missing\"}")).Shown);
        Assert.True(DownloadsWords.ButtonOf(default).Shown);
    }

    [Theory]
    [InlineData("{\"state\":\"resting\",\"rev\":3}", "{\"state\":\"ok\",\"rev\":3}", true)]     // the game ended, or a press woke it: the folder did not change
    [InlineData("{\"state\":\"resting\"}", "{\"state\":\"missing\"}", true)]
    [InlineData("{\"state\":\"stopped\"}", "{\"state\":\"ok\"}", true)]
    [InlineData("{\"state\":\"ok\",\"rev\":3}", "{\"state\":\"ok\",\"rev\":3}", false)]
    [InlineData("{\"state\":\"ok\",\"rev\":3}", "{\"state\":\"ok\",\"rev\":4}", true)]
    [InlineData("{\"state\":\"ok\",\"rev\":3}", "{\"state\":\"ok\"}", false)]
    [InlineData("null", "{\"state\":\"ok\",\"rev\":0}", true)]
    [InlineData("{\"state\":\"resting\"}", "{\"state\":\"resting\",\"rev\":9}", false)]
    [InlineData("{\"state\":\"ok\",\"rev\":3}", "{\"state\":\"resting\",\"rev\":9}", false)]
    [InlineData("{\"state\":\"resting\"}", "null", false)]
    public void BAR_897_an_open_shelf_reads_again_once_the_feature_is_awake(string view, string state, bool reads) =>
        Assert.Equal(reads, DownloadsWords.ReadsAgain(J(view), J(state)));

    [Theory]
    [InlineData("{\"state\":\"resting\",\"reason\":\"a game\"}", "resting")]   // the rest came while the folder was being read: said when the read ends
    [InlineData("{\"state\":\"stopped\"}", "stopped")]
    [InlineData("null", "ok")]
    [InlineData("{\"state\":\"ok\"}", "ok")]
    public void BAR_897_a_rest_that_starts_during_the_read_is_shown_when_it_ends(string heard, string shown) =>
        Assert.Equal(shown, DownloadsWords.AfterRead(J("{\"state\":\"ok\",\"rev\":3}"), J(heard)).GetProperty("state").GetString());

    [Theory]
    [InlineData("null", "Downloads — reading…", "reading", 0)]
    [InlineData("{\"ok\":true,\"state\":\"ok\",\"newCount\":0}", "Downloads", "ok", 0)]
    [InlineData("{\"ok\":true,\"state\":\"ok\",\"newCount\":4}", "Downloads — 4 new", "new", 4)]
    [InlineData("{\"ok\":false,\"state\":\"missing\",\"reason\":\"it is gone\",\"newCount\":4}", "Downloads unavailable — it is gone", "off", 0)]
    [InlineData("{\"ok\":false}", "Downloads unavailable — no reason was given", "off", 0)]
    [InlineData("{\"ok\":true,\"state\":\"unreadable\",\"reason\":\"no right\"}", "Downloads unavailable — no right", "off", 0)]
    [InlineData("{\"ok\":true,\"state\":\"resting\",\"reason\":\"a game is running\",\"newCount\":2}", "Downloads", "resting", 0)]
    [InlineData("{\"ok\":true,\"state\":\"stopped\"}", "Downloads — stopped", "resting", 0)]
    public void BAR_868_the_tooltip_says_reading_new_unavailable_or_resting(string state, string tip, string status, int fresh)
    {
        var b = DownloadsWords.ButtonOf(J(state));
        Assert.Equal(tip, b.Tip);
        Assert.Equal(status, b.Status);
        Assert.Equal(fresh, b.Fresh);
        Assert.Equal(status == "off", b.Bad);
        Assert.Equal(status == "resting", b.Resting);
    }

    [Theory]
    [InlineData("null", false)]
    [InlineData("{\"ok\":true,\"state\":\"ok\"}", false)]
    [InlineData("{\"ok\":true,\"state\":\"resting\",\"reason\":\"a game is running\"}", false)]   // a press opens it during a game too
    [InlineData("{\"ok\":true,\"state\":\"stopped\"}", true)]
    [InlineData("{\"ok\":false,\"state\":\"missing\"}", true)]
    public void BAR_868_the_button_is_muted_only_when_a_press_would_not_help(string state, bool muted) => Assert.Equal(muted, DownloadsWords.Muted(J(state)));

    [Theory]
    [InlineData("missing", "Your Downloads folder is missing")]
    [InlineData("unreadable", "Mantle cannot read your Downloads folder")]
    [InlineData("unresolved", "Downloads folder not found")]
    [InlineData("reading", "Not read yet")]
    [InlineData("resting", "Paused while you play")]
    [InlineData("error", "Downloads unavailable")]
    [InlineData("", "Downloads unavailable")]
    public void BAR_895_every_state_without_a_list_has_its_heading(string state, string heading) => Assert.Equal(heading, DownloadsWords.Heading(state));

    [Fact]
    public void BAR_894_905_the_reading_words_the_cut_off_note_and_the_shorter_list()
    {
        Assert.Equal("Reading your Downloads folder…", DownloadsWords.Reading);
        Assert.StartsWith("This panel may be cut off at the screen edge: ", DownloadsWords.CutOff);
        Assert.Equal(366, DownloadsWords.ListMax("", null));
        Assert.Equal(300, DownloadsWords.ListMax("a note", null));
        Assert.Equal(300, DownloadsWords.ListMax(null, "a detail"));
    }

    /// The path only: nothing in the folder is listed or opened.
    [Fact]
    public void BAR_873_Windows_names_the_known_Downloads_folder()
    {
        var p = DownloadsFeature.KnownDownloads();
        Assert.False(string.IsNullOrEmpty(p), "Windows gave no Downloads folder");
        Assert.True(Path.IsPathFullyQualified(p!), "not a full path");
    }
}
