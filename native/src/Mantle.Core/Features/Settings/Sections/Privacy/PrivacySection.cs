using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

[Section]
public static class PrivacySection
{
    public static SectionDef Section => new("privacy", "Privacy & security")
    {
        Icon = "shield", Order = 100, Help = "Windows Security, app permissions, diagnostics, search",
        Keywords = "privacy security permissions app permissions defender antivirus",
        Uris = ["ms-settings:privacy"],
    };
}
