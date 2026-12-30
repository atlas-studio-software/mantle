using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Mantle.App.Shell.Diagnostics;

/// <summary>
/// Where Mantle's memory goes (lane n-mem), for a --test run only: a second start's --test-memory=&lt;tag&gt; writes one line for
/// the whole program, one for the kinds of blocks it holds, one for its heaps, one for the graphics memory Windows counts to
/// it, one per owner of pictures and one for its windows. Outside a --test run nothing is counted and nothing is kept.
/// </summary>
internal static unsafe class MemoryMeter
{
    sealed record Pic(string Owner, nint Weak);   // the picture's own weak reference: the wrapper here can go long before the picture does
    static readonly List<Pic> Pics = new();

    /// Counts a picture to its owner while it lives (a weak reference, so counting keeps nothing). UI thread.
    public static T Own<T>(string owner, T bmp) where T : BitmapSource
    {
        if (!Host.Args.Test) return bmp;
        try { if (WeakOf(bmp) is var w && w != 0) lock (Pics) Pics.Add(new(owner, w)); }
        catch (Exception e) { Host.Log.Line("memory meter: a picture of " + owner + " is not counted (" + e.GetType().Name + ")"); }
        return bmp;
    }

    static readonly Guid WeakSource = new("00000038-0000-0000-C000-000000000046"), Inspectable = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");

    static nint WeakOf(object o)
    {
        nint it = WinRT.MarshalInspectable<object>.FromManaged(o), source = 0, weak = 0;
        try
        {
            if (Marshal.QueryInterface(it, in WeakSource, out source) < 0) return 0;
            return ((delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(void***)source)[3])(source, &weak) < 0 ? 0 : weak;
        }
        finally { if (source != 0) Marshal.Release(source); WinRT.MarshalInspectable<object>.DisposeAbi(it); }
    }

