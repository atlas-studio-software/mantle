using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.TaskManager;

/// <summary>What only a hand on the keyboard had checked of the task manager: its shortcut, its own taskbar button, how fast it
/// comes, and that its numbers and graphs look right (files-taskmgr.md).</summary>
[TestClass]
public class TaskHandTests
{
    static (byte[] Px, int W, int H) Take(Rectangle r) => (Win32.Grab(r.X, r.Y, r.Width, r.Height), r.Width, r.Height);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Win32.RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string? title);
    static int Off(byte[] px, int i, int j) => Math.Abs(px[i] - px[j]) + Math.Abs(px[i + 1] - px[j + 1]) + Math.Abs(px[i + 2] - px[j + 2]);

    [TestMethod]
    public void Ctrl_Shift_Esc_opens_it_and_it_has_its_own_button_on_the_taskbar()
    {
        using var r = new TaskRun("hand-chord");
        r.Click("taskmgr.close");
        r.Until(() => !r.Up(), "the window stayed after its close button");
        r.Second("--test-chord=Ctrl+Shift+Esc");                             // a test Mantle does not hook the keyboard: the chord comes from a second start
        r.Until(r.Up, "Ctrl+Shift+Esc did not open it");
        Thread.Sleep(1200);
        Assert.AreEqual(1, Win32.WindowsOf(r.App.Proc.Id, TaskRun.Title).Count, "one press, one window");
        r.Second("--test-chord=Win+E");
        r.Until(() => Win32.WindowsOf(r.App.Proc.Id, FilesRun.Title).Count == 1, "Win+E did not open Files", 10000);

        // Windows' own taskbar: two windows of the same program under two buttons
        List<(string Id, string Name)> Buttons()
        {
            IntPtr tray = FindWindowW("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return new();
            return Host.Uia.FromHandle(tray).FindAllDescendants().Select(e => (e.Properties.AutomationId.ValueOrDefault ?? "", FilesRun.NameOf(e)))
                .Where(x => x.Item1.StartsWith("Appid:") && x.Item2.StartsWith("Mantle")).ToList();
        }
        r.Until(() => Buttons().Count(b => b.Name.StartsWith("Mantle Task Manager") || b.Name.StartsWith("Mantle Files")) == 2,
            () => "the taskbar's buttons: " + string.Join(" / ", Buttons()), 10000);
        Assert.AreEqual(2, Buttons().Select(b => b.Id).Distinct().Count(), "both windows share one button: " + string.Join(" / ", Buttons()));
        Host.Screenshot("taskmgr-hand-taskbar");
    }

    [TestMethod]
    public void It_opens_with_its_last_list_and_never_empty_and_kept_ready_it_is_there_at_once()
    {
        foreach (bool keep in new[] { false, true })
        {
            using var r = new TaskRun(keep ? "hand-kept" : "hand-cold", profile: d => { if (keep) File.WriteAllText(Path.Combine(d, "keep-ready.json"), "{\"keepReady.taskmgr\":true}"); });
            for (int i = 0; i < 2; i++)
            {
                GetWindowRect(Win32.WindowsOf(r.App.Proc.Id, TaskRun.Title)[0], out var w);
                var list = Rectangle.FromLTRB(w.Left + (w.Right - w.Left) * 2 / 5, w.Top + (w.Bottom - w.Top) * 2 / 5, w.Right - 40, w.Bottom - 80);
                r.Click("taskmgr.close");
                r.Until(() => !r.Up(), "the window stayed after its close button");
                Thread.Sleep(800);
                var bare = Take(list).Px;                                      // the desktop has lines too: only what differs from it is the window
                // the first picture in which the window can be seen already holds the list: many colours, not one sheet
                var chord = Task.Run(() => r.Second("--test-chord=Ctrl+Shift+Esc"));
                Assert.IsTrue(Host.Until(r.Up, 15000), "Ctrl+Shift+Esc did not open it");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var kept = new List<(long At, int Ink, bool There)>();
                while (sw.ElapsedMilliseconds < 1500)
                {
                    long at = sw.ElapsedMilliseconds;
                    var (px, _, _) = Take(list);
                    int ink = 0;
                    for (int p = 4; p < px.Length; p += 4) if (Off(px, p, p - 4) > 60) ink++;
                    kept.Add((at, ink, Frames.Apart(px, bare) > 2));
                    if (keep && kept[^1].There && kept.Count(k => k.There) == 1) Host.Screenshot($"taskmgr-hand-kept-{i}-first");
                    Thread.Sleep(15);
                }
                if (keep) Host.Screenshot($"taskmgr-hand-kept-{i}-end");
                int full = kept[^1].Ink;
                Assert.IsTrue(full > 300, "no list after a second and a half: " + full);
                Assert.IsTrue(kept[^1].There, "the window is not where it was before");
                var seen = kept.First(k => k.There); var first = kept.First(k => k.There && k.Ink > full / 2);
                Console.WriteLine($"TASKMGR-OPEN keep={keep} #{i}: window seen at {seen.At} ms, its list at {first.At} ms; " + string.Join(" ", kept.Take(keep ? kept.Count : 12).Select(k => k.At + ":" + k.Ink)));
                Assert.IsTrue(first.At == seen.At, $"the window stood empty for {first.At - seen.At} ms before its list came");
                Assert.IsTrue(first.At <= (keep ? 250 : 700), $"the list came only {first.At} ms after the window opened");
                chord.Wait();
                r.Again();
            }
            var opens = r.Log().Split('\n').Where(l => Regex.IsMatch(l, @"taskmgr: opened \((cold|warm)[^)]*\) via ")).ToList();
            foreach (var l in opens) Console.WriteLine(l.Trim());
            if (!keep) continue;
            StringAssert.Contains(opens[^1], "(warm", "the window that was kept was made again: " + opens[^1].Trim());
        }
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void The_kernel_part_of_the_CPU_graph_is_a_stronger_tint_under_the_line(string theme)
    {
        using var r = new TaskRun("hand-kernel-" + theme, theme);
        r.Click("taskmgr.rail.performance");
        r.El("taskmgr.perf.card.cpu", 15000);
        r.El("taskmgr.perf.graph.u", 5000);
        // work that is mostly Windows' own: asking for the time stamp of a file, over and over, on half the processors
        using var stop = new CancellationTokenSource();
        string f = Path.GetTempFileName();
        var busy = Enumerable.Range(0, Math.Max(1, Environment.ProcessorCount / 2)).Select(_ => new Thread(() => { while (!stop.IsCancellationRequested) File.GetLastWriteTimeUtc(f); }) { IsBackground = true }).ToList();
        foreach (var t in busy) t.Start();
        try
        {
            Thread.Sleep(9000);
            FilesRun.MoveTo(TaskRun.Mid(r.El("taskmgr.perf.title")));
            // the newest values stand at the right end; near the bottom there the kernel's part is under the line
            Rectangle Low() { var g = r.El("taskmgr.perf.graph.u").BoundingRectangle; return new Rectangle(g.Right - g.Width / 12, g.Bottom - g.Height / 12, g.Width / 20, g.Height / 24); }
            double plain = Host.Luminance(Low());
            r.Shot("hand-kernel-off-" + theme);
            Mouse.RightClick(TaskRun.Mid(r.El("taskmgr.perf.graph.u")));
            r.Click("taskmgr.menu.kernel");
            r.Until(() => r.Try("taskmgr.menu") == null, "the menu stayed");
            Thread.Sleep(1500);
            double with = Host.Luminance(Low());
            r.Shot("hand-kernel-on-" + theme);
            Console.WriteLine($"KERNEL {theme}: {plain:0.0} -> {with:0.0}");
            Assert.IsTrue(Math.Abs(with - plain) >= 3, $"nothing stronger lies under the line: {plain:0.0} and {with:0.0}");
        }
        finally { stop.Cancel(); foreach (var t in busy) t.Join(2000); File.Delete(f); }
    }

    [TestMethod]
    public void The_numbers_on_Details_stand_digit_under_digit_at_the_right()
    {
        using var r = new TaskRun("hand-digits");
        r.Click("taskmgr.rail.details");
        r.Until(() => r.Has("taskmgr.head.pid") && r.Rows().Count > 6, "the Details list did not come up", 15000);
        FilesRun.MoveTo(TaskRun.Mid(r.El("taskmgr.rail.details")));
        Thread.Sleep(600);
        r.Shot("hand-details-numbers");
        bool uneven = false;
        foreach (string col in new[] { "pid", "mem" }.Where(c => r.Has("taskmgr.head." + c)))
        {
            var head = r.El("taskmgr.head." + col).BoundingRectangle;
            var ends = new List<int>(); var starts = new HashSet<int>();
            foreach (var row in r.Rows().Where(TaskRun.Shown).Skip(1))
            {
                var b = row.BoundingRectangle;
                if (b.Height < 10) continue;
                var (px, w, h) = Take(new Rectangle(head.X, b.Y + b.Height / 4, head.Width, b.Height / 2));
                int first = -1, last = -1;
                for (int x = 0; x < w; x++)
                    for (int y = 0; y < h; y++)
                        if (Off(px, 4 * (y * w + x), 4 * (y * w + 1)) > 120) { if (first < 0) first = x; last = x; break; }
                if (last < 0) continue;
                ends.Add(last); starts.Add(first / 4);
            }
            Console.WriteLine($"DIGITS {col}: ends {string.Join(",", ends)} starts {string.Join(",", starts)} of {head.Width}");
            Assert.IsTrue(ends.Count >= 5, col + ": too few numbers could be read off the screen: " + ends.Count);
            Assert.IsTrue(ends.Max() - ends.Min() <= 3, $"{col}: the numbers do not end under each other: {string.Join(", ", ends)}");
            uneven |= starts.Count > 1;
            Assert.IsTrue(ends.Max() > head.Width / 2, col + ": the numbers stand at the left of their column");
        }
        Assert.IsTrue(uneven, "every number is as long as the next in both columns: nothing shows which side they stand at");
    }
}
