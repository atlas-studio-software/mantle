using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Google Calendar on Date &amp; time (ui/settings/sections/time.js, gcalGroup). Not a page: Date &amp; time puts
/// <see cref="Status"/> among its reads and <see cref="Groups"/> at its end. The account and the calendars' names are shown
/// here and nowhere else; a calendar's row id is a hash, because the main calendar's own id is the account's address.</summary>
public static class CalendarGroup
{
    const string P = "time.datetime.gcal", Name = "gcal";

    /// The part's own state, again at each of its pushes, and every half minute so "3 min ago" stays true. A part that does
    /// not answer is a state to show, not a page that failed.
    public static Read Status => new(Name, async p =>
        await p.Road.CommandAsync("gcal.status", new JsonObject()).ConfigureAwait(true) is { Ok: true } r ? r : Reading.Good(JsonDocument.Parse("""{"absent":true}""").RootElement))
    { On = ["gcal.status"], Every = TimeSpan.FromSeconds(30) };

    public static IReadOnlyList<GroupDef> Groups =>
    [
        new("Google Calendar",
            new StatusRow(P, "Google Calendar") { From = Name, Keywords = "google calendar gcal events agenda sync connect account", Show = r => State(r[Name]) },
            new ButtonRow(P + ".signin", "Sign in with Google")
            {
                Text = "Sign in with Google", Tone = Tone.Info, Keywords = "google calendar sign in connect login account",
                Write = Write.Command("gcal.signIn", _ => new()) with { Reads = [Name] },
                Show = r => Running(r) is not { } s || (s.Yes("signedIn") && !s.Yes("needsSignIn")) ? Look.Hide : new Look
                {
                    Text = s.Yes("signingIn") ? "Waiting for your browser…" : "Sign in with Google",
                    Help = s.Yes("client") ? "Opens Google's sign-in page in your default browser" : "Choose your Google client file first (below)",
                    Disabled = !s.Yes("client") || s.Yes("signingIn") || !s.Yes("canEncrypt"),
                },
            },
            new StatusRow(P + ".synced", "Last synced")
            {
                SearchLabel = "Google Calendar last synced", Keywords = "google calendar sync status offline",
                Show = r => Running(r) is not { } s || !s.Yes("signedIn") ? Look.Hide : new Look
                {
                    Value = s.Num("syncedAt") is { } at and > 0 ? Ago(at) : s.Yes("syncing") ? "Syncing now…" : "Not yet",
                    Tone = s.Has("error") ? Tone.Warn : Tone.Ok,
                    Reason = s.Has("error") && !s.Yes("needsSignIn") ? Say.Cap(Here(s.Some("error.reason") ?? "the last sync did not finish")) : null,
                },
            }),
        GroupDef.Live(P + ".cals", Name, Calendars, "Your calendars"),
        new((string?)null,
            new ButtonRow(P + ".signout", "Sign out")
            {
                Text = "Sign out", Help = "Ends Mantle's access at Google and deletes the sign-in and the cached events from this PC",
                SearchLabel = "Sign out of Google Calendar", Keywords = "google calendar sign out disconnect revoke",
                Write = Write.Command("gcal.signOut", _ => new()) with { Reads = [Name] },
                Show = r => Running(r) is { } s && s.Yes("signedIn") ? new Look() : Look.Hide,
            },
            new ButtonRow(P + ".client", "Google client file")
            {
                Text = "Choose Google client file…", SearchLabel = "Choose Google client file", Keywords = "google cloud oauth client json desktop app credentials",
                Write = Write.Command("gcal.pickClient", _ => new()) with { Reads = [Name] },
                Show = r => Running(r) is not { } s ? Look.Hide : new Look
                {
                    Help = s.Yes("client") ? "A Desktop app client is saved on this PC, encrypted" : "The JSON you downloaded for your \"Desktop app\" client in Google Cloud",
                    Reason = s.Some("clientReason"),
                },
            }),
    ];

    /// Null until it answered, and while the part is off or not there: then only the first row is drawn.
    static Reading? Running(Readings r) => r[Name] is { Ok: true } s && !s.Yes("absent") && !s.No("enabled") ? s : null;

    static Look State(Reading s)
    {
        if (s.Yes("absent"))
            return new Look { Value = "Off", Reason = "Mantle's Google Calendar part is not running, so nothing can be connected (it may be turned off in Mantle's tray menu)" };
        if (s.No("enabled")) return new Look { Value = "Off", Reason = "Turned off in Mantle's tray menu: the clock's calendar shows no Google events" };
        bool ended = s.Yes("needsSignIn"), signedIn = s.Yes("signedIn");
        var who = s.Some("account");
        return new Look
        {
            Value = signedIn && ended ? "Sign-in ended" + (who is null ? "" : $" ({who})") : signedIn ? who is null ? "Signed in" : "Signed in as " + who : "Not connected",
            Tone = signedIn && !ended ? Tone.Ok : Tone.Info,
            Help = "Read-only: your events show in the clock's calendar; Mantle never changes them",
            Reason = ended ? Here(s.Some("error.reason") ?? "Google ended Mantle's sign-in; sign in again")
                : s.Yes("canEncrypt") ? null : "Windows encryption (DPAPI) is not available, so Mantle will not store a Google sign-in",
        };
    }

    static IEnumerable<GroupDef> Calendars(Readings r)
    {
        if (Running(r) is not { } s || !s.Yes("signedIn")) return [];
        var all = s.List("calendars");
        if (all.Count > 0)
            return
            [
                new((string?)null, [.. all.Select(c =>
                {
                    string id = c.Text("id") ?? "";
                    bool on = c.Yes("on");
                    return new ToggleRow($"{P}.cal.{Perso.KeyOf(id)}", c.Text("name") ?? "")
                    {
                        Help = c.Yes("primary") ? "Your main calendar" : null, Show = _ => Look.Of(on),
                        Write = Write.Command("gcal.setCalendar", v => new() { ["calendar"] = id, ["on"] = v.On }) with { Reads = [Name] },
                    };
                })]),
            ];
        return s.Yes("needsSignIn") || !s.Has("syncedAt") ? []
            : [new((string?)null, new StatusRow(P + ".cal.none", "Calendars")
            {
                Show = _ => new Look { Value = "None", Tone = Tone.Info, Reason = "This Google account has no calendars Mantle can read, so the clock's calendar shows no events" },
            })];
    }

    /// Reasons are written for the clock's flyout ("... in Settings"); here they already are in Settings.
    static string Here(string why) => why.TrimEnd('.').EndsWith(" in Settings", StringComparison.Ordinal) ? why.TrimEnd('.')[..^" in Settings".Length] : why;

    static string Ago(double at)
    {
        double s = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - at) / 1000, m = s / 60, h = m / 60;
        return s < 60 ? "just now" : m < 60 ? $"{Math.Round(m)} min ago" : h < 48 ? $"{Math.Round(h)} h ago" : $"{Math.Round(h / 24)} days ago";
    }
}
