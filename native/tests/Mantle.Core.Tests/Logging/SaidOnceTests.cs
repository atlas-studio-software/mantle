using System;
using System.IO;
using System.Linq;
using Mantle.Core.Logging;
using Xunit;

namespace Mantle.Core.Tests.Logging;

public class SaidOnceTests
{
    [Fact]
    public void A_reason_is_news_once_and_again_after_another_reason_or_after_it_worked()
    {
        var s = new SaidOnce();
        Assert.Equal(new[] { true, false, false, true, true, false }, new[] { "a", "a", "a", "b", "a", "a" }.Select(s.News));
        s.Worked();
        Assert.True(s.News("a"));
        Assert.False(s.News("a"));
    }
}
