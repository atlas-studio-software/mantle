using System;
using System.Buffers.Binary;

namespace Mantle.Core.Features.Timers;

/// <summary>
/// lane n-timer-notes: the done pop-up's sound (ui/timer/timer.js chime(), TIMER-074), made here as a WAV so nothing is
/// shipped or read from disk: two soft falling sine notes, the second a little quieter. Each note rises to its peak in
/// 30 ms and dies away over the rest of 1.1 s, both on exponential curves. Pure; the app plays the bytes.
/// </summary>
public static class TimerChime
{
    public const int Rate = 44100;
    /// Each note: its pitch, when it starts and how loud it gets (1 = full scale).
    public static readonly (double Hz, double At, double Peak)[] Notes = { (880.0, 0.03, 0.20), (659.25, 0.25, 0.16) };
    public const double Rise = 0.03, Fall = 1.1, NoteLen = 1.15, Floor = 0.0001;
    public const double Seconds = 1.40;   // the second note's start + NoteLen
    public const int HeaderBytes = 44;

    /// The loudness of one note, t seconds after it starts (0 outside it).
    public static double Gain(double t, double peak)
    {
        if (t < 0 || t >= NoteLen) return 0;
        if (t < Rise) return Floor * Math.Pow(peak / Floor, t / Rise);
        if (t < Fall) return peak * Math.Pow(Floor / peak, (t - Rise) / (Fall - Rise));
        return Floor;
    }

    /// One sample, t seconds from the start, -1..1.
    public static double At(double t)
    {
        double v = 0;
        foreach (var (hz, at, peak) in Notes)
            if (t >= at) v += Math.Sin(2 * Math.PI * hz * (t - at)) * Gain(t - at, peak);
        return v;
    }

    /// The whole sound as a mono 16-bit PCM WAV file in memory.
    public static byte[] Wav()
    {
        int n = (int)Math.Round(Seconds * Rate), data = n * 2;
        var b = new byte[HeaderBytes + data];
        var s = b.AsSpan();
        "RIFF"u8.CopyTo(s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], 36 + data);
        "WAVEfmt "u8.CopyTo(s[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1);          // PCM
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], 1);          // mono
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], Rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);
        "data"u8.CopyTo(s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], data);
        for (int i = 0; i < n; i++)
            BinaryPrimitives.WriteInt16LittleEndian(s[(HeaderBytes + i * 2)..], (short)Math.Round(At((double)i / Rate) * short.MaxValue));
        return b;
    }
}