    /// The picture, or null when it is gone.
    static BitmapSource? Alive(nint weak)
    {
        nint it = 0; Guid iid = Inspectable;
        if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(void***)weak)[3])(weak, &iid, &it) < 0 || it == 0) return null;
        try { return WinRT.MarshalInspectable<BitmapSource>.FromAbi(it); } finally { Marshal.Release(it); }
    }

    /// Every line of one reading. On the UI thread, because a picture says its size only there.
    public static void Write(string tag, Action<string> log)
    {
        if (!Host.Args.Test) return;
        if (tag.StartsWith("probe-", StringComparison.Ordinal)) { MemoryProbe.Run(tag[6..], log); return; }   // TEMP mem-3
        MemoryProbe.Listen();   // TEMP mem-3
        void Say(string what, Func<string> text)
        {
            string s;
            try { s = text(); } catch (Exception e) { s = "not known (" + e.GetType().Name + ")"; }
            log($"memory meter ({tag}): {what}: {s}");
        }
        Say("total", Total);
        foreach (var l in Blocks()) log($"memory meter ({tag}): {l}");
        Say("handles", Handles);
        Say("made since the last reading", MemoryProbe.Made);   // TEMP mem-3
        Say("heaps", Heaps);
        Say("graphics", Graphics);
        Say("pictures", Pictures);
        Say("windows", Windows);
        Say("closed windows still held", StillHeld);
        Say("loaded", Loaded);
    }

    // ------------------------------------------------------------------ windows that were closed and are still held
    sealed class Shut { public required string Kind; public nint Win, Content, App, Backdrop; public bool Closed; }
    static readonly List<Shut> Shuts = new();

    /// Follows one window (weak references only), so a closed one that is still in memory is counted. UI thread.
    public static void Made(string kind, Microsoft.UI.Xaml.Window win)
    {
        if (!Host.Args.Test) return;
        static nint Of(Func<object?> o) { try { return o() is { } it ? WeakOf(it) : 0; } catch (Exception) { return 0; } }
        Shuts.Add(new() { Kind = kind, Win = Of(() => win), Content = Of(() => win.Content), App = Of(() => win.AppWindow), Backdrop = Of(() => win.SystemBackdrop) });
    }
    public static void Closed(Microsoft.UI.Xaml.Window win)
    {
        if (!Host.Args.Test) return;
        foreach (var s in Shuts) if (!s.Closed && Lives(s.Win) is { } it) { try { s.Closed = ReferenceEquals(WinRT.MarshalInspectable<object>.FromAbi(it), win); } finally { Marshal.Release(it); } }
    }

    /// The thing itself with one reference more (the caller gives it back), or null when it is gone.
    static nint? Lives(nint weak)
    {
        nint it = 0; Guid iid = Inspectable;
        return weak != 0 && ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(void***)weak)[3])(weak, &iid, &it) >= 0 && it != 0 ? it : null;
    }

    static string StillHeld()
    {
        static string N(IEnumerable<nint> w) { var all = w.ToList(); int n = 0; foreach (nint x in all) if (Lives(x) is { } it) { Marshal.Release(it); n++; } return all.All(x => x == 0) ? "?" : n.ToString(CultureInfo.InvariantCulture); }
        var by = Shuts.Where(s => s.Closed).GroupBy(s => s.Kind).Select(g => $"{g.Key}: of {g.Count()} closed, window {N(g.Select(s => s.Win))}, content {N(g.Select(s => s.Content))}, app window {N(g.Select(s => s.App))}, backdrop {N(g.Select(s => s.Backdrop))}");
        return string.Join("; ", by) is { Length: > 0 } t ? t : "none closed yet";
    }

    static string Mb(double bytes) => (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

    static string Total()
    {
        using var p = System.Diagnostics.Process.GetCurrentProcess();
        var gc = GC.GetGCMemoryInfo();
        return $"private {Mb(p.PrivateMemorySize64)}, working set {Mb(p.WorkingSet64)}, peak private {Mb(p.PeakPagedMemorySize64)}, managed heap {Mb(GC.GetTotalMemory(false))}, managed committed {Mb(gc.TotalCommittedBytes)}, threads {p.Threads.Count}, handles {p.HandleCount}";
    }

    // ------------------------------------------------------------------ the blocks Windows gave this program
    static readonly (string Name, long To)[] Sizes = { ("under 1 MB", 1L << 20), ("1-4 MB", 4L << 20), ("4-8 MB", 8L << 20), ("8-16 MB", 16L << 20), ("16-64 MB", 64L << 20), ("over 64 MB", long.MaxValue) };

    static List<string> Blocks()
    {
        const uint Commit = 0x1000, Private = 0x20000, Mapped = 0x40000, Combined = 0x400;
        var by = new Dictionary<nint, (long Commit, bool Wc, uint Type, int Parts)>();
        nint at = 0;
        while (VirtualQuery(at, out var m, (nuint)sizeof(MBI)) != 0)
        {
            if (m.State == Commit && m.Type is Private or Mapped)
            {
                by.TryGetValue(m.AllocationBase, out var was);
                by[m.AllocationBase] = (was.Commit + (long)m.RegionSize, was.Wc || (m.Protect & Combined) != 0, m.Type, was.Parts + 1);
            }
            nint next = m.BaseAddress + (nint)m.RegionSize;
            if (next <= at) break;
            at = next;
        }
        var own = by.Values.Where(b => b.Type == Private).ToList();
        var lines = new List<string> {
            $"blocks: private {Mb(own.Sum(b => b.Commit))} in {own.Count}, of it write-combined {Mb(own.Where(b => b.Wc).Sum(b => b.Commit))}; mapped {Mb(by.Values.Where(b => b.Type == Mapped).Sum(b => b.Commit))}",
        };
        long from = 0;
        var parts = new List<string>();
        foreach (var (name, to) in Sizes)
        {
            var these = own.Where(b => b.Commit >= from && b.Commit < to).ToList();
            parts.Add($"{name}: {Mb(these.Sum(b => b.Commit))} in {these.Count}");
            from = to;
        }
        lines.Add("block sizes: " + string.Join(", ", parts));
        lines.Add("biggest blocks: " + string.Join(", ", own.OrderByDescending(b => b.Commit).Take(16).Select(b => Mb(b.Commit) + (b.Wc ? " write-combined" : "") + $" ({b.Parts})")));
        return lines;
    }

    internal static string Heaps()
    {
        var hs = new nint[256];
        uint n = GetProcessHeaps((uint)hs.Length, hs);
        long used = 0, held = 0;
        var each = new List<(long Held, long Used)>();
        for (int i = 0; i < Math.Min(n, hs.Length); i++)
        {
            var s = new HEAP_SUMMARY { cb = (uint)sizeof(HEAP_SUMMARY) };
            if (!HeapSummary(hs[i], 0, ref s)) continue;
            used += (long)s.cbAllocated; held += (long)s.cbCommitted;
            each.Add(((long)s.cbCommitted, (long)s.cbAllocated));
        }
        return $"{n} heaps, in use {Mb(used)}, held {Mb(held)}; biggest " + string.Join(", ", each.OrderByDescending(e => e.Held).Take(4).Select(e => $"{Mb(e.Used)} of {Mb(e.Held)}"));
    }

    // ------------------------------------------------------------------ what Windows counts to this program on each graphics adapter
    static string Graphics()
    {
        Guid f1 = new("770aae78-f26f-4dba-a829-253c83d1b387"), a3 = new("645967a4-1392-4310-a798-8053ce3e93fd");
        nint factory;
        int hr = CreateDXGIFactory1(&f1, &factory);
        if (hr < 0) return $"not known (0x{hr:X8})";
        var said = new List<string>();
        try
        {
            for (uint i = 0; ; i++)
            {
                nint ad;
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)factory)[12])(factory, i, &ad) < 0) break;
                nint ad3;
                int q = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)(*(nint**)ad)[0])(ad, &a3, &ad3);
                Marshal.Release(ad);
                if (q < 0) continue;
                ulong* local = stackalloc ulong[4]; ulong* shared = stackalloc ulong[4];
                var ask = (delegate* unmanaged[Stdcall]<nint, uint, int, ulong*, int>)(*(nint**)ad3)[14];
                bool ok = ask(ad3, 0, 0, local) >= 0 & ask(ad3, 0, 1, shared) >= 0;
                Marshal.Release(ad3);
                said.Add(ok ? $"adapter {i}: {Mb(local[1])} on it, {Mb(shared[1])} shared" : $"adapter {i}: not told");
            }
        }
        finally { Marshal.Release(factory); }
        return said.Count == 0 ? "no adapter" : string.Join("; ", said);
    }

    // ------------------------------------------------------------------ pictures and windows
    static string Pictures()
    {
        List<Pic> all;
        lock (Pics) { all = Pics.ToList(); Pics.Clear(); }
        var by = new SortedDictionary<string, (int N, long Bytes, string Big, long BigBytes)>(StringComparer.Ordinal);
        foreach (var p in all)
        {
            if (Alive(p.Weak) is not { } b) { Marshal.Release(p.Weak); continue; }
            lock (Pics) Pics.Add(p);
            int w = b.PixelWidth, h = b.PixelHeight;
            long bytes = 4L * w * h;
            by.TryGetValue(p.Owner, out var was);
            by[p.Owner] = (was.N + 1, was.Bytes + bytes, bytes >= was.BigBytes ? $"{w}x{h}" : was.Big, Math.Max(was.BigBytes, bytes));
        }
        return $"{Mb(by.Values.Sum(v => v.Bytes))} by size; " + (by.Count == 0 ? "none" : string.Join("; ", by.OrderByDescending(p => p.Value.Bytes).Select(p => $"{p.Key} {p.Value.N}, {Mb(p.Value.Bytes)}, biggest {p.Value.Big}")));
    }

    /// Mantle's own words for its windows; a pop-up's title can hold a program's name, so it is only "pop-up".
    static string Windows()
    {
        var found = new List<(string Name, int W, int H, bool Shown)>();
        uint me = (uint)Environment.ProcessId;
        var text = new char[128];
        nint h = 0;
        while ((h = FindWindowExW(0, h, null, null)) != 0)
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (pid != me) continue;
            int cn = GetClassNameW(h, text, text.Length);
            string cls = new(text, 0, cn);
            if (!cls.StartsWith("WinUI", StringComparison.Ordinal)) continue;
            int tn = GetWindowTextW(h, text, text.Length);
            string title = new(text, 0, tn);
            string name = title.StartsWith("Mantle pop-up", StringComparison.Ordinal) ? "pop-up"
                : title.StartsWith("Mantle surface: ", StringComparison.Ordinal) ? title[16..] : title.StartsWith("Mantle", StringComparison.Ordinal) ? title : "an app window";
            GetClientRect(h, out var r);
            int cloaked = 0;
            DwmGetWindowAttribute(h, 14, &cloaked, 4);
            found.Add((name, r.R - r.L, r.B - r.T, IsWindowVisible(h) && cloaked == 0));
        }
        var sb = new StringBuilder();
        sb.Append(found.Count).Append(" made, ").Append(found.Count(f => f.Shown)).Append(" shown, one full picture of each is ")
          .Append(Mb(found.Sum(f => 4.0 * f.W * f.H))).Append(": ");
        sb.AppendJoin("; ", found.OrderByDescending(f => (long)f.W * f.H).Select(f => $"{f.Name} {f.W}x{f.H}{(f.Shown ? " shown" : "")}"));
        return sb.ToString();
    }

    // ------------------------------------------------------------------ handles, by the kind of thing they are to Windows
    internal static string Handles()
    {
        uint size = 1 << 20;
        nint all = Marshal.AllocHGlobal((int)size);
        nint name = Marshal.AllocHGlobal(4096);
        try
        {
            int hr;
            while ((hr = NtQueryInformationProcess(-1, 51, all, size, out uint need)) == unchecked((int)0xC0000004) && size < 1 << 26) { size = Math.Max(size * 2, need); all = Marshal.ReAllocHGlobal(all, (nint)size); }
            if (hr < 0) return $"not told (0x{hr:X8})";
            var by = new Dictionary<uint, (int N, nint One)>();
            nint n = *(nint*)all;
            for (nint i = 0; i < n; i++)
            {
                byte* e = (byte*)all + 16 + i * 40;                          // PROCESS_HANDLE_TABLE_ENTRY_INFO: value, two counts, access, type, attributes
                uint type = *(uint*)(e + 28);
                by.TryGetValue(type, out var was);
                by[type] = (was.N + 1, *(nint*)e);
            }
            var said = new List<(int N, string Name)>();
            foreach (var (type, (count, one)) in by)
            {
                bool ok = NtQueryObject(one, 2, name, 4096, out _) >= 0;     // the kind's own name, never the thing's
                said.Add((count, ok ? new string((char*)*(nint*)(name + 8), 0, *(ushort*)name / 2) : "kind " + type));
            }
            return string.Join(", ", said.OrderByDescending(k => k.N).Take(16).Select(k => $"{k.Name} {k.N}"));
        }
        finally { Marshal.FreeHGlobal(all); Marshal.FreeHGlobal(name); }
    }

    static string Loaded() => string.Join(", ", new[] { "EmbeddedBrowserWebView.dll", "d3d10warp.dll", "d3d11.dll", "d2d1.dll", "mf.dll", "mfplat.dll", "msmpeg2vdec.dll", "Windows.Media.Playback.MediaPlayer.dll", "Microsoft.ui.xaml.dll" }
        .Select(m => m + (GetModuleHandleW(m) != 0 ? " yes" : " no")));

    [StructLayout(LayoutKind.Sequential)] struct MBI { public nint BaseAddress, AllocationBase; public uint AllocationProtect, Partition; public nuint RegionSize; public uint State, Protect, Type, Pad; }
    [StructLayout(LayoutKind.Sequential)] struct HEAP_SUMMARY { public uint cb; public nuint cbAllocated, cbCommitted, cbReserved, cbMaxReserve; }
    [StructLayout(LayoutKind.Sequential)] struct RC { public int L, T, R, B; }
    [DllImport("kernel32.dll")] static extern nuint VirtualQuery(nint at, out MBI m, nuint size);
    [DllImport("kernel32.dll")] static extern uint GetProcessHeaps(uint n, [Out] nint[] heaps);
    [DllImport("kernel32.dll")] static extern bool HeapSummary(nint heap, uint flags, ref HEAP_SUMMARY s);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string name);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(nint process, int what, nint to, uint size, out uint need);
    [DllImport("ntdll.dll")] static extern int NtQueryObject(nint handle, int what, nint to, uint size, out uint need);
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(Guid* iid, nint* factory);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string? cls, string? title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint h, [Out] char[] text, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint h, [Out] char[] text, int n);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint h, out RC r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h, int what, int* value, int size);
}
