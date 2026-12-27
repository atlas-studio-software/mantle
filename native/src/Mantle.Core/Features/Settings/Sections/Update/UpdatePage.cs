using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>Check for updates: what Windows Update is doing, what this PC still needs, and the pause.</summary>
[PageOf("update")]
public static class UpdatePage
{
    const double Week = 7 * 864e5;

    public static PageDef Page => new("windows-update", "Check for updates")
    {
        Order = 10, Icon = "refresh", Help = "Check for updates, what this PC needs, pause",
        Reads = [UpdateKit.Status with { Pace = r => TimeSpan.FromSeconds(UpdateKit.Checking(r) ? 2 : 60) }, UpdateKit.List("The updates", follow: true)],
        Groups =
        [
            new(null,
                new StatusRow("update.main.status", "Windows Update")
                {
                    From = "status", ReadLead = UpdateKit.Lead, Show = Headline,
                    SearchLabel = "Windows Update status", Keywords = "up to date updates available status",
                },
                new ButtonRow("update.main.check", "Check for updates")
                {
                    Help = "Asks Microsoft for new updates now; nothing is downloaded or installed by this", Text = "Check for updates", Tone = Tone.Info,
                    Keywords = "check updates now scan patch upgrade", Uris = ["ms-settings:windowsupdate"],
                    Write = Write.Verb("update.check", _ => new JsonObject(), timeoutMs: 15000) with { Reads = ["status"] },
                    Show = r =>
                    {
                        bool running = UpdateKit.Checking(r), busy = !running && Busy(r["status"]) != null;
                        return new Look
                        {
                            Disabled = running, Text = running ? "Checking…" : busy ? "Try again" : "Check for updates",
                            Help = busy ? "Asks Windows Update again; it said it was busy last time" : "Asks Microsoft for new updates now; nothing is downloaded or installed by this",
                        };
                    },
                }),
            new(null,
                Status("build", "Windows version", "Windows version", "build version os 24h2 25h2", s => new Look
                {
                    Value = string.Join(" ", new[] { s.Text("build.name"), s.Text("build.version") }.Where(x => !string.IsNullOrEmpty(x))) is { Length: > 0 } v ? v : "Windows",
                    Help = "Build " + (s.Text("build.build") is { Length: > 0 } b ? b : "unknown"),
                }),
                Status("checked", "Last checked", "Last checked for updates", "last checked", s => Moment(s, "lastCheck")),
                Status("installed", "Last installed", "Last installed update", "last installed", s => Moment(s, "lastInstall")),
                Status("restart", "Restart", "Restart required", "restart reboot pending finish installing", s => new Look
                {
                    Value = s.Yes("rebootRequired") ? "Needed to finish installing" : s.No("rebootRequired") ? "Not needed" : "Not reported",
                    Tone = s.Yes("rebootRequired") ? Tone.Warn : Tone.Ok,
                    Info = "Read only here: Mantle never restarts your PC for updates; restart from Start when it suits you and Windows finishes installing then",
                })),
            new("Updates this PC needs",
                new NoteRow("update.main.pendingWhy", UpdateKit.InstallWhy),
                new ListRow("update.main.pending", "Updates this PC needs")
                {
                    From = "list", ReadLead = "The updates", Empty = "None: Windows Update knows of nothing this PC still needs",
                    Keywords = "pending updates waiting download install", Show = r => new Look { Items = UpdateKit.Items(r["list"].List("pending")) },
                }),
            new("More options",
                new ChoiceRow("update.main.pause", "Pause updates")
                {
                    From = "status", ReadLead = UpdateKit.Lead, Style = ChoiceStyle.Dropdown, Show = r => PauseLook(r["status"].At("pause")),
                    Keywords = "pause resume stop delay updates weeks", Write = Pause,
                }),
        ],
    };

    static StatusRow Status(string id, string label, string search, string words, Func<Reading, Look> show) => new("update.main." + id, label)
    {
        From = "status", ReadLead = UpdateKit.Lead, SearchLabel = search, Keywords = words, Show = r => show(r["status"]),
    };

    static string? Busy(Reading s) => UpdateWords.Busy(s.Text("check.code"));

