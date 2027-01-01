using System;
using System.Globalization;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Updates;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>About Mantle (settings.js V.about): which build this is, how long it has run, what it runs on, its log folder.
/// The window paints the same blurred wallpaper copy in light and dark, so its row has one set of words.</summary>
[PageOf("about")]
public static class AboutPage
{
    const string Lead = "About Mantle", NotReported = "Not reported";

    public static PageDef Page => new("about", "About Mantle")
    {
        Icon = "info", Help = "Version, updates, uptime, logs",
        // once a second, so "Up for" counts; the answer is made in memory
        Reads =
        [
            Read.Command("about", "settings.about") with { Every = TimeSpan.FromSeconds(1) },
            // read once and at every push: the feature says each change, so nothing is asked on a tick
            Read.Command("updates", "updates.state") with { On = ["updates.state"] },
        ],
        Groups =
        [
            new("Mantle",
                new StatusRow("about.version", "Mantle version")
                {
                    From = "about", ReadLead = Lead, SearchLabel = "Mantle version", Keywords = "about version build commit mantle",
                    Show = r => r["about"] is var a && Say.Words(a, "commit") is { } c
                        ? new() { Label = Version(a), Help = "Build " + (c.Length > 7 ? c[..7] : c) }
                        : new() { Label = Version(a), Info = "The exact build is unknown: " + (Say.Words(a, "commitReason") ?? "no reason came back") },
                },
                new StatusRow("about.uptime", "Running since")
                {
                    From = "about", ReadLead = Lead, SearchLabel = "Running since", Keywords = "uptime started running since restart",
                    Show = r => new() { Label = "Running since " + Since(r["about"].Num("startedAt")), Help = r["about"].Num("uptimeMs") is { } up ? "Up for " + Say.Duration(up) : null },
                },
                new StatusRow("about.mode", "How Mantle runs")
                {
                    From = "about", ReadLead = Lead,
                    Show = r => r["about"].Text("mode") == "test"
                        ? new() { Label = "Test copy", Help = "A test copy of Mantle: switches here show what they would do and change nothing on this PC" }
                        : new() { Label = "Running as your shell", Help = "Mantle starts when you sign in and replaces the Windows taskbar, Start and Settings" },
                },
                new ButtonRow("about.welcome", "Welcome tour")
                {
                    From = "about", ReadLead = Lead, Text = "Show again", Keywords = "welcome tour first run first start onboarding intro getting started show again keys switch back windows taskbar",
                    Help = "The three cards from Mantle’s first start: what changed, the keys, and how to switch back to Windows’ taskbar",
                    Show = r => r["about"].Yes("welcome") ? new() : Look.Off("This version of Mantle has no welcome tour yet"),
                    Write = new Write(async (p, _) =>
                    {
                        var r = await p.Road.CommandAsync("welcome.show", new JsonObject { ["via"] = "Settings" }).ConfigureAwait(true);
                        return !r.Ok ? Answer.No(r.Reason ?? "no reason came back") : new(true) { Note = r.Yes("already") ? "The welcome is already open" : null };
                    }),
                }),
            new("Updates",
                new StatusRow("about.updates.last", "Last looked")
                {
                    From = "updates", ReadLead = Updates, SearchLabel = "Updates", Keywords = "updates update check for updates new version release last looked upgrade", Show = Looked,
                },
                new ButtonRow("about.updates.offer", "A new Mantle is out")
                {
                    From = "updates", ReadLead = Updates, Text = "Show", Help = "Shows the banner with the download again", Show = Offered,
                    // an installed Mantle updates itself from here; every other copy, and a version Mantle gave up on, has the banner
                    Write = new Write((p, _) => (Hands(p.Readings["updates"]) ? Write.Command("updates.update", _ => new JsonObject()) : Write.Command("updates.show", _ => new JsonObject())).Run(p, default)),
                },
                new StatusRow("about.updates.after", "The last update") { From = "updates", ReadLead = Updates, Show = After },
                new ButtonRow("about.updates.look", "Look for a new version")
                {
                    From = "updates", ReadLead = Updates, Text = "Look now", Keywords = "check for updates now look now",
                    Show = r => r["updates"] is var u && u.Yes("checking") ? new() { Text = "Looking…", Disabled = true }
                        : Off(u) is { } off ? new() { Text = "Look now", Disabled = true, Reason = off } : new() { Text = "Look now" },
                    Write = new Write(async (p, _) =>
                    {
                        var r = await p.Road.CommandAsync("updates.check", null).ConfigureAwait(true);
                        // a look that failed is the "Last looked" row's to say, where one nobody asked for says it too
                        return r.Ok || r.Reason?.StartsWith(UpdateCheck.NotChecked, StringComparison.Ordinal) == true ? Answer.Done : Answer.No(r.Reason ?? "no reason came back");
                    }),
                },
                new ToggleRow("about.updates.on", "Look for new versions by itself")
                {
                    From = "updates", ReadLead = Updates, Keywords = "check for updates automatically switch turn off",
                    Help = Looks,
                    Show = r => Look.Of(r["updates"].Yes("enabled")) with
                    {
                        Help = Looks + (r["updates"].Yes("install.can") ? ". Switched off, Mantle does not update itself either" : " and downloads nothing"),
                    },
                    Write = Write.Feature("updates") with { Reads = ["updates"] },
                },
                new ToggleRow("about.updates.auto", "Install updates by itself")
                {
                    From = "updates", ReadLead = Updates, Keywords = "install updates automatically by itself automatic update switch turn off",
                    Help = "When nobody is using the PC and no game, call or recording is on. Mantle closes and starts again, which takes about a minute. If the new version does not start, the old one is put back.",
                    Show = r => r["updates"] is var u && !u.Yes("install.can") ? Look.Hide
                        : Off(u) is { } off ? new() { Value = false, Disabled = true, Reason = off == UpdatesFeature.OffSwitch ? "Looking for new versions is switched off" : off }
                        : Look.Of(u.Yes("install.auto")),
                    Write = Write.Command("updates.auto", v => new JsonObject { ["on"] = v.On }, r => r.Has("install.auto") ? r.Yes("install.auto") : default),
                }),
            new("Window",
                new StatusRow("about.glass", "Window glass")
                {
                    From = "about", ReadLead = Lead, SearchLabel = "Window glass", Keywords = "glass frosted blur transparent acrylic solid window wallpaper",
                    Show = r => r["about"].Text("glass") switch
                    {
                        "frost" => new() { Label = "Wallpaper glass window", Help = "This window shows your wallpaper, blurred, under its tint" },
                        "solid" => new() { Label = "Solid window (no wallpaper picture)", Info = Say.Cap(Say.Words(r["about"], "glassReason") ?? "Mantle gave no reason") },
                        "waiting" => new() { Label = "Wallpaper glass: waiting for the picture…" },
                        _ => new() { Label = "Window glass: not reported" },
                    },
                }),
            new("Runtime", Fact("dotnet", ".NET", ".NET, WinUI and Windows", "electron chrome chromium node dotnet winui windows versions"), Fact("winui", "WinUI"), Fact("windows", "Windows")),
            new("Logs",
                new ButtonRow("about.logs", "Log folder")
                {
                    From = "about", ReadLead = Lead, Text = "Open log folder", Keywords = "logs log file diagnostics troubleshooting",
                    Show = r => (Say.Words(r["about"], "logDir") ?? Say.Words(r["about"], "logFile")) is { } at ? new() { Help = at }
                        : new() { Help = NotReported, Disabled = true, Reason = Say.Cap(Say.Words(r["about"], "logReason") ?? "Mantle gave no reason") },
                    Write = new Write(async (p, _) =>
                    {
                        var r = await p.Road.CommandAsync("settings.openLogs", null).ConfigureAwait(true);
                        return !r.Ok ? Answer.No(r.Reason ?? "no reason came back")
                            : r.Yes("dryRun") ? new(true, "Test run: the log folder was not opened") { DryRun = true } : Answer.Done;
                    }),
                },
                new ButtonRow("about.windows", "All Windows settings")
                {
                    Help = "The Windows Settings app, for anything Mantle does not cover", Text = "Open", Windows = "ms-settings:", Keywords = "windows settings control panel",
                }),
        ],
    };

