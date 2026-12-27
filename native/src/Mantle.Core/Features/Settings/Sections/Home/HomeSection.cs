using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

[Section]
public static class HomeSection
{
    public static SectionDef Section => new("home", "Home") { Group = SectionGroup.Home, Icon = "home", Order = 0, Keywords = "overview at a glance start" };
}
