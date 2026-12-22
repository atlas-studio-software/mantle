using System.Text.RegularExpressions;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Search;

/// <summary>
/// lib/features/search.js WORDS, #plain and #explainCallError: every sentence the search feature can put on screen, and
/// the two rules that keep an internal (HRESULTs, "sidecar", a stack) off it.
/// </summary>
public static partial class SearchWords
{
    public const string Generic = "File search isn't working right now. Try again in a moment.";
    public const string Slow = "Windows Search took too long to answer. Try again.";
    public const string Starting = "File search is starting up. Try again in a moment.";
    public const string Old = "File search needs Mantle to be restarted after its last update.";
    public const string Long = "That's too long to be a file name.";
    public const string NotText = "Type the name of a file to search for it.";
    public const string NotOffered = "Mantle only opens files from its own search results. Search for the file again.";
    public const string BadPath = "That isn't a file Mantle can open.";
    public const string Outside = "Mantle only opens files inside your user folder.";
    public const string Gone = "That file isn't there any more. It may have been moved or deleted.";
    public const string NoOpen = "Windows couldn't open this file.";
    public const string NoReveal = "Windows couldn't show this file in its folder.";
    public const string WebLong = "That's too long to search the web for (over 500 characters).";
    public const string WebNothing = "There's nothing typed to search the web for.";
    public const string WebFail = "Your browser didn't open. Try again.";
    public const string WebDefault = "Opened in your default browser.";
    public const string CopyFail = "Mantle couldn't copy the answer.";
    public const string CopyNothing = "There's no calculation to copy.";
    public const string CopyLong = "That calculation is too long to copy.";
    public const string StatusFail = "Mantle couldn't check Windows Search right now.";

    [GeneratedRegex(@"sidecar|ole ?db|hresult|0x[0-9a-f]{6,}|exception|collatordso|\bprovider\b|\bundefined\b|\bnull\b|\bNaN\b|\[object|\bstack\b|\bE[A-Z]{3,}\b|\.cs\b|\bipc\b|\bdry ?run\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Jargon();

    /// A reason for the screen: kept when it is already plain words, replaced when it is empty or reads like an internal.
    public static string? Plain(string? reason, string? fallback)
    {
        string s = (reason ?? "").Trim();
        return s.Length == 0 || Jargon().IsMatch(s) ? fallback : s;
    }

    [GeneratedRegex(@"unknown command|no command called", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex UnknownRe();
    [GeneratedRegex(@"^expired\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex ExpiredRe();
    [GeneratedRegex(@"time[sd]? ?out", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex TimeoutRe();
    [GeneratedRegex(@"not running|restart|starting|exited|gone", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex DownRe();

    /// <summary>
    /// A platform call that failed: a KIND for the log (never the query, a name or a path) and the words for the screen.
    /// Superseded: a newer query took over, which is not an error. The typed outcome decides; the text decides for a plain Failed.
    /// </summary>
    public static (bool Superseded, string Kind, string Reason) Explain(PlatformReply r)
    {
        string m = (r.Error ?? "").Trim();
        if (r.Outcome == PlatformOutcome.Cancelled || string.Equals(m, "cancelled", System.StringComparison.OrdinalIgnoreCase)) return (true, "superseded", "");
        if (UnknownRe().IsMatch(m)) return (false, "old-sidecar", Old);
        if (r.Outcome == PlatformOutcome.Expired || ExpiredRe().IsMatch(m)) return (false, "expired", Slow);
        if (r.Outcome == PlatformOutcome.TimedOut || TimeoutRe().IsMatch(m)) return (false, "timeout", Slow);
        if (r.Outcome == PlatformOutcome.Refused || DownRe().IsMatch(m)) return (false, "sidecar-down", Starting);
        return (false, "call-failed", Generic);
    }
}
