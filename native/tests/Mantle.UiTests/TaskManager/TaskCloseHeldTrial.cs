using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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
                    Assert.IsTrue(Lives(r), "Mantle ended or answers no more");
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

    /// Which way of closing ends Mantle: always dropped after "destroyed", with everything the opening left let go before the close.
    [TestMethod]
    [DataRow("0", "the window's children")]
    [DataRow("0", "every element, no pattern")]
    [DataRow("A", "the window's children")]
    [DataRow("A", "every element, no pattern")]
    [DataRow("B", "the window's children")]
    [DataRow("B", "every element, no pattern")]
    public void Way(string way, string kind)
    {
        const string Var = "MANTLE_TEST_TIES";
        Environment.SetEnvironmentVariable(Var, way);
        try
        {
            using var r = new TaskRun("held");
            Console.WriteLine($"WAY {way} \"{kind}\" before: {Counts(r)}");
            for (int n = 1; n <= 8; n++)
            {
                if (n > 1) r.Open();
                var held = new List<object>();
                Collect();
                int count = Pieces(r, kind, held), gone = Gone(r);
                r.Click("taskmgr.close");
                r.Until(() => Gone(r) > gone, "the window was not taken down", 8000);
                Assert.IsTrue(r.Log().Contains($"TRIAL way {way}"), "Mantle does not run way " + way);
                held.Clear();
                typeof(TaskRun).GetProperty(nameof(TaskRun.Win))!.SetValue(r, null);
                Collect();
                bool lives = Lives(r);
                Console.WriteLine($"WAY {way} \"{kind}\" round {n}: {count} held, {(lives ? "lives; " + Counts(r) : "ENDED")}");
                Assert.IsTrue(lives, $"WAY {way} \"{kind}\": Mantle ended in round {n}");
            }
            Console.WriteLine($"WAY {way} " + string.Join(" / ", r.Log().Split('\n').Where(l => l.Contains("TRIAL let go") || l.Contains("was not let go")).TakeLast(2).Select(l => l.Trim())));
        }
        finally { Environment.SetEnvironmentVariable(Var, null); }
    }

    [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int which);
    static string Counts(TaskRun r)
    {
        var p = r.App.Proc; p.Refresh();
        return $"GDI {GetGuiResources(p.Handle, 0)}, USER {GetGuiResources(p.Handle, 1)}, handles {p.HandleCount}, private {p.PrivateMemorySize64 / 1048576.0:0.0} MB";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Pieces(TaskRun r, string kind, List<object> held)
    {
        AutomationElement[] of = kind switch
        {
            "the window's own element only" => [],
            "the window's children" => r.Win.FindAllChildren(),
            "rows" => r.Rows().ToArray(),
            "all but the list" => r.Win.FindAllDescendants().Where(e => { try { return e.Properties.AutomationId.ValueOrDefault is { } id && id.StartsWith("taskmgr.") && !id.StartsWith("taskmgr.row") && id != "taskmgr.list"; } catch (Exception) { return false; } }).ToArray(),
            _ => r.Win.FindAllDescendants(),
        };
        held.AddRange(of);
        return of.Length;
    }

    static void Collect() { for (int i = 0; i < 2; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); } }

    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint msg, IntPtr wp, IntPtr lp, uint flags, uint ms, out IntPtr result);
    /// A process that crashed is still there while its dump is written: so its UI thread is asked too.
    static bool Lives(TaskRun r)
    {
        if (Host.Until(() => r.App.Proc.HasExited, 800)) return false;
        var bar = Win32.WindowsOf(r.App.Proc.Id, "Mantle top bar");
        return bar.Count > 0 && SendMessageTimeoutW(bar[0], 0, 0, 0, 0, 6000, out _) != 0;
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
