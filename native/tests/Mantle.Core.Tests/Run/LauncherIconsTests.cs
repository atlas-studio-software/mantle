using Mantle.Core.Platform;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.LauncherIndex;
using Xunit;

namespace Mantle.Core.Tests.Run;

/// <summary>The pictures on the launcher's app rows (lib/launcher-index.js fillIcons, fillStoreIcons, iconKnown).</summary>
public sealed class LauncherIconsTests
{
    const string Png2 = "data:image/png;base64,iVBORw0KGg==";

    /// An icon source that answers only when told to.
    sealed class Gate
    {
        readonly ConcurrentDictionary<string, TaskCompletionSource<(string?, string?)>> _open = new(StringComparer.OrdinalIgnoreCase);
        public int Most;
        public int Waiting => _open.Count;
        public string[] Paths => _open.Keys.ToArray();
        public ValueTask<(string?, string?)> Ask(string p)
        {
            var t = _open[p] = new();
            Most = Math.Max(Most, _open.Count);
            return new(t.Task);
        }
        public void Answer(string p, string? icon, string? why = null) { if (_open.TryRemove(p, out var t)) t.SetResult((icon, why)); }
        /// Answers every ask, and the ones they make room for, until the fill is over.
        public async Task AnswerAll(LauncherService svc, string? icon)
        {
            await LauncherRig.Until(() => { foreach (var p in Paths) Answer(p, icon); return svc.IconsSettled.IsCompleted; }, "the icons");
        }
    }

