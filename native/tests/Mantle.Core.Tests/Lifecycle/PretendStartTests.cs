using System.Text.Json;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

public class PretendStartTests
{
    [Fact]
    public void ItSaysWhatWouldHaveBeenStarted()
    {
        using var d = JsonDocument.Parse(PretendStart.Text(@"X:\made up\Mantle-Setup.exe", "/S /UPDATE=0123456789abcdef", @"X:\made up"));
        Assert.Equal(@"X:\made up\Mantle-Setup.exe", d.RootElement.GetProperty("file").GetString());
        Assert.Equal("/S /UPDATE=0123456789abcdef", d.RootElement.GetProperty("arguments").GetString());
        Assert.Equal(@"X:\made up", d.RootElement.GetProperty("folder").GetString());
    }
}
