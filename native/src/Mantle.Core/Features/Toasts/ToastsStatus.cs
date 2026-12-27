using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Mantle.Core.Features.Notifications;

namespace Mantle.Core.Features.Toasts;

// Port of lib/features/_toasts-status.js: whose pop-ups the user gets right now, in ONE line and a reason
// (Settings > System > Notifications; the "No silent failures" rule). Pure: every input is a plain value.

/// <summary>{mode: mantle | windows | none, line, why, tone: ok | info | warn, at}</summary>
public sealed record ToastsStatusLine(string Mode, string Line, string? Why, string Tone, double? At);

public static class ToastsStatus
{
    public static readonly IReadOnlyDictionary<string, string> Lines = new Dictionary<string, string>
    {
        ["mantle"] = "Banners: Mantle", ["windows"] = "Banners: Windows' own", ["none"] = "Banners: none",
    };

    /// 100 -> "0.1 s", 10000 -> "10 s".
    public static string Secs(double ms)
    {
        double s = ms / 1000;
        return (s == Math.Floor(s) ? s.ToString(CultureInfo.InvariantCulture) : Math.Round(s, 2).ToString(CultureInfo.InvariantCulture)) + " s";
    }

    /// A sentence for inside parentheses: no trailing period, first letter lower unless it names Windows/Mantle.
    public static string Inner(string? s)
    {
        string t = Regex.Replace((s ?? "").Trim(), @"[.\s]+$", "");
        if (Regex.IsMatch(t, "^[A-Z][a-z]") && !Regex.IsMatch(t, @"^(Windows|Mantle)\b")) t = char.ToLowerInvariant(t[0]) + t[1..];
        return t;
    }

    /// looksWhy (the helper's own words) -> what got slower, plainly; null = nothing did.
    public static string? LooksWords(string? looks, string? looksWhy)
    {
        if (string.IsNullOrEmpty(looks) || looks == "wal-index header") return null;
        string w = looksWhy ?? "";
        string cause = Regex.IsMatch(w, "could not be (opened|mapped|viewed)") ? "the quick check could not be set up"
            : Regex.IsMatch(w, "header did not|data_version") ? "the quick check missed a change"
            : "a quicker check was switched off";
        return looks == "full signature" ? $"each check reads the whole list, because {cause}" : $"each check asks the notification database, because {cause}";
    }

    static ToastsStatusLine Make(string mode, string? why, string tone, double? at = null) => new(mode, Lines[mode], why != null ? Inner(why) : null, tone, at);

    /// <param name="hhmm">the clock's HH:mm of a unix-ms time (local in the app, fixed in tests)</param>
    public static ToastsStatusLine Of(bool on, string? accessWhy, string? applyWhy, bool helperReady, SafetyState? safety,
        WatchState? watch, double now, Func<double, string> hhmm)
    {
        if (!on) return Make("windows", "Mantle's style is off", "info");
        var down = safety?.Down;
        var last = safety?.Last;
        if (down != null || !helperReady)
        {
            double since = down?.At ?? now;
            var ran = last != null && last.At >= since ? last : null;
            bool starting = down?.Starting == true;
            string what = starting ? "Mantle's notification helper has not started yet" : "Mantle's notification helper stopped";
            string when = starting ? $"{what} (since {hhmm(since)})" : $"{what} at {hhmm(since)}";
            if (ran is { Ok: true, Nothing: true }) return Make("windows", $"{what}; Windows shows its own pop-ups", "warn", ran.At);
            if (ran is { Ok: true }) return Make("windows", $"{what}; restored at {hhmm(ran.At)}", "warn", ran.At);
            if (ran != null) return Make("none", $"{what} and Windows' pop-ups could not be put back: {Inner(ran.Why)}", "warn", ran.At);
            if (safety?.Running == true) return Make("none", $"{when}; Windows' own pop-ups are being put back now", "warn", since);
            string wait = safety is { GraceMs: > 0 } ? $"within {Secs(safety.GraceMs)}" : "shortly";
            return Make("none", $"{when}; Windows' own pop-ups come back {wait} unless it starts", "warn", since);
        }
        if (accessWhy != null) return Make("windows", accessWhy, "warn");
        var bits = new List<string>();
        string tone = "ok";
        if (watch is { Watching: false })
        {
            tone = "warn";
            bits.Add($"checking every {Secs(watch.FallbackPollMs)}, because {Inner(watch.WatchReason ?? "the notification watch would not start")}");
        }
        else if (watch is { Coming: true })
        {
            bits.Add(watch.Changes == "event" ? "Windows tells Mantle about each new notification"
                : $"checking every {Secs(watch.PollMs ?? 100)}, because Windows won't send change events to this app");
            if (LooksWords(watch.Looks, watch.LooksWhy) is { } lw) { bits.Add(lw); tone = "info"; }
        }
        else if (watch != null)
        {
            tone = "info";
            string how = watch.PollMs is double p ? $"checking every {Secs(p)}; " : "";
            string why = (watch.Why ?? "").Contains("older than the early signal", StringComparison.Ordinal)
                ? "Mantle's notification helper is an older build that sends no early signal" : watch.Why ?? "this helper sends no early signal";
            bits.Add($"{how}banners wait for the full list, because {Inner(why)}");
        }
        if (watch is { Missed: > 0 })
        {
            bits.Add($"{watch.Missed} new notification{(watch.Missed == 1 ? "" : "s")} came without the early signal and showed late");
            if (tone == "ok") tone = "info";
        }
        if (applyWhy != null) { bits.Add($"some apps still get Windows' own pop-up too: {Inner(applyWhy)}"); tone = "warn"; }
        return Make("mantle", bits.Count > 0 ? string.Join("; ", bits) : null, tone);
    }
}
