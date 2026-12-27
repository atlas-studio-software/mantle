using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

[Section]
public static class TimeSection
{
    public static SectionDef Section => new("time", "Time & language")
    {
        Icon = "clock", Order = 70, Help = "Date, time zone, region, typing, speech",
        Keywords = "clock date time zone timezone language region locale format typing keyboard speech voice",
    };
}
