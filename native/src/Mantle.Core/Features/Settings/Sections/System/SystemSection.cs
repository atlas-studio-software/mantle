using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

[Section]
public static class SystemSection
{
    public static SectionDef Section => new("system", "System")
    {
        Icon = "display", Order = 10, Keywords = "pc computer system settings",
        Help = "Display, sound, notifications, power, storage, multitasking, about",
    };
}
