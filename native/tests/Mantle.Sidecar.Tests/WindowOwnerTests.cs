// WindowOwnerTests.cs - whose window a dialog is, whatever its style (WindowList.TopOwner, a line of
// ../../src/Mantle.Sidecar/native-edits.xml). The windows are this test's own, never shown and far off the screen.
// Cloud runner only.
using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.Sidecar.Tests {
  [TestClass, DoNotParallelize]
  public class WindowOwnerTests {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr p);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);

    const uint Popup = 0x80000000, Caption = 0x00C00000;   // WS_POPUP; WS_CAPTION without it, as a Windows Forms dialog has

    static IntPtr Make(uint style, IntPtr owner) {
      IntPtr h = CreateWindowExW(0x08000080, "STATIC", "Mantle owner fixture", style, -6000, -6000, 10, 10, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
      Assert.AreNotEqual(IntPtr.Zero, h, "the test's window was not made");
      return h;
    }

    [TestMethod]
    public void A_dialog_belongs_to_the_window_at_the_top_of_its_owners_whatever_its_style() {
      IntPtr owner = IntPtr.Zero, dialog = IntPtr.Zero, second = IntPtr.Zero;
      try {
        owner = Make(Popup, IntPtr.Zero);
        dialog = Make(Caption, owner);
        second = Make(Caption, dialog);
        Assert.AreEqual(owner, WindowList.TopOwner(owner), "the window itself");
        Assert.AreEqual(owner, WindowList.TopOwner(dialog), "its dialog");
        Assert.AreEqual(owner, WindowList.TopOwner(second), "the dialog's own dialog");
        Assert.AreEqual(IntPtr.Zero, WindowList.TopOwner(IntPtr.Zero), "no window");
      } finally {
        foreach (IntPtr h in new[] { second, dialog, owner }) if (h != IntPtr.Zero) DestroyWindow(h);
      }
    }
  }
}
