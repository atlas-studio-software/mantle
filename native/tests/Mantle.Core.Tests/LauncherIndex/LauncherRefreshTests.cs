using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Mantle.Core.Tests.Features;
using Xunit;

namespace Mantle.Core.Tests.LauncherIndex;

/// <summary>The launcher's Store list, its caches and its rebuilds (lib/launcher-index.js, lib/apps.js).</summary>
public sealed class LauncherRefreshTests
{
    // LAU-125
    [Fact]
    public void StoreAppsComeFromWindowsOwnList()
    {
        Assert.Equal(["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", StoreApps.Script], WindowsReaders.StoreArgs);
        Assert.Equal(TimeSpan.FromSeconds(20), WindowsReaders.StoreTimeout);
        Assert.Contains("Get-StartApps", StoreApps.Script);
        Assert.Contains("-like '*!*'", StoreApps.Script);
        Assert.Contains("OutputEncoding=[Text.Encoding]::UTF8", StoreApps.Script);

        var list = StoreApps.Parse("Zebra Notes\tExample.ZebraNotes_8wekyb3d8bbwe!App\r\nA program\tC:\\Tools\\x.exe\r\nNo id\t\r\nno tab\r\n" +
            "Zébra Café\tExample.ZebraCafe_8wekyb3d8bbwe!App\r\nAgain\texample.zebranotes_8wekyb3d8bbwe!app\r\n");
        Assert.Equal([LauncherRig.Notes, new StoreApp("Zébra Café", "Example.ZebraCafe_8wekyb3d8bbwe!App")], list);
        var rows = StoreApps.Items(list, new HashSet<string> { "zébra café" });   // a shortcut of that name wins
        var row = Assert.Single(rows);
        Assert.Equal(("app", "Zebra Notes", "Microsoft Store app", LauncherRig.AppsFolder + LauncherRig.Notes.Aumid, LauncherRig.Notes.Aumid),
            (row.Kind, row.Name, row.Subtitle, row.Path, row.Aumid));
    }

