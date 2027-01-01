using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Mantle.Core.Lifecycle;
using Microsoft.Win32;
using Windows.Networking.Connectivity;

namespace Mantle.App.Features.Updates;

/// <summary>What Windows says about the moment. All of it is read only, and none of it belongs on the UI or the host thread.</summary>
internal static class UpdateWindows
{
    // ---- the screen, as the session window hears it (App.xaml.cs SessionWindow): only the last word is kept
    /// GUID_SESSION_DISPLAY_STATUS: this session's screen is off (0), on (1) or dimmed (2).
    public static readonly Guid SessionDisplay = new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
    public const int PBT_POWERSETTINGCHANGE = 0x8013;
    static volatile int _screen = -1;

    public static bool? ScreenOn => _screen switch { 0 => false, 1 or 2 => true, _ => null };

    /// A POWERBROADCAST_SETTING: which setting (16 bytes), how many bytes follow, those bytes.
    public static void Heard(IntPtr setting)
    {
        if (setting != IntPtr.Zero && Marshal.PtrToStructure<Guid>(setting) == SessionDisplay && Marshal.ReadInt32(setting, 16) >= 4)
            _screen = Marshal.ReadInt32(setting, 20);
    }

    // ---- controllers
    /// The connected ones, at most four.
    public static IReadOnlyList<PadReading> Pads()
    {
        var pads = new List<PadReading>();
        for (uint i = 0; i < 4; i++)
            switch (XInputGetState(i, out var s))
            {
                case 0: pads.Add(new(s.Buttons, s.LeftTrigger, s.RightTrigger, s.LeftX, s.LeftY, s.RightX, s.RightY)); break;
                case 1167: break;   // ERROR_DEVICE_NOT_CONNECTED
                case var error: throw new Win32Exception(error);
            }
        return pads;
    }

    public static (bool? On, int? Percent) Battery()
        => GetSystemPowerStatus(out var s) ? MomentFacts.Battery(s.Line, s.Flag, s.Percent) : throw new Win32Exception(Marshal.GetLastWin32Error());

    /// Does the internet connection cost by use? Null: there is none, or Windows does not know.
    public static bool? Metered()
        => NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost() is { } cost
            ? cost.Roaming || cost.OverDataLimit || cost.NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable ? true
                : cost.NetworkCostType == NetworkCostType.Unrestricted ? false : null
            : null;

    /// Is Smart App Control on? The setup reads the same value (installer/mantle.nsi).
    public static bool? SmartControl()
    {
        using var policy = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CI\Policy");
        return MomentFacts.SmartControl(policy?.GetValue("VerifiedAndReputablePolicyState"));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XINPUT_STATE { public uint Packet; public ushort Buttons; public byte LeftTrigger, RightTrigger; public short LeftX, LeftY, RightX, RightY; }
    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS { public byte Line, Flag, Percent, Saver; public int Seconds, FullSeconds; }

    [DllImport("xinput1_4.dll")] static extern int XInputGetState(uint user, out XINPUT_STATE state);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
}
