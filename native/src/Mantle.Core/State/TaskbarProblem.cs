namespace Mantle.Core.State;

/// <summary>
/// The bar's "Windows taskbar showing" problem (Mantle.App Chips.cs; bar.js chipData), as a pure rule: a LIVE run whose
/// taskbar Mantle asked to auto-hide and did not get. Not while nothing has been asked yet (the reason is still "not
/// started yet": the first second or two of every start), and not after Mantle put it back on purpose (a quit or a
/// restore). Before r19 the pip said "Windows would not let Mantle hide its taskbar" in both of those moments, in every
/// live session, although the hide was in force all along. A refusal is retried (ShellGuard's auto-hide ladder), and the
/// pip clears on the answer that works.
/// </summary>
public static class TaskbarProblem
{
    public static bool Showing(ShellState? s) =>
        s != null && s.Mode == ShellMode.Live && !s.Taskbar.Autohide && !s.Taskbar.PutBack && s.Taskbar.Reason != ShellState.NotStartedYet;
}
