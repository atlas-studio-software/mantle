using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

/// <summary>Windows Accessibility's settings (ui/settings/sections/accessibility.js).</summary>
[Section]
public static class AccessibilitySection
{
    public static SectionDef Section => new("accessibility", "Accessibility")
    {
        Icon = "person", Order = 90, Help = "Text size, contrast, Magnifier, Narrator, keyboard",
        Keywords = "accessibility ease of access vision hearing interaction a11y",
    };
}
