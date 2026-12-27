using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > Notifications (system.js renderNotifications): Windows' own switches, Mantle's panels and banners, and every sender.</summary>
[PageOf("system")]
public static class NotificationsPage
{
    static readonly TimeSpan Pace = TimeSpan.FromSeconds(10);
    const string Id = "system.notifications.", Banners = "notifications.banners";
    const string PrivacyUri = "ms-settings:privacy-notifications";

    public static PageDef Page => new("notifications", "Notifications")
    {
        Order = 30, Icon = "notifications", Help = "Alerts from apps and system, Do not disturb, Focus", Replaces = ["notifications"],
        Reads =
        [
            Read.Verb("notify", "sysnotify.get", 20000) with { Every = Pace },
            SystemRows.Mantle with { Every = Pace },
            Read.Command("banners", "toasts.state") with { Every = Pace, On = ["settings.changed"] },
        ],
        Groups =
        [
            new("Notifications",
                Global("toasts", "Notifications", "Get notifications from apps and other senders") with
                    { Keywords = "toasts banners alerts", Uris = ["ms-settings:notifications"] },
                new ToggleRow("notifications.dnd", "Do not disturb")
                {
                    From = "notify", Help = "Banners are silenced; priority notifications still come through",
                    Show = r => Part(r["notify"], "dnd", "on"),
                    Write = Write.Verb("sysnotify.dnd", v => new JsonObject { ["on"] = v.On }, a => a.Value("on")),
                    Keywords = "quiet hours focus assist silence", Uris = ["ms-settings:quiethours"],
                },
                SystemRows.Tells(Id + "rules", "Turn on Do not disturb automatically", "notify", "This setting",
                    n => Look.Of(PlainWords.Of(n.Text("rules.why")) ?? "—"))),
            new("Focus",
                new ChoiceRow(Id + "focusLength", "Focus session length")
                {
                    Style = ChoiceStyle.Dropdown, Start = 30, Write = Write.Keep(),
                    Options = new[] { 15, 20, 25, 30, 45, 60, 90, 120, 180, 240 }.Select(m => new Option(m, Length(m))).ToArray(),
                },
                new ToggleRow(Id + "focus", "Focus session")
                {
                    From = "notify", Help = "Turns on Do not disturb and hides badges for the length above",
                    Show = r => Part(r["notify"], "focus", "active"),
                    Write = Write.Verb("sysnotify.focus", (p, v) => v.On
                        ? new JsonObject { ["on"] = true, ["minutes"] = (int)(p.Readings.ValueOf(Id + "focusLength").Number ?? 30) }
                        : new JsonObject { ["on"] = false }, a => a.Value("active")),
                    Keywords = "focus timer concentrate", Uris = ["ms-settings:focus"],
                }),
            new("Sounds and lock screen",
                Global("sound", "Allow notifications to play sounds") with { Keywords = "sound chime" },
                Global("lockScreen", "Show notifications on the lock screen") with { Keywords = "lock screen" },
                Global("criticalLock", "Show reminders and incoming calls on the lock screen")),
            new("Mantle",
                SystemRows.Switcher("notifications.panels", "winKeys", "Mantle's notification and quick settings panels",
                    "Win+N opens the notification center and Win+A quick settings, both drawn by Mantle", "Mantle's switches") with
                    { SearchLabel = "Mantle's notification panel", Keywords = "win+n win+a quick settings" },
                new ToggleRow(Banners, "Show notifications in Mantle's style")
                {
                    // the switch lives on Mantle's features, not on the banners: a feature that is off answers nothing
                    From = "mantle", ReadLead = "Mantle's banners",
                    Help = "New notifications pop up as Mantle banners; Windows' own pop-up is turned off for each app and put back when Mantle stops",
                    Show = r => SystemRows.FeatureOf(r, "toasts") is { } f ? Look.Of(f.Yes("enabled")) : Look.Off("Mantle's toasts feature is not installed") with { Value = false },
                    Write = Write.Feature("toasts") with { Reads = ["banners"], AgainMs = [400] },
                    Keywords = "toasts pop-ups popups banners style theme",
                },
                new StatusRow(Banners + ".state", "Mantle's banners now") { Start = "Reading…", Show = r => Ready(r) ? BannersNow(r) : null },
                new StatusRow(Banners + ".status", "Notification status") { Help = "Reading…", Show = r => Ready(r) ? BannersWhy(r) : null },
                new ButtonRow(Banners + ".access", "Notification access")
                {
                    Help = "Mantle can only show banners once Windows lets it read notifications", Text = "Open Windows' setting",
                    Show = r => r["banners"].Yes("on") && !r["banners"].Yes("accessOk") ? new Look() : Look.Hide,
                    Write = WriteMore.WindowsPage(p => p.Readings["banners"].Text("fixUri") ?? PrivacyUri),
                }),
            new("Notifications from apps and other senders",
                new NoteRow(Id + "appsNote", "Sound and lock screen per app are Windows-only; see each app's note"),
                new NoteRow(Id + "appsWhy", "") { Tone = Tone.Warn, Show = r => NoApps(r) is { } why ? new Look { Label = PlainWords.Of(why) } : Look.Hide },
                new ListRow(Id + "apps", "Apps")
                {
                    From = "notify", ReadLead = "The list of apps", Empty = "No app has sent a notification yet",
                    SearchLabel = "Notifications from apps", Keywords = "per app banners priority senders",
                    Show = r => NoApps(r) != null ? Look.Hide : new Look
                    {
                        Items = r["notify"].List("apps").Where(a => a.Text("app") is { Length: > 0 }).OrderBy(NameOf, StringComparer.CurrentCultureIgnoreCase).Select(Item).ToArray(),
                    },
                    Act = (item, action) => SetApp(item.Key, action),
                }),
        ],
    };

