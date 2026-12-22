using System;
using System.Text.Json;
using Mantle.Core.Features.Clipboard;
using Xunit;

namespace Mantle.Core.Tests.ClipEmoji;

// lane n-launcher-clip: the clipboard panel's words (ui/clipboard/clipboard.js banner, renderEmpty, renderFoot, body).
public class ClipWordsTests
{
    static JsonElement J(string s) => JsonDocument.Parse(s).RootElement.Clone();
    static ClipBanner? B(string list, string arm = "{}") => ClipWords.Banner(J(list), J(arm));

    // CLIP-066
    [Theory]
    [InlineData(0, 0, "")]
    [InlineData(1, 0, "1 item")]
    [InlineData(1, 1, "1 item, 1 pinned")]
    [InlineData(12, 3, "12 items, 3 pinned")]
    public void The_count_is_a_sentence(int n, int pins, string want) => Assert.Equal(want, ClipWords.Count(n, pins));

    // CLIP-018, CLIP-042, CLIP-051: each caveat in words, the most serious one wins
    [Fact]
    public void The_banner_says_the_most_serious_caveat_and_only_that_one()
    {
        Assert.Null(B("{\"mode\":\"history\"}"));
        Assert.Null(ClipWords.Banner(null, null));
        Assert.Equal("Not recording new copies: the listener failed.", B("{\"mode\":\"off\",\"error\":\"the listener failed\",\"stopped\":true,\"pinsError\":\"x\"}")!.Text);
        Assert.Equal("Clipboard history is switched off in the Mantle tray menu.", B("{\"mode\":\"off\",\"stopped\":true}", "{\"elevated\":true}")!.Text);
        Assert.Null(B("{\"mode\":\"off\"}"));
        var test = B("{\"mode\":\"observe\"}")!;
        Assert.True(test.Info);
        Assert.Equal("Pinned items: the file could not be read.", B("{\"mode\":\"history\",\"pinsError\":\"the file could not be read.\"}", "{\"elevated\":true}")!.Text);
        var up = B("{\"mode\":\"history\"}", "{\"elevated\":true,\"selfElevated\":false}")!;
        Assert.Equal(ClipWords.Elevated, up.Text);
        Assert.False(up.Info);
        Assert.Null(B("{\"mode\":\"history\"}", "{\"elevated\":true,\"selfElevated\":true}"));
        Assert.Equal("Mantle could not tell.", B("{\"mode\":\"history\"}", "{\"error\":\"Mantle could not tell.\"}")!.Text);
    }

    // CLIP-037: why the last copy is not in the list
    [Theory]
    [InlineData("private", "the app that copied it marked it private (password managers do), so Mantle never keeps it", true)]
    [InlineData("busy", "another app was holding the clipboard when it changed", false)]
    [InlineData("tooLarge", "it is larger than the 4 MB an item can be", false)]
    [InlineData("unreadableImage", "its picture could not be read", false)]
    [InlineData("unsupported", "it holds no text, picture or files that Mantle can keep", false)]
    [InlineData("error", "it could not be read", false)]
    public void A_skipped_last_copy_says_why(string reason, string words, bool info)
    {
        var b = B("{\"mode\":\"history\",\"stats\":{\"recent\":[{\"result\":\"skipped\",\"reason\":\"" + reason + "\"},{\"result\":\"added\"}]}}")!;
        Assert.Equal("Your last copy is not here: " + words + ".", b.Text);
        Assert.Equal(info, b.Info);
    }

    [Fact]
    public void A_kept_last_copy_or_an_unknown_reason_says_nothing()
    {
        Assert.Null(B("{\"mode\":\"history\",\"stats\":{\"recent\":[{\"result\":\"added\"},{\"result\":\"skipped\",\"reason\":\"busy\"}]}}"));
        Assert.Null(B("{\"mode\":\"history\",\"stats\":{\"recent\":[]}}"));
        Assert.Null(B("{\"mode\":\"history\",\"stats\":{\"recent\":[{\"result\":\"skipped\",\"reason\":\"brand-new\"}]}}"));
    }

    // CLIP-066: the empty states
    [Fact]
    public void The_empty_state_tells_no_match_an_unread_history_and_an_empty_one_apart()
    {
        Assert.Equal(("Nothing copied yet", "Copy text, a picture or files and it shows up here. Mantle keeps this history in memory only; pinned items are saved, encrypted."), ClipWords.Empty("", null, true));
        Assert.Equal(("Nothing matches “zz”", "Backspace edits the filter."), ClipWords.Empty("zz", null, true));
        Assert.Equal(("The clipboard history could not be read", "Mantle's helper did not answer."), ClipWords.Empty("zz", "Mantle's helper did not answer", true));
        Assert.Equal(("The clipboard history could not be read", "Mantle's helper did not answer."), ClipWords.Empty("", ClipWords.UnreadPrefix + "Mantle's helper did not answer", true));   // not said twice
    }

    // CLIP-039, 068: without a pins file (native may not write it) nothing in the panel says that pins are saved
    [Fact]
    public void Without_a_pins_file_the_empty_state_and_the_pin_tooltip_promise_this_run_only()
    {
        Assert.Equal(("Nothing copied yet", "Copy text, a picture or files and it shows up here. Mantle keeps this history in memory only, and pinned items are kept only until Mantle closes this time."), ClipWords.Empty("", null, false));
        Assert.Equal("Pin: keep it after Clear all, until Mantle closes (P)", ClipWords.PinTip(false));
        Assert.Equal("Pin: keep it after Clear all and restarts (P)", ClipWords.PinTip(true));
    }

    // CLIP-065: files on a row
    [Fact]
    public void Files_show_three_and_count_the_rest_and_a_name_without_an_extension_is_a_folder()
    {
        var f = new ClipFile("a.txt", null);
        Assert.Null(ClipWords.MoreFiles(new ClipItem { FileCount = 3, Files = new[] { f, f, f } }));
        Assert.Equal("+ 5 more", ClipWords.MoreFiles(new ClipItem { FileCount = 8, Files = new[] { f, f, f, f } }));
        Assert.False(ClipWords.LooksLikeFolder(f));
        Assert.True(ClipWords.LooksLikeFolder(new ClipFile("Holiday plans", null)));
        Assert.True(ClipWords.LooksLikeFolder(new ClipFile("v1.2", null, true)));
    }

    // CLIP-067: the footer
    [Fact]
    public void The_pin_key_is_Ctrl_P_while_the_filter_has_the_typing()
    {
        Assert.Equal("P", ClipWords.Foot("", false)[2].Key);
        Assert.Equal("Ctrl+P", ClipWords.Foot("a", false)[2].Key);
        Assert.Equal("Ctrl+P", ClipWords.Foot("", true)[2].Key);
        Assert.Equal(("Esc", "Close"), ClipWords.Foot("", false)[^1]);
    }

    // CLIP-064
    [Fact]
    public void Only_a_base64_picture_is_a_thumbnail()
    {
        Assert.Equal(new byte[] { 1, 2, 3 }, ClipWords.Thumb("data:image/jpeg;base64,AQID"));
        Assert.Null(ClipWords.Thumb(null));
        Assert.Null(ClipWords.Thumb("https://example.com/a.png"));
        Assert.Null(ClipWords.Thumb("data:image/png;base64,!!"));
        Assert.Null(ClipWords.Thumb("data:image/png;base64,"));
        Assert.Equal("Picture, 640 by 360", ClipWords.Picture(new ClipItem { W = 640, H = 360 }));
    }
}
