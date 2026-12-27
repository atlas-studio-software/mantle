using Mantle.Core.Features.BarShell;
using Xunit;

namespace Mantle.Core.Tests.BarShell;

// ui/bar/bar.js PLAIN / plain() / said(): BAR-043.
public sealed class PlainWordsTests
{
    [Theory]
    [InlineData("the sidecar is not running", "Mantle's helper is not running")]
    [InlineData("window.mantle is undefined", "Mantle is nothing")]
    [InlineData("bar.pinned failed: no answer", "Mantle failed: no answer")]
    [InlineData("the bridge bar.open is gone", "Mantle is gone")]
    [InlineData("could not read it (main.js buildPinned)  twice", "could not read it twice")]
    [InlineData("open C:/x failed (ENOENT)", "open C:/x failed")]
    [InlineData("no hwnd for this AUMID", "no window for this app")]
    [InlineData(null, "")]
    public void Words_only_for_the_log_are_replaced_or_removed(string? raw, string plain) => Assert.Equal(plain, PlainWords.Plain(raw));

    [Fact]
    public void A_reason_that_still_reads_technically_gives_way_to_the_bars_own_sentence()
    {
        Assert.Equal("Windows said no", PlainWords.Said("Windows said no", "fallback"));
        Assert.Equal("fallback", PlainWords.Said("the hook timed out after 4000 ms", "fallback"));
        Assert.Equal("fallback", PlainWords.Said("explorer.exe did not answer", "fallback"));
        Assert.Equal("fallback", PlainWords.Said("", "fallback"));
        Assert.Equal("fallback", PlainWords.Said(null, "fallback"));
    }
}
