using System.Linq;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.QuickLinks;
using Xunit;

namespace Mantle.Core.Tests.QuickLinks;

/// <summary>lib/quick-links.js: Windows' Win+X rows, their letters and the submenu.</summary>
public class WinXLinksTests
{
    [Fact]
    public void The_rows_are_Windows_own_in_its_order()
    {
        Assert.Equal(new[] { "Installed apps", "Mobility Center", "Power Options", "Event Viewer", "System", "Device Manager", "Network Connections",
            "Disk Management", "Computer Management", "Terminal", "Terminal (Admin)", "Task Manager", "Settings", "File Explorer", "Search", "Run",
            "Shut down or sign out", "Desktop" }, WinXLinks.Links.Select(l => WinXLinks.Parse(l.Label).Text));
        Assert.Equal(new[] { "Sign out", "Sleep", "Hibernate", "Shut down", "Restart" }, WinXLinks.Power.Select(p => WinXLinks.Parse(p.Label).Text));
        Assert.Equal(new[] { "signout", "shutdown", "restart" }, WinXLinks.Power.Where(p => p.Confirm).Select(p => p.Id));
        // every letter is unique in its menu, so one key picks one row
        Assert.Equal(WinXLinks.Links.Count, WinXLinks.Links.Select(l => WinXLinks.Parse(l.Label).Key).Distinct().Count());
        Assert.Equal(WinXLinks.Power.Count, WinXLinks.Power.Select(p => WinXLinks.Parse(p.Label).Key).Distinct().Count());
        Assert.Equal(new[] { "eventvwr.msc", "devmgmt.msc", "diskmgmt.msc", "compmgmt.msc", "mblctr.exe" }.OrderBy(x => x),
            WinXLinks.Links.Where(l => l.Run?.Kind == "exec").Select(l => l.Run!.File!).OrderBy(x => x));
    }

    /// LAU-108: each row in Windows' order under its heading, with the letter that is underlined and that picks it.
    [Fact]
    public void Every_row_stands_in_its_group_and_its_underlined_letter_picks_it()
    {
        string[] want = [ "Tools: Installed a(p)ps", "Tools: Mo(b)ility Center", "Tools: Power (O)ptions", "Tools: Event (V)iewer", "Tools: S(y)stem", "Tools: Device (M)anager",
            "Tools: Net(w)ork Connections", "Tools: Dis(k) Management", "Tools: Computer Mana(g)ement", "Tools: Term(i)nal", "Tools: Terminal ((A)dmin)",
            "Open: (T)ask Manager", "Open: Setti(n)gs", "Open: File (E)xplorer", "Open: (S)earch", "Open: (R)un",
            "Power and desktop: Sh(u)t down or sign out", "Power and desktop: (D)esktop" ];
        static string Drawn(Mantle.Core.Features.Search.LauncherRow r) { var l = QuickMenu.LabelOf(r.Item)!; return l.Before + "(" + l.Letter + ")" + l.After; }
        var m = new QuickMenu();
        Assert.Equal(want, m.Rows().Groups.SelectMany(g => g.Rows.Select(r => g.Label + ": " + Drawn(r))));
        foreach (var row in m.Rows().Flat) Assert.Equal(row.Item.Id, "q:" + WinXLinks.ByKey(QuickMenu.LabelOf(row.Item)!.Letter)!.Id);
        Assert.Equal(new[] { "S(i)gn out", "(S)leep", "(H)ibernate", "Sh(u)t down", "(R)estart" },
            WinXLinks.Power.Select(p => WinXLinks.Parse(p.Label)).Select(l => l.Before + "(" + l.Letter + ")" + l.After));
    }

    [Fact]
    public void A_label_splits_round_its_letter_and_a_key_picks_its_row_in_any_case()
    {
        Assert.Equal(new QuickLabel("Device Manager", "Device ", "M", "anager", "m"), WinXLinks.Parse("Device &Manager"));
        Assert.Equal(new QuickLabel("Plain", "Plain", "", "", ""), WinXLinks.Parse("Plain"));
        Assert.Equal(new QuickLabel("End&", "End&", "", "", ""), WinXLinks.Parse("End&"));
        Assert.Equal("devices", WinXLinks.ByKey("M")!.Id);
        Assert.Equal("devices", WinXLinks.ByKey("m")!.Id);
        Assert.Equal("terminaladmin", WinXLinks.ByKey("a")!.Id);
        Assert.Null(WinXLinks.ByKey("mm"));
        Assert.Null(WinXLinks.ByKey("z"));
        Assert.Equal("hibernate", WinXLinks.PowerByKey("H")!.Id);
        Assert.Equal("desktop", WinXLinks.ById("desktop")!.Id);
        Assert.Null(WinXLinks.ById("nope"));
    }
}
