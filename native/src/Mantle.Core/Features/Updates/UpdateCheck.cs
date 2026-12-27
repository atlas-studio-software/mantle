using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Updates;

/// <summary>What a request came back with. <see cref="Fault"/> set = there was no answer at all.</summary>
public sealed record UpdateAnswer(int Status, string Body = "", string? ETag = null, string? RetryAfter = null, string? RateRemaining = null,
    string? RateReset = null, UpdateFault? Fault = null);

/// Why there was no answer.
public enum UpdateFault { NotFound, Late, Refused, Other }

/// <summary>The one request the check makes. The real one is <see cref="UpdateNet"/>; every unit test hands in a pretend one.</summary>
public interface IUpdateWeb
{
    Task<UpdateAnswer> GetAsync(Uri address, IReadOnlyDictionary<string, string> headers, TimeSpan limit, CancellationToken stop);
}

public enum UpdateStatus { Idle, Off, None, Current, Available, Error }

/// <summary>What Mantle knows about its updates: one record behind the banner, the tray row, Settings and <c>updates.state</c>.</summary>
/// <param name="Reason">The state as a sentence, always there.</param>
/// <param name="DownloadWhy">Why there is no direct link to the installer (<see cref="Download"/> is null).</param>
/// <param name="RetryAt">When GitHub said to ask again (ms), after its limit was reached.</param>
public sealed record UpdateView(UpdateStatus Status, string Reason, string? Tag = null, string? Name = null, string? Download = null,
    string? DownloadWhy = null, string? Page = null, long? CheckedAt = null, long? RetryAt = null)
{
    public static readonly UpdateView Idle = new(UpdateStatus.Idle, "Mantle has not checked for updates yet");

    /// The view's word in <c>updates.state</c> (the Electron Mantle's own words).
    public string Word => Status switch
    {
        UpdateStatus.Off => "off", UpdateStatus.None => "none", UpdateStatus.Current => "current", UpdateStatus.Available => "available",
        UpdateStatus.Error => "error", _ => "idle",
    };
}

