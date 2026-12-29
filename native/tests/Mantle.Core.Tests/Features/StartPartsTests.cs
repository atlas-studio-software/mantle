using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Mantle.Core.Features;
using Mantle.Core.State;
using Xunit;

namespace Mantle.Core.Tests.Features;

/// <summary>lane n-startfix: one optional part of the host's start job that fails is said and the next one runs
/// (Core/Features/StartParts.cs), and the job's last log line, which tools/ci.ps1's smoke stage asks for.</summary>
public class StartPartsTests
{
    readonly ShellStateHub _hub = new(ShellState.Initial(ShellMode.Test, BarEdge.Bottom));
    readonly List<string> _log = new();
    StartParts Parts() => new(_hub, _log.Add);

    [Fact]
    public void A_part_that_throws_is_said_and_the_next_part_runs()
    {
        var parts = Parts();
        var ran = new List<string>();
        Assert.True(parts.Run("one", "one thing", () => ran.Add("one")));
        Assert.False(parts.Run("two", "keeping windows ready", () => throw new TypeInitializationException("Secret.Name", new InvalidOperationException("C:\\a\\private.txt"))));
        Assert.True(parts.Run("three", "third thing", () => ran.Add("three")));

        Assert.Equal(new[] { "one", "three" }, ran);
        Assert.Equal(new[] { "two" }, parts.Failed);
        // the log: the part, the type and the code; never the exception's own text
        string line = Assert.Single(_log);
        Assert.StartsWith("mantle: a start part failed: two: ", line);
        Assert.Contains("InvalidOperationException", line);
        Assert.DoesNotContain("private", line);
        // the tray and "More" list it by its name, in plain words
        var problem = Assert.Single(ShellStateHub.Problems(_hub.Current), p => p.Piece == "keeping windows ready");
        Assert.StartsWith("did not start (", problem.Reason);
        Assert.EndsWith("Restart Mantle to try again.", problem.Reason);
        Assert.DoesNotContain("private", problem.Reason);
        Assert.DoesNotContain("0x", problem.Reason);
        Assert.DoesNotContain("Exception", problem.Reason);
    }

    [Fact]
    public void The_last_line_says_that_the_job_finished_and_names_the_parts_that_failed()
    {
        var parts = Parts();
        parts.Run("one", "one", () => { });
        Assert.Equal("mantle: the start job finished", parts.Finished);
        parts.Run("two", "two", () => throw new InvalidOperationException());
        parts.Run("three", "three", () => throw new InvalidOperationException());
        parts.Run("two", "two", () => throw new InvalidOperationException());
        Assert.Equal("mantle: the start job finished; parts that failed: two, three", parts.Finished);
    }

    [Fact]
    public void A_log_or_a_state_listener_that_throws_does_not_stop_the_start()
    {
        _hub.OnChange(_ => throw new InvalidOperationException());
        var parts = new StartParts(_hub, _ => throw new IOException());
        Assert.False(parts.Run("one", "one", () => throw new InvalidOperationException()));
        bool next = false;
        Assert.True(parts.Run("two", "two", () => next = true));
        Assert.True(next);
    }

    // ---- the two ends of it, from the sources (Mantle.App is not referenced here)

    static string NativeDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));
    static string Read(params string[] rel) => File.ReadAllText(Path.Combine(rel.Prepend(NativeDir()).ToArray())).Replace("\r\n", "\n");

    [Fact]
    public void The_app_starts_the_platform_and_then_writes_the_line_outside_every_part()
    {
        string app = Read("src", "Mantle.App", "App.xaml.cs");
        // eight spaces: the method's own level, so no part's failure can skip them
        int start = app.IndexOf("\n        _platform.Start();\n", StringComparison.Ordinal);
        int done = app.IndexOf("\n        log(parts.Finished);", StringComparison.Ordinal);
        Assert.True(start > 0 && done > start, "HostStart ends with _platform.Start() and then the finished line");
        // the hand-over of the surfaces to the window thread stands there too: eight spaces again, whatever the block inside grows to
        Assert.Contains("\n        if (!surfaces.PostUi(() => {\n            try { surfaces.Start(wires, \"start\", Made); }\n", app);
    }

    [Fact]
    public void The_smoke_stage_asks_for_the_lines_the_app_writes()
    {
        string ci = Read("tools", "ci.ps1"), app = Read("src", "Mantle.App", "App.xaml.cs");
        Assert.Contains("'" + StartParts.Done + "'", ci);
        Assert.Contains("parts that failed", ci);
        Assert.Contains("a host-thread job failed", ci);
        Assert.Contains("\"a host-thread job failed: \"", app);
        Assert.Contains(" sidecar ok: ", ci);
        Assert.Contains("$\"sidecar {s.State.ToString().ToLowerInvariant()}: {s.Reason}\"", app);
        Assert.Contains("(not there: the platform will say so)", ci);
        Assert.Contains("(not there: the platform will say so)", Read("src", "Mantle.Core", "Platform", "SidecarLocator.cs"));
        // both runs of the stage, the visible one and the quiet one
        Assert.Contains("Start-Faults $nativeLog ", ci);
        Assert.Contains("Start-Faults $quietLog ", ci);
    }
}
