using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Updates;

/// <summary>
/// What is going on at the PC right now, as far as Mantle knows: is it a good moment to install an update, which closes Mantle
/// for a minute? Every fact can be null = not known. Without the last input or the full screen fact no update goes on by itself:
/// it could close Mantle under somebody's hands. The others hold nothing back when they are not known, and nothing holds back an
/// "Update now"; which ones they were is in the log once (<see cref="Unknown"/>).
/// </summary>
public sealed record UpdateMoment
{
    /// Seconds since the last key or mouse input.
    public double? IdleSeconds { get; init; }
    /// Seconds since a game controller was last used: Windows does not count one as input.
    public double? ControllerSeconds { get; init; }
    /// A game, something full screen or a presentation is on.
    public bool? FullScreen { get; init; }
    /// Mantle rests because a game runs, also when the game is not in front.
    public bool? Resting { get; init; }
    /// The screen is locked or off, or another person's session is the one in front. The new Mantle has to draw its bar to count as
    /// started, and it cannot while the screen is off.
    public bool? Away { get; init; }
    /// A screen recording is under way, or a clip is being written to its file. The clip feature only being on does not count:
    /// it is on all day, so no moment would ever be good.
    public bool? Recording { get; init; }
    public bool? Camera { get; init; }
    public bool? Microphone { get; init; }
    /// Sound is playing now, in Mantle's player or anywhere else.
    public bool? Sound { get; init; }
    /// Seconds until the next timer or alarm; <see cref="double.PositiveInfinity"/> = none is set.
    public double? TimerSeconds { get; init; }
    /// Something half done in one of Mantle's own windows, as in "a note is being written"; "" = nothing.
    public string? HalfDone { get; init; }
    public bool? OnBattery { get; init; }
    /// 0 to 100.
    public int? BatteryPercent { get; init; }
    /// The internet connection costs by use.
    public bool? Metered { get; init; }
    /// Seconds since this Mantle started.
    public double? UpSeconds { get; init; }
    /// Windows is shutting down, restarting or signing out.
    public bool? Ending { get; init; }
    /// Windows' Smart App Control is on. Mantle's files are not signed, so Windows could start neither the new Mantle nor the old one
    /// that setup puts back.
    public bool? SmartControl { get; init; }

    public const double IdleFor = 2 * 60, ControllerFor = 5 * 60, TimerWithin = 5 * 60, UpFor = 10 * 60;
    public const int BatteryLeast = 30;
    /// The one reason that does not pass by itself, in the setup's own words (installer/mantle.nsi).
    public const string SmartControlOn = "Smart App Control is on in Windows, and it could stop the new Mantle from starting";

    /// <summary>The first reason not to install now, in plain words; null = go. <paramref name="asked"/>: somebody pressed "Update now",
    /// so only what would be lost or broken counts.</summary>
    public static string? WhyNot(UpdateMoment moment, bool asked)
    {
        ArgumentNullException.ThrowIfNull(moment);
        var m = moment;
        if (m.Ending == true) return "Windows is shutting down or signing out";
        if (m.SmartControl == true) return SmartControlOn;   // before what passes: a game ends, this stays
        if (Playing(m) is { } game) return game;
        if (m.Recording == true) return "the screen is being recorded, or a clip is being saved";
        if (!string.IsNullOrEmpty(m.HalfDone)) return m.HalfDone;
        if (asked) return null;
        if (m.Away == true) return "the screen is locked or off, or somebody else is signed in";
        if (m.UpSeconds < UpFor) return "Mantle started less than 10 minutes ago";
        if (m.FullScreen is null) return "Mantle cannot tell whether something full screen is on";
        if (m.IdleSeconds is null) return "Mantle cannot tell whether the PC is in use";
        if (m.IdleSeconds < IdleFor) return "the PC was used in the last 2 minutes";
        if (m.ControllerSeconds < ControllerFor) return "a controller was used in the last 5 minutes";
        if (m.Camera == true) return "the camera is in use";
        if (m.Microphone == true) return "the microphone is in use";
        if (m.Sound == true) return "sound is playing";
        if (m.TimerSeconds <= TimerWithin) return "a timer ends within 5 minutes";
        if (m.OnBattery == true && m.BatteryPercent < BatteryLeast) return "the PC is on battery with less than 30 % left";
        return null;
    }

    /// <summary>The first reason not to download now, or null. Nothing on the screen closes for it, so it needs no quiet moment.</summary>
    public static string? WhyNotFetch(UpdateMoment moment, bool asked)
    {
        ArgumentNullException.ThrowIfNull(moment);
        if (asked) return WhyNot(moment, true);
        if (moment.Ending == true) return "Windows is shutting down or signing out";
        if (moment.SmartControl == true) return SmartControlOn;
        return Playing(moment) ?? (moment.Metered == true ? "the internet connection is metered" : null);
    }

    static string? Playing(UpdateMoment m) => m.FullScreen == true ? "a game or something full screen is on" : m.Resting == true ? "a game is running" : null;

    /// The facts nobody could tell, in words for the log.
    public IReadOnlyList<string> Unknown => new (string Name, bool Known)[]
    {
        ("the last input", IdleSeconds is not null), ("a controller", ControllerSeconds is not null), ("full screen", FullScreen is not null), ("a running game", Resting is not null),
        ("the lock screen", Away is not null), ("a recording", Recording is not null), ("the camera", Camera is not null),
        ("the microphone", Microphone is not null), ("sound", Sound is not null), ("timers", TimerSeconds is not null),
        ("half-done work", HalfDone is not null), ("the battery", OnBattery is false || (OnBattery is true && BatteryPercent is not null)),
        ("a metered connection", Metered is not null), ("how long Mantle runs", UpSeconds is not null), ("the end of the session", Ending is not null),
        ("Smart App Control", SmartControl is not null),
    }.Where(f => !f.Known).Select(f => f.Name).ToArray();
}
