using System;
using Mantle.Core.Features.WindowList;
using Xunit;

namespace Mantle.Core.Tests.WindowList;

public class TaskTipTests
{
    static TaskItem Item(string name, string kind, int windows, string? icon = "data:image/png;base64,AA", string? iconReason = null)
    {
        var w = new TaskWindow[windows];
        for (int i = 0; i < windows; i++) w[i] = new TaskWindow("" + (i + 1), 1, "t" + i, false, false);
        return new TaskItem("id", name, kind, @"c:\x\a.exe", null, icon, iconReason, w);
    }

    [Fact]
    public void The_tooltip_counts_the_windows_and_says_what_the_other_buttons_do()
    {
        Assert.Equal("Notes\nMiddle-click for a new window, right-click for more", TaskTip.For(Item("Notes", "pinned", 0)));
        Assert.Equal("Notes — 1 window\nMiddle-click for a new window, right-click for more", TaskTip.For(Item("Notes", "pinned", 1)));
        Assert.Equal("Notes — 3 windows\nRight-click for more", TaskTip.For(Item("Notes", "running", 3)));
    }

    [Fact]
    public void A_missing_icon_gives_its_reason()
    {
        Assert.Equal("Notes\n(no icon: the shortcut has no picture)\nRight-click for more",
            TaskTip.For(Item("Notes", "running", 0, null, "the shortcut has no picture")));
        Assert.Contains("\n(no icon: Windows gave no reason)", TaskTip.For(Item("Notes", "running", 0, null, "")));
    }

    [Fact]
    public void Mantles_own_app_says_whose_it_is_and_why_it_would_open_windows_own()
    {
        var pin = Item("Mantle Settings", "pinned", 0) with { Mantle = StandIns.Settings };
        Assert.Equal("Mantle Settings\n(Mantle's, in place of Windows Settings; right-click: Windows Settings)\nMiddle-click for a new window, right-click for more", TaskTip.For(pin));
        Assert.Contains("\n(right-click: Windows Settings)", TaskTip.For(pin with { SelfPin = true }));
        Assert.Contains("\n(right-click: Windows Settings)\nRight-click for more", TaskTip.For(Item("Mantle Settings", "running", 1).Named(StandIns.Settings)));
        var off = TaskTip.For(pin with { StandInReason = "Mantle Settings is switched off in the tray, so this opens Windows Settings" });
        Assert.Contains("\n(Mantle Settings is switched off in the tray, so this opens Windows Settings)", off, StringComparison.Ordinal);
    }
}

static class TaskTipTestExt { public static TaskItem Named(this TaskItem i, MantleApp a) => i with { Mantle = a }; }