    // ---- Windows' own switches ----
    static ToggleRow Global(string key, string label, string? help = null) => new(Id + key, label)
    {
        From = "notify", Help = help, Show = r => Part(r["notify"], "globals." + key, "on"),
        Write = Write.Verb("sysnotify.set", v => new JsonObject { ["key"] = key, ["on"] = v.On }, a => a.Value("on")),
    };
    static Look Part(Reading n, string path, string value)
    {
        var p = n.At(path);
        if (!p.Has(value)) return Look.Off("This setting could not be read: " + (p.Text("why") ?? "Windows did not report it"));
        return p.No("writable") ? Look.Off(p.Text("why") ?? SystemRows.NoWhy) with { Value = p.Yes(value) } : Look.Of(p.Yes(value));
    }
    static string Length(int minutes) => minutes < 60 ? $"{minutes} minutes" : minutes == 60 ? "1 hour" : FormattableString.Invariant($"{minutes / 60.0} hours");

    // ---- Mantle's banners ----
    static bool Ready(Readings r) => !r["banners"].IsWaiting && !r["mantle"].IsWaiting;
    /// Off by choice, told apart from "not running": the banners themselves cannot say it, a feature that is off answers nothing.
    static bool IsOff(Readings r) => r["banners"].Ok ? !r["banners"].Yes("on") : SystemRows.FeatureOf(r, "toasts") is { } f && !f.Yes("enabled");
    const string NoAccess = "Windows is not letting Mantle read notifications, so Windows keeps showing its own pop-ups";
    static string Fail(Readings r) => SystemRows.Could("Mantle's banners", r["banners"]);

    static Look BannersNow(Readings r)
    {
        var t = r["banners"];
        if (IsOff(r)) return Now("Off", "Windows shows its own pop-ups", Tone.Info);
        if (!t.Ok) return Now("Not running", "Windows shows its own pop-ups. " + Fail(r), Tone.Warn);
        if (!t.Yes("accessOk")) return Now("Waiting for access", t.Text("accessWhy") ?? NoAccess, Tone.Warn);
        if (t.Text("reason") is { Length: > 0 } why) return Now("Needs a look", why, Tone.Warn);
        var quiet = t.Text("quiet") is { Length: > 0 } q ? $" The last one waited because {q}." : "";
        return t.Num("covered") is > 0 and var n
            ? Now("On for " + Say.Plural((int)n, "app"), "Mantle shows their pop-ups; Windows' own are off for them and come back when Mantle stops." + quiet, Tone.Ok)
            : Now("On", "Mantle shows the pop-ups; an app is covered from its first notification on." + quiet, Tone.Ok);
    }
    static Look Now(string value, string help, Tone tone) => new() { Value = value, Help = PlainWords.Of(help), Tone = tone };

