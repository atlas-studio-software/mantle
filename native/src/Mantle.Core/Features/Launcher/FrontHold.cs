using System;

namespace Mantle.Core.Features.Launcher;

/// Whose window is in front.
public enum FrontIs { Ours, Mantle, Nobody, Other }

/// What the user did since the open that can mean "I want to be somewhere else". Typing and moving the pointer are none.
public enum UserAct { None, Click, WinKey, Escape, KeyChord, OtherKey, Unseen }

public enum FrontDo
{
    /// It has the front: nothing to do.
    Keep,
    /// Too soon to say: look again in <see cref="FrontHold.GraceMs"/>.
    LookAgain,
    /// Ask Windows for the front (again).
    Ask,
    /// The loss is the user's wish, or another app insists: close, as a lost front always did.
    Close,
    /// Never had the front and Windows keeps refusing: stay, and say so.
    SayNoKeyboard,
}

/// <param name="SinceOpenMs">since the open</param>
/// <param name="HadIt">the launcher was in front at some moment of this open</param>
/// <param name="Asks">how often this rule has asked for the front in this open</param>
/// <param name="WinHeld">the Win key is still down and nothing else was pressed with it: a second tap, which closes by itself</param>
/// <param name="FullScreen">a game or an app without a frame fills the screen in front</param>
public readonly record struct FrontSeen(double SinceOpenMs, FrontIs Front, UserAct Act, bool HadIt, int Asks, bool WinHeld = false, bool FullScreen = false);

/// <summary>
/// The first second after a key opened the launcher. The app that was in front can take the front back by itself, or Windows
/// can refuse it to the launcher; neither is the user's wish, so the launcher stays up and asks again, a few times in a
/// limited time. Anything the user did since the open (a click elsewhere, Alt+Tab, the Win key, Esc) makes a lost front
/// his wish at once. After the limits a lost front closes it, so an app that really puts a window in front keeps it. PURE.
/// </summary>
public static class FrontHold
{
    public const int HoldMs = 1000, MaxAsks = 4, GraceMs = 25, SettleMs = 50;
    /// Over a full-screen app it is one ask, at the time it always was: never fight a game.
    public const int FullScreenAsks = 1, FullScreenFirstMs = 80, FullScreenSettleMs = 120;

    public static FrontDo Decide(in FrontSeen s)
    {
        if (s.Front == FrontIs.Ours) return FrontDo.Keep;
        bool inTime = s.SinceOpenMs < HoldMs;
        if (s.Act != UserAct.None) return s.Act == UserAct.WinKey && s.WinHeld && inTime ? FrontDo.LookAgain : FrontDo.Close;
        if (s.Front == FrontIs.Mantle) return s.HadIt ? FrontDo.Close : End(s);
        if (!inTime) return End(s);
        if (s.FullScreen) return s.HadIt ? FrontDo.Close : s.Asks < FullScreenAsks ? FrontDo.Ask : FrontDo.SayNoKeyboard;
        // between two windows nobody is in front for a moment: whoever gets it has not taken it yet
        if (s.Front == FrontIs.Nobody && s.HadIt && s.SinceOpenMs < HoldMs / 2) return FrontDo.LookAgain;
        return s.Asks < MaxAsks ? FrontDo.Ask : End(s);
    }

    static FrontDo End(in FrontSeen s) => s.HadIt ? FrontDo.Close : FrontDo.SayNoKeyboard;

    /// The one line for the log: never a title, never an app.
    public static string Words(in FrontSeen s, int ask) =>
        (s.HadIt ? "the front was lost with no click or key of the user" : "Windows did not give the front")
        + $" ({s.Front switch { FrontIs.Nobody => "no window has it", FrontIs.Mantle => "another of Mantle's windows has it", _ => "another app has it" }}, {s.SinceOpenMs:0} ms after the open): asked for it, {ask} of {(s.FullScreen ? FullScreenAsks : MaxAsks)}";

    /// <summary>What a key press means for a lost front. Letters, digits, editing and arrows belong to the line he types in, also
    /// when they reach another app; a modifier alone is nothing yet.</summary>
    public static UserAct Key(int vk, bool alt, bool ctrl, bool win)
    {
        if (vk is 0x5B or 0x5C) return UserAct.WinKey;
        if (vk is 0x10 or 0x11 or 0x12 or 0x14 or (>= 0xA0 and <= 0xA5) or 0xE7 /* text sent as a packet */ or 0xE8 or 0xFF /* Mantle's own masking key */) return UserAct.None;
        if (alt || ctrl || win) return UserAct.KeyChord;                     // Alt+Tab, Ctrl+Esc, Win+E
        if (vk == 0x1B) return UserAct.Escape;
        bool typing = vk is 0x08 or 0x20 or (>= 0x21 and <= 0x28) or 0x2D or 0x2E or (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) or (>= 0x60 and <= 0x6F) or (>= 0xBA and <= 0xC0) or (>= 0xDB and <= 0xDF) or 0xE2;
        return typing ? UserAct.None : UserAct.OtherKey;
    }

    /// <summary>Input reached Windows that the watch did not see: a touch or a pen, or keys in a window it may not listen to. All
    /// three are ticks of Environment.TickCount; the slack is Windows' own clock step and the way to the watch.</summary>
    public static bool Unseen(int lastInput, int openedAt, int lastSeen, int slackMs = 60) =>
        unchecked(lastInput - openedAt) > slackMs && unchecked(lastInput - lastSeen) > slackMs;
}

/// <summary>What the user did since the open, written by the watch's thread and read by the launcher's. The first act stays; but
/// the Win key held with another key is a chord and no longer a tap.</summary>
public sealed class UserActs
{
    readonly object _gate = new();
    UserAct _act;
    bool _winDown;
    int _seen;

    public UserActs(int openedAt) { OpenedAt = _seen = openedAt; }
    public int OpenedAt { get; }

    public UserAct Act { get { lock (_gate) return _act; } }
    /// A Win key that is down, alone so far.
    public bool WinHeld { get { lock (_gate) return _act == UserAct.WinKey && _winDown; } }
    public int LastSeen { get { lock (_gate) return _seen; } }

    public void Saw(int tick) { lock (_gate) _seen = tick; }

    /// True: this press is an act (the first, or the one that made a chord of the Win key).
    public bool Key(int vk, bool down, bool alt, bool ctrl, int tick)
    {
        lock (_gate)
        {
            _seen = tick;
            bool win = vk is 0x5B or 0x5C;
            if (!down) { if (win) _winDown = false; return false; }
            var a = FrontHold.Key(vk, alt, ctrl, _winDown && !win);
            if (win) _winDown = true;
            if (a == UserAct.None || (_act != UserAct.None && !(_act == UserAct.WinKey && a == UserAct.KeyChord))) return false;
            _act = a;
            return true;
        }
    }

    public bool Press(bool inside, int tick)
    {
        lock (_gate)
        {
            _seen = tick;
            if (inside || _act != UserAct.None) return false;
            _act = UserAct.Click;
            return true;
        }
    }
}