    const string Updates = "The update check";
    const string Looks = "2 minutes after Mantle starts and then every 6 hours, never during a game. It asks GitHub for the latest release";

    static string? Off(Reading u) => Say.Words(u, "off") ?? (u.No("enabled") ? UpdatesFeature.OffSwitch : null);

    /// Does "Update now" put this version in, or is it the user's to download?
    static bool Hands(Reading u) => u.Yes("install.can") && Say.Words(u, "install.byHand") is null;

    /// The newer version: where it stands, and the button that goes with it.
    static Look Offered(Readings r)
    {
        var u = r["updates"];
        string step = u.Text("install.step") ?? "none";
        bool can = u.Yes("install.can"), here = can && step is "ready" or "starting";   // still installed when a later look failed
        if (u.Text("view.status") != "available" && !here) return Look.Hide;
        string label = "Mantle " + (Say.Words(u, "view.tag") ?? Say.Words(u, "install.tag") ?? "") + " is out";
        if (!can) return new() { Label = label };
        if (!Hands(u) && step != "starting") return new() { Label = label, Help = "Mantle does not install it by itself: " + Say.Words(u, "install.byHand") };
        string? why = Say.Words(u, "install.reason");
        bool auto = u.Yes("install.auto");
        var look = new Look { Label = label, Text = "Update now", Working = "Updating…" };
        if (step == "starting") return look with { Text = "Updating…", Disabled = true, Help = "The installer is starting. Mantle closes and starts again" };
        if (u.Yes("install.finishing")) look = look with { Disabled = true, Reason = Say.Cap(UpdatesFeature.Unfinished) };
        if (why == UpdateMoment.SmartControlOn)
            return look with { Help = (step == "ready" ? "Downloaded. " : "") + (auto ? "It waits: " : "") + why + ". You can install it by hand from the release page" };
        return look with
        {
            Help = step switch
            {
                "fetching" => "Downloading…",
                "ready" when auto => why is null ? "Downloaded. Mantle installs it when nobody is using the PC" : "Downloaded. It waits: " + why,
                "ready" => "Downloaded. Press Update now to install it",
                _ when why is not null => Say.Cap(why),
                _ => auto ? "Mantle installs it when nobody is using the PC" : "Press Update now to install it",
            },
        };
    }

