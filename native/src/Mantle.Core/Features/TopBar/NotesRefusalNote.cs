using System.Threading;

namespace Mantle.Core.Features.TopBar;

/// <summary>
/// The strip note for a refused notes press (TOP-174, the CEO's review via the EM t_3cb9a4): native has no notes pad yet,
/// so every press is refused (NotesFeature.NoSurface). The note "Quick notes: &lt;reason&gt;" shows ONCE per run; every
/// later refusal is only logged. One instance = one run: the top bar keeps it in a static, so a surface that is destroyed
/// and made again in the same process does not show it twice, and a new app process starts with a new one.
/// Thread-safe (Interlocked), so two quick presses cannot both win.
/// </summary>
public sealed class NotesRefusalNote
{
    public const string Prefix = "Quick notes: ";
    /// The words when the refusal carried no reason.
    public const string NoReason = "the pad did not open, and no reason came back";
    /// Appended to the log line of a refused press whose note was already shown in this run.
    public const string AlreadySaid = "said once on the strip already";

    int _shown;

    /// The note for this refusal: its words the first time in this run, null every later time.
    public string? Next(string? why) => Interlocked.Exchange(ref _shown, 1) == 0 ? Text(why) : null;

    /// True once the note has been handed out in this run.
    public bool Shown => Volatile.Read(ref _shown) != 0;

    /// "Quick notes: " and the reason, or <see cref="NoReason"/> when there is none.
    public static string Text(string? why) => Prefix + (string.IsNullOrEmpty(why) ? NoReason : why);
}
