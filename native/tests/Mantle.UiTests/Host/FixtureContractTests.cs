using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.HostTests;

/// <summary>
/// Lane strip-rows-flake (EM t_b0d88f): the "running app" fixture contract. Running_app_button_focuses_minimizes_and_restores_its_window
/// failed with "the fixture window 'UiFixture B ...' did not appear in 20 s" (GH 47295553894, the pwsh.exe fixture), and
/// Host.Fixture said nothing more: it polls for the window for 20 s and never reads the fixture's output, so a fixture that
/// died at once looks the same as one that was slow. The contract: a fixture that exits early with an error makes Host.Fixture
/// fail FAST (well under its 20 s wait) with the fixture's own error text in the message. Checked for the PowerShell
/// fixture and for the native one (Mantle.UiFixture.exe, built by this project's build).
/// </summary>
[TestClass]
public class FixtureContractTests
{
    const string Says = "fixture contract probe: no window today";

    [DataTestMethod]
    [DataRow("powershell.exe")]
    [DataRow("Mantle.UiFixture.exe")]
    public void A_fixture_that_exits_early_fails_fast_with_its_error_text(string exe)
    {
        Host.Guard();
        var sw = Stopwatch.StartNew();
        Exception? got = null;
        try { using var f = new Host.Fixture($"Fixture contract {Guid.NewGuid().ToString("N")[..6]}", 60, 60, exe, failWith: Says); }
        catch (Exception e) { got = e; }
        sw.Stop();
        Assert.IsNotNull(got, $"{exe}: the fixture was told to fail, but Host.Fixture returned a window");
        Assert.IsInstanceOfType(got, typeof(AssertFailedException), $"{exe}: Host.Fixture threw {got!.GetType().Name} ({got.Message}), not a test failure");
        Assert.IsTrue(sw.ElapsedMilliseconds < 10000, $"{exe}: Host.Fixture took {sw.ElapsedMilliseconds} ms to fail (want < 10000: the fixture had already exited); its message: {got.Message}");
        StringAssert.Contains(got.Message, Says, $"{exe}: Host.Fixture's failure does not carry the fixture's error text");
    }
}