    // LAU-130
    [Fact]
    public void TheStoreListIsReadOnceInTenMinutesAndOnlyTheFirstBuildWaits() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time, LauncherRig.Notes);
        await rig.Svc.IndexAsync();
        Assert.NotNull(rig.Row("Zebra Notes"));                    // the first build waited for it
        time.Advance(TimeSpan.FromMinutes(9));
        await rig.Svc.IndexAsync(refresh: true);
        Assert.Equal(1, rig.StoreReads);

        // stale: read again behind a build that does not wait for it
        var gate = new TaskCompletionSource<StoreRead>();
        rig.StoreAnswer = gate.Task;
        time.Advance(TimeSpan.FromMinutes(1));                     // the timer's rebuild finds it ten minutes old
        var build = rig.Svc.IndexAsync(refresh: true);
        Assert.True(build.IsCompleted);
        Assert.NotNull(rig.Row("Zebra Notes"));                    // the old list meanwhile
        await LauncherRig.Until(() => rig.StoreReads == 2, "the second read");
        gate.SetResult(new StoreRead(true, [LauncherRig.Notes, LauncherRig.Maps], ""));
        await LauncherRig.Until(() => { _ = rig.Svc.IndexAsync(refresh: true); return rig.Row("Zebra Maps") != null; }, "the new list");
        Assert.Equal(2, rig.StoreReads);
    });

    // LAU-130
    [Fact]
    public void TheFirstBuildWaitsFourSecondsAtMost() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time) { StoreAnswer = new TaskCompletionSource<StoreRead>().Task };
        var first = rig.Svc.IndexAsync();
        time.AdvanceMs(3999);
        Assert.False(first.IsCompleted);
        time.AdvanceMs(1);
        await first;
        Assert.Contains("Store apps are still loading", rig.AppsReason);
        Assert.NotNull(rig.Row("Audacity"));
        var second = rig.Svc.IndexAsync(refresh: true);            // it waits as long: there is still no list at all
        time.AdvanceMs(4000);
        await second;
        // the read starts on a pool thread, and this clock does not wait for one
        await LauncherRig.Until(() => Volatile.Read(ref rig.StoreReads) > 0, "the Store read to start");
        Assert.Equal(1, rig.StoreReads);
    });

    // LAU-132
    [Fact]
    public void AStoreListThatLandsLateJoinsTheBuildItMissed() => HostLoop.Run(async (loop, time) =>
    {
        var gate = new TaskCompletionSource<StoreRead>();
        using var rig = new LauncherRig(time) { StoreAnswer = gate.Task };
        rig.Icons(_ => new((LauncherRig.Png, null)));
        var first = rig.Svc.IndexAsync();
        time.AdvanceMs(4000);
        var missed = await first;
        time.AdvanceMs(3000);
        IndexSnapshot? told = null;
        rig.Svc.Changed += s => told = s;
        gate.SetResult(new StoreRead(true, [LauncherRig.Notes], ""));
        await LauncherRig.Until(() => told != null, "the late list");
        await rig.Svc.IconsSettled;

        var now = rig.Svc.Current;
        Assert.Equal(1, rig.Builds);
        Assert.Equal(missed.BuiltAt, now.BuiltAt);
        Assert.Equal(missed.Items.Count + 1, now.Items.Count);
        var late = Assert.Single(now.Items, i => missed.Items.All(m => m.Id != i.Id));
        Assert.Equal(Js.StableId("app", "aumid:" + LauncherRig.Notes.Aumid), late.Id);
        Assert.Equal(missed.Sources.First(s => s.Name == "apps").Count + 1, now.Sources.First(s => s.Name == "apps").Count);
        Assert.DoesNotContain("Store apps", rig.AppsReason);
        Assert.Contains(LauncherRig.AppsFolder + LauncherRig.Notes.Aumid, rig.Asked);
        Assert.Equal(LauncherRig.Png, rig.Row("Zebra Notes")!.Icon);
        await rig.Svc.IndexAsync(refresh: true);
        Assert.Contains(rig.Svc.Current.Items, i => i.Id == late.Id);   // a rebuild gives it the same id
    });

    // LAU-133
    [Fact]
    public void TheFooterSaysWhyStoreAppsAreMissing() => HostLoop.Run(async (loop, time) =>
    {
        Assert.Equal("Store apps are still loading", StoreApps.Part(false, true, "", pending: true));
        Assert.Equal("Store apps are missing: Windows did not list them", StoreApps.Part(false, true, "", pending: false));
        Assert.Equal("Store apps are missing: the list broke", StoreApps.Part(false, false, "the list broke", pending: false));
        Assert.Equal("", StoreApps.Part(true, false, "the list broke", pending: false));

        // a read that fails after the build stops saying "still loading" and says why
        var gate = new TaskCompletionSource<StoreRead>();
        using var rig = new LauncherRig(time) { StoreAnswer = gate.Task };
        var first = rig.Svc.IndexAsync();
        time.AdvanceMs(4000);
        await first;
        Assert.Contains("Store apps are still loading", rig.AppsReason);
        gate.SetResult(new StoreRead(false, [], "Windows did not list its Store apps in time"));
        await LauncherRig.Until(() => rig.AppsReason.Contains("missing", StringComparison.Ordinal), "the reason");
        Assert.Contains("Store apps are missing: Windows did not list its Store apps in time", rig.AppsReason);
        Assert.DoesNotContain("still loading", rig.AppsReason);

        // and it goes once the list is in
        rig.StoreAnswer = null;
        rig.Store = new StoreRead(true, [LauncherRig.Notes], "");
        await rig.Svc.IndexAsync(refresh: true);
        Assert.DoesNotContain("Store apps", rig.AppsReason);
    });

    // LAU-182
    [Fact]
    public void ALateStoreAppIsSearchableTheMomentItLands() => HostLoop.Run(async (loop, time) =>
    {
        var gate = new TaskCompletionSource<StoreRead>();
        using var rig = new LauncherRig(time) { StoreAnswer = gate.Task };
        var first = rig.Svc.IndexAsync();
        time.AdvanceMs(4000);
        await first;
        Assert.Null(rig.Row("Zebra Notes"));
        gate.SetResult(new StoreRead(true, [LauncherRig.Notes], ""));
        await LauncherRig.Until(() => rig.Row("Zebra Notes") != null, "the late app in a search");
        Assert.Equal(1, rig.Builds);
        var r = rig.Svc.Launch(rig.Row("Zebra Notes")!.Id);
        Assert.True(r.Ok && r.DryRun, r.Reason);
    });

    // LAU-149
    [Fact]
    public void EveryPageASectionClaimsOpensMantlesPage()
    {
        var rows = SettingsTable.Build().Items;
        Assert.True(SettingsTable.Claims.Length > 50);
        Assert.Equal(SettingsTable.Claims.Length, SettingsTable.Claims.Select(c => c.Uri.ToLowerInvariant()).Distinct().Count());   // one section keeps a page
        foreach (var c in SettingsTable.Claims)
        {
            Assert.Equal(new SettingsTable.Cover(c.Section, c.Page, c.Row), SettingsTable.CoverOf(c.Uri.ToUpperInvariant()));
            var row = Assert.Single(rows, i => string.Equals(i.Path, c.Uri, StringComparison.OrdinalIgnoreCase));
            Assert.Equal("Mantle Settings", row.Subtitle);
        }
        // a page nothing claims stays Windows' own
        Assert.Null(SettingsTable.CoverOf("ms-settings:mobile-devices"));
        Assert.Equal("Windows Settings", rows.Single(i => i.Path == "ms-settings:mobile-devices").Subtitle);
    }

    // LAU-165
    [Fact]
    public void KnownStateOutlivesARebuildSoASettingsRowOpensAtOnce() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time, LauncherRig.Notes);
        rig.Icons(_ => new((LauncherRig.Png, null)));
        await rig.Svc.IndexAsync(); await rig.Svc.IconsSettled;
        int asked = rig.Asked.Count;
        Assert.True(asked > 0);
        for (int i = 0; i < 3; i++)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            await rig.Svc.IndexAsync(refresh: true); await rig.Svc.IconsSettled;
        }
        Assert.Equal((4, 1, 1, asked), (rig.Builds, rig.SleepReads, rig.StoreReads, rig.Asked.Count));
        string id = rig.Svc.Current.Items.First(i => i.Path == "ms-settings:display").Id;
        Assert.True(rig.Svc.Launch(id).Ok);
        await rig.Svc.IndexAsync(refresh: true);
        var sw = Stopwatch.StartNew();
        var r = rig.Svc.Launch(id);
        Assert.True(r.Ok && r.DryRun, r.Reason);
        Assert.True(sw.ElapsedMilliseconds < 60, "a Settings row took " + sw.ElapsedMilliseconds + " ms to open");
    });

    // LAU-166
    [Fact]
    public void OneBuildTenMinutesSharedAndRebuiltByTheTimer() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time, LauncherRig.Notes);
        var a = rig.Svc.IndexAsync();
        var b = rig.Svc.IndexAsync();                               // two callers, one build (the first may be done already)
        var snap = await a;
        Assert.Same(snap, await b);
        Assert.Equal(1, rig.Builds);
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Same(snap, await rig.Svc.IndexAsync());
        for (int i = 0; i < 20; i++) rig.Svc.Search("aud");        // a keystroke never builds
        Assert.Equal(1, rig.Builds);
        await rig.Svc.IndexAsync(refresh: true);
        Assert.Equal(2, rig.Builds);
        time.Advance(TimeSpan.FromSeconds(294));
        Assert.Equal(2, rig.Builds);
        time.Advance(TimeSpan.FromSeconds(6));                     // ten minutes after the first build, nobody asking
        Assert.Equal(3, rig.Builds);
        time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(4, rig.Builds);
        Assert.Equal(time.GetUtcNow(), rig.Svc.Current.BuiltAt);
    });

    // LAU-167
    [Fact]
    public void AnOpenThatRefreshesFindsTheNewAppAndAsksWindowsNothing() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time, LauncherRig.Notes);
        await rig.Svc.IndexAsync();
        Assert.Null(rig.Row("Zebra Paint"));
        rig.Install("Zebra Paint");
        time.Advance(TimeSpan.FromMinutes(2));
        await rig.Svc.IndexAsync(refresh: true);
        Assert.NotNull(rig.Row("Zebra Paint"));
        Assert.Equal((1, 1), (rig.SleepReads, rig.StoreReads));   // no powercfg, no PowerShell
    });

    // LAU-168
    [Fact]
    public void ABrokenBuildOrSearchIsAReasonNotACrash() => HostLoop.Run(async (loop, time) =>
    {
        using var rig = new LauncherRig(time, LauncherRig.Notes);
        rig.Roots.Broken = "the folder list broke";
        await rig.Svc.IndexAsync();
        var bad = Assert.Single(rig.Svc.Current.Sources);
        Assert.Equal(("apps", 0, "error", "the app list could not be made: the folder list broke"), (bad.Name, bad.Count, bad.Status, bad.Reason));
        Assert.Empty(rig.Svc.Search("audacity"));
        Assert.Equal("the app list could not be made: the folder list broke", rig.Svc.Launch("app:none").Reason);

        rig.Roots.Broken = null;
        await rig.Svc.IndexAsync();                                // the next open builds again
        Assert.NotNull(rig.Row("Audacity"));

        var real = rig.Svc.Searcher;
        rig.Svc.Searcher = (_, _, _) => throw new Mantle.Core.Platform.SaidException("the ranking broke");
        Assert.Empty(rig.Svc.Search("audacity"));
        bad = Assert.Single(rig.Svc.Current.Sources);
        Assert.Equal(("error", "the search failed: the ranking broke"), (bad.Status, bad.Reason));
        Assert.DoesNotContain("audacity", rig.Log.All, StringComparison.OrdinalIgnoreCase);

        rig.Svc.Searcher = real;
        await rig.Svc.IndexAsync();
        Assert.NotNull(rig.Row("Audacity"));
    });
}
