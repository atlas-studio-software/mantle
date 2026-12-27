using Mantle.Core.Platform;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Mantle.Core.Tests.Features;
using Mantle.Core.Tests.Search;

namespace Mantle.Core.Tests.LauncherIndex;

/// <summary>
/// The launcher's service on the golden fixture's Start Menu, with a hand-moved clock, a Store list and sleep states
/// that count their reads, and an icon source that counts its asks. Runs on <see cref="HostLoop"/>. Always a test run.
/// </summary>
internal sealed class LauncherRig : IDisposable
{
    public const string Png = "data:image/png;base64,iVBORw0KGgo=";
    public const string AppsFolder = @"shell:AppsFolder\";
    public static readonly StoreApp Notes = new("Zebra Notes", "Example.ZebraNotes_8wekyb3d8bbwe!App");
    public static readonly StoreApp Maps = new("Zebra Maps", "Example.ZebraMaps_8wekyb3d8bbwe!App");
    public static readonly StoreApp Mail = new("Zebra Mail", "Example.ZebraMail_8wekyb3d8bbwe!App");

    public readonly LauncherGoldenTests.Fixture Fx = new();
    public readonly ListLog Log = new();
    public readonly ManualTime Time;
    public readonly BreakableRoots Roots;
    public readonly LauncherService Svc;
    public readonly ConcurrentQueue<string> Asked = new();
    public StoreRead Store;
    /// Set: a Store read answers with this task instead.
    public Task<StoreRead>? StoreAnswer;
    public int SleepReads, StoreReads;

    public LauncherRig(ManualTime time, params StoreApp[] store)
    {
        Time = time;
        Store = new StoreRead(true, store, "");
        Roots = new BreakableRoots(Fx.Inputs.Roots);
        Svc = new LauncherService(new IndexInputs
        {
            Roots = Roots, ProfileFiles = Fx.Inputs.ProfileFiles, Clock = time,
            ReadSleep = ct => { SleepReads++; return Fx.Inputs.ReadSleep(ct); },
            ReadStore = _ => { Interlocked.Increment(ref StoreReads); return StoreAnswer ?? Task.FromResult(Store); },
        }, test: true, Log);
    }

    /// Every ask is counted, then answered.
    public void Icons(Func<string, ValueTask<(string? Icon, string? Reason)>> answer) =>
        Svc.IconSource = p => { Asked.Enqueue(p); return answer(p); };

    public string AppsReason => Svc.Current.Sources.First(s => s.Name == "apps").Reason;
    public int Builds => Log.Lines.Count(l => l.StartsWith("launcher: index ", StringComparison.Ordinal));
    public LauncherItem? Row(string name) => Svc.Search(name).Select(h => h.Item).FirstOrDefault(i => i.Name == name);

    /// The paths a build asks a picture for: every app row that is not Mantle's own.
    public List<string> Askable() => Svc.Current.Items.Where(i => i.Kind == "app" && i.MantleApp == null)
        .Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// A new shortcut in the Start Menu (a copy of one of the fixture's).
    public string Install(string name)
    {
        string to = Path.Combine(Fx.Pd, name + ".lnk");
        File.Copy(Path.Combine(Fx.Pd, "Audacity.lnk"), to);
        return to;
    }

    /// Waits for work on another thread (a Store read) to come back to the loop.
    public static async Task Until(Func<bool> done, string what)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            if (sw.Elapsed.TotalSeconds > 10) throw new Xunit.Sdk.XunitException("waited 10 s for: " + what);
            Thread.Sleep(1);
            await Task.Yield();
        }
    }

    public void Dispose() => Fx.Dispose();

    internal sealed class BreakableRoots(IReadOnlyList<StartMenuRoot> real) : IReadOnlyList<StartMenuRoot>
    {
        public string? Broken;
        IReadOnlyList<StartMenuRoot> Now => Broken == null ? real : throw new SaidException(Broken);
        public StartMenuRoot this[int index] => Now[index];
        public int Count => Now.Count;
        public IEnumerator<StartMenuRoot> GetEnumerator() => Now.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
