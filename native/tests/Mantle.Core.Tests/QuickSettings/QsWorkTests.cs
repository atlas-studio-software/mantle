using Mantle.Core.Features.QuickSettings;
using Xunit;

namespace Mantle.Core.Tests.QuickSettings;

public class QsWorkTests
{
    /// The list closed while Mantle scanned, connected or switched the output: the answer is dropped, so the next opening
    /// must not find any of it still under way (its buttons stayed off until Mantle was started again).
    [Theory]
    [InlineData("wifi")]
    [InlineData("bt")]
    [InlineData("sound")]
    public void A_list_left_in_the_middle_of_something_opens_again_with_nothing_under_way(string view)
    {
        var w = new QsWork();
        w.Enter(view);
        int asked = w.Gen;
        w.Scanning = true; w.Wifi = ("ssid:Cafe", "connect"); w.Bt = ("d1", "connect"); w.Output = "o1";
        Assert.True(w.Alive(asked, view));
        w.Leave();
        Assert.False(w.Alive(asked, view));
        w.Enter(view);
        Assert.False(w.Alive(asked, view));   // the late answer is not this opening's
        Assert.Equal((view, false, null, null, null), (w.View, w.Scanning, w.Wifi?.Key, w.Bt?.Id, w.Output));
    }
}
