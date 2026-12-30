using System;

namespace Mantle.Core.Platform;

/// Where a window's keys go right now.
public enum KeysAt
{
    /// It is not in front: the keys are another window's.
    AnotherWindow,
    /// It has no input window yet.
    NoInput,
    /// XAML hears them.
    Home,
    /// Another child of the window was given them on purpose.
    AnotherChild,
    /// Nobody hears them: the frame, a window round the input window, or no window at all has the focus.
    Astray,
}

/// <summary>A window in front whose keyboard focus is not on the window XAML reads from is deaf, however right it looks. Read
/// from four window handles, so the rule needs no window to be tested.</summary>
public static class KeysRule
{
    /// <param name="window">the window asked about</param>
    /// <param name="front">the window in front</param>
    /// <param name="input">the window XAML reads this one's keys from; zero while there is none</param>
    /// <param name="had">the window of this thread that has the keyboard focus; zero for none</param>
    /// <param name="inside">is the second window somewhere inside the first</param>
    public static KeysAt Where(nint window, nint front, nint input, nint had, Func<nint, nint, bool> inside)
    {
        if (window == 0 || front != window) return KeysAt.AnotherWindow;
        if (input == 0) return KeysAt.NoInput;
        if (had == input) return KeysAt.Home;
        if (had == 0 || had == window || inside(had, input)) return KeysAt.Astray;
        if (inside(input, had)) return KeysAt.Home;
        return inside(window, had) ? KeysAt.AnotherChild : KeysAt.Astray;
    }
}
