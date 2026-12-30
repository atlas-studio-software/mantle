using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests;

// Lane n-ui2b: one test's app must never stand over the next one's. A rig that starts the app and then fails in its own first
// steps throws before the test's "using" holds it, so nobody ended that Mantle: its window stayed in front and 40 tests after
// it failed (step 90). The rigs end their own on the way out where they can; this is the net under all of them.

/// <summary>
/// The [TestClass] of every class in this project: found before MSTest's own, because every test's namespace is inside this
/// one. The same way in as MSTest's own STATestClass. It changes nothing about how a test runs or is judged.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class TestClassAttribute : Microsoft.VisualStudio.TestTools.UnitTesting.TestClassAttribute
{
    public override TestMethodAttribute GetTestMethodAttribute(TestMethodAttribute? testMethodAttribute) =>
        new EndsWhatItStarted(testMethodAttribute ?? new TestMethodAttribute());

    /// <summary>Runs the test as it is (each data row on its own, with its TestInitialize and TestCleanup), then ends every
    /// process it started that still runs. What a ClassInitialize started was there before, so it stays.</summary>
    sealed class EndsWhatItStarted(TestMethodAttribute test) : TestMethodAttribute
    {
        public override TestResult[] Execute(ITestMethod testMethod)
        {
            int mark = Host.Mark();
            QuickSettings.QsClick.CloseStanding(testMethod.TestMethodName);
            try { return test.Execute(testMethod); }
            finally
            {
                int left = Host.EndSince(mark);
                if (left > 0) Console.WriteLine($"LEFT-RUNNING {testMethod.TestMethodName}: {left} process(es) it started were still running and are ended now");
            }
        }
    }
}
