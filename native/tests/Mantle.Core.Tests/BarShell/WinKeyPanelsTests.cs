using System.Text.Json;
using Mantle.Core.Features.BarShell;
using Mantle.Core.Features.Notifications;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

public class WinKeyPanelsTests
{
    [Fact]
    public void The_event_says_the_letter_and_only_a_banner_click_says_open_only()
    {
        Assert.Equal("{\"key\":\"n\"}", WinKeyPanels.Ask("n").GetRawText());
        Assert.Equal("{\"key\":\"n\",\"only\":\"open\"}", WinKeyPanels.Ask("n", onlyOpen: true).GetRawText());
        Assert.Equal(("a", false), WinKeyPanels.Read(WinKeyPanels.Ask("a")));
        Assert.Equal(("n", true), WinKeyPanels.Read(WinKeyPanels.Ask("n", true)));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"key\":5}")]
    public void An_event_that_names_no_key_opens_nothing(string json)
    {
        var (key, only) = WinKeyPanels.Read(JsonDocument.Parse(json).RootElement);
        Assert.Null(key);
        Assert.False(only);
        Assert.Equal("none", NotificationWords.WinKey(key, only, null, true));
    }

    [Fact]
    public void Only_the_two_chords_have_a_letter()
    {
        Assert.Equal("n", WinKeyPanels.Letter("Win+N"));
        Assert.Equal("a", WinKeyPanels.Letter("Win+A"));
        Assert.Null(WinKeyPanels.Letter("Win+V"));
        Assert.Null(WinKeyPanels.Letter(null));
    }
}
