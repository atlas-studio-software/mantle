using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// App power's rows in the stat dropdowns (TOP-111..135) on the made-up sample. A --test copy changes no app: the helper
/// is never asked, and the panel says so. What the rows decide is Mantle.Core.Tests' TopBarAppsTests; this proves the
/// drawn half: the row unfolds into a window that grew for it, its controls carry their roles, a press shows at once, the
/// RAM and GPU dropdowns show the same change, and the row folds again.
/// </summary>
public partial class TopBarSurfaceTests
{
    static bool IsOn(AutomationElement win, string id) => Find(win, id).Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On;
    static bool Picked(AutomationElement win, string id) => Find(win, id).Patterns.SelectionItem.Pattern.IsSelected.Value;
    static bool IsOpen(AutomationElement win, string id) => Find(win, id).Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Expanded;

    [DataTestMethod]
    [DataRow("light", 364)]
    [DataRow("dark", 384)]
    public void An_apps_row_unfolds_its_limits_shows_a_change_at_once_and_folds_again(string theme, int width)
    {
        using var app = Launch("topbar-apps-" + theme, theme);
        IntPtr bar = Up(app);
        int pct = FrameProbe.PrimaryScale();
        double S(double dip) => dip * pct / 100.0;
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);

        // the rows: a named group of menu items that say whether they are open, one width (TOP-111, TOP-116, TOP-135)
        Invoke(win, "topbar.stat.cpu");
        var group = Find(win, "topbar.apps");
        Assert.AreEqual("Top apps", group.Name);
        Assert.AreEqual(ControlType.Group, group.ControlType);
        const string row = "topbar.menu.0.3";
        Assert.AreEqual("Visual Studio Code 11%", NameOf(win, row));
        Assert.AreEqual(ControlType.MenuItem, Find(win, row).ControlType);
        Assert.IsFalse(IsOpen(win, row));
        double wide = Find(win, "topbar.menu.0").BoundingRectangle.Width + S(12);
        Assert.IsTrue(Math.Abs(wide - S(width)) <= 3, $"the dropdown is {wide:0} px wide, want {S(width):0}");
        int folded = Height(bar);

        // open: the window grows first, then the panel unfolds inside it (TOP-114, TOP-115)
        Invoke(win, row);
        Host.LogContains(() => app.Log, "topbar: app row opened: cpu row 0", "the row did not open", 4000);
        Assert.IsTrue(IsOpen(win, row));
        Assert.IsTrue(Host.Until(() => Height(bar) > folded + S(60), 4000), $"the window did not grow for the panel: {folded} -> {Height(bar)} px");
        Assert.IsTrue(Host.Until(() => Find(win, "topbar.app.remember").BoundingRectangle is { Height: > 0 } r && r.Bottom <= Find(win, "topbar.menu.0.7").BoundingRectangle.Top, 4000),
            "the panel did not unfold between its row and the last app's");
        var panel = Find(win, "topbar.menu.0").BoundingRectangle;
        foreach (var id in new[] { "topbar.app.eco", "topbar.app.priority.normal", "topbar.app.cpuCap.10", "topbar.app.remember" })
        {
            var r = Find(win, id).BoundingRectangle;
            Assert.IsTrue(r.Width > 0 && r.Left >= panel.Left && r.Right <= panel.Right, $"{id} ({r}) is cut by the dropdown ({panel})");
        }
        Assert.AreEqual(ControlType.RadioButton, Find(win, "topbar.app.priority.normal").ControlType);
        Assert.AreEqual(ControlType.CheckBox, Find(win, "topbar.app.remember").ControlType);
        Assert.AreEqual("Efficiency mode", NameOf(win, "topbar.app.eco"));
        Assert.IsTrue(IsOn(win, "topbar.app.remember"), "Remember is not on by default");
        Assert.IsTrue(Picked(win, "topbar.app.priority.normal"), "Normal is not the picked priority");
        Find(win, "topbar.app.test");   // TOP-130: a test copy says so
        Host.Screenshot("topbar-apps-cpu-" + theme);

