using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Toasts;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Updates;

// The BANNER half of lib/features/updates.js for an installed copy: the offer, what its buttons do, "Later", and the tray's
// words. The Electron Mantle's other cards (progress, a failed update, a version that did not start) belong to a copy that
// updates itself from git, which this one never does: they are gone (docs/lanes/updates.md).
// One banner, one key. Calls and answers belong on the host thread, like OwnBanners'.

/// <summary>"Later", kept across restarts. Save answers why it could not be kept, or null.</summary>
public interface IUpdateLater
{
    (string? Tag, double UntilMs) Get();
    Task<string?> SaveAsync(string? tag, double untilMs);
}

public static class UpdateCards
{
    internal static string NoDot(string s) => s.Trim().TrimEnd('.');
    static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    static readonly OwnButtonPost Later = new("later", "Later"), Ok = new("ok", "OK");
    static OwnBannerPost Card(string title, string body, string? detail, string tone, params OwnButtonPost[] actions) =>
        new(title, body, detail, "Mantle", tone, null, actions);

    /// How to update by hand: the detail of an offer Mantle has no link for.
    public static string Steps(UpdateView v)
    {
        ArgumentNullException.ThrowIfNull(v);
        string from = v.Download ?? (v.Page is { } page ? $"the release page: {page}" : "the Mantle release page on GitHub");
        return $"1. Download {UpdateSource.Installer} from {from}\n2. Run it: it asks Mantle to put Windows back and quit, installs the update, and starts Mantle again.";
    }

    /// The card for a release that is out.
    /// <param name="byHand">Why Mantle does not install this one by itself any more; null: there is nothing to say about that.</param>
    public static OwnBannerPost Offer(UpdateView v, string? byHand = null)
    {
        ArgumentNullException.ThrowIfNull(v);
        string tag = v.Tag ?? "the new version", named = !string.IsNullOrEmpty(v.Name) && v.Name != tag ? NoDot(v.Name) + ". " : "", title = $"Mantle {tag} is out";
        string installed = $"{named}This copy was installed with {UpdateSource.Installer}";
        if (byHand is not null) installed = $"{named}Mantle did not install it by itself: {NoDot(byHand)}. This copy was installed with {UpdateSource.Installer}";
        if (v.Download is not null)
            return Card(title, $"{installed}. Download the new installer and run it: it asks Mantle to put Windows back and quit, installs the update and starts Mantle again.",
                null, "info", v.Page is null ? [new("download", "Download", true), Later] : [new("download", "Download", true), new("page", "Release page"), Later]);
        string why = NoDot(string.IsNullOrWhiteSpace(v.DownloadWhy) ? $"the {tag} release has no {UpdateSource.Installer} yet" : v.DownloadWhy);
        string body = $"{installed}, but Mantle cannot link the installer because {why}.";
        return v.Page is not null
            ? Card(title, body + " Open the release page to see the release on GitHub.", null, "info", new("page", "Open release page", true), Later)
            : Card(title, body + " To update by hand:", Steps(v), "info", Later);
    }

    public static OwnBannerPost LinkFailed(bool download, string tag, string reason, string? link) => Card($"Mantle could not open the {(download ? "download" : "release page")} for {tag}",
        $"{Capital(NoDot(reason))}.{(string.IsNullOrEmpty(link) ? "" : " Open the link below in a browser yourself.")}", link, "error", Ok);
}

/// <summary>The one card about updates on the screen, and its buttons.</summary>
public sealed class UpdateBanners(OwnBanners banners, IUpdateLater later, Func<string, Task<string?>> open, IToastClock clock, Action<string>? log = null) : IDisposable
{
    public const string Key = "updates";
    public const double LaterMs = 24 * 60 * 60 * 1000;

    readonly Action<string> _log = log ?? (_ => { });
    UpdateView? _view;
    string? _byHand;
    bool _stopped;

    /// The kind of card that is up (null: none), for the state and the tests: "offer" or "link-failed".
    public string? Posted { get; private set; }
    /// The tray's row while a release is on offer; it stays through "Later", and pressing it is <see cref="ShowAgain"/>.
    public string? TrayRow => _view is { Status: UpdateStatus.Available, Tag: { } t } ? $"Update Mantle to {t}…" : null;
    string Tag => _view?.Tag ?? "the new version";

    void Post(string kind, OwnBannerPost card) { if (_stopped) return; Posted = kind; banners.Post(Key, card, OnAction); }

    /// Take the card away (the switch was turned off, or the release is gone).
    public void Drop() { Posted = null; banners.Drop(Key); }

    /// <summary>A check came back.</summary>
    /// <param name="itself">Mantle installs this release by itself: no offer.</param>
    /// <param name="byHand">Why it does not any more, for the offer.</param>
    public void Show(UpdateView v, bool asked = false, bool itself = false, string? byHand = null)
    {
        ArgumentNullException.ThrowIfNull(v);
        if (_stopped) return;
        (_view, _byHand) = (v, byHand);
        if (Posted == "link-failed" && !asked) return;   // the reason stays until it is read
        if (v.Status != UpdateStatus.Available || v.Tag is null || itself) { if (Posted is not null) Drop(); return; }
        if (!asked && later.Get() is var l && l.Tag == v.Tag && clock.NowMs < l.UntilMs) return;
        Post("offer", UpdateCards.Offer(v, byHand));
    }

    /// The tray's row was pressed: the offer comes back whatever "Later" said.
    public (bool Ok, string? Reason) ShowAgain()
    {
        if (_view is not { Status: UpdateStatus.Available } v) return (false, _view?.Reason ?? UpdateView.Idle.Reason);
        Show(v, true, byHand: _byHand);
        return (true, null);
    }

    async Task<OwnAnswer?> OnAction(string action)
    {
        switch (action)
        {
            case "download" or "page": return await OpenLink(action == "download");
            case "later": return await Later();
            case "ok" or "close":
                if (Posted == "offer") return await Later();
                Posted = null;
                return new(Keep: false);
            default: return new(Keep: true);
        }
    }

    async Task<OwnAnswer> Later()
    {
        string? tag = _view?.Tag;
        Posted = null;
        if (await later.SaveAsync(tag, clock.NowMs + LaterMs) is { } why) _log("\"Later\" was not saved (" + why + "), so the offer comes back at the next check");
        return new(Keep: Posted is not null);   // a newer one was offered while it was saved
    }

    async Task<OwnAnswer?> OpenLink(bool download)
    {
        string? link = download ? _view?.Download : _view?.Page, why;
        string tag = Tag;
        if (link is null || !Regex.IsMatch(link, @"^https://\S+\z", RegexOptions.IgnoreCase))
            why = $"the {(download ? "installer" : "release page")} link is {(string.IsNullOrEmpty(link) ? "missing" : "not a secure web link")}";
        else
            try { why = await open(link); } catch (Exception e) { why = $"Windows could not open the link ({PlatformWords.Why(e)})"; }
        if (why is null) return await Later();
        _log($"the {(download ? "download" : "release page")} was not opened");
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