    /// Which banners show and why, on one line: quiet words, or the warning line when it needs a look.
    static Look BannersWhy(Readings r)
    {
        var t = r["banners"];
        var (line, why, warn) =
            t.Ok && t.Text("status.line") is { Length: > 0 } said ? (said, t.Text("status.why"), t.Text("status.tone") == "warn")
            : IsOff(r) ? ("Banners: Windows' own", "Mantle's style is off", false)
            : !t.Ok ? ("Banners: Windows' own", "Mantle's banners are not running; " + Fail(r), true)
            : !t.Yes("accessOk") ? ("Banners: Windows' own", t.Text("accessWhy") ?? NoAccess, true)
            : t.Text("reason") is { Length: > 0 } bad ? ("Banners: Windows' own", bad, true)
            : ("Banners: Mantle", null, false);
        why = PlainWords.Of(why)?.Trim().TrimEnd('.', ' ');
        var text = string.IsNullOrEmpty(why) ? line : $"{line} ({why})";
        return warn ? new Look { Help = "", Reason = text } : new Look { Help = text };
    }

    // ---- the senders ----
    static string NameOf(Reading a) => a.Text("name") is { Length: > 0 } n ? n : a.Text("app") ?? "";
    /// Why there is no list: said instead of "no app has sent one yet", which would be a guess.
    static string? NoApps(Readings r) => r["notify"].Ok && r["notify"].List("apps").Count == 0 && r["notify"].Text("appsWhy") is { Length: > 0 } why ? why : null;
    static string Priority(Reading a) => a.Num("priority") switch { 0 => "Normal", 1 => "High", 99 => "Top", null => "unknown", _ => a.Value("priority").ToString() };

    static ListItem Item(Reading a)
    {
        bool on = a.Yes("enabled"), banner = a.Yes("banner"), center = a.Yes("center");
        var bits = new List<string> { Say.OnOff(on), banner ? "banners" : "no banners", center ? "in notification center" : "not in notification center", "priority " + Priority(a) };
        if (a.Has("sound")) bits.Add($"sound {(a.Yes("sound") ? "on" : "off")} (Windows-only)");
        return new ListItem(a.Text("app")!, NameOf(a))
        {
            Mono = a.Text("name") is not { Length: > 0 }, Icon = a.Text("icon"), Help = string.Join(" · ", bits),
            Actions =
            [
                new("enabled", on ? "Turn off" : "Turn on"),
                new("banner", banner ? "Hide banners" : "Show banners") { Disabled = !on },
                new("center", center ? "Hide in center" : "Show in center") { Disabled = !on },
                new("priority", "Priority: " + Priority(a)) { Disabled = !on },
            ],
        };
    }

    /// The other way from what Windows has now; the priority goes Normal, High, Top and round again. An app that has left the
    /// list since is refused: there is nothing to turn round.
    static Write SetApp(string app, string key)
    {
        var set = Write.Verb("sysnotify.app", (p, _) =>
        {
            var a = Sender(p, app)!;
            Val next = key != "priority" ? !a.Yes(key) : a.Num("priority") switch { 0 => 1, 1 => 99, _ => 0 };
            return new JsonObject { ["app"] = app, ["key"] = key, ["value"] = next.Node };
        });
        return set with { Run = (p, v) => Sender(p, app) == null ? Task.FromResult(Answer.No("refresh the page: that app is not listed any more")) : set.Run(p, v) };
    }
    static Reading? Sender(PageRun p, string app) => p.Readings["notify"].List("apps").FirstOrDefault(x => x.Text("app") == app);
}
