using System;
using System.Collections.Generic;
using Mantle.Core.Features.Updates;
using Xunit;

namespace Mantle.Core.Tests.Features.Updates;

// Is now a good moment to install, or to download? Plain facts in, one reason out.
public class UpdateMomentTests
{
    /// Nothing is going on, and everything is known.
    internal static readonly UpdateMoment Quiet = new()
    {
        IdleSeconds = 120, ControllerSeconds = 300, FullScreen = false, Resting = false, Away = false, Recording = false, Camera = false, Microphone = false, Sound = false,
        TimerSeconds = double.PositiveInfinity, HalfDone = "", OnBattery = false, BatteryPercent = 100, Metered = false, UpSeconds = 600, Ending = false, SmartControl = false,
    };

    /// Each fact that says "wait": the words, and whether it also stops somebody who pressed "Update now".
    static readonly Dictionary<string, (UpdateMoment M, string Why, bool Asked)> Bad = new()
    {
        ["ending"] = (Quiet with { Ending = true }, "Windows is shutting down or signing out", true),
        ["smart control"] = (Quiet with { SmartControl = true }, "Smart App Control is on in Windows, and it could stop the new Mantle from starting", true),
        ["full"] = (Quiet with { FullScreen = true }, "a game or something full screen is on", true),
        ["resting"] = (Quiet with { Resting = true }, "a game is running", true),
        ["recording"] = (Quiet with { Recording = true }, "the screen is being recorded, or a clip is being saved", true),
        ["half"] = (Quiet with { HalfDone = "a note is being written" }, "a note is being written", true),
        ["away"] = (Quiet with { Away = true }, "the screen is locked or off, or somebody else is signed in", false),
        ["young"] = (Quiet with { UpSeconds = 599 }, "Mantle started less than 10 minutes ago", false),
        ["used"] = (Quiet with { IdleSeconds = 119 }, "the PC was used in the last 2 minutes", false),
        ["controller"] = (Quiet with { ControllerSeconds = 299 }, "a controller was used in the last 5 minutes", false),
        ["no input fact"] = (Quiet with { IdleSeconds = null }, "Mantle cannot tell whether the PC is in use", false),
        ["no full screen fact"] = (Quiet with { FullScreen = null }, "Mantle cannot tell whether something full screen is on", false),
        ["camera"] = (Quiet with { Camera = true }, "the camera is in use", false),
        ["microphone"] = (Quiet with { Microphone = true }, "the microphone is in use", false),
        ["sound"] = (Quiet with { Sound = true }, "sound is playing", false),
        ["timer"] = (Quiet with { TimerSeconds = 300 }, "a timer ends within 5 minutes", false),
        ["battery"] = (Quiet with { OnBattery = true, BatteryPercent = 29 }, "the PC is on battery with less than 30 % left", false),
    };

    public static TheoryData<string> Names() => new(Bad.Keys);

    [Theory]
    [MemberData(nameof(Names))]
    public void Each_fact_alone_is_a_reason_in_words(string name)
    {
        var (m, why, asked) = Bad[name];
        Assert.Equal(why, UpdateMoment.WhyNot(m, false));
        Assert.Equal(asked ? why : null, UpdateMoment.WhyNot(m, true));
    }

    [Fact]
    public void A_quiet_moment_goes_and_an_unknown_one_only_for_Update_now_and_a_download()
    {
        Assert.Null(UpdateMoment.WhyNot(Quiet, false));
        Assert.Empty(Quiet.Unknown);
        var nothing = new UpdateMoment();
        Assert.NotNull(UpdateMoment.WhyNot(nothing, false));
        Assert.Null(UpdateMoment.WhyNot(new UpdateMoment { IdleSeconds = 120, FullScreen = false }, false));   // the other facts may be missing
        Assert.Null(UpdateMoment.WhyNot(nothing, true));
        Assert.Null(UpdateMoment.WhyNotFetch(nothing, false));
        Assert.Equal(16, nothing.Unknown.Count);
        Assert.Equal(new[] { "the microphone" }, (Quiet with { Microphone = null }).Unknown);
        Assert.Equal(new[] { "Smart App Control" }, (Quiet with { SmartControl = null }).Unknown);
        Assert.Equal(new[] { "the battery" }, (Quiet with { OnBattery = true, BatteryPercent = null }).Unknown);
    }

    /// It stays when the game is over, so it is what the page says from the start. Not known, it holds nothing back.
    [Fact]
    public void Smart_App_Control_is_said_before_what_passes_by_itself_and_not_known_it_holds_nothing_back()
    {
        var game = Quiet with { SmartControl = true, FullScreen = true, Recording = true, Metered = true };
        foreach (bool asked in new[] { false, true })
        {
            Assert.Equal(UpdateMoment.SmartControlOn, UpdateMoment.WhyNot(game, asked));
            Assert.Equal(UpdateMoment.SmartControlOn, UpdateMoment.WhyNotFetch(game, asked));
            Assert.Null(UpdateMoment.WhyNot(Quiet with { SmartControl = null }, asked));
            Assert.Null(UpdateMoment.WhyNotFetch(Quiet with { SmartControl = null }, asked));
        }
    }

    [Fact]
    public void The_edges_go()
    {
        Assert.Null(UpdateMoment.WhyNot(Quiet with { TimerSeconds = 301 }, false));
        Assert.Null(UpdateMoment.WhyNot(Quiet with { OnBattery = true, BatteryPercent = 30 }, false));
        Assert.Null(UpdateMoment.WhyNot(Quiet with { OnBattery = false, BatteryPercent = 5 }, false));
        Assert.Null(UpdateMoment.WhyNot(Quiet with { OnBattery = true, BatteryPercent = null }, false));
        Assert.Null(UpdateMoment.WhyNot(Quiet with { Metered = true }, false));   // the installer is here already
    }

    [Fact]
    public void A_download_waits_only_for_a_game_a_metered_connection_and_the_end_of_the_session()
    {
        foreach (var (name, (m, why, asked)) in Bad)
        {
            Assert.Equal(name is "ending" or "smart control" or "full" or "resting" ? why : null, UpdateMoment.WhyNotFetch(m, false));
            Assert.Equal(asked ? why : null, UpdateMoment.WhyNotFetch(m, true));
        }
        Assert.Equal("the internet connection is metered", UpdateMoment.WhyNotFetch(Quiet with { Metered = true }, false));
        Assert.Null(UpdateMoment.WhyNotFetch(Quiet with { Metered = true }, true));   // whoever presses "Update now" wants it now
    }
}
