using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.HostTests;

/// <summary>
/// lane flake-explain (step 2): the foreground guard's contract, from two native fixtures (no Mantle app). Fixture
/// "ours" is the test's own window; "intruder" (Mantle.UiFixtureB.exe, never handed to the guard) stands in for the
/// Windows Shell Experience Host that took the front in run 20261205-081447-c07f63 (PopupTests "More did not open";
/// TopmostTests x2 "the fixture could not take the foreground").
/// </summary>
[TestClass]
public sealed class ForegroundGuardTests
{
    [TestCleanup]
    public void Cleanup() => Host.KillAll();

    static Exception? Catch(Action a)
    {
        try { a(); return null; }
        catch (Exception e) { return e; }
    }

    static string Say(Exception? e) => e is null ? "(nothing was thrown)" : e.GetType().Name + ": " + e.Message;

    /// A foreign window takes the front after the case's own window was put there: the check that then fails ends
    /// Inconclusive, and the reason names the window that took it and the check's own words.
    [TestMethod]
    public void A_foreign_window_that_takes_the_front_turns_a_failed_check_into_Inconclusive_naming_it()
    {
        Host.Guard();
        using var ours = new Host.Fixture("Guard fixture ours", 200, 150, Host.Fixture.Native);
        using var guard = new ForegroundGuard("guard-foreign", ours.Proc.Id);
        guard.Front(ours.Hwnd, "PRECONDITION: the test's own fixture takes the front");
        using var intruder = new Host.Fixture("Guard fixture intruder", 760, 150, Host.Fixture.NativeB);
        Assert.IsTrue(ZOrder.Foreground(intruder.Hwnd), "PRECONDITION: the intruder could not take the front");
        var got = Catch(() => guard.Require(false, "the thing under test did not happen"));
        Console.WriteLine("GUARD foreign: " + Say(got));
        Assert.IsTrue(got is AssertInconclusiveException, "a failed check after a foreign window took the front did not end Inconclusive: " + Say(got));
        StringAssert.Contains(got!.Message, "Mantle.UiFixtureB", "the reason does not name the process that took the front");
        StringAssert.Contains(got.Message, "Guard fixture intruder", "the reason does not name the window that took the front");
        StringAssert.Contains(got.Message, "the thing under test did not happen", "the reason lost the check's own words");
    }

    /// Only the test's own windows were in front: a failed check stays a failure (the guard never hides a product fault).
    [TestMethod]
    public void A_failed_check_with_only_our_own_windows_in_front_still_fails()
    {
        Host.Guard();
        using var ours = new Host.Fixture("Guard fixture ours 2", 200, 150, Host.Fixture.Native);
        using var guard = new ForegroundGuard("guard-ours", ours.Proc.Id);
        guard.Front(ours.Hwnd, "PRECONDITION: the test's own fixture takes the front");
        var got = Catch(() => guard.Require(false, "the thing under test did not happen"));
        Console.WriteLine("GUARD ours: " + Say(got));
        Assert.IsTrue(got is AssertFailedException, "a failed check with only our own windows in front did not fail: " + Say(got));
        StringAssert.Contains(got!.Message, "the thing under test did not happen", "the failure lost the check's own words");
    }

    /// The case's own window cannot take the front while a foreign window holds it: Inconclusive, naming the holder.
    /// The refusal is forced (take returns false), so this does not depend on Windows' foreground lock.
    [TestMethod]
    public void A_window_that_cannot_take_the_front_from_a_foreign_one_ends_Inconclusive_naming_the_holder()
    {
        Host.Guard();
        using var ours = new Host.Fixture("Guard fixture ours 3", 200, 150, Host.Fixture.Native);
        using var intruder = new Host.Fixture("Guard fixture intruder 3", 760, 150, Host.Fixture.NativeB);
        using var guard = new ForegroundGuard("guard-front", ours.Proc.Id);
        Assert.IsTrue(ZOrder.Foreground(intruder.Hwnd), "PRECONDITION: the intruder could not take the front");
        var got = Catch(() => guard.Front(ours.Hwnd, "the test's own fixture could not take the foreground", _ => false));
        Console.WriteLine("GUARD front: " + Say(got));
        Assert.IsTrue(got is AssertInconclusiveException, "a window that could not take the front from a foreign one did not end Inconclusive: " + Say(got));
        StringAssert.Contains(got!.Message, "Mantle.UiFixtureB", "the reason does not name the process that holds the front");
        StringAssert.Contains(got.Message, "Guard fixture intruder 3", "the reason does not name the window that holds the front");
    }
}
