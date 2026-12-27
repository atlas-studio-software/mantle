// WebWallFeeds.cs - the two things a web wallpaper can ask to be told all the time (lane n-wall-web; lib/wallpaper.js#feeds).
//
// CPU and memory once a second, and the pointer. Neither has a timer unless a page that is seen and running wants it.
using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Desktop;

namespace Mantle.Core.Features.Wallpapers.Web;

/// <summary>The timers. One thread only (the UI thread).</summary>
/// <param name="after">a one-shot timer on this thread</param>
/// <param name="sys">the figures as Lively's JSON; <see cref="WebWallMachine.Read"/></param>
/// <param name="pointer">where the pointer is on the wallpaper, or null when it is not on it; <see cref="At"/></param>
public sealed class WebWallFeeds(Func<TimeSpan, Action, IDisposable> after, Func<string> sys, Func<(int X, int Y)?> pointer)
{
    public static readonly TimeSpan SysEvery = TimeSpan.FromSeconds(1), PointerEvery = TimeSpan.FromMilliseconds(66);
    IDisposable? _sys, _pointer;
    (int, int)? _last;

    /// <summary>Starts what is wanted and stops the rest; null = not wanted.</summary>
    public void Run(Action<string>? tellSys, Action<int, int>? tellPointer)
    {
        Stop();
        if (tellSys != null) { sys(); Sys(tellSys); }   // the first look at the CPU only sets the start: a share is between two looks
        if (tellPointer != null) Pointer(tellPointer);
    }

    void Sys(Action<string> tell) => _sys = after(SysEvery, () => { Sys(tell); tell(sys()); });
    void Pointer(Action<int, int> tell) => _pointer = after(PointerEvery, () => {
        Pointer(tell);
        if (pointer() is not { } p || p == _last) return;
        _last = p;
        tell(p.X, p.Y);
    });

    public void Stop()
    {
        _sys?.Dispose(); _pointer?.Dispose();
        _sys = _pointer = null;
        _last = null;
    }

    /// <summary>A point on the screen as the page counts it: from the wallpaper's corner, in its own pixels; null outside it.</summary>
    public static (int X, int Y)? At(int x, int y, int left, int top, int width, int height, double scale)
    {
        if (x < left || y < top || x >= left + width || y >= top + height || scale <= 0) return null;
        return ((int)Math.Round((x - left) / scale), (int)Math.Round((y - top) / scale));
    }
}

/// <summary>The figures: the names once, the rest when asked. Graphics load and network speed are 0, as in Electron; its card says so.</summary>
public sealed class WebWallMachine
{
    readonly SysStats _stats = new();
    static readonly Lazy<Task<(string Cpu, string Gpu, string Net)>> _names = new(() => Task.Run(Names));

    public string Read()
    {
        var names = _names.Value is { IsCompletedSuccessfully: true } t ? t.Result : ("CPU", "GPU", NoNetwork);
        var (free, total) = SysStats.MemoryNow();
        return Json(names.Item1, names.Item2, names.Item3, _stats.CpuNow(), free, total);
    }

    const string NoNetwork = "no network";

    /// Lively's names, in its order.
    public static string Json(string cpu, string gpu, string net, double load, ulong free, ulong total) => new JsonObject {
        ["NameCpu"] = cpu.Trim() is { Length: > 0 } c ? c : "CPU", ["NameGpu"] = gpu.Trim() is { Length: > 0 } g ? g : "GPU", ["NameNetCard"] = net,
        ["CurrentCpu"] = Math.Round(load, 1), ["CurrentGpu3D"] = 0, ["CurrentRamAvail"] = Math.Round(free / 1048576.0),
        ["CurrentNetUp"] = 0, ["CurrentNetDown"] = 0, ["TotalRam"] = Math.Round(total / 1048576.0),
    }.ToJsonString();

    static (string, string, string) Names()
    {
        string cpu = "", gpu = "", net = NoNetwork;
        try {
            if (OperatingSystem.IsWindows()) {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                cpu = k?.GetValue("ProcessorNameString") as string ?? "";
            }
        } catch (Exception) { /* "CPU" */ }
        try {
            var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            for (uint i = 0; i < 16 && EnumDisplayDevicesW(null, i, ref d, 0); i++) if ((d.StateFlags & 4 /* the main screen's */) != 0) { gpu = d.DeviceString; break; }
        } catch (Exception) { /* "GPU" */ }
        try {
            net = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && n.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork))?.Name ?? NoNetwork;
        } catch (Exception) { /* no network */ }
        return (cpu, gpu, net);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string? device, uint n, ref DISPLAY_DEVICE d, uint flags);
}