    static Look Headline(Readings r)
    {
        var s = r["status"];
        int? n = r["list"].Ok ? r["list"].List("pending").Count : null;
        bool running = UpdateKit.Checking(r);
        string? busy = running ? null : Busy(s);
        string? error = running ? null : busy ?? UpdateWords.Why(s.Text("check.code")) ?? (s.Text("check.error") is { Length: > 0 } e ? e : null);
        bool installing = s.Yes("installing") && !running && busy == null, restart = s.Yes("rebootRequired");
        string? policy = s.Text("noAutoUpdate") is { Length: > 0 } p ? p : null;
        return new Look
        {
            Value = running ? "Checking for updates…" : busy != null ? "Windows Update is busy" : installing ? "Installing updates…" : restart ? "Restart required"
                : n > 0 ? Say.Plural(n.Value, "update") + " waiting" : n == 0 ? "You're up to date" : "Reading…",
            Tone = running || installing ? Tone.Info : busy != null || restart || n > 0 ? Tone.Warn : n == 0 ? Tone.Ok : Tone.None,
            Help = installing ? "Windows Update is installing updates by itself; Mantle never installs or restarts"
                : s.Yes("pause.paused") ? "Updates are paused until " + UpdateKit.Day(s.Num("pause.until") ?? 0)
                : policy != null ? null : "Windows Update checks and installs by itself outside your active hours",
            Reason = policy ?? busy ?? (error != null ? "The last check did not finish: " + error : null),
            Info = s.Num("check.finished") is { } at && !running && error == null
                ? $"Checked {UpdateKit.Ago(at)}: {s.Num("check.found") ?? 0} found{(s.Num("check.optional") is > 0 and var o ? $", {o} optional" : "")}" : null,
        };
    }

    static Look Moment(Reading s, string key)
    {
        string? why = s.Text("wuaWhy") is { Length: > 0 } w ? w : null;
        return new Look { Value = s.Num(key) is > 0 and var at ? ShortDate.Of(at) : why != null ? "—" : "Never", Reason = why };
    }

    // Windows counts its limit from the day the pause began: extending moves the end, never the start.
    static Look PauseLook(Reading p)
    {
        double max = p.Num("maxDays") is > 0 and var d ? d : 35;
        var weeks = Enumerable.Range(1, 5).Where(w => w * 7 <= max).ToArray();
        double all = Math.Floor(max / 7);
        string? locked = p.Text("locked") is { Length: > 0 } l ? "Read only here: " + l : null;
        if (!p.Yes("paused"))
            return new Look
            {
                Value = "0", Disabled = locked != null, Reason = locked, Help = $"Stops updates for up to {all} weeks",
                Options = [new("0", "Not paused"), .. weeks.Select(w => new Option(w.ToString(), "Pause for " + Say.Plural(w, "week")))],
            };
        double until = p.Num("until") ?? 0;
        double? since = p.Num("since") is > 0 and var x ? x : null;
        var more = since is { } from ? weeks.Where(w => from + w * Week > until).Select(w => new Option("x" + w, "Extend to " + UpdateKit.Day(from + w * Week))).ToArray() : [];
        return new Look
        {
            Value = "paused", Disabled = locked != null,
            Options = [new("paused", "Paused until " + UpdateKit.Day(until)), new("0", "Resume updates"), .. more],
            Help = since is { } began ? $"Paused since {UpdateKit.Day(began)}. Windows allows {all} weeks in all, counted from that day" : "Paused",
            Reason = locked ?? (since == null ? "Windows did not record when this pause began, so Mantle cannot extend it; resume updates, then pause again" : null),
            Info = locked == null && since != null && more.Length == 0
                ? "This pause is already as long as Windows allows. Windows asks for updates to be installed before they can be paused again" : null,
        };
    }

    static Write Pause
    {
        get
        {
            var ask = Write.Elevated("update.pause", "pause or resume Windows Update for this PC", v => PauseArgs(v.Text!)!, a => a.Value("value")) with { AgainMs = [300] };
            return ask with
            {
                Run = async (p, v) => v.Text == "paused" ? Answer.Now("paused")   // how it is now: nothing to do
                    : PauseArgs(v.Text) == null ? Answer.No(v.Text == "x0" ? "only a pause can be extended (weeks 1 to 5)" : "weeks must be a whole number from 0 (resume) to 5")
                    : await ask.Run(p, v).ConfigureAwait(true),
            };
        }
    }

    /// "0".."5" pauses for that many weeks from now (0 = resume); "x1".."x5" makes the running pause that long in all. Null = neither.
    internal static JsonObject? PauseArgs(string? pick) => pick switch
    {
        [>= '0' and <= '5' and var w] => new JsonObject { ["weeks"] = w - '0' },
        ['x', >= '1' and <= '5' and var w] => new JsonObject { ["weeks"] = w - '0', ["extend"] = true },
        _ => null,
    };
}
