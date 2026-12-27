using System.Linq;
using Mantle.Core.Features.Settings.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// The words of ui/settings/model.test.js.
public class SayTests
{
    static Reading R(string json) => FakeRoad.Read(json);

    [Theory]
    [InlineData(12_000d, "12 s")]
    [InlineData(4 * 60_000d, "4 min")]
    [InlineData(184 * 60_000d, "3 hr 4 min")]
    [InlineData(51 * 3_600_000d, "2 d 3 hr")]
    [InlineData(null, "—")]
    public void Duration(double? ms, string said) => Assert.Equal(said, Say.Duration(ms));

    [Theory]
    [InlineData(63.6, "64%")]
    [InlineData(0d, "0%")]
    [InlineData(null, "—")]
    public void Percent(double? n, string said) => Assert.Equal(said, Say.Percent(n));

    [Theory]
    [InlineData(9d, "9 B")]
    [InlineData(1536d, "1.5 KB")]
    [InlineData(128849018880d, "120 GB")]
    [InlineData(null, "—")]
    public void Bytes(double? n, string said) => Assert.Equal(said, Say.Bytes(n));

    [Theory]
    [InlineData("""{"ok":true,"present":true,"percent":72,"ac":false,"secondsLeft":11040}""", "72% · on battery · 3 hr 4 min left", false)]
    [InlineData("""{"ok":true,"present":true,"percent":72,"ac":true,"charging":true}""", "72% · charging", false)]
    [InlineData("""{"ok":true,"present":true,"percent":60,"ac":true}""", "60% · plugged in, not charging", false)]
    [InlineData("""{"ok":true,"present":true,"percent":100,"ac":true}""", "100% · plugged in, full", false)]
    [InlineData("""{"ok":false,"reason":"it failed"}""", "it failed", true)]
    public void Battery(string json, string said, bool warn) => Assert.Equal(new Said(said, warn), Say.Battery(R(json)));
    [Fact] public void No_battery() => Assert.True(Say.NoBattery(R("""{"ok":true,"present":false,"percent":null,"ac":true}""")));

    [Theory]
    [InlineData("""{"ok":true,"kind":"wifi","internet":true,"wifi":{"connected":true,"ssid":"Home-5G","band":"5 GHz"}}""", "Connected to Home-5G · 5 GHz", false)]
    [InlineData("""{"ok":true,"kind":"ethernet","internet":true}""", "Ethernet", false)]
    [InlineData("""{"ok":true,"kind":"ethernet","internet":false}""", "Ethernet · no internet", true)]
    [InlineData("""{"ok":false,"reason":"x"}""", "x", true)]
    public void Network(string json, string said, bool warn) => Assert.Equal(new Said(said, warn), Say.Network(R(json)));

    [Theory]
    [InlineData("\"C:\\Program Files\\Cloud Drive\\clouddrive.exe\" /background", "clouddrive.exe /background")]
    [InlineData("C:\\Apps\\chat\\chat.exe --minimized", "chat.exe --minimized")]
    [InlineData("C:\\Program Files\\Audio Helper\\helper.exe -s", "helper.exe -s")]
    [InlineData("", "")]
    public void Command(string all, string said) => Assert.Equal(said, Say.Command(all));
    [Fact] public void A_long_command_is_cut() => Assert.True(Say.Command("\"C:\\x\\a.exe\" " + new string('y', 100), 30).Length <= 30);

    [Theory]
    [InlineData("Win+Shift+S", "Win|Shift|S")]
    [InlineData("PrintScreen", "PrintScreen")]
    [InlineData("Ctrl++", "Ctrl|+")]
    public void Key_caps(string keys, string caps) => Assert.Equal(caps, string.Join("|", Say.KeyCaps(keys)));

    [Theory]
    [InlineData("cloud drive", "C")]
    [InlineData("  (x)", "X")]
    [InlineData("", "?")]
    public void Letter(string name, string letter) => Assert.Equal(letter, Say.Letter(name));

    [Theory]
    [InlineData("""{"enabled":false}""", Tone.None, "Off")]
    [InlineData("""{"enabled":true,"ok":false,"reason":"the sidecar is restarting"}""", Tone.Warn, "the sidecar is restarting")]
    [InlineData("""{"enabled":true,"ok":true,"resting":"a game runs"}""", Tone.Info, "Resting while a game runs")]
    [InlineData("""{"enabled":true,"ok":true,"running":true,"chords":["Win+V"]}""", Tone.Ok, "On · Win+V")]
    [InlineData("""{"enabled":true,"ok":true,"running":true,"keys":false,"keysReason":"another app holds it"}""", Tone.Warn, "On, but its keys are Windows' right now: another app holds it")]
    [InlineData("""{"name":"lookaway","enabled":false,"ok":false,"reason":"The camera did not let go: its light may still be on"}""", Tone.Warn, "The camera did not let go: its light may still be on")]
    [InlineData("""{"name":"lookaway","enabled":false,"ok":true}""", Tone.None, "Off")]
    public void A_features_state(string json, Tone tone, string said) => Assert.Equal((tone, said), Say.Feature(R(json)));

