using System;

namespace Mantle.Core.Features.Player;

/// <summary>
/// A song running with nothing to hear it on: Windows' player stops when there is no sound device, so its place comes from the clock instead,
/// at the same speed the song would have. It holds no file and no timer; who shows it asks <see cref="At"/> as often as it likes.
/// </summary>
public sealed class SilentRun
{
    readonly Func<long> _nowMs;
    double _from, _speed = 1;
    long _since;

    public SilentRun(Func<long> nowMs, double length) { _nowMs = nowMs; Length = double.IsFinite(length) && length > 0 ? length : 0; }

    public double Length { get; }
    public bool Playing { get; private set; }
    public double At => Playing ? Math.Clamp(_from + (_nowMs() - _since) / 1000.0 * _speed, 0, Length) : _from;
    public bool AtEnd => At >= Length;

    public void Play() { if (Playing) return; _since = _nowMs(); Playing = true; }
    public void Pause() { _from = At; Playing = false; }
    public void Seek(double seconds) { if (!double.IsFinite(seconds)) return; _from = Math.Clamp(seconds, 0, Length); _since = _nowMs(); }
    public void Speed(double speed) { if (!double.IsFinite(speed) || speed <= 0) return; _from = At; _since = _nowMs(); _speed = speed; }
}
