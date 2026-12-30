using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.QuickSettings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.BarFrame;

/// <summary>The clean-up before each test: Windows' own notification centre left open does not stand over the next test.</summary>
[TestClass]
public class StandingShellTests
{
    [TestMethod]
    public void Windows_notification_centre_left_open_is_closed_before_the_next_test()
    {
        Host.Guard();
        Keyboard.TypeSimultaneously(VirtualKeyShort.LWIN, VirtualKeyShort.KEY_N);
        if (!Host.Until(() => QsClick.Standing() != IntPtr.Zero, 6000)) Assert.Inconclusive("Windows did not open its notification centre here");
        Thread.Sleep(600);                                                   // it slides in
        Assert.IsTrue(QsClick.CloseStanding("the check of the clean-up"), "it still stands open");
        Thread.Sleep(600);
        Assert.AreEqual(IntPtr.Zero, QsClick.Standing(), "it came back");
    }
}
