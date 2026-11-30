using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TopBar;

/// <summary>
/// TOP-021, a disabled bar title, native v2's treatment (the Product Designer's spec t_907855, EM round 2 E), on the
/// made-up Notepad++ with its Search menu (m2) disabled (MANTLE_TEST_TOPBAR app=npp-off): it is available to UIA as
/// an enabled, keyboard-focusable button with ItemStatus "unavailable"; it wears the same ink as an enabled title; a
/// press opens nothing (one log line), shows its tooltip at once and hides it after 4 s; and with a menu open, sliding
/// the real pointer onto it closes that menu. Core's TopBarTitleOffTests covers the decisions.
/// </summary>
public partial class TopBarSurfaceTests
{
    /// The ink pixel of a title in the light theme: the darkest of its rectangle's middle rows (its text), as luminance.
    static double InkOf(AutomationElement e)
    {
        var r = e.BoundingRectangle;
        int x = (int)r.Left + 3, y = (int)r.Top + (int)(r.Height * 0.25), w = Math.Max(1, (int)r.Width - 6), h = Math.Max(1, (int)(r.Height * 0.5));
        var px = Win32.Grab(x, y, w, h);
        double min = 255;
        for (int i = 0; i < px.Length; i += 4) min = Math.Min(min, 0.114 * px[i] + 0.587 * px[i + 1] + 0.299 * px[i + 2]);
        return min;
    }

    [TestMethod]
    public void A_disabled_title_looks_the_same_hovers_and_focuses_opens_nothing_and_closes_an_open_menu_when_slid_onto()
    {
        FrameProbe.CursorAway();
        using var app = Launch("topbar-title-off", env: p => p.Environment["MANTLE_TEST_TOPBAR"] = "app=npp-off&stats=ok");
        IntPtr bar = Up(app);
        Host.LogContains(() => app.Log, "focus: Notepad++, ", "the made-up app's focus never reached the strip", 6000);
        Host.LogContains(() => app.Log, "topbar: fit: ", "the strip never fitted its titles", 4000);
        Thread.Sleep(400);
        var win = Host.Uia.FromHandle(bar);
        var off = Find(win, "topbar.title.m2");
        var on = Find(win, "topbar.title.m1");
        Assert.AreEqual("Search", off.Name);
        Assert.AreEqual("unavailable", off.Properties.ItemStatus.ValueOrDefault, "the disabled title's ItemStatus");
        Assert.AreEqual("", on.Properties.ItemStatus.ValueOrDefault ?? "", "an enabled title has no ItemStatus");
        Assert.IsTrue(off.Properties.IsEnabled.Value, "the disabled title is a disabled control (it must stay enabled: hover, focus and tooltip)");
        Assert.IsTrue(off.Properties.IsKeyboardFocusable.Value, "the disabled title cannot take the keyboard focus");

        // the same ink as an enabled title, at rest (light theme: the darkest pixel of each one's text)
        double inkOn = InkOf(on), inkOff = InkOf(off);
        Console.WriteLine($"ink luminance: Edit {inkOn:0.0}, Search (disabled) {inkOff:0.0}");
        Assert.IsTrue(Math.Abs(inkOn - inkOff) <= 24, $"the disabled title's ink ({inkOff:0.0}) is not the enabled one's ({inkOn:0.0}): a title's contrast must not depend on its state");
        Host.Screenshot("topbar-title-off-light");

        // a press opens nothing, shows the tooltip at once and hides it after 4 s
        Press(app, win, "topbar.title.m2", "topbar: title pressed: m2 (disabled; nothing opened)");
        Thread.Sleep(300);
        Assert.IsFalse(app.Log.Contains("topbar: menu opened: m2", StringComparison.Ordinal), "the disabled title opened its menu:\n" + Tail(app.Log));
        Assert.IsNull(win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.menu.0")), "a dropdown is open after a press on the disabled title");
        Host.LogContains(() => app.Log, "topbar: title tooltip hidden: m2 (4 s)", "the press's tooltip did not show and hide itself after 4 s", 6500);

        // with Edit's menu open, the real pointer slides from Edit onto Search: the open menu closes. REAL moves (SendInput,
        // MoveTo in TopBarMenuPointerTests.cs), never a SetCursorPos jump: WinUI raises PointerEntered only for real input
        // (StripTests.Previews.cs:77-78), so rebuild 2's jump onto Search never reached SlideKey (TopBarSurface.cs:286).
        Press(app, win, "topbar.title.m1", "topbar: title pressed: m1 (open;");
        var edit = Mid(Find(win, "topbar.title.m1"));
        var search = Mid(Find(win, "topbar.title.m2"));                    // read after the menu opened (the titles relaid)
        _at = (edit.X, edit.Y);
        MoveTo(edit.X, edit.Y);                                             // onto the open title first: no slide
        Assert.IsFalse(app.Log.Contains("topbar: title slide: m1", StringComparison.Ordinal), "hovering the open title slid:\n" + Tail(app.Log));
        MoveTo(search.X, search.Y);
        Host.LogContains(() => app.Log, "topbar: title slide: m2 is disabled; the open menu closed", "sliding onto the disabled title did not close Edit's menu", 3000);
        Assert.IsTrue(Host.Until(() => win.FindFirstDescendant(cf => cf.ByAutomationId("topbar.menu.0")) == null, 2000), "a dropdown is still open after sliding onto the disabled title");
        FrameProbe.CursorAway();
        Assert.IsFalse(app.Log.Contains("topbar: menu opened: m2", StringComparison.Ordinal), "the disabled title opened its menu on the slide:\n" + Tail(app.Log));
        Assert.IsFalse(app.Proc.HasExited, "the app exited");
    }
}
