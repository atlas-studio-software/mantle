// TEMP mem-3: which part of a window stays after it closed, and what makes managed memory while Mantle rests
using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Mantle.App.Shell.Diagnostics;

internal static partial class MemoryProbe
{
    sealed partial class Ears : EventListener
    {
        public readonly Dictionary<string, long> By = new();
        protected override void OnEventSourceCreated(EventSource s) { if (s.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(s, EventLevel.Verbose, (EventKeywords)1); }
        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName?.StartsWith("GCAllocationTick", StringComparison.Ordinal) != true || e.PayloadNames is not { } names || e.Payload is not { } got) return;
            string type = got[names.IndexOf("TypeName")] as string ?? "?";
            lock (By) By[type] = By.GetValueOrDefault(type) + Convert.ToInt64(got[names.IndexOf("AllocationAmount64")], CultureInfo.InvariantCulture);
        }
    }
    static Ears? s_ears;
    static long s_was;
    public static void Listen() => s_ears ??= new();
    public static string Made()
    {
        long now = GC.GetTotalAllocatedBytes(), more = now - s_was;
        s_was = now;
        if (s_ears == null) return "?";
        lock (s_ears.By)
        {
            string t = string.Join(", ", s_ears.By.OrderByDescending(k => k.Value).Take(12).Select(k => $"{k.Key} {k.Value / 1048576.0:0.0}"));
            s_ears.By.Clear();
            return $"{more / 1048576.0:0.0} MB; {t}; collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}; knobs {string.Join(", ", GC.GetConfigurationVariables().Where(k => k.Key.Contains("en0")).Select(k => k.Key + "=" + k.Value))}";
        }
    }

    static async Task Clear() { for (int i = 0; i < 3; i++) { await Task.Run(() => { GC.Collect(2, GCCollectionMode.Aggressive, true, true); GC.WaitForPendingFinalizers(); }); await Task.Delay(300); } }

    public static async void Run(string what, Action<string> log)
    {
        try
        {
            await Clear();
            log($"probe ({what}) before: {MemoryMeter.Handles()}; {MemoryMeter.Heaps()}");
            for (int i = 0; i < 10; i++)
            {
                if (what == "timers")
                {
                    for (int k = 0; k < 20; k++) { var t = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer(); t.IsRepeating = false; t.Interval = TimeSpan.FromMilliseconds(5); t.Tick += (_, _) => { if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return; t.Stop(); }; t.Start(); }
                    await Task.Delay(200);
                    continue;
                }
                var w = new Window();
                bool all = what is "all" or "letgo";
                if (all || what is "grid" or "hidden") w.Content = new Grid { Children = { new TextBlock { Text = "Sample" } } };
                if (all || what == "backdrop") w.SystemBackdrop = new Mantle.App.Native.TransparentBackdrop();
                if (all || what == "frame") { w.ExtendsContentIntoTitleBar = true; }
                nint h = WinRT.Interop.WindowNative.GetWindowHandle(w);
                w.AppWindow.MoveAndResize(new(-4000, 100, 900, 600));
                if (what != "hidden") w.AppWindow.Show(false);
                if (all || what == "strips") InputNonClientPointerSource.GetForWindowId(w.AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption, new global::Windows.Graphics.RectInt32[] { new(0, 0, 300, 30) });
                await Task.Delay(400);
                if (what == "letgo") { w.SystemBackdrop = null; w.Content = null; }
                w.Close();
                await Task.Delay(200);
            }
            await Clear();
            log($"probe ({what}) after 10: {MemoryMeter.Handles()}; {MemoryMeter.Heaps()}");
        }
        catch (Exception e) { log($"probe ({what}) after 10: failed {e.GetType().Name} 0x{e.HResult:X8}"); }
    }
}
