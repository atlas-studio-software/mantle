using System;

namespace Mantle.Core.Features.Launcher;

/// Whose window is in front.
public enum FrontIs { Ours, Mantle, Nobody, Other }

/// What the user did since the open that can mean "I want to be somewhere else". Typing and moving the pointer are none.
public enum UserAct { None, Click, WinKey, Escape, KeyChord, OtherKey }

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
/// <param name="FullScreen">a game or an app without a frame fills the screen in front</param>
/// <param name="LostMs">when it lost the front it had, since the open</param>
public readonly record struct FrontSeen(double SinceOpenMs, FrontIs Front, UserAct Act, bool HadIt, int Asks, bool FullScreen = false, double LostMs = 0);

/// <summary>
/// The first second after a key opened the launcher. The app that was in front can take the front back by itself, or Windows
/// can refuse it to the launcher; neither is the user's wish, so the launcher stays up and asks again, a few times in a
/// limited time. Anything the user did since the open (a click elsewhere, Alt+Tab, the Win key, Esc) makes a lost front
/// his wish at once, and so does losing it later than an app takes it back by itself: a click can go unseen when something else
/// read the button first. After the limits a lost front closes it, so an app that really puts a window in front keeps it. PURE.
/// </summary>
public static class FrontHold
{
    public const int HoldMs = 1000, MaxAsks = 4, GraceMs = 25, SettleMs = 50;
    /// An app that takes the front back by itself does it at once (seen: 20-150 ms after the open).
    public const int TakenBackMs = 400;
    /// Over a full-screen app it is one ask, at the time it always was: never fight a game.
    public const int FullScreenAsks = 1, FullScreenFirstMs = 80, FullScreenSettleMs = 120;

    public static FrontDo Decide(in FrontSeen s)
    {
        if (s.Front == FrontIs.Ours) return FrontDo.Keep;
        bool inTime = s.SinceOpenMs < HoldMs;
        if (s.Act != UserAct.None) return s.Act == UserAct.WinKey && inTime ? FrontDo.LookAgain : FrontDo.Close;
        if (s.HadIt && s.LostMs >= TakenBackMs) return FrontDo.Close;
        if (s.Front == FrontIs.Mantle && s.HadIt) return FrontDo.Close;      // another panel of Mantle's took its place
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

    /// <summary>What the user did since the open, from the keys pressed since then (by virtual key) and whether a mouse button went
    /// down outside the launcher. Letters, digits, editing and arrows belong to the line he types in, also when they reach
    /// another app; Shift and Ctrl alone are nothing. Alt is always a wish (Alt+Tab), Win with another key too (Win+E); Win alone
    /// is a second tap that closes the launcher by itself.</summary>
    public static UserAct Act(bool clicked, ReadOnlySpan<bool> pressed)
    {
        if (clicked) return UserAct.Click;
        if (pressed[0x12] || pressed[0xA4] || pressed[0xA5]) return UserAct.KeyChord;
        bool win = pressed[0x5B] || pressed[0x5C], any = false, other = false;
        for (int vk = 1; vk < pressed.Length; vk++)
        {
            if (!pressed[vk] || Nothing(vk)) continue;
            any = true;
            other |= vk != 0x1B && !Typing(vk);
        }
        if (win) return any ? UserAct.KeyChord : UserAct.WinKey;
        return pressed[0x1B] ? UserAct.Escape : other ? UserAct.OtherKey : UserAct.None;
    }

    /// The mouse buttons: a click counts only outside the launcher, so they come in on their own.
    public static bool IsButton(int vk) => vk is 1 or 2 or 4 or 5 or 6;

    /// Modifiers, text sent as a packet or from an input method, and Mantle's own masking keys.
    static bool Nothing(int vk) => IsButton(vk) || vk is 0x10 or 0x11 or 0x14 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA3) or 0xE5 or 0xE7 or 0xE8 or 0xFF;
    static bool Typing(int vk) => vk is 0x08 or 0x20 or (>= 0x21 and <= 0x28) or 0x2D or 0x2E or (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) or (>= 0x60 and <= 0x6F) or (>= 0xBA and <= 0xC0) or (>= 0xDB and <= 0xDF) or 0xE2;
}
