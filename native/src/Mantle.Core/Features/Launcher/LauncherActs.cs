namespace Mantle.Core.Features.Launcher;

/// <summary>
/// One action per decision (launcher.js once; LAU-095): the same action on the same row is ignored while its request is on its
/// way and for <see cref="GapMs"/> after it was sent, so a double-click or a double Enter is one launch however fast it answers.
/// </summary>
public sealed class FireOnce
{
    public const long GapMs = 500;
    string? _inFlight, _last;
    long _at;

    public bool Take(string id, string action, long now)
    {
        var key = id + "|" + action;
        if (_inFlight == key || (_last == key && now - _at < GapMs)) return false;
        _inFlight = _last = key; _at = now;
        return true;
    }

    public void Done(string id, string action) { if (_inFlight == id + "|" + action) _inFlight = null; }
}

/// <summary>
/// Ask first (launcher.js arm / disarm / activatePower; LAU-098/099). The first Enter arms the row, a second on the SAME row
/// within <see cref="ArmMs"/> confirms; nothing confirms in the first <see cref="ArmMinMs"/> (a double-click is not two decisions).
/// </summary>
public sealed class ArmState
{
    public const long ArmMs = 5_000, ArmMinMs = 250;
    public enum Press { Armed, TooSoon, Confirmed }

    public string? Id { get; private set; }
    public long At { get; private set; }

    public bool Is(string id) => Id != null && Id == id;

    public Press Enter(string id, long now)
    {
        if (Id != id || now - At >= ArmMs) { Id = id; At = now; return Press.Armed; }
        if (now - At < ArmMinMs) return Press.TooSoon;
        Id = null;
        return Press.Confirmed;
    }

    /// Takes the arm back; false when nothing was armed.
    public bool Disarm() { if (Id == null) return false; Id = null; return true; }

    /// The five seconds are over.
    public bool Expire(long now) => Id != null && now - At >= ArmMs && Disarm();

    /// The selection is on another row, or the armed row left the list.
    public bool Leave(string? selected) => Id != null && Id != selected && Disarm();
}
