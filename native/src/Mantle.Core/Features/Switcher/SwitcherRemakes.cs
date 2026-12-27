namespace Mantle.Core.Features.Switcher;

/// <summary>
/// How often a lost switcher window is made again. Three windows lost in a row leave Alt+Tab with Windows (whatever kills
/// them would kill the next one too), but a window that drew and then stayed up for <see cref="ProvedMs"/> ends the row:
/// losses days apart never add up. Drawing alone is not enough, or a window that draws and dies would be made for ever.
/// </summary>
public sealed class SwitcherRemakes
{
    public const int Max = 3;
    public const long ProvedMs = 60_000;

    long? _drewAt;

    /// Windows made again since the last one that proved itself.
    public int Tries { get; private set; }

    /// <summary>The window drew (its first time counts; the clock is any steady one, in ms).</summary>
    public void Drew(long now) => _drewAt ??= now;

    /// <summary>The window is gone: true = make another one, false = that was the last try.</summary>
    public bool Lost(long now)
    {
        if (_drewAt is long at && now - at >= ProvedMs) Tries = 0;
        _drewAt = null;
        if (Tries >= Max) return false;
        Tries++;
        return true;
    }
}
