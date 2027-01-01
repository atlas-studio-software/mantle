using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

// Mantle's own part of the sidebar. Names, icons, help and search words are ui/settings/model.js SECTIONS' and, for the
// two section files, ui/settings/sections/{apppower,ramreclaim}.js'.

[Section]
public static class MantleSection
{
    public static SectionDef Section => new("mantle", "Mantle")
    {
        Group = SectionGroup.Mantle, Icon = "mantle", Order = 1000, Help = "Features, switcher, keep ready",
        Keywords = "features options mantle shell",
    };
}

[Section]
public static class AppPowerSection
{
    public static SectionDef Section => new("apppower", "App power")
    {
        Group = SectionGroup.Mantle, Icon = "power", Order = 1005, Help = "CPU, memory and graphics limits for apps",
        Keywords = "cpu limit efficiency mode priority memory ram limit gpu graphics slow down throttle",
    };
}

[Section]
public static class WindowsPiecesSection
{
    public static SectionDef Section => new("ramreclaim", "Windows pieces")
    {
        Group = SectionGroup.Mantle, Icon = "windows", Order = 1006, Help = "Windows parts Mantle replaces, turned off to save memory",
        Keywords = "memory ram save free windows widgets search highlights start menu searchhost background preload",
    };
}

[Section]
public static class ScreenTimeSection
{
    public static SectionDef Section => new("screentime", "Screen time")
    {
        Group = SectionGroup.Mantle, Icon = "clock", Order = 1007, Help = "How long you spend in each app, today and over the last week",
        Keywords = "app time usage screen time foreground history apps hours week app usage time spent",
    };
}

[Section]
public static class ShortcutsSection
{
    public static SectionDef Section => new("shortcuts", "Keyboard shortcuts")
    {
        Group = SectionGroup.Mantle, Icon = "keyboard", Order = 1010, Help = "Every key Mantle owns",
        Keywords = "keys hotkeys chords shortcuts",
    };
}

[Section]
public static class AboutSection
{
    public static SectionDef Section => new("about", "About Mantle")
    {
        Group = SectionGroup.Mantle, Icon = "info", Order = 1020, Help = "Version, updates, uptime, logs",
        Keywords = "about version commit update updates uptime logs",
    };
}
