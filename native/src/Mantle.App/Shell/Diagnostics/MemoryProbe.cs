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

    static string Kids(nint of)
    {
        var said = new List<string>(); nint c = 0;
        while ((c = FindWindowExW(of, c, null, null)) != 0) said.Add(Mantle.App.Native.Win32.ClassName(c) + (FindWindowExW(c, 0, null, null) != 0 ? " (" + Kids(c) + ")" : ""));
        return string.Join(", ", said);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string? cls, string? title);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyWindow(nint h);

    public static async void Run(string what, Action<string> log)
    {
        try
        {
            await Clear();
            log($"probe ({what}) before: {MemoryMeter.Handles()}; {MemoryMeter.Heaps()}");
            var k = what.Split('+');
            for (int i = 0; i < 10; i++)
            {
                var w = new Window();
                nint h = WinRT.Interop.WindowNative.GetWindowHandle(w);
                if (k.Contains("plain")) w.AppWindow.SetPresenter(Microsoft.UI.Windowing.OverlappedPresenter.Create());
                var p = (Microsoft.UI.Windowing.OverlappedPresenter)w.AppWindow.Presenter;
                if (k.Contains("nobuttons")) { p.IsMaximizable = false; p.IsMinimizable = false; }
                if (k.Contains("notitle")) p.SetBorderAndTitleBar(true, false);
                if (k.Contains("noboth")) p.SetBorderAndTitleBar(false, false);
                w.AppWindow.MoveAndResize(new(-4000, 100, 900, 600));
                if (k.Contains("backdrop")) w.SystemBackdrop = new Mantle.App.Native.TransparentBackdrop();
                w.AppWindow.Show(false);
                if (k.Contains("strips")) InputNonClientPointerSource.GetForWindowId(w.AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption, new global::Windows.Graphics.RectInt32[] { new(0, 0, 300, 30) });
                await Task.Delay(300);
                if (i == 0) log($"probe ({what}) children: {Kids(h)}");
                if (k.Contains("undo")) { p.SetBorderAndTitleBar(true, true); await Task.Delay(50); }
                if (k.Contains("undoboth")) { p.SetBorderAndTitleBar(false, false); await Task.Delay(50); }
                if (k.Contains("kill")) { nint c = 0; while ((c = FindWindowExW(h, 0, "ReunionWindowingCaptionControls", null)) != 0 && DestroyWindow(c)) { } }
                if (i == 0 && k.Length > 1) log($"probe ({what}) children before it closes: {Kids(h)}");
                if (k.Contains("dispose")) { var a = w.AppWindow; w.Close(); a.Destroy(); } else w.Close();
                await Task.Delay(200);
            }
            await Clear();
            log($"probe ({what}) after 10: {MemoryMeter.Handles()}; {MemoryMeter.Heaps()}");
        }
        catch (Exception e) { log($"probe ({what}) after 10: failed {e.GetType().Name} 0x{e.HResult:X8}"); }
    }
}
