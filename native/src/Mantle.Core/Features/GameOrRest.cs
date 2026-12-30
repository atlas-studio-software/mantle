using System;

namespace Mantle.Core.Features;

/// <summary>
/// One yes or no: a listed game is in front (<see cref="GameWatch"/>), or Mantle rests (<c>mantle.rest</c>, sent by --test-rest
/// only). <c>tell</c> hears the first state when it is a yes, then every change. The Esc of an open pop-up follows it
/// (KEY-029). Host thread only.
/// </summary>
public sealed class GameOrRest : IDisposable
{
    readonly Action<bool> _tell;
    readonly IDisposable? _off;
    bool _game, _rest, _said;

    public GameOrRest(GameWatch? games, Action<bool> tell)
    {
        _tell = tell ?? throw new ArgumentNullException(nameof(tell));
        _off = games?.OnChange(now => { _game = now.Front is not null; Say(); });
        _game = games?.Now.Front is not null;
        Say();
    }

    public void Rest(bool on) { _rest = on; Say(); }

    void Say()
    {
        bool on = _game || _rest;
        if (on == _said) return;
        _said = on;
        _tell(on);
    }

    public void Dispose() => _off?.Dispose();
}
