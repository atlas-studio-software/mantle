using System;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Desktop;
using Xunit;

namespace Mantle.Core.Tests.Features.Desktop;

/// <summary>DESK-091, DESK-100: the switch of "Hide desktop widgets under windows", and what its row says when the
/// desktop layer reports trouble with the watch. No window.</summary>
public class WidgetHideFeatureTests
{
    static async Task<Rig> Load(ManualTime time)
    {
        var r = new Rig(time, test: false);
        r.Platform.Start();
        var a = typeof(WidgetHideFeature).GetCustomAttribute<FeatureAttribute>()!;
        r.Host.Load(new[] { FeatureDescriptor.Of(a, () => new WidgetHideFeature()) });
        await r.Host.Installed;
        return r;
    }

    static bool[] Told(Rig r) => r.Events.Published.Where(p => p.Name == "widgethide.on").Select(p => ((WidgetHideOn)p.Payload!).On).ToArray();

    static async Task Report(Rig r, JsonObject what) => Assert.True((await r.Bus.CallAsync("widgethide.health", what)).Ok);

    [Fact]
    public void It_starts_on_and_the_switch_tells_the_desktop_both_ways_and_says_what_off_means() => HostLoop.Run(async (_, time) =>
    {
        var r = await Load(time);
        Assert.True(((WidgetHideOn)r.Events.ReplayValue("widgethide.on")!).On);     // a desktop made later hears "on"
        Assert.True(r.Hub.Piece("widgethide").Ok);

        r.Host.SetEnabled("widgethide", false, "the tray");
        await Task.Yield();
        Assert.False(Told(r)[^1]);
        Assert.False(((WidgetHideOn)r.Events.ReplayValue("widgethide.on")!).On);
        Assert.Equal("switched off, so the widgets always show", r.Hub.Piece("widgethide").Reason);

        r.Host.SetEnabled("widgethide", true, "the tray");
        await Task.Yield();
        Assert.True(Told(r)[^1]);
        Assert.True(r.Hub.Piece("widgethide").Ok);
        await r.Host.StopAllAsync("the test ended");
        Assert.False(Told(r)[^1]);                                                   // stopped: every widget shows
    });

    [Fact]
    public void Trouble_from_the_desktop_is_a_row_in_its_own_words_and_goes_when_it_is_over() => HostLoop.Run(async (_, time) =>
    {
        var r = await Load(time);
        string why = WidgetCover.WatchFailed("access denied");
        await Report(r, new JsonObject { ["ok"] = false, ["reason"] = why });
        Assert.False(r.Hub.Piece("widgethide").Ok);
        Assert.Equal(why, r.Hub.Piece("widgethide").Reason);
        Assert.Contains("access denied", why);

        await Report(r, new JsonObject { ["ok"] = true });
        Assert.True(r.Hub.Piece("widgethide").Ok);

        await Report(r, new JsonObject { ["ok"] = false });                          // never a row with no words
        Assert.False(r.Hub.Piece("widgethide").Ok);
        Assert.Contains("without a reason", r.Hub.Piece("widgethide").Reason);

        r.Host.SetEnabled("widgethide", false, "the tray");                          // off: its trouble is nobody's worry
        await Task.Yield();
        await Report(r, new JsonObject { ["ok"] = false, ["reason"] = why });
        Assert.Equal(WidgetCover.Off, r.Hub.Piece("widgethide").Reason);
        await r.Host.StopAllAsync("the test ended");
    });
}
