using System.Runtime.CompilerServices;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>TEMPORARY trial: Mantle outlives its closed Task Manager when a UI Automation client still holds pieces of that window.</summary>
[TestClass]
public class TaskCloseHeldTrial
{
    const int Rounds = 40;

    [TestMethod]
    public void Mantle_stays_when_held_pieces_of_a_closed_window_are_dropped()
    {
        using var r = new TaskRun("held");
        var said = new List<string>();
        int done = 0;
        try
        {
            for (int n = 1; n <= Rounds; n++)
            {
                bool before = n % 2 == 1;
                string half = before ? "dropped before the window was gone" : "dropped after \"destroyed\"";
                try
                {
                    if (n > 1) r.Open();
                    int gone = Gone(r);
                    var held = new List<object>();
                    var (elements, patterns) = Hold(r, held);
                    r.Click("taskmgr.close");
                    if (!before) r.Until(() => Gone(r) > gone, "the window was not taken down", 8000);
                    bool early = Gone(r) == gone;
                    held.Clear();
                    for (int i = 0; i < 2; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
                    bool stillEarly = Gone(r) == gone;                       // the whole drop came before "destroyed"
                    if (before) r.Until(() => Gone(r) > gone, "the window was not taken down", 8000);
                    Assert.IsFalse(Host.Until(() => r.App.Proc.HasExited, 800), "Mantle ended");
                    done = n;
                    if (n == 5 || n % 10 == 0 || n < 3)
                    {
                        r.App.Proc.Refresh();
                        said.Add($"round {n}: held {elements} elements and {patterns} patterns, {half} (drop began {(early ? "before" : "after")} it, ended {(stillEarly ? "before" : "after")} it), private {r.App.Proc.PrivateMemorySize64 / 1048576.0:0.0} MB");
                    }
                }
                catch (Exception e)
                {
                    bool ended = Host.Until(() => r.App.Proc.HasExited, 3000);
                    Assert.Fail($"TRIAL round {n} ({half}): {(ended ? "Mantle has ENDED, code 0x" + r.App.Proc.ExitCode.ToString("X8") : "Mantle still runs")}: {e.Message}{r.Tail()}");
                }
            }
        }
        finally
        {
            Console.WriteLine($"TRIAL rounds without an end: {done} of {Rounds}");
            foreach (var s in said) Console.WriteLine("TRIAL " + s);
        }
    }

    static int Gone(TaskRun r) => r.Log().Split('\n').Count(l => l.TrimEnd().EndsWith("taskmgr: destroyed", StringComparison.Ordinal));

    /// Everything a screen reader could still have in its hands: every element of the window, and patterns of the first 150.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static (int Elements, int Patterns) Hold(TaskRun r, List<object> held)
    {
        int patterns = 0, at = 0;
        var all = r.Rows().Concat(r.Win.FindAllDescendants()).ToList();
        foreach (var e in all)
        {
            held.Add(e);
            if (at++ >= 150) continue;
            foreach (var get in new Func<AutomationElement, object?>[]
            {
                x => x.Patterns.Invoke.PatternOrDefault, x => x.Patterns.SelectionItem.PatternOrDefault, x => x.Patterns.ScrollItem.PatternOrDefault,
                x => x.Patterns.Value.PatternOrDefault, x => x.Patterns.Scroll.PatternOrDefault, x => x.Patterns.Text.PatternOrDefault,
            })
                try { if (get(e) is { } p) { held.Add(p); patterns++; } }
                catch (Exception x) when (x is System.Runtime.InteropServices.COMException or TimeoutException or FlaUI.Core.Exceptions.FlaUIException) { }   // a row that left meanwhile
        }
        return (all.Count, patterns);
    }
}