        // a change shows at once and stays (TOP-119, TOP-120, TOP-131)
        Find(win, "topbar.app.eco").Patterns.Toggle.Pattern.Toggle();
        Assert.IsTrue(Host.Until(() => IsOn(win, "topbar.app.eco") && Picked(win, "topbar.app.priority.low"), 4000), "Efficiency mode did not show as on with Low picked");
        Thread.Sleep(3500);             // past the 3 s a reply is held for: the samples agree
        Assert.IsTrue(IsOn(win, "topbar.app.eco"), "Efficiency mode sprang back");
        Assert.IsTrue(IsOpen(win, row), "the samples folded the panel");
        Host.Screenshot("topbar-apps-cpu-on-" + theme);

        // fold: the panel's controls go and the window gives the room back (TOP-114, TOP-115)
        Invoke(win, row);
        Assert.IsTrue(Host.Until(() => win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.app.eco")) is null, 4000), "the folded panel kept its controls");
        Assert.IsTrue(Host.Until(() => Height(bar) <= folded + 2, 4000), $"the window kept the panel's room: {Height(bar)} px, was {folded}");

        // the other dropdowns carry their own panels (TOP-122, TOP-124, TOP-127)
        Invoke(win, "topbar.stat.cpu");
        Invoke(win, "topbar.stat.mem");
        OpenFirst("mem"); Find(win, "topbar.app.memLow"); Find(win, "topbar.app.trim"); Find(win, "topbar.app.memCap.536870912");
        Host.Screenshot("topbar-apps-mem-" + theme);
        Invoke(win, "topbar.stat.mem");
        Invoke(win, "topbar.stat.gpu");
        OpenFirst("gpu"); Find(win, "topbar.app.honest");
        Host.Screenshot("topbar-apps-gpu-" + theme);

        void OpenFirst(string kind)
        {
            var first = Host.Until(() => Find(win, "topbar.apps").FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem)).FirstOrDefault(m => m.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Collapsed), 4000);
            Assert.IsNotNull(first, $"no app that can be changed in the {kind} dropdown");
            first!.Patterns.ExpandCollapse.Pattern.Expand();
            Host.LogContains(() => app.Log, $"topbar: app row opened: {kind} row ", $"the {kind} row did not open", 4000);
        }
    }

    /// The memory dropdown's own panel, pressed (TOP-113, TOP-122, TOP-123, TOP-124, TOP-128, TOP-129), and a row Mantle
    /// leaves alone (TOP-112). The marks are read by their words and by the row's own status, which lists every setting.
    [TestMethod]
    public void The_memory_panel_presses_its_limits_marks_the_row_and_goes_back_to_normal()
    {
        using var app = Launch("topbar-apps-memory");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);
        Invoke(win, "topbar.stat.mem");
        AutomationElement[] Rows() => Find(win, "topbar.apps").FindAllDescendants(cf => cf.ByControlType(ControlType.MenuItem));
        ExpandCollapseState State(AutomationElement m) => m.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value;
        bool Shows(string text) => Find(win, "topbar.apps").FindFirstDescendant(cf => cf.ByName(text)) is not null;

        // a protected row: no state to open, its reason in its name and on the line under it
        var shut = Host.Until(() => Rows().FirstOrDefault(m => State(m) == ExpandCollapseState.LeafNode), 6000);
        Assert.IsNotNull(shut, "no row in the memory dropdown says that Mantle leaves it alone");
        int colon = shut!.Name.IndexOf(": ", StringComparison.Ordinal);
        Assert.IsTrue(colon > 0, $"a row that cannot be changed does not say why ({shut.Name.Length} characters)");
        Assert.IsTrue(Shows(shut.Name[(colon + 2)..]), "the reason is not on a line under the row");

        var row = Rows().First(m => State(m) == ExpandCollapseState.Collapsed);
        row.Patterns.ExpandCollapse.Pattern.Expand();
        Host.LogContains(() => app.Log, "topbar: app row opened: mem row ", "the memory row did not open", 4000);
        string Status() => row.Properties.ItemStatus.ValueOrDefault ?? "";
        Assert.AreEqual("", Status());
        Assert.IsTrue(Picked(win, "topbar.app.memCap.0"), "Off is not the picked memory limit");

        Find(win, "topbar.app.memLow").Patterns.Toggle.Pattern.Toggle();
        Assert.IsTrue(Host.Until(() => IsOn(win, "topbar.app.memLow") && Status() == "Lower memory priority" && Shows("RAM ↓"), 4000), $"the switch did not mark the row: '{Status()}'");
        Find(win, "topbar.app.memCap.536870912").Patterns.SelectionItem.Pattern.Select();
        Assert.IsTrue(Host.Until(() => Picked(win, "topbar.app.memCap.536870912") && Status() == "Lower memory priority · Memory limit 512 MB" && Shows("RAM 512 MB"), 4000), $"the limit did not mark the row: '{Status()}'");

        // Free up memory answers beside the button, and the button can be pressed again
        Invoke(win, "topbar.app.trim");
        Assert.IsTrue(Host.Until(() => Find(win, "topbar.app.trim.result").Name.Length > 0 && NameOf(win, "topbar.app.trim") == "Free up memory", 8000), "Free up memory gave no answer");

        // Remember is a box with two states once a rule exists; Back to normal takes the marks away
        Find(win, "topbar.app.remember").Patterns.Toggle.Pattern.Toggle();
        Assert.IsTrue(Host.Until(() => !IsOn(win, "topbar.app.remember"), 4000), "Remember did not go off");
        Invoke(win, "topbar.app.reset");
        Assert.IsTrue(Host.Until(() => Status() == "" && !IsOn(win, "topbar.app.memLow") && Picked(win, "topbar.app.memCap.0") && !Shows("RAM ↓"), 4000), $"Back to normal left the row marked: '{Status()}'");
        Assert.AreEqual(ExpandCollapseState.Expanded, State(row), "Back to normal folded the panel");
    }

    [TestMethod]
    public void The_keyboard_opens_an_apps_panel_walks_it_and_folds_it()
    {
        using var app = Launch("topbar-apps-keys");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        var win = Host.Uia.FromHandle(bar);
        // a real press: the bar has the keyboard (the guarded one: it says what lay over the cell when it is not heard)
        QsClick.Until(Find(win, "topbar.stat.cpu"), () => app.Log.Contains("topbar: stat pressed: cpu (open", StringComparison.Ordinal), 4000);
        Host.LogContains(() => app.Log, "topbar: stat pressed: cpu (open", "the CPU dropdown did not open", 500);
        Find(win, "topbar.apps");
        string Focused() => Host.Uia.FocusedElement()?.Properties.AutomationId.ValueOrDefault ?? "";
        void Press(FlaUI.Core.WindowsAPI.VirtualKeyShort k, string want, string why)
        {
            FlaUI.Core.Input.Keyboard.Type(k);
            Assert.IsTrue(Host.Until(() => Focused() == want, 3000), $"{why}: the keyboard is on '{Focused()}', want '{want}'");
        }
        Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.DOWN, "topbar.menu.0.3", "Down lights the first app");
        Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN, "topbar.app.eco", "Enter opens it on its first control");
        Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.TAB, "topbar.app.priority.normal", "Tab goes to the picked chip");
        Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.LEFT, "topbar.app.priority.belownormal", "Left goes one chip back");
        Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE, "topbar.menu.0.3", "Escape folds back to the row");
        Assert.IsFalse(IsOpen(win, "topbar.menu.0.3"));
    }
}
