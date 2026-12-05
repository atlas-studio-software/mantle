using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

/// <summary>
/// lane flake-explain (step 2): the shared foreground guard for the UI tests that need a window of their own in front
/// (a fixture, or the bar for its keys). Its contract: a case that cannot be set up because ANOTHER process (not the app
/// under test, not this test host, not one of the test's own fixtures) holds or takes the foreground ends Inconclusive,
/// naming that window; a failure with only our own windows in front stays a failure. Never a silent pass.
///
/// RED (this commit): today's behaviour routed through one place, so ForegroundGuardTests can fail first. Front is the
/// old Assert.IsTrue(ZOrder.Foreground(h), what), Require the old Assert.IsTrue(ok, message). The green adds the watch.
/// </summary>
internal sealed class ForegroundGuard : IDisposable
{
    readonly HashSet<int> _ours = new() { Environment.ProcessId };

    /// <param name="test">a short name for the log lines (the red writes none)</param>
    /// <param name="ours">the processes whose windows count as the test's own (the app under test, the fixtures)</param>
    public ForegroundGuard(string test, params int[] ours)
    {
        _ = test;
        foreach (int p in ours) _ours.Add(p);
    }

    /// One more process of the test's own (a fixture or an app started after the guard).
    public void Own(int pid) => _ours.Add(pid);

    /// Put `h` in front for the case to start from.
    public void Front(IntPtr h, string what, Func<IntPtr, bool>? take = null) => Assert.IsTrue((take ?? ZOrder.Foreground)(h), what);

    /// A check that depends on the window put in front by Front staying there.
    public void Require(bool ok, string message) => Assert.IsTrue(ok, message);

    public void Dispose() { }
}
