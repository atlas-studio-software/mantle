using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Toasts;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Updates;

// The BANNER half of lib/features/updates.js for an installed copy: the offer to install a new version or, where Mantle cannot,
// to download it; what its buttons do, "Later", the download, what came of an update, and the tray's words.
// One banner, one key. Calls and answers belong on the host thread, like OwnBanners'.

/// <summary>"Later", kept across restarts. Save answers why it could not be kept, or null.</summary>
public interface IUpdateLater
{
    (string? Tag, double UntilMs) Get();
    Task<string?> SaveAsync(string? tag, double untilMs);
}

/// <summary>How a release that is out can get here.</summary>
/// <param name="Can">Mantle can install it: "Update now".</param>
/// <param name="Auto">Mantle installs updates by itself.</param>
/// <param name="ByHand">Why Mantle gave this version up, for the offer to download it.</param>
/// <param name="Waited">Its installer has waited for days for a quiet moment.</param>
/// <param name="Held">Why Mantle cannot install it now, when that does not pass by itself: a card offers the download instead.</param>
public sealed record UpdateRoad(bool Can = false, bool Auto = false, string? ByHand = null, bool Waited = false, string? Held = null)
{
    public bool Itself => Can && Auto;
}

public static class UpdateCards
{
    /// What every refusal of "Update now" begins with; the card has it as its title.
    public const string NotUpdated = "Mantle was not updated: ";
    /// How long "Mantle was updated" stays.
    public const int UpdatedMs = 15_000;

    internal static string NoDot(string s) => s.Trim().TrimEnd('.');
    static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    static readonly OwnButtonPost Later = new("later", "Later"), Ok = new("ok", "OK"), New = new("page", "What's new");
    static OwnBannerPost Card(string title, string body, string? detail, string tone, params OwnButtonPost[] actions) =>
        new(title, body, detail, "Mantle", tone, null, actions);

    /// What the installer does, true for a copy it made and for any other: it only closes and replaces the Mantle in its own folder.
    const string Run = "It closes Mantle, installs the new version and starts it again. If you run Mantle from another folder, quit that one first.";

    /// How to update by hand: the detail of an offer Mantle has no link for.
    public static string Steps(UpdateView v)
    {
        ArgumentNullException.ThrowIfNull(v);
        string from = v.Download ?? (v.Page is { } page ? $"the release page: {page}" : "the Mantle release page on GitHub");
        return $"1. Download {UpdateSource.Installer} from {from}\n2. Run it. {Run}";
    }

    /// The card for a release that is out.
    /// <param name="byHand">Why Mantle does not install this one by itself any more; null: there is nothing to say about that.</param>
    public static OwnBannerPost Offer(UpdateView v, string? byHand = null)
    {
        ArgumentNullException.ThrowIfNull(v);
        string tag = v.Tag ?? "the new version", named = !string.IsNullOrEmpty(v.Name) && v.Name != tag ? NoDot(v.Name) + ". " : "", title = $"Mantle {tag} is out";
        if (byHand is not null) named += $"Mantle did not install it by itself: {NoDot(byHand)}. ";
        if (v.Download is not null)
            return Card(title, $"{named}Download {UpdateSource.Installer} and run it. {Run}",
                null, "info", v.Page is null ? [new("download", "Download", true), Later] : [new("download", "Download", true), new("page", "Release page"), Later]);
        string why = NoDot(string.IsNullOrWhiteSpace(v.DownloadWhy) ? $"the {tag} release has no {UpdateSource.Installer} yet" : v.DownloadWhy);
        string body = $"{named}Mantle cannot link the installer because {why}.";
        return v.Page is not null
            ? Card(title, body + " Open the release page to see the release on GitHub.", null, "info", new("page", "Open release page", true), Later)
            : Card(title, body + " To update by hand:", Steps(v), "info", Later);
    }

    /// <summary>A release Mantle can install, with "Update now".</summary>
    /// <param name="waited">The card that comes by itself after days without a quiet moment.</param>
    public static OwnBannerPost Install(UpdateView v, bool auto, bool waited = false)
    {
        ArgumentNullException.ThrowIfNull(v);
        string tag = v.Tag ?? "the new version";
        OwnButtonPost now = new("update", "Update now", true);
        return Card(waited ? $"Mantle {tag} is ready to install" : $"Mantle {tag} is out",
            waited ? "It has waited 3 days for a moment when nobody uses the PC. It closes Mantle and starts it again, which takes about a minute."
                : $"{(auto ? "Mantle installs it by itself when nobody is using the PC." : "Mantle can install it now.")} It closes and starts again, which takes about a minute.",
            null, "info", v.Page is null ? [now, Later] : [now, New, Later]);
    }

    public static OwnBannerPost Fetching(string tag) => Card($"Mantle {tag} is being downloaded", "Mantle closes when it is done and starts again.", null, "info");

    /// <param name="why">The words <c>updates.update</c> answers with.</param>
    public static OwnBannerPost Failed(string why)
    {
        ArgumentNullException.ThrowIfNull(why);
        return Card("Mantle was not updated", Capital(NoDot(why.StartsWith(NotUpdated, StringComparison.Ordinal) ? why[NotUpdated.Length..] : why)) + ".", null, "error", Ok);
    }

