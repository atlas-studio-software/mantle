using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

/// <summary>Windows Update: what it says, its pause and its active hours. Mantle never installs, removes, downloads or restarts.</summary>
[Section]
public static class UpdateSection
{
    public static SectionDef Section => new("update", "Windows Update")
    {
        Icon = "refresh", Order = 110, Help = "Updates, pause, history, active hours", Keywords = "windows update updates patch upgrade",
    };
}
