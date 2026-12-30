// OwnWindows.cs - which of Mantle's own windows are apps (Alt+Tab, Task View and the bar all ask Switcher.IsMantleApp) and
// which can cover a widget on the desktop. In native the four app windows are WinUI ones, so the two edited lines of
// ../../src/Mantle.Sidecar/native-edits.xml are what these ask.
//
// Pure: made-up classes and titles, no window is opened or read.
using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass]
  public class OwnWindows {
    const string WinUi = "WinUIDesktopWin32WindowClass", Chromium = "Chrome_WidgetWin_1";
    const int Own = 11, Parent = 22, Other = 33;
    static readonly string[] Apps = { "Mantle Settings", "Mantle Task Manager", "Mantle Files", "Mantle Player" };

    /// SWI-036, BAR-291
    [TestMethod]
    public void The_four_app_windows_are_listed_whichever_of_mantles_two_builds_drew_them() {
      foreach (string cls in new[] { WinUi, Chromium })
        foreach (string t in Apps) Assert.IsTrue(Mantle.Switcher.IsMantleApp(cls, t), cls + " / " + t);
    }

    [TestMethod]
    public void Every_other_window_of_mantles_own_is_not() {
      foreach (string t in new[] { "", null, "Mantle bar", "Mantle notes", "Mantle wallpapers", "Mantle switcher", "Mantle desktop", "Mantle",
                                   "Mantle Files - notes", "mantle files", " Mantle Files", "Files" })
        Assert.IsFalse(Mantle.Switcher.IsMantleApp(WinUi, t), "title '" + t + "'");
      foreach (string cls in new[] { "", null, "Notepad", "WinUIDesktopWin32WindowClass2", "Microsoft.UI.Content.DesktopChildSiteBridge", "Shell_TrayWnd", "tooltips_class32" })
        Assert.IsFalse(Mantle.Switcher.IsMantleApp(cls, "Mantle Files"), "class '" + cls + "'");
    }

    static Mantle.WidgetCover.Win W(string title, int pid = Parent, string cls = WinUi) =>
      new Mantle.WidgetCover.Win { Hwnd = "1", Cls = cls, Title = title, Pid = pid, L = 100, T = 100, R = 900, B = 700 };
    static string Ignored(Mantle.WidgetCover.Win w) => Mantle.WidgetCover.Ignored(w, Own, Parent);

    [TestMethod]
    public void The_bar_and_pop_ups_still_never_cover_a_widget_and_an_app_window_does_as_any_window() {
      foreach (string t in new[] { "Mantle bar", "Mantle notes", "Mantle volume", "" }) Assert.AreEqual("Mantle's own bar or pop-up", Ignored(W(t)), t);
      foreach (string t in Apps) Assert.IsNull(Ignored(W(t)), t);
      Assert.IsNull(Ignored(W("a letter", Other, "Notepad")));
      Assert.AreEqual("Mantle's helper", Ignored(W("Mantle Files", Own)));
    }

    [TestMethod]
    public void An_app_window_that_is_hidden_kept_ready_or_minimised_covers_nothing() {
      var w = W("Mantle Files"); w.Visible = false; Assert.AreEqual("not visible", Ignored(w));
      w = W("Mantle Files"); w.Iconic = true; Assert.AreEqual("minimised", Ignored(w));
      w = W("Mantle Files"); w.Cloaked = true; StringAssert.StartsWith(Ignored(w), "cloaked");
    }
  }
}