    public static OwnBannerPost Updated(string to) => Card($"Mantle was updated to {to}", "", null, "ok", New, Ok) with { LifeMs = UpdatedMs };

    public static OwnBannerPost RolledBack(string from, string to) => Card($"Mantle {to} did not start",
        $"{from} was put back and works as before. Mantle does not try this version by itself again.", null, "error", Ok);

    /// <param name="page">Where all releases are: the one that did not start is not the one to send somebody to.</param>
    public static OwnBannerPost Broken(string from, string to, string why, string page) => Card($"Mantle {to} did not start",
        $"{from} could not be put back: {NoDot(why)}. To install Mantle by hand:", Steps(new UpdateView(UpdateStatus.Idle, "", Page: page)), "error", Ok);

    public static OwnBannerPost LinkFailed(bool download, string tag, string reason, string? link) => Card($"Mantle could not open the {(download ? "download" : "release page")} for {tag}",
        $"{Capital(NoDot(reason))}.{(string.IsNullOrEmpty(link) ? "" : " Open the link below in a browser yourself.")}", link, "error", Ok);
}

/// <summary>The one card about updates on the screen, and its buttons.</summary>
/// <param name="update">"Update now": null once the installer was started, otherwise why not.</param>
/// <param name="here">The installer of the release that is out is here already, or runs.</param>
public sealed class UpdateBanners(OwnBanners banners, IUpdateLater later, Func<string, Task<string?>> open, IToastClock clock, Action<string>? log = null,
    Func<Task<string?>>? update = null, Func<bool>? here = null) : IDisposable
{
    public const string Key = "updates";
    public const double LaterMs = 24 * 60 * 60 * 1000;

    readonly Action<string> _log = log ?? (_ => { });
    UpdateView? _view;
    UpdateRoad _road = new();
    string? _wanted;                 // the release whose card somebody asked for: it stays although Mantle installs that one by itself
    string? _updating;               // "Update now" was pressed on a card for this one, and its end is still open
    string _page = "", _pageTag = "";   // the release behind "Mantle was updated"
    IDisposable? _life;
    bool _stopped;

    /// The kind of card that is up (null: none), for the state and the tests: "offer" (to download), "install", "waited",
    /// "fetching", "updated", or one that says what went wrong: "link-failed", "failed", "rolled-back", "broken".
    public string? Posted { get; private set; }
    /// The tray's row while a release is on offer; it stays through "Later", and pressing it is <see cref="ShowAgain"/>.
    public string? TrayRow => _view is { Status: UpdateStatus.Available, Tag: { } t } ? $"Update Mantle to {t}…" : null;
    string Tag => _view?.Tag ?? "the new version";
    bool Offers => Posted is "offer" or "install" or "waited";
    /// A card only its reader takes away.
    bool Stays => _updating is not null || Posted is "failed" or "rolled-back" or "broken";

    void Post(string kind, OwnBannerPost card, Action? drawn = null)
    {
        if (_stopped) return;
        // "Updated" goes by itself after its time, which begins when it is drawn: it never shares its place on the page with another card
        if (Posted is not null && (kind == "updated" || Posted == "updated")) banners.Drop(Key);
        _life?.Dispose();
        _life = null;
        Posted = kind;
        banners.Post(Key, card, OnAction, drawn);
    }

    void Drop()
    {
        _life?.Dispose();
        (_life, Posted, _wanted) = (null, null, null);
        banners.Drop(Key);
    }

    /// The checks were turned off: no offer any more. What went wrong stays until it is read, and an "Update now" goes on.
    public void Off()
    {
        _view = null;
        if (Offers || Posted == "link-failed") Drop();
    }

    /// <summary>A check came back, or how the release can get here has changed.</summary>
    public void Show(UpdateView v, bool asked = false, UpdateRoad? road = null)
    {
        ArgumentNullException.ThrowIfNull(v);
        if (_stopped) return;
        (_view, _road) = (v, road ?? new());
        if (Stays || (Posted is "link-failed" or "updated" && !asked)) return;   // the reason stays until it is read; the offer comes after "updated"
        if (v.Status != UpdateStatus.Available || v.Tag is null) { if (Posted is not (null or "updated")) Drop(); return; }
        if (_road.Itself && !_road.Waited)
        {
            if (_wanted == v.Tag && (Posted == "install" || (Posted == "offer" && _road.Held is not null))) Offer(v);
            else if (Posted is not (null or "updated")) Drop();
            return;
        }
        if (!asked && later.Get() is var l && l.Tag == v.Tag && clock.NowMs < l.UntilMs) return;
        Offer(v);
    }

    void Offer(UpdateView v)
    {
        if (!_road.Can || _road.Held is not null) Post("offer", UpdateCards.Offer(v, _road.ByHand ?? _road.Held));
        else if (_road is { Itself: true, Waited: true }) Post("waited", UpdateCards.Install(v, true, true));
        else Post("install", UpdateCards.Install(v, _road.Auto));
    }

    /// The tray's row was pressed: the card comes back whatever "Later" said, also when Mantle installs the release by itself.
    public (bool Ok, string? Reason) ShowAgain(UpdateRoad? road = null)
    {
        if (_view is not { Status: UpdateStatus.Available } v) return (false, _view?.Reason ?? UpdateView.Idle.Reason);
        if (_updating is { } tag)
        {
            if (here?.Invoke() == true) return (false, $"Mantle {tag} is being installed");
            Post("fetching", UpdateCards.Fetching(tag));
            return (true, null);
        }
        (_road, _wanted) = (road ?? _road, v.Tag);
        Offer(v);
        return (true, null);
    }

    /// <summary>What became of the update before this start. A refused one and one that was cut off are in the log only: Mantle tries again, and the offer says why when it stops trying.</summary>
    public void After(UpdateAfter a, UpdateSource from)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(from);
        if (a.Was is not { } w) return;
        switch (a.Kind)
        {
            case UpdateOutcome.Updated when !Stays && Posted != "link-failed":
                (_page, _pageTag) = (from.PageOf(w.Tag), w.Tag);
                Post("updated", UpdateCards.Updated(w.To), () => { if (Posted == "updated") _life = clock.Later(UpdateCards.UpdatedMs, () => Gone()); });
                break;
            case UpdateOutcome.RolledBack: Post("rolled-back", UpdateCards.RolledBack(w.From, w.To)); break;
            case UpdateOutcome.Broken: Post("broken", UpdateCards.Broken(w.From, w.To, a.Why ?? "no reason was given", from.Releases)); break;
        }
    }

    /// "Mantle was updated" goes; an offer that came meanwhile is next.
    OwnAnswer Gone()
    {
        Drop();
        if (_view is { } v) Show(v, road: _road);
        return new(Keep: Posted is not null);
    }

    async Task<OwnAnswer?> OnAction(string action)
    {
        switch (action)
        {
            case "update": return UpdateNow();
            case "download": return await OpenLink(_view?.Download, Tag, true);
            case "page": return Posted == "updated" ? await OpenLink(_page, _pageTag, false) : await OpenLink(_view?.Page, Tag, false);
            case "later": return await Later();
            case "ok" or "close":
                if (Offers) return await Later();
                if (Posted == "updated") return Gone();
                Posted = null;
                return new(Keep: false);
            default: return new(Keep: true);
        }
    }

    // ---- "Update now" on a card

    /// Answers at once: the download takes as long as it takes.
    OwnAnswer UpdateNow()
    {
        if (_updating is null && update is not null)
        {
            _updating = Tag;
            if (here?.Invoke() == true) Drop();   // nothing to download: Mantle closes in a moment
            else Post("fetching", UpdateCards.Fetching(_updating));
            _ = Updating(update);
        }
        return new(Keep: Posted is not null);
    }

    async Task Updating(Func<Task<string?>> run)
    {
        string? why;
        try { why = await run(); }
        catch (Exception e)
        {
            _log($"\"Update now\" broke ({PlatformWords.Kind(e)})");
            why = "something went wrong inside Mantle";
        }
        if (why is not null) Failed(why);
    }

    /// The "Update now" somebody pressed on a card ended without an update, also minutes after the installer was started.
    public void Failed(string why)
    {
        if (_updating is null) return;
        _updating = null;
        Post("failed", UpdateCards.Failed(why));
    }

    async Task<OwnAnswer> Later()
    {
        string? tag = _view?.Tag;
        (Posted, _wanted) = (null, null);
        if (await later.SaveAsync(tag, clock.NowMs + LaterMs) is { } why) _log("\"Later\" was not saved (" + why + "), so the offer comes back at the next check");
        return new(Keep: Posted is not null);   // a newer one was offered while it was saved
    }

    async Task<OwnAnswer?> OpenLink(string? link, string tag, bool download)
    {
        string? from = Posted, why;
        if (link is null || !Regex.IsMatch(link, @"^https://\S+\z", RegexOptions.IgnoreCase))
            why = $"the {(download ? "installer" : "release page")} link is {(string.IsNullOrEmpty(link) ? "missing" : "not a secure web link")}";
        else
            try { why = await open(link); } catch (Exception e) { why = $"Windows could not open the link ({PlatformWords.Why(e)})"; }
        if (why is not null) _log($"the {(download ? "download" : "release page")} was not opened");
        if (Stays) return new(Keep: Posted is not null);   // pressed on, or something went wrong, while the browser was asked
        if (why is null)
            return from == "offer" ? await Later() : from == "updated" && Posted == from ? Gone() : new(Keep: Posted is not null);   // who read what is new may still press "Update now"
        Post("link-failed", UpdateCards.LinkFailed(download, tag, why, string.IsNullOrEmpty(link) ? _view is { } v ? UpdateCards.Steps(v) : null : link));
        return new(Keep: true);
    }

    public void Dispose()
    {
        if (_stopped) return;
        Drop();
        _stopped = true;
    }
}
