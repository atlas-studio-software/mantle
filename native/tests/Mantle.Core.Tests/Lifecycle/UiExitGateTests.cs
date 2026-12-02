using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Mantle.Core.Lifecycle;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// UiExitGate (lane quit-exit (c), t_449fe5): once the app leaves its loop, no host or watcher work reaches the UI thread.
/// CI run 46596771043: look.json changed 22 ms after "exit: asked the app loop to end", the bar's data handler was queued
/// onto the closed bar, and the process died 0xC000027B. The UI-level reproduction is QuitExitTests' look.json storm.
public class UiExitGateTests
{
    static (UiExitGate Gate, List<string> Lines) Make()
    {
        var lines = new List<string>();
        var g = new UiExitGate();
        g.Log = s => { lock (lines) lines.Add(s); };
        return (g, lines);
    }

    [Fact]
    public void An_open_gate_passes_everything_and_says_nothing()
    {
        var (g, lines) = Make();
        Assert.False(g.Closed);
        Assert.True(g.Pass("a data change (LocalLook)"));
        Assert.True(g.Pass("a theme change"));
        Assert.Empty(lines);
    }

    [Fact]
    public void Closed_once_it_passes_nothing_says_the_close_once_and_each_dropped_kind_once()
    {
        var (g, lines) = Make();
        Assert.True(g.Close("Mantle was asked to quit (--quit)"));
        Assert.False(g.Close("again"));
        Assert.True(g.Closed);
        for (int i = 0; i < 5; i++) Assert.False(g.Pass("a data change (SharedLook)"));
        Assert.False(g.Pass("a theme change"));
        Assert.Single(lines, l => l.StartsWith("exit: the UI gate is closed (Mantle was asked to quit (--quit))", StringComparison.Ordinal));
        Assert.Single(lines, l => l == "exit: dropped a data change (SharedLook) (the app is leaving)");
        Assert.Single(lines, l => l == "exit: dropped a theme change (the app is leaving)");
        Assert.Equal(3, lines.Count);
    }

    [Fact]
    public void Work_queued_before_the_close_that_runs_after_it_is_dropped()
    {
        var (g, _) = Make();
        int ran = 0;
        Action before = g.Wrap("a data change (SharedLook)", () => ran++);   // queued while the gate was open
        before();
        Assert.Equal(1, ran);
        Action queued = g.Wrap("a data change (SharedLook)", () => ran++);
        g.Close("--quit");
        queued();                                                            // the UI thread runs it after the close
        Assert.Equal(1, ran);
    }

    [Fact]
    public void Watchers_asking_from_many_threads_while_it_closes_never_throw_and_see_it_closed_after()
    {
        var (g, lines) = Make();
        var t = Enumerable.Range(0, 8).Select(i => Task.Run(() => { for (int k = 0; k < 2000; k++) g.Pass("kind " + (k % 3)); })).ToArray();
        g.Close("--quit");
        Task.WaitAll(t);
        Assert.False(g.Pass("kind 0"));
        Assert.True(lines.Count <= 4);   // the close + at most one line per kind
    }

    // ------------------------------------------------------------------ the app's side, pinned from the sources
    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
    static string Read(params string[] parts) => File.ReadAllText(Path.Combine(parts));

    [Fact]
    public void The_app_closes_the_gate_and_stops_the_data_watcher_before_it_queues_the_exit_and_its_ui_roads_ask_the_gate()
    {
        string app = Read(NativeDir(), "src", "Mantle.App", "App.xaml.cs");
        int leave = app.IndexOf("void LeaveLoop(", StringComparison.Ordinal);
        Assert.True(leave > 0, "App.LeaveLoop is gone");
        string body = app[leave..app.IndexOf("void ExitOnUi(", leave, StringComparison.Ordinal)];
        int close = body.IndexOf("UiExitGate.App.Close(", StringComparison.Ordinal);
        int stop = body.IndexOf("Host.Data.Dispose()", StringComparison.Ordinal);
        int exit = body.IndexOf("TryEnqueue(() => ExitOnUi(", StringComparison.Ordinal);
        Assert.True(close > 0 && stop > close && exit > stop, "LeaveLoop must close the gate, then stop the data watcher, then queue the exit");
        int data = app.IndexOf("Host.Data.Changed +=", StringComparison.Ordinal);
        Assert.True(data > 0 && app.IndexOf("UiExitGate.App.Pass(what)", data, StringComparison.Ordinal) is var p && p > data && p < data + 900,
            "the data change handler must ask the gate before and when its UI work runs");
        Assert.Contains("UiExitGate.App.Pass(\"a theme change\")", app);
        Assert.Contains("Func<Action, bool> postUi = PostBarLink;", app);
        Assert.DoesNotContain("return _queue?.TryEnqueue(() => a()) ?? false;", app);
        Assert.Contains("UiExitGate.App.Pass(\"a surface host job\")", Read(NativeDir(), "src", "Mantle.App", "Shell", "Host", "SurfaceHost.cs"));
        string glass = Read(NativeDir(), "src", "Mantle.App", "Shell", "Glass", "DesktopGlass.cs");
        Assert.Contains("UiExitGate.App.Pass(\"a glass look change\")", glass);
        Assert.Contains("UiExitGate.App.Pass(\"a glass still change\")", glass);
    }

