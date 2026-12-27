using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using Mantle.Core.Features.Timers;
using Xunit;

namespace Mantle.Core.Tests.Features.Timers;

// lane n-timer-notes: the done pop-up's sound (ui/timer/timer.js chime, TIMER-074). Bytes only: nothing is played.
public class TimerChimeTests
{
    static short[] Samples()
    {
        byte[] w = TimerChime.Wav();
        return Enumerable.Range(0, (w.Length - TimerChime.HeaderBytes) / 2).Select(i => BinaryPrimitives.ReadInt16LittleEndian(w.AsSpan(TimerChime.HeaderBytes + i * 2))).ToArray();
    }

    /// How much of one pitch is in a stretch of the sound (one bin of a Fourier transform).
    static double Power(short[] s, double from, double to, double hz)
    {
        double re = 0, im = 0;
        for (int i = (int)(from * TimerChime.Rate); i < (int)(to * TimerChime.Rate); i++)
        {
            double a = 2 * Math.PI * hz * i / TimerChime.Rate;
            re += s[i] * Math.Cos(a); im += s[i] * Math.Sin(a);
        }
        return Math.Sqrt(re * re + im * im);
    }

    [Fact]
    public void It_is_a_whole_mono_16_bit_wav_file()
    {
        byte[] w = TimerChime.Wav();
        Assert.Equal("RIFF", Encoding.ASCII.GetString(w, 0, 4));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(w, 8, 8));
        Assert.Equal("data", Encoding.ASCII.GetString(w, 36, 4));
        Assert.Equal(w.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(w.AsSpan(4)));
        Assert.Equal(w.Length - 44, BinaryPrimitives.ReadInt32LittleEndian(w.AsSpan(40)));
        Assert.Equal(TimerChime.Rate, BinaryPrimitives.ReadInt32LittleEndian(w.AsSpan(24)));
        Assert.Equal((int)Math.Round(1.40 * 44100), Samples().Length);
    }

    [Fact]
    public void The_first_note_is_A5_then_E5_joins_a_little_quieter_and_both_die_away()
    {
        short[] s = Samples();
        Assert.True(Power(s, 0.05, 0.23, 880) > 10 * Power(s, 0.05, 0.23, 659.25));      // only the first note yet
        Assert.True(Power(s, 0.30, 0.80, 659.25) > 2 * Power(s, 0.30, 0.80, 880));       // the second leads once it is in
        Assert.Equal(0.20, TimerChime.Gain(0.03, 0.20), 3);                             // the peak, 30 ms in
        Assert.Equal(0.16, TimerChime.Gain(0.03, 0.16), 3);
        Assert.InRange(s.Take((int)(0.25 * TimerChime.Rate)).Max(v => Math.Abs((int)v)) / 32767.0, 0.17, 0.201);
        Assert.True(s.Max(v => Math.Abs((int)v)) / 32767.0 < 0.37);                     // never loud, never clipped
        Assert.All(s.Take((int)(0.029 * TimerChime.Rate)), v => Assert.Equal(0, v));     // starts and ends in silence: no click
        Assert.All(s.TakeLast(400), v => Assert.InRange((int)v, -8, 8));
    }
}
