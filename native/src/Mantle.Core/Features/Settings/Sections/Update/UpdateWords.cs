using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.Settings.Sections;

/// <summary>Windows Update's codes in words (Microsoft's Windows Update error reference). A code never reaches a page.</summary>
static class UpdateWords
{
    const string NoNet = "Windows could not reach the update service. Check the internet connection; Windows tries again by itself";
    const string BusyNow = "Windows Update is busy with another check or an install, so it did not check now. Try again in a few minutes";
    const string Stopping = "Windows Update was stopping (Windows may be restarting or shutting down), so it did not check. Try again in a minute";

    /// Why an update did not install, or a check did not finish. Null = not one of the common ones.
    public static string? Why(string? code) => code != null && Reasons.TryGetValue(code, out var w) ? w : null;
    /// Set = Windows Update refused because it was busy: another check or install, or the service stopping.
    public static string? Busy(string? code) => code != null && Refusals.TryGetValue(code, out var w) ? w : null;

    static readonly Dictionary<string, string> Reasons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0x80070005"] = "Windows did not allow it: it needs administrator rights",
        ["0x80070070"] = "There was not enough free space on the disk. Free some space; Windows tries again by itself",
        ["0x80070643"] = "The installer stopped with an error. Windows usually tries it again by itself",
        ["0x800F0922"] = "Windows could not finish it: the system reserved partition may be too small, or the network dropped",
        ["0x800F081F"] = "Windows could not find files it needed to install it",
        ["0x800F0906"] = "Windows could not download files it needed to install it",
        ["0x80073712"] = "Some Windows system files are damaged, so it could not be installed",
        ["0x80070002"] = "Windows could not find files it needed to install it",
        ["0x80070422"] = "The Windows Update service is turned off",
        ["0x800705B4"] = "It took too long and Windows stopped it. Windows tries again by itself",
        ["0x8024200D"] = "The download did not finish. Windows tries again by itself",
        ["0x80246008"] = "The download did not finish. Windows tries again by itself",
        ["0x80242016"] = "It did not finish after the restart. Windows tries again by itself",
        ["0x80240017"] = "It does not apply to this PC",
        ["0x8024000B"] = "It was cancelled before it finished",
        ["0x8024402C"] = NoNet,
        ["0x8024401C"] = NoNet,
        ["0x80072EE2"] = NoNet,
        ["0x80072EFD"] = NoNet,
        ["0x80072F8F"] = NoNet,
        ["0x80244022"] = NoNet,
    };
    static readonly Dictionary<string, string> Refusals = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0x80240009"] = BusyNow,
        ["0x80240016"] = "Windows Update is installing, or waiting for a restart to finish installing, so it did not check now. Try again later",
        ["0x8024001B"] = "Windows Update is updating itself, so it did not check now. Try again in a few minutes",
        ["0x8024001E"] = Stopping,
        ["0x80248000"] = Stopping,
        ["0x80248001"] = BusyNow,
        ["0x8024800C"] = BusyNow,
        ["0x8024800F"] = BusyNow,
        ["0x8024A000"] = BusyNow,
        ["0x8001010A"] = BusyNow,
        ["0x80010001"] = BusyNow,
    };
}