    // LAU-159
    [Fact]
    public void EightAreAskedAtOnceAndLateOnesFillInWithoutARebuild() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time);
        var gate = new Gate();
        rig.Icons(gate.Ask);
        var snap = await rig.Svc.IndexAsync();                      // the rows are there before any picture is
        Assert.Equal(LauncherService.IconBatch, gate.Waiting);
        Assert.Null(rig.Row("Audacity")!.Icon);
        time.AdvanceMs(4000);
        Assert.Contains(" icons still loading, they appear next time you open this", rig.AppsReason);

        string first = gate.Paths[0];
        gate.Answer(first, LauncherRig.Png); loop.Drain();
        Assert.Equal(LauncherService.IconBatch, gate.Waiting);      // one done, the next one asked
        await gate.AnswerAll(rig.Svc, LauncherRig.Png);
        Assert.Equal(8, gate.Most);
        Assert.Equal(rig.Askable().Count, rig.Asked.Count);
        Assert.Equal(LauncherRig.Png, rig.Row("Audacity")!.Icon);
        Assert.Equal((1, snap.BuiltAt), (rig.Builds, rig.Svc.Current.BuiltAt));
        Assert.DoesNotContain("icons", rig.AppsReason);
    });

    // LAU-160
    [Fact]
    public void AMissWaitsTenMinutesAndAPictureIsRecheckedByARebuild() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time);
        string none = Path.Combine(rig.Fx.Pd, "Audacity.lnk"), firefox = Path.Combine(rig.Fx.Pd, "Firefox.lnk");
        rig.Icons(p => new((p == none ? null : LauncherRig.Png, p == none ? "Windows has no icon for it" : null)));
        await rig.Svc.IndexAsync(); await rig.Svc.IconsSettled;
        int all = rig.Asked.Count;

        // a changed shortcut is asked again at the next rebuild, not by an open
        time.Advance(TimeSpan.FromMinutes(1));
        File.SetLastWriteTimeUtc(firefox, File.GetLastWriteTimeUtc(firefox).AddMinutes(-5));
        rig.Asked.Clear();
        await rig.Svc.IndexAsync(); await rig.Svc.IconsSettled;
        Assert.Empty(rig.Asked);
        await rig.Svc.IndexAsync(refresh: true); await rig.Svc.IconsSettled;
        Assert.Equal([firefox], rig.Asked);

        // nine minutes in, the miss is still left alone
        time.Advance(TimeSpan.FromMinutes(8));
        rig.Asked.Clear();
        await rig.Svc.IndexAsync(refresh: true); await rig.Svc.IconsSettled;
        Assert.Empty(rig.Asked);

        // ten minutes: the timer's rebuild asks the miss, and the pictures again two at a time behind the old ones
        var gate = new Gate();
        rig.Icons(gate.Ask);
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Contains(none, gate.Paths);
        Assert.Equal(1 + LauncherService.IconRefreshBatch, gate.Waiting);
        Assert.Equal(LauncherRig.Png, rig.Row("Blender 4.2")!.Icon);
        await gate.AnswerAll(rig.Svc, Png2);
        Assert.Equal(1 + LauncherService.IconRefreshBatch, gate.Most);
        Assert.Equal(all - 1, rig.Asked.Count);                     // all but the shortcut asked nine minutes ago
        Assert.Equal(Png2, rig.Row("Blender 4.2")!.Icon);
        Assert.Equal(Png2, rig.Row("Audacity")!.Icon);
        Assert.Equal(LauncherRig.Png, rig.Row("Firefox")!.Icon);
    });

    // LAU-161
    [Fact]
    public void AFailedAskKeepsThePictureAndTheFooterSaysWhatIsMissing() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time);
        rig.Icons(_ => new((LauncherRig.Png, null)));
        await rig.Svc.IndexAsync(); await rig.Svc.IconsSettled;
        int n = 0;
        rig.Icons(_ => throw new SaidException(n++ == 0 ? "the first reason" : "a later reason"));
        rig.Install("Zebra Paint");
        time.Advance(TimeSpan.FromMinutes(10));
        await rig.Svc.IconsSettled;
        Assert.True(n > 1);
        Assert.Equal(LauncherRig.Png, rig.Row("Audacity")!.Icon);   // it keeps the picture it had
        Assert.Null(rig.Row("Zebra Paint")!.Icon);                 // with none, a letter tile
        Assert.Contains("icons unavailable: the first reason", rig.AppsReason);
        Assert.DoesNotContain("a later reason", rig.AppsReason);

        using var slow = new LauncherRig(time);
        var gate = new Gate();
        slow.Icons(gate.Ask);
        await slow.Svc.IndexAsync();
        Assert.DoesNotContain("icons", slow.AppsReason);
        time.AdvanceMs(4000);
        Assert.Contains(slow.Askable().Count + " icons still loading, they appear next time you open this", slow.AppsReason);
        await gate.AnswerAll(slow.Svc, LauncherRig.Png);
        Assert.DoesNotContain("icons", slow.AppsReason);
    });

    // LAU-162
    [Fact]
    public void OneStoreProbeDecidesForTheRest() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time, LauncherRig.Notes, LauncherRig.Maps, LauncherRig.Mail);
        string? store = null;
        rig.Icons(p => new((p.StartsWith(LauncherRig.AppsFolder, StringComparison.Ordinal) ? store : LauncherRig.Png, null)));
        string[] StoreAsks() => rig.Asked.Where(p => p.StartsWith(LauncherRig.AppsFolder, StringComparison.Ordinal)).ToArray();
        await rig.Svc.IndexAsync(); await rig.Svc.IconsSettled;
        Assert.Single(StoreAsks());                                 // one probe, empty: the others are not asked
        Assert.Null(rig.Row("Zebra Maps")!.Icon);
        time.Advance(TimeSpan.FromMinutes(5));
        await rig.Svc.IndexAsync(refresh: true); await rig.Svc.IconsSettled;
        Assert.Single(StoreAsks());

        store = Png2;
        time.Advance(TimeSpan.FromMinutes(5));                     // ten minutes: probed again, and now the rest follow
        await rig.Svc.IconsSettled;
        Assert.Equal(1 + 3, StoreAsks().Length);
        Assert.Equal(new[] { LauncherRig.Notes, LauncherRig.Maps, LauncherRig.Mail }.Select(a => LauncherRig.AppsFolder + a.Aumid).Order(StringComparer.Ordinal),
            StoreAsks().Distinct().Order(StringComparer.Ordinal));
        foreach (var name in new[] { "Zebra Notes", "Zebra Maps", "Zebra Mail" }) Assert.Equal(Png2, rig.Row(name)!.Icon);
    });

    // LAU-163
    [Fact]
    public void ARebuildAsksOnlyTheNewApp() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time, LauncherRig.Notes);
        rig.Icons(_ => new((LauncherRig.Png, null)));
        await rig.Svc.IndexAsync(); await rig.Svc.IconsSettled;
        Assert.True(rig.Asked.Count > 50);
        rig.Asked.Clear();
        string added = rig.Install("Zebra Paint");
        File.Delete(Path.Combine(rig.Fx.Pd, "Firefox.lnk"));
        time.Advance(TimeSpan.FromMinutes(1));
        await rig.Svc.IndexAsync(refresh: true); await rig.Svc.IconsSettled;
        Assert.Equal([added], rig.Asked);
        Assert.Null(rig.Row("Firefox"));
    });

    // LAU-164
    [Fact]
    public void MantlesRowsWearMantlesIconsAndAreNeverAsked() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time, new StoreApp("Media Player", "Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic"));
        rig.Icons(_ => new((LauncherRig.Png, null)));
        await rig.Svc.IndexAsync(); await rig.Svc.IconsSettled;
        var items = rig.Svc.Current.Items;
        var own = items.Where(i => i.Kind == "app" && i.MantleApp != null).ToList();
        Assert.Equal(["files", "player", "settings", "taskmgr"], own.Select(i => i.MantleApp!).Distinct().Order(StringComparer.Ordinal));
        Assert.All(own, i => Assert.Equal("mantle:" + i.MantleApp, i.IconKey));
        Assert.All(items.Where(i => i.Kind != "app"), i => Assert.True(i.Icon == null && (i.IconKey == null || i.IconKey.StartsWith("mantle:", StringComparison.Ordinal)), i.Name));
        Assert.All(items.Where(i => i.Kind is "command" or "power"), i => Assert.Null(i.IconKey));
        Assert.Equal(rig.Askable().Order(StringComparer.Ordinal), rig.Asked.Order(StringComparer.Ordinal));   // app rows that are not Mantle's, and no other
        Assert.DoesNotContain(rig.Asked, p => p.StartsWith("mantle:", StringComparison.Ordinal));
    });
}