    static Health H(string features) => Health.Of(R($$"""{"ok":true,"features":[{{features}}]}"""));

    [Fact]
    public void Health_counts()
    {
        var h = H("""{"name":"a","enabled":true,"ok":true},{"name":"b","enabled":true,"ok":false,"reason":"r"},{"name":"c","enabled":false},{"name":"d","enabled":true,"ok":true,"resting":"a game runs"}""");
        Assert.Equal((4, 3, 1, 1), (h.Total, h.On, h.Bad.Count, h.Resting.Count));
        Assert.Equal("r", h.Bad[0].Reason);
    }

    [Fact]
    public void Keys_that_went_back_to_windows_carry_their_cause_without_their_own_names()
    {
        var h = H("""
            {"name":"v","label":"Clipboard","enabled":true,"ok":true,"chords":["Win+V"],"keys":false,"keysReason":"Win+V: Windows' own (not taken yet)"},
            {"name":"s","label":"Shots","enabled":true,"ok":true,"chords":["Win+Shift+S","PrintScreen"],"keys":false,"keysReason":"Win+Shift+S, PrintScreen: Windows' own (not taken yet)"},
            {"name":"x","label":"Odd","enabled":true,"ok":true,"chords":["Win+X"],"keys":false,"keysReason":"no prefix here"},
            {"name":"b","label":"Broken","enabled":true,"ok":false,"chords":["Win+B"],"keys":false,"reason":"it threw"}
            """);
        Assert.Equal(["Windows' own (not taken yet)", "Windows' own (not taken yet)", null, null], h.Bad.Select(b => b.Cause));
        Assert.Equal(("Win+V", "Win+Shift+S, PrintScreen"), (h.Bad[0].Keys, h.Bad[1].Keys));
        Assert.StartsWith("its keys are Windows' right now: Win+V: ", h.Bad[0].Reason);   // the whole reason stays
        Assert.Equal((null, "it threw"), (h.Bad[3].Keys, h.Bad[3].Reason));
    }

    [Fact]
    public void Resting_is_no_fault_and_resting_and_broken_is()
    {
        var h = H("""
            {"name":"r","label":"Rests","enabled":true,"ok":true,"chords":["Win+V"],"keys":false,"keysReason":"Win+V: Windows' own","resting":"a game runs"},
            {"name":"rb","label":"Broken","enabled":true,"ok":false,"reason":"it threw","chords":["Win+B"],"keys":false,"resting":"a game runs"}
            """);
        Assert.Equal(("rb", "r"), (Assert.Single(h.Bad).Name, Assert.Single(h.Resting).Name));
    }

    [Theory]
    [InlineData("", "not installed")]
    [InlineData("""{"name":"taskmgr","commands":["taskmgr.open"],"enabled":false}""", "switched off")]
    [InlineData("""{"name":"taskmgr","commands":["taskmgr.open"],"enabled":true,"ok":true,"running":true,"resting":"a game runs"}""", "resting while a game runs")]
    [InlineData("""{"name":"taskmgr","commands":["taskmgr.state"],"enabled":true,"ok":true,"running":true}""", "not installed")]
    [InlineData("""{"name":"taskmgr","commands":["taskmgr.open"],"enabled":true,"ok":true,"running":true}""", null)]
    public void The_task_manager(string feature, string? why)
    {
        var said = Say.NoTaskManager(R($$"""{"features":[{{feature}}]}"""));
        if (why == null) Assert.Null(said); else Assert.Contains(why, said);
    }

    [Theory]
    [InlineData("""{"type":"folder","value":null,"defaultLabel":"Windows' Screenshots folder"}""", "Windows' Screenshots folder")]
    [InlineData("""{"type":"choice","value":"b","choices":[{"value":"a","label":"A"},{"value":"b","label":"Bee"}]}""", "Bee")]
    [InlineData("""{"type":"number","value":5,"unit":"s"}""", "5 s")]
    [InlineData("""{"type":"bool","value":true}""", "On")]
    public void An_option(string json, string said) => Assert.Equal(said, Say.OptionValue(R(json)));

    [Fact]
    public void A_screen()
    {
        Assert.Equal(["2560 × 1600", "150%", "120 Hz", "Landscape"], Say.Display(R("""{"width":2560,"height":1600,"scalePercent":150,"hz":120,"rotation":0}""")).Select(f => f.Value));
        Assert.All(Say.Display(R("{}")), f => Assert.Equal("Not reported", f.Value));
    }
}
