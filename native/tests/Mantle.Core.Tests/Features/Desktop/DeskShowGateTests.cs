using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.App.Surfaces.Desktop;
using Mantle.Core.Features;
using Mantle.Core.Features.Desktop;
using Xunit;

namespace Mantle.Core.Tests.Features.Desktop;

/// <summary>
/// Lane r17-desktop-show. A live start logged an unobserved NullReferenceException in DesktopSurface.Show, reached from
/// UnderTheIconsAsync (the ladder's Done after the sidecar's desktop {hwnd}). Show dereferenced <c>_win.AppWindow</c>
/// with only <c>_win</c> checked, and it was the first AppWindow use after the attach made the window a child of
/// Explorer's desktop; the Done handler discarded the task (<c>_ = UnderTheIconsAsync(..)</c>), so the error surfaced only
/// later through TaskScheduler.UnobservedTaskException. Mantle.App/Surfaces/Desktop/DeskShowGate.cs (pure C#) is compiled
/// in here as a link; these tests drive it with Core's own RemakeLadder on a hand-moved clock, in the orders the old code
/// got wrong, and read DesktopSurface's source for the wiring.
/// </summary>
public class DeskShowGateTests
{
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string DeskDir => Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "..", "src", "Mantle.App", "Surfaces", "Desktop"));
    static string Src(string file) => File.ReadAllText(Path.Combine(DeskDir, file)).Replace("\r\n", "\n");

    /// The member that starts at <paramref name="marker"/>, up to its closing brace at member indent.
    static string Member(string src, string marker)
    {
        int i = src.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(i >= 0, "not found in the source: " + marker);
        int end = src.IndexOf("\n    }", i, StringComparison.Ordinal);
        return src[i..(end < 0 ? src.Length : end)];
    }

    /// The surface's try (TryAttachAsync) and Done (UnderTheIconsAsync) with the sidecar's answer held open, on Core's
    /// own RemakeLadder.
    sealed class Layer
    {
        public readonly DeskShowGate Gate = new();
        public readonly List<string> Out = new();
        public TaskCompletionSource<bool> Answer = new();
        public readonly RemakeLadder Ladder;

        public Layer(ManualTime time)
        {
            Gate.Made();   // Create: window 1, held hidden until it is under the icons
            Ladder = new RemakeLadder(new HostClock(time), async (n, make, when) => {
                if (make) Gate.Made();
                int gen = Gate.Gen;
                bool ok = await Answer.Task;   // desktop {hwnd} is out at the sidecar
                if (Gate.Late(gen) is { } late) { Out.Add("try dropped: " + late); return null; }
                if (ok) Gate.Attached(gen);
                return new RemakeTry(ok, ok ? null : "refused");
            });
            Ladder.Done += (n, when) => {
                int gen = Gate.AttachedGen;
                Out.Add(Gate.Late(gen) is { } why ? "show dropped: " + why : $"shown: window {gen}");
            };
            Ladder.GaveUp += (tries, why, when) => Out.Add("gave up");
        }
    }

    /// DESK-045: the panes' one motion is the fade of a covered widget and the menu's is its way in; nothing here runs on its own.
    [Fact]
    public void Nothing_on_the_desktop_layer_moves_at_rest()
    {
        foreach (string f in Directory.GetFiles(DeskDir, "*.cs"))
        {
            string code = Src(Path.GetFileName(f));
            foreach (string loop in new[] { "RepeatBehavior", "IterationBehavior", "Storyboard", "KeyFrameAnimation", "StartAnimation" })
                Assert.False(code.Contains(loop, StringComparison.Ordinal), Path.GetFileName(f) + " has " + loop);
        }
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Src("DeskPanes.cs"), "new ScalarTransition"));
        Assert.Contains("LevitateMotion.PopIn(root)", Src("DeskMenuWindow.cs"));
    }

    [Fact]
    public void The_usual_start_the_answer_comes_back_and_the_same_open_window_is_shown() => HostLoop.Run(async (_, time) =>
    {
        var l = new Layer(time);
        var run = l.Ladder.RunAsync(0, false, "at start");
        l.Answer.SetResult(true);
        await run;
        Assert.Equal(new[] { "shown: window 1" }, l.Out);
    });

    [Fact]
    public void An_answer_that_lands_after_the_window_closed_and_was_made_again_neither_shows_nor_gives_up_the_new_window() => HostLoop.Run(async (_, time) =>
    {
        // the old order: Explorer took window 1 while desktop {hwnd} was out, Gone made window 2 (held hidden, waiting for
        // its own try); the late "ok" then ran Done and Show showed window 2, never attached, over every app
        var l = new Layer(time);
        var run = l.Ladder.RunAsync(0, false, "at start");
        l.Gate.Closed();   // Gone
        l.Gate.Made();     // the remake's MakeWindow
        l.Answer.SetResult(true);
        await run;
        Assert.Equal(new[] { "try dropped: a newer window (number 2) replaced the one it was meant for (number 1)" }, l.Out);
        Assert.Equal(0, l.Gate.AttachedGen);
        Assert.False(l.Ladder.Pending);   // a dropped try schedules nothing: Gone's own ladder carries window 2
    });

    [Fact]
    public void A_late_refusal_for_a_closed_window_does_not_feed_the_retries_or_the_give_up() => HostLoop.Run(async (_, time) =>
    {
        var l = new Layer(time);
        var run = l.Ladder.RunAsync(5, false, null);   // the sixth try: a refusal would give up and close the CURRENT window
        l.Gate.Closed();
        l.Gate.Made();
        l.Answer.SetResult(false);
        await run;
        Assert.Equal(new[] { "try dropped: a newer window (number 2) replaced the one it was meant for (number 1)" }, l.Out);
    });

    [Fact]
    public void A_close_or_a_remake_while_the_pending_fit_runs_drops_the_show_after_the_fit()
    {
        var g = new DeskShowGate();
        g.Made();
        Assert.True(g.Attached(1));
        int gen = g.AttachedGen;                 // UnderTheIconsAsync, before its await FitAsync
        Assert.Null(g.Late(gen));
        g.Closed();                              // Explorer restarted while the fit was out
        Assert.Equal("its window closed first", g.Late(gen));
        g.Made();                                // and the ladder made the next one before the fit came back
        Assert.Equal("a newer window (number 2) replaced the one it was meant for (number 1)", g.Late(gen));
        Assert.False(g.Attached(1));             // the old window's answer is not remembered for the new one
        Assert.Equal(0, g.AttachedGen);
        Assert.True(g.Attached(2));
        Assert.Null(g.Late(g.AttachedGen));
    }

    [Fact]
    public void Done_twice_for_the_same_open_window_shows_it_both_times_and_a_show_before_any_window_is_dropped()
    {
        var none = new DeskShowGate();
        Assert.Equal("no window of it is under the icons now (it closed or was given up on first)", none.Late(none.AttachedGen));
        Assert.Equal("window 1 was not made yet", none.Late(1));
        var g = new DeskShowGate();
        g.Made();
        Assert.True(g.Attached(1));
        Assert.Null(g.Late(g.AttachedGen));      // Show is idempotent on the same window: a second Done is harmless
        Assert.True(g.Attached(1));
        Assert.Null(g.Late(g.AttachedGen));
    }

    [Fact]
    public void After_destroy_nothing_shows_even_a_window_made_after_it()
    {
        var g = new DeskShowGate();
        g.Made();
        Assert.True(g.Attached(1));
        g.Destroyed();
        Assert.Equal("the desktop layer was destroyed first", g.Late(1));
        g.Made();
        Assert.Equal("the desktop layer was destroyed first", g.Late(g.Gen));
        Assert.False(g.Attached(g.Gen));
    }

    [Fact]
    public void A_window_without_an_AppWindow_is_shown_through_its_handle_and_a_child_keeps_its_style()
    {
        Assert.Equal("app", DeskShowGate.Road(true));
        Assert.Equal("handle", DeskShowGate.Road(false));
        Assert.True(DeskShowGate.StripFrame(false));
        Assert.False(DeskShowGate.StripFrame(true));   // StripFrame writes WS_POPUP: it would undo the attach's WS_CHILD
    }

    [Fact]
    public void A_fire_and_forget_failure_is_logged_once_and_a_success_says_nothing()
    {
        var lines = new List<string>();
        DeskShowGate.Observe(Task.FromException(new NullReferenceException("Object reference not set to an instance of an object.")), lines.Add, "showing it under the icons").Wait();
        Assert.Equal(new[] { "showing it under the icons failed (NullReferenceException 0x80004003); nothing else was changed" }, lines);
        var quiet = DeskShowGate.Observe(Task.CompletedTask, lines.Add, "the first try to put it under the icons");
        Assert.True(quiet.IsCanceled);
        Assert.Single(lines);
    }

    [Fact]
    public void DesktopSurface_never_dereferences_Window_AppWindow_after_the_attach_and_observes_its_async_roads()
    {
        var main = Src("DesktopSurface.cs");
        var bare = new Regex(@"_win[!?]?\.AppWindow");
        foreach (var m in new[] { "public void Show(string why)", "public void Hide(string why)", "    void Report()", "internal void OpenMenuForTest(" })
            Assert.False(bare.IsMatch(Member(main, m)), $"{m.Trim()} reads _win.AppWindow directly (null once the layer is a child of Explorer's desktop): use AppWin() / Where()");
        var shown = main[main.IndexOf("public bool Shown =>", StringComparison.Ordinal)..];
        Assert.False(bare.IsMatch(shown[..shown.IndexOf('\n')]), "Shown reads _win.AppWindow directly: use AppWin()");
        Assert.Contains("DeskShowGate.StripFrame(IsChild())", Member(main, "public void Show(string why)"));
        Assert.Contains("_gate.Made();", Member(main, "void MakeWindow()"));
        Assert.Contains("_gate.Destroyed();", Member(main, "public void Destroy(string why)"));
        Assert.Contains("_gate.Late(gen)", Member(main, "AttachAsync(string why, int gen)"));
        Assert.Contains("DeskShowGate.Observe(RemakeAsync(", Member(main, "void FirstShow()"));

        var remake = Src("DesktopSurface.Remake.cs");
        Assert.DoesNotContain("_ = UnderTheIconsAsync", remake);
        Assert.Contains("DeskShowGate.Observe(UnderTheIconsAsync(", remake);
        var under = Member(remake, "async Task UnderTheIconsAsync(");
        Assert.Equal(2, Regex.Matches(under, @"DroppedLate\(gen").Count);   // before the fit and after it
        Assert.True(under.IndexOf("DroppedLate(gen, what + ", StringComparison.Ordinal) < under.IndexOf("Show(", StringComparison.Ordinal));
        Assert.Contains("_gate.Closed();", Member(remake, "void NoWindow("));
        Assert.Contains("NoWindow(", Member(remake, "void Gone("));
        Assert.Contains("NoWindow(", Member(remake, "void MakeAnew("));
        Assert.Contains("_gate.Closed();", Member(remake, "void GiveUp("));
        Assert.Contains("catch (Exception e)", Member(remake, "async Task<RemakeTry?> AttemptAsync("));
    }

    /// The sidecar's fit answers child:false whenever the size stayed the same, and a scale-only change keeps the size: with
    /// that answer the layer was never made anew and its widgets kept the old size.
    [Fact]
    public void FitAsync_asks_Windows_itself_whether_the_layer_is_inside_the_desktop()
    {
        var fit = Member(Src("DesktopSurface.Remake.cs"), "async Task FitAsync(");
        Assert.Contains("bool inside = IsChild();", fit);
        Assert.Contains("DesktopLayer.Anew(inside, ", fit);
        Assert.DoesNotContain("TryGetProperty(\"child\"", fit);
        Assert.True(fit.IndexOf("Task.Delay(150)", StringComparison.Ordinal) < fit.IndexOf("IsChild()", StringComparison.Ordinal), "asked before the wait, in which the window can change");
        Assert.Contains("Win32.GWL_STYLE", Src("DesktopSurface.cs").Split('\n').Single(l => l.Contains("bool IsChild() =>")));
    }
}
