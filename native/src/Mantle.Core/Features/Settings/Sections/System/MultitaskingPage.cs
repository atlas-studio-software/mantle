using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Multitasking (system.js renderMultitasking): Mantle's own snapping, Alt+Tab and Task view first, then Windows'.</summary>
[PageOf("system")]
public static class MultitaskingPage
{
    public static PageDef Page => new("multitasking", "Multitasking")
    {
        Order = 60, Icon = "multitasking", Help = "Snap windows, desktops, task switching",
        Reads = [SystemRows.Multi, SystemRows.Mantle],
        Groups =
        [
            new("Mantle",
                SystemRows.Feature("system.multitasking.mantleSnap", "snap", "Mantle's snapping",
                    "Win+Left / Right / Up / Down and Win+Z snap layouts, drawn by Mantle") with { Keywords = "win+left win+z snap" },
                SystemRows.Switcher("system.multitasking.mantleAltTab", "altTab", "Mantle's Alt+Tab",
                    "Mantle's window switcher replaces Windows' Alt+Tab", "Mantle's switcher") with { Keywords = "alt tab switcher" },
                SystemRows.Feature("system.multitasking.mantleTaskView", "taskview", "Mantle's Task view (Win+Tab)",
                    "Desktops and open windows, drawn by Mantle") with { Keywords = "win+tab task view" }),
            new("Snap windows",
                Toggle("snap", "Snap windows (Windows)", "Windows' own snapping, used wherever Mantle's is off") with
                    { SearchLabel = "Snap windows", Keywords = "snap layouts assist", Uris = ["ms-settings:multitasking"] },
                Toggle("snapFlyout", "Show snap layouts when I hover over a window's maximise button"),
                Toggle("snapBar", "Show snap layouts when I drag a window to the top of my screen"),
                Toggle("snapAssist", "Show what I can snap next to it"),
                Toggle("snapGroups", "Show my snapped windows when I hover over taskbar apps"),
                Toggle("snapFill", "When I snap a window, size it to fill the available space"),
                Toggle("jointResize", "When I resize a snapped window, resize the one next to it too")),
            new("Title bar window shake",
                Toggle("shake", "Title bar window shake", "Shake a window's title bar to minimise all the others") with { Keywords = "aero shake minimise" }),
            new("Desktops",
                Choice("desktopsTaskbar", "On the taskbar, show windows open on", Desktops) with { SearchLabel = "Desktops", Keywords = "virtual desktops taskbar" },
                Choice("desktopsAltTab", "Pressing Alt+Tab (Windows) shows windows open on", Desktops)),
            new("Alt+Tab",
                Choice("altTabTabs", "Show tabs from apps when snapping or pressing Alt+Tab (Windows)",
                    [new(3, "Don't show tabs"), new(2, "3 most recent tabs"), new(1, "5 most recent tabs"), new(0, "20 most recent tabs")]) with
                    { SearchLabel = "Alt+Tab tabs", Keywords = "alt tab edge tabs" }),
        ],
    };

    static Option[] Desktops => [new(1, "Only the desktop I'm using"), new(0, "All desktops")];
    static ToggleRow Toggle(string key, string label, string? help = null) => SystemRows.Toggle("system.multitasking." + key, key, label, help);
    static ChoiceRow Choice(string key, string label, Option[] options) => SystemRows.Choice("system.multitasking." + key, key, label, ChoiceStyle.Dropdown, options);
}