/// <summary>
/// Is a newer Mantle out (lib/updater.js latest + checkPackaged)? What to ask, and what the answer means. Nothing here
/// waits, keeps a clock or shows anything: <see cref="UpdatesFeature"/> does.
/// </summary>
public static class UpdateCheck
{
    public const string NotChecked = "Couldn't check for updates: ";
    public const string NothingPublished = "No release of Mantle has been published yet";
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    public static IReadOnlyDictionary<string, string> Headers(UpdateCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accept"] = "application/vnd.github+json", ["User-Agent"] = "mantle-updater", ["X-GitHub-Api-Version"] = "2022-11-28",
        };
        if (cache.Match is { } etag) h["If-None-Match"] = etag;
        return h;
    }

    /// <summary>Ask, and read the answer. A cache comes back only when there is something new to save.</summary>
    public static async Task<(UpdateView View, UpdateCache? Save)> RunAsync(IUpdateWeb web, UpdateSource from, UpdateCache cache, string version,
        long nowMs, TimeZoneInfo zone, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(web);
        ArgumentNullException.ThrowIfNull(from);
        var a = await web.GetAsync(from.Latest, Headers(cache), Limit, stop).ConfigureAwait(true);
        return Read(a, from, cache, version, nowMs, zone);
    }

    public static (UpdateView View, UpdateCache? Save) Read(UpdateAnswer a, UpdateSource from, UpdateCache cache, string version, long nowMs, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(cache);
        (UpdateView, UpdateCache?) Bad(string why, long? retryAt = null) => (new UpdateView(UpdateStatus.Error, NotChecked + why, CheckedAt: nowMs, RetryAt: retryAt), null);
        if (a.Fault is { } fault) return Bad(FaultWords(fault, from.Host));
        if (a.Status == 304 && cache.Release is { } kept) return (Compare(kept, version, nowMs), cache with { At = nowMs });
        if (a.Status == 404) return (new UpdateView(UpdateStatus.None, NothingPublished, CheckedAt: nowMs), new UpdateCache(null, null, nowMs));
        if (RetryAt(a, nowMs) is { } at)
            return Bad($"GitHub's limit on checks without an account was reached; Mantle tries again at {Clock(at, zone)}", at);
        if (a.Status != 200) return Bad($"GitHub answered {a.Status.ToString(CultureInfo.InvariantCulture)}");
        UpdateRelease? release;
        string? why;
        try
        {
            using var doc = JsonDocument.Parse(a.Body);
            (release, why) = UpdateRelease.Read(doc.RootElement, from);
        }
        catch (JsonException) { return Bad("GitHub's answer was not readable"); }
        return release is null ? Bad(why!) : (Compare(release, version, nowMs), new UpdateCache(a.ETag, release, nowMs));
    }

    /// The release against this copy's own version.
    public static UpdateView Compare(UpdateRelease r, string version, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(version);
        var view = new UpdateView(UpdateStatus.Current, "", r.Tag, r.Name, Page: UpdateRelease.IsHttps(r.Url) ? r.Url : null, CheckedAt: nowMs);
        var want = UpdateVersion.Parse(r.Tag);
        var have = UpdateVersion.Parse(version);
        if (want is null || have is null)
        {
            string which = want is null && have is null ? "neither is" : want is null ? "the tag is not" : "the version is not";
            return view with { Status = UpdateStatus.Error, Reason = $"{NotChecked}Mantle cannot compare the latest release's tag \"{Cut(r.Tag)}\" with this copy's version \"{Cut(version)}\" ({which} a version number like 1.2.3)" };
        }
        int c = want.CompareTo(have);
        if (c == 0) return view with { Reason = $"Mantle is up to date ({r.Tag})" };
        if (c < 0) return view with { Reason = $"Mantle is up to date: this copy ({version}) is newer than the latest release ({r.Tag})" };
        string? download = UpdateRelease.IsHttps(r.Setup) ? r.Setup : null;
        return view with
        {
            Status = UpdateStatus.Available, Reason = $"Mantle {r.Tag} is out", Download = download,
            DownloadWhy = download is not null ? null : r.SetupWhy ?? (r.SetupKnown ? $"the {r.Tag} release has no {UpdateSource.Installer} yet"
                : $"the saved copy of the {r.Tag} release has no link to its {UpdateSource.Installer}"),
        };
    }

    static string Cut(string s) => s.Length > 60 ? s[..60] : s;

    /// No answer, in words with nothing a person cannot use (the Electron Mantle adds the system's own error code).
    public static string FaultWords(UpdateFault fault, string host) => fault switch
    {
        UpdateFault.NotFound => $"no internet connection ({host} could not be found)",
        UpdateFault.Late => $"no answer from {host} within {Limit.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s (no internet connection, or it is slow)",
        UpdateFault.Refused => $"no internet connection ({host} could not be reached)",
        _ => $"{host} could not be reached",
    };

    /// When GitHub's limit is over (ms), or null when this answer is not about the limit.
    static long? RetryAt(UpdateAnswer a, long nowMs)
    {
        double after = Num(a.RetryAfter);
        if (a.Status != 429 && !(a.Status == 403 && (a.RateRemaining?.Trim() == "0" || after > 0))) return null;
        if (after > 0) return nowMs + (long)(Math.Min(after, MaxWaitS) * 1000);
        double reset = Num(a.RateReset) * 1000;
        return reset > 0 && reset < nowMs + MaxWaitS * 1000.0 ? (long)reset : nowMs + 3_600_000;
    }

    /// No answer may put the next check off for longer than a day.
    const int MaxWaitS = 86_400;

    static double Num(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : 0;

    static string Clock(long ms, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone).ToString("HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>When the next look is due.</summary>
public sealed record UpdatePace(TimeSpan First, TimeSpan Every)
{
    public static readonly UpdatePace Normal = new(TimeSpan.FromMinutes(2), TimeSpan.FromHours(6));

    /// After a failure, after waking, and while something full screen is in the way.
    public static readonly TimeSpan Retry = TimeSpan.FromMinutes(30);
    /// Turned on again, and after a game.
    public static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);
    /// Waking up: the network is not there in the first seconds.
    public static readonly TimeSpan AfterWake = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Least = TimeSpan.FromSeconds(1);

    public static TimeSpan AtLeast(TimeSpan t) => t < Least ? Least : t;

    public TimeSpan After(UpdateView v, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(v);
        if (v.Status != UpdateStatus.Error) return AtLeast(Every);
        if (v.RetryAt is { } at) return TimeSpan.FromMilliseconds(Math.Max(60_000, at - nowMs));
        return Retry;
    }
}
