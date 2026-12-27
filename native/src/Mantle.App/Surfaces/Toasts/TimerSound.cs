using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Mantle.Core.Features.Timers;

namespace Mantle.App.Surfaces.Toasts;

/// <summary>lane n-timer-notes: the timer's two sounds. The chime (TimerChime's bytes) is played by Windows itself from
/// memory, off the UI and host threads; the beep is Windows' own message sound, for when the pop-up or the chime failed.
/// TimerFeature never asks for either in a --test run.</summary>
internal static class TimerSound
{
    const uint SND_SYNC = 0x0000, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004;

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PlaySoundW(byte[] sound, IntPtr module, uint flags);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool MessageBeep(uint type);

    /// Played to its end, or false with the reason. Synchronous on a pool thread: Windows reads the bytes while it plays,
    /// and only the synchronous call says whether there was anything to play them on.
    public static Task<(bool Ok, string? Reason)> Chime() => Task.Run<(bool, string?)>(() =>
        PlaySoundW(TimerChime.Wav(), IntPtr.Zero, SND_MEMORY | SND_SYNC | SND_NODEFAULT) ? (true, null) : (false, "Windows has nothing to play it on"));

    /// <paramref name="log"/> hears a beep Windows refused (its words are for the log only).
    public static void Beep(string why, Action<string> log)
    {
        if (!MessageBeep(0)) log($"timer: Windows refused the beep (error {Marshal.GetLastWin32Error()}): {why}");
    }
}
