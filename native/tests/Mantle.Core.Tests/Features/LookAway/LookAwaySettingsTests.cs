using System.Linq;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Mantle.Core.Tests.Features.Settings;
using Xunit;

namespace Mantle.Core.Tests.Features.LookAway;

/// Look-away's own rows on the Mantle page of Settings. The shared tests take a switch that starts on and a first choice
/// that is the usual one; neither is so here.
public class LookAwaySettingsTests
{
    const string Row = "mantle.feature.lookaway", Delay = "mantle.option.lookaway.delay", Turn = "mantle.option.lookaway.turn";

    [Fact]
    public void Its_switch_starts_off_with_its_options_waiting_and_turns_on()
    {
        var pc = new MantleFakes("lookaway");
        using var t = PageTest.Open("mantle", MantlePage.Page, pc.Road);
        Assert.Equal(("Blur the screen when I look away", false, false, "Off"), (t[Row].Label, t[Row].Value.On, t[Row].Disabled, t[Row].Info));
        Assert.True(t[Delay].Disabled && t[Turn].Disabled);
        t.Page.Change(Row, true);
        Assert.Equal("""settings.enable {"feature":"lookaway","on":true}""", pc.Road.Last("settings.enable"));
        Assert.True(t[Row].Value.On);
        Assert.False(t[Delay].Disabled || t[Turn].Disabled);
    }

    [Theory]
    [InlineData("Watching. The camera light is on")]
    [InlineData("Paused while another app uses the camera. The camera is off")]
    public void Its_line_says_what_the_camera_does(string words)
    {
        var pc = On();
        pc["lookaway"] = pc["lookaway"] with { Reason = words };
        using var t = PageTest.Open("mantle", MantlePage.Page, pc.Road);
        Assert.Equal((words, Tone.Ok), (t[Row].Info ?? t[Row].Reason, t[Row].Tone));
    }

    [Fact]
    public void The_delay_is_a_number_with_its_limits_and_unit()
    {
        var pc = On();
        using var t = PageTest.Open("mantle", MantlePage.Page, pc.Road);
        var def = (NumberRow)t[Delay].Def;
        Assert.Equal(("Blur after looking away for", 0.5, 10, 0.5, "s"), (t[Delay].Label, def.Min, def.Max, def.Step, def.Unit));
        Assert.Equal(1.5, t[Delay].Value.Number);
        t.Page.Change(Delay, 3);
        Assert.Equal("""settings.option {"feature":"lookaway","key":"delay","value":3}""", pc.Road.Last("settings.option"));
        Assert.Equal((3, "Back to 1.5 s"), (t[Delay].Value.Number, t[Delay + ".reset"].Label));
    }

    [Fact]
    public void The_turn_is_a_choice_that_starts_at_the_clear_one()
    {
        var pc = On();
        using var t = PageTest.Open("mantle", MantlePage.Page, pc.Road);
        Assert.Equal(("A turned head counts as away", "normal"), (t[Turn].Label, t[Turn].Value.ToString()));
        Assert.Equal("small=Small turn|normal=Clear turn|never=Never, only when no face is seen", string.Join("|", t[Turn].Options.Select(o => o.Value + "=" + o.Label)));
        t.Page.Change(Turn, t[Turn].Options[2].Value);
        Assert.Equal("""settings.option {"feature":"lookaway","key":"turn","value":"never"}""", pc.Road.Last("settings.option"));
        Assert.Equal(("never", "Back to Clear turn"), (t[Turn].Value.ToString(), t[Turn + ".reset"].Label));
    }

    static MantleFakes On()
    {
        var pc = new MantleFakes("lookaway");
        pc["lookaway"] = pc["lookaway"] with { Enabled = true, Running = true };
        return pc;
    }
}
