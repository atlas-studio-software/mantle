using Mantle.Core.Platform;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.LauncherIndex;
using Xunit;

namespace Mantle.Core.Tests.Run;

/// <summary>Window layouts in the launcher (lib/launcher-layouts.js).</summary>
public sealed class LauncherLayoutsTests
{
    const string Off = "window layouts are not running (the feature is off, resting, or did not start)";
    static readonly LayoutRow Desk = new("Zebra Desk", 4, ["Alpha", "Bravo", "Charlie", "Delta"]);
    static LayoutRunner Fine => (_, dry, _) => new(new LaunchResult(true, DryRun: dry));

    // LAU-156
    [Fact]
    public void ALayoutIsARowReadFreshOnEverySearch() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time);
        await rig.Svc.IndexAsync();
        Assert.Null(rig.Row("Layout: Zebra Desk"));
        rig.Svc.Layouts.Set([Desk, new("Solo", 1, ["Alpha"]), new("Bare", 0, [])], Fine);
        var row = rig.Row("Layout: Zebra Desk")!;
        Assert.Equal(("setting", "Window layout: 4 windows (Alpha, Bravo, Charlie…)", "mantle:layout:Zebra Desk"), (row.Kind, row.Subtitle, row.Path));
        Assert.Equal(Js.StableId("layout", "Zebra Desk"), row.Id);
        Assert.Matches("^layout:[0-9a-f]{12}$", row.Id);
        Assert.Equal(Js.StableId("layout", "zebra desk"), row.Id);   // the name in small letters is what is hashed
        Assert.Equal(["Window layout: 1 window (Alpha)", "Window layout: 0 windows"], rig.Svc.Layouts.Rows().Skip(1).Select(r => r.Subtitle));
        Assert.DoesNotContain(rig.Svc.Current.Items, i => i.Path.StartsWith("mantle:layout:", StringComparison.Ordinal));
        Assert.Equal(1, rig.Builds);
        rig.Svc.Layouts.Set([]);
        Assert.Null(rig.Row("Layout: Zebra Desk"));
    });

    // LAU-157
    [Fact]
    public void LayoutsOutliveARebuildAndABrokenBridgeCostsOnlyItsRows() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time);
        rig.Svc.Layouts.Set([Desk], Fine);                          // before there is an index
        await rig.Svc.IndexAsync();
        await rig.Svc.IndexAsync(refresh: true);
        Assert.NotNull(rig.Row("Layout: Zebra Desk"));
        rig.Svc.Layouts.Set([Desk with { Name = "Zebra Sofa" }]);   // a new list keeps the runner
        Assert.True((await rig.Svc.LaunchAsync(rig.Row("Layout: Zebra Sofa")!.Id)).Ok);

        rig.Svc.LayoutRows = () => throw new InvalidOperationException("the bridge broke");
        Assert.NotNull(rig.Row("Audacity"));
        Assert.All(rig.Svc.Current.Sources, s => Assert.NotEqual("error", s.Status));
        Assert.Contains(rig.Log.Lines, l => l.StartsWith("launcher: the window layouts could not be listed", StringComparison.Ordinal));
    });

    // LAU-158
    [Fact]
    public void ChoosingALayoutRunsItOrSaysWhyNot() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time);
        await rig.Svc.IndexAsync();
        var ran = new List<(string, bool, string)>();
        rig.Svc.Layouts.Set([Desk], (name, dry, via) => { ran.Add((name, dry, via)); return new(new LaunchResult(true, DryRun: dry)); });
        string id = rig.Row("Layout: Zebra Desk")!.Id;
        var r = await rig.Svc.LaunchAsync(id);
        Assert.True(r.Ok && r.DryRun, r.Reason);
        var layouts = rig.Svc.Layouts;
        await layouts.RunAsync("mantle:layout:Zebra Desk", dryRun: false);
        Assert.Equal([("Zebra Desk", true, "the launcher"), ("Zebra Desk", false, "the launcher")], ran);
        Assert.DoesNotContain("Zebra", rig.Log.All);

        layouts.Set([Desk], (_, _, _) => throw new SaidException("no screen"));
        Assert.Equal(new LaunchResult(false, "the layout could not run: no screen"), await rig.Svc.LaunchAsync(id));
        layouts.Set([Desk], (_, _, _) => new((LaunchResult?)null));
        Assert.Equal(new LaunchResult(false, "the layout did not say whether it ran"), await rig.Svc.LaunchAsync(id));

        layouts.Clear();
        Assert.Equal(new LaunchResult(false, Off), await layouts.RunAsync("mantle:layout:Zebra Desk", dryRun: true));
        layouts.Clear("window layouts are turned off");
        Assert.Equal(new LaunchResult(false, "window layouts are turned off"), await layouts.RunAsync("mantle:layout:Zebra Desk", dryRun: true));
    });
}
