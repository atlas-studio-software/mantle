using System.Text.Json;
using Mantle.Core.Commands;

namespace Mantle.Core.Features.BarShell;

/// <summary>What a click on the bar got back from Mantle: null when it did what was asked, else why not, in the words of
/// whoever refused (ui/bar/bar.js act and callR; a command that answers ok:false is a refusal like one that throws).</summary>
public static class BarAnswer
{
    public static string? Failure(CommandResult r, string silent = "Mantle did not say why")
    {
        if (!r.Ok) return string.IsNullOrWhiteSpace(r.Error) ? silent : r.Error;
        if (r.Result.ValueKind != JsonValueKind.Object || !r.Result.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.False) return null;
        return r.Result.TryGetProperty("reason", out var why) && why.ValueKind == JsonValueKind.String && why.GetString() is { } s && s.Trim().Length > 0 ? s : silent;
    }

    /// The bar is up before Mantle's host is: a click in that first moment is answered, not swallowed.
    public const string NoRoad = "Mantle is still starting; try again in a moment";
}

/// <summary>The words for a wake from sleep (main.js powerMonitor 'resume'; BAR-154, BAR-180).</summary>
public static class BarWake
{
    /// How long after the wake the bar is put back: Windows moves windows and screens about in the first second.
    public const int PutBackMs = 1500;
    /// A sleep notice younger than this at the wake was only sent now, so it says nothing about the length of the sleep.
    public const long LateNoticeMs = 15000;
    public const string Asleep = "the PC is going to sleep";
    public const string Why = "the PC woke from sleep";

    /// <param name="sleptMs">Milliseconds from Windows' sleep notice to the wake; null when no notice came.</param>
    public static string Say(long? sleptMs)
    {
        string how = sleptMs is not { } ms ? ""
            : ms < LateNoticeMs ? " (Windows sent its sleep notice only now, so how long it slept is not known)"
            : $" after {System.Math.Round(ms / 60000.0, System.MidpointRounding.AwayFromZero):0} min asleep";
        return $"the PC woke up{how}; the bar is put back in 1.5 s";
    }
}
