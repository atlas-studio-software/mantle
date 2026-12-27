using System;
using System.Threading.Tasks;
using Mantle.Core.Features.Switcher;
using Xunit;

namespace Mantle.Core.Tests.Features.Switcher;

public class SwitcherPicturesTests
{
    [Fact]
    public async Task A_picture_that_failed_once_is_tried_again_and_then_kept()
    {
        var p = new SwitcherPictures<string>();
        int asked = 0;
        Task<string> Decode(string u) => ++asked == 1 ? Task.FromException<string>(new InvalidOperationException("not now")) : Task.FromResult("picture of " + u);

        var (none, why) = await p.Get("a", Decode);
        Assert.Null(none);
        Assert.Equal("not now", why?.Message);
        Assert.Equal(("picture of a", (Exception?)null), await p.Get("a", Decode));
        Assert.Equal("picture of a", (await p.Get("a", Decode)).Picture);
        Assert.Equal(2, asked);                         // decoded once more, never a third time
    }

    [Fact]
    public async Task A_decoder_that_throws_at_once_is_words_too()
    {
        var (none, why) = await new SwitcherPictures<string>().Get("a", _ => throw new FormatException("not base64"));
        Assert.Null(none);
        Assert.IsType<FormatException>(why);
    }

    [Fact]
    public async Task The_store_is_emptied_only_when_it_holds_more_than_a_screenful()
    {
        var p = new SwitcherPictures<string>();
        for (int i = 0; i < SwitcherPictures<string>.Max; i++) await p.Get("p" + i, Task.FromResult);
        p.Trim();
        Assert.Equal(SwitcherPictures<string>.Max, p.Count);
        await p.Get("one more", Task.FromResult);
        p.Trim();
        Assert.Equal(0, p.Count);
    }
}