    /// Lane quit-exit (c2), t_4fd8e8: CI run 46602007376 (uitest-surfaces) logged "bar tasks: fit: all 1 on the strip" 5 ms
    /// AFTER "exit: asked the app loop to end", then the process died: the closing bar's size changes re-judged the strip.
    /// A source pin (the crash is 1 in 10, not reproducible on demand): every bar road the layout/size changes or the strip's
    /// lists reach must stop once the gate is closed.
    [Fact]
    public void The_bar_strip_and_islands_do_no_layout_work_and_take_no_new_list_once_the_gate_is_closed()
    {
        string bar = Path.Combine(NativeDir(), "src", "Mantle.App", "Surfaces", "Bar");
        static string Body(string src, string head, int len = 400)
        {
            int at = src.IndexOf(head, StringComparison.Ordinal);
            Assert.True(at >= 0, head + " is gone");
            return src.Substring(at, Math.Min(len, src.Length - at));
        }
        string ovf = Read(bar, "Tasks", "BarWindow.Overflow.cs");
        Assert.Contains("UiExitGate.App.Closed) return;", Body(ovf, "void Judge()"));
        Assert.Contains("Dock.LayoutUpdated += (_, _) => { if (_ovfDirty && !Mantle.Core.Lifecycle.UiExitGate.App.Closed) ApplyOverflow(); };", ovf);
        Assert.Contains("UiExitGate.App.Closed) return;", Body(Read(bar, "Frame", "BarWindow.Islands.cs"), "void LayoutIslands(string why)"));
        string tasks = Read(bar, "Tasks", "BarWindow.Tasks.cs");
        Assert.Contains("UiExitGate.App.Closed) return;", Body(tasks, "void SyncCells()", 200));
        Assert.Contains("!Mantle.Core.Lifecycle.UiExitGate.App.Closed) WriteCells();", tasks);
        string host = Read(bar, "Tasks", "BarTasksHost.cs");
        foreach (var what in new[] { "the strip's new list", "the strip's new marks", "the strip's windows problem" })
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(host, System.Text.RegularExpressions.Regex.Escape($"UiExitGate.App.Pass(\"{what}\")")).Count);
    }

    /// Lane quit-capture (EM t_21d774): ONE gated road onto the UI thread. In the app, the surface host and the bar every post
    /// goes through UiPost.PostUi (the gate asked before queuing and when it runs); the only raw TryEnqueue left is
    /// App.LeaveLoop's own exit, which must run after the gate is closed. Fails on 174114f1 (40 raw posts there).
    [Fact]
    public void No_raw_TryEnqueue_is_left_in_the_app_the_surface_host_or_the_bar()
    {
        string src = Path.Combine(NativeDir(), "src", "Mantle.App");
        var files = new List<string> {
            Path.Combine(src, "App.xaml.cs"),
            Path.Combine(src, "BarWindow.xaml.cs"),
            Path.Combine(src, "Shell", "Host", "SurfaceHost.cs"),
        };
        files.AddRange(Directory.GetFiles(Path.Combine(src, "Surfaces", "Bar"), "*.cs", SearchOption.AllDirectories));
        var raw = new List<string>();
        foreach (var f in files) {
            var lines = File.ReadAllLines(f);
            for (int i = 0; i < lines.Length; i++)
                if (lines[i].Contains(".TryEnqueue(", StringComparison.Ordinal) && !lines[i].Contains("_queue?.TryEnqueue(() => ExitOnUi(code))", StringComparison.Ordinal))
                    raw.Add($"{Path.GetRelativePath(src, f)}:{i + 1}");
        }
        Assert.True(raw.Count == 0, "raw TryEnqueue (use PostUi): " + string.Join(", ", raw));
        Assert.Single(File.ReadAllLines(Path.Combine(src, "App.xaml.cs")), l => l.Contains(".TryEnqueue(", StringComparison.Ordinal));
        string post = Read(src, "Shell", "UiPost.cs");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(post, System.Text.RegularExpressions.Regex.Escape("UiExitGate.App.Pass(what)")).Count);
        int first = post.IndexOf("UiExitGate.App.Pass(what)", StringComparison.Ordinal);
        Assert.True(first > 0 && first < post.IndexOf("q.TryEnqueue(priority,", StringComparison.Ordinal), "UiPost must ask the gate before it queues");
    }
}