    /// What became of the update before this start; there is a row only when there was one.
    static Look After(Readings r)
    {
        var u = r["updates"];
        string from = Say.Words(u, "install.after.from") ?? "the old version", to = Say.Words(u, "install.after.to") ?? "the new version";
        string? why = Say.Words(u, "install.after.reason") is { } w ? Say.Cap(w) : null;
        return u.Text("install.after.kind") switch
        {
            null or "" => Look.Hide,
            "updated" => new() { Label = $"Updated from {from} to {to}", Tone = Tone.Ok },
            "rolled-back" => new() { Label = $"{to} did not start, so {from} was put back", Tone = Tone.Warn },
            "refused" => new() { Label = $"The installer for {to} stopped before it changed anything", Help = why, Tone = Tone.Warn },
            "broken" => new() { Label = $"{to} did not start, and {from} could not be put back", Help = why, Tone = Tone.Warn },
            _ => new() { Label = $"The update to {to} was cut off before it was done", Help = why, Tone = Tone.Warn },
        };
    }

    /// When Mantle last looked, and what it found or why it could not.
    static Look Looked(Readings r)
    {
        var u = r["updates"];
        string label = u.Num("view.checkedAt") is > 0 and var at ? "Last looked " + Since(at) : "Not looked yet";
        if (Off(u) is { } off) return new() { Label = label, Help = off, Tone = Tone.None };
        return u.Text("view.status") switch
        {
            "error" => new() { Label = label, Help = Say.Words(u, "view.reason") ?? "no reason came back", Tone = Tone.Warn },
            "available" => new() { Label = label, Help = "There is a new version", Tone = Tone.Info },
            "current" or "none" => new() { Label = label, Help = Say.Words(u, "view.reason") ?? "", Tone = Tone.Ok },
            _ => new() { Label = label, Help = u.Num("nextAt") is > 0 and var next ? "Mantle looks by itself on " + Since(next) : "Mantle looks by itself soon", Tone = Tone.None },
        };
    }

    static string Version(Reading a) => "Mantle " + (Say.Words(a, "version") ?? "(version unknown)");

    /// "Mon, Oct 12, 3:04 PM"
    static string Since(double? ms)
        => ms is > 0 and < 253402300800000 ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms).LocalDateTime.ToString("ddd, MMM d, h:mm tt", CultureInfo.InvariantCulture) : "an unknown time";

    static StatusRow Fact(string key, string label, string? search = null, string? keywords = null) => new("about.runtime." + key, label)
    {
        From = "about", ReadLead = Lead, SearchLabel = search, Keywords = keywords,
        Show = r => Look.Of(Say.Words(r["about"], key) ?? NotReported),
    };
}
