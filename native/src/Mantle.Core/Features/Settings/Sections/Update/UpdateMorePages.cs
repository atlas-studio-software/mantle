using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>Update history: the newest 60, with why one did not install in words.</summary>
[PageOf("update")]
public static class UpdateHistoryPage
{
    public static PageDef Page => new("history", "Update history")
    {
        Order = 20, Icon = "clock", Help = "Every update installed or removed", Reads = [UpdateKit.History],
        Groups =
        [
            new(null, new StatusRow("update.history.count", "Updates in the history")
            {
                From = "history", ReadLead = "The update history", Keywords = "how many updates installed",
                Show = r =>
                {
                    var items = r["history"].List("items");
                    int failed = items.Count(h => !h.Yes("ok"));
                    return new Look
                    {
                        Value = (r["history"].Num("total") ?? items.Count).ToString(), Help = $"The newest {items.Count} are listed" + (failed > 0 ? $", {failed} did not succeed" : ""),
                        Info = "Mantle shows the history; removing an installed update is not something Mantle does",
                    };
                },
            }),
            new("Newest first", new ListRow("update.history.list", "Newest first")
            {
                From = "history", ReadLead = "The update history", Empty = "Windows has no update history yet",
                SearchLabel = "Update history", Keywords = "installed updates history failed", Uris = ["ms-settings:windowsupdate-history"],
                Show = r => new Look { Items = r["history"].List("items").Select(Item).ToArray() },
            }),
        ],
    };

    static ListItem Item(Reading h, int i) => new($"h{i}{HashKey.Of(h.Text("title") + h.Value("date"))}", UpdateKit.Named(h.Text("title")))
    {
        Help = (h.Num("date") is > 0 and var at ? ShortDate.Of(at) : "No date") + (h.Text("op") == "uninstall" ? " · removed" : ""),
        Value = h.Text("result"), Reason = h.Yes("ok") ? null : UpdateWords.Why(h.Text("code")) ?? "Windows Update did not give a reason",
    };
}

/// <summary>Advanced options: the active hours, and what Windows' own switches and Delivery Optimization are set to.</summary>
[PageOf("update")]
public static class UpdateAdvancedPage
{
    const string HoursDoes = "change the active hours Windows Update keeps for this PC";

    public static PageDef Page => new("advanced", "Advanced options")
    {
        Order = 30, Icon = "gear", Help = "Active hours, optional updates, Delivery Optimization",
        Reads = [UpdateKit.Status, UpdateKit.List("The optional updates", follow: false)],
        Groups =
        [
            new("Active hours",
                new StatusRow("update.advanced.active-hours", "Active hours")
                {
                    Help = "Windows Update does not restart this PC during these hours", From = "status", ReadLead = UpdateKit.Lead,
                    Keywords = "active hours restart schedule working hours", Uris = ["ms-settings:windowsupdate-options"],
                    Show = r =>
                    {
                        var h = r["status"].At("hours");
                        string span = UpdateKit.Hour(h.Num("start") ?? 8) + " – " + UpdateKit.Hour(h.Num("end") ?? 17);
                        return h.Yes("auto") ? new Look { Value = "Set by Windows", Info = "Windows last stored " + span }
                            : new Look { Value = span, Info = h.Yes("set") ? null : "Not set yet: Windows' default applies" };
                    },
                },
                new ChoiceRow("update.advanced.active-auto", "Adjust active hours")
                {
                    From = "status", ReadLead = UpdateKit.Lead, Options = [new("auto", "Automatically"), new("manual", "Manually")],
                    SearchLabel = "Adjust active hours automatically", Keywords = "active hours automatic automatically smart intelligent manual manually",
                    Show = r =>
                    {
                        var h = r["status"].At("hours");
                        return new Look
                        {
                            Value = h.Yes("auto") ? "auto" : "manual", Disabled = Locked(h) != null, Reason = Locked(h),
                            Help = h.Yes("auto") ? "Windows sets them from when you use this PC" : "You choose when they start and end",
                        };
                    },
                    Write = Write.Elevated("update.smartHours", "change how Windows Update sets the active hours for this PC",
                        v => new JsonObject { ["on"] = v.Text == "auto" }, a => a.Value("value")) with { AgainMs = [300] },
                },
                Hour("active-start", "Start time", "Active hours start time", "active hours start", "start", 8),
                Hour("active-end", "End time", "Active hours end time", "active hours end", "end", 17)),
            new("Options",
                Flag("latest", "latest", "Get the latest updates as soon as they're available", "Non-security updates and features as soon as they roll out"),
                Flag("otherProducts", "other-products", "Receive updates for other Microsoft products", "Office and other Microsoft apps update with Windows"),
                Flag("expedite", "expedite", "Get me up to date", "Restarts as soon as possible, even inside active hours, to finish updating"),
                Flag("metered", "metered", "Download updates over metered connections", "Data charges may apply"),
                Flag("restartNotify", "restart-notify", "Notify me when a restart is required to finish updating", "A notice before Windows restarts"),
                new NoteRow("update.advanced.optionsWhy", "")
                {
                    Show = r => r["status"].Ok ? new Look { Label = "Read only here: " + (r["status"].Text("flags.why") is { Length: > 0 } w ? w : "Windows keeps these") } : Look.Hide,
                }),
            new("Optional updates",
                new NoteRow("update.advanced.optionalWhy", UpdateKit.InstallWhy),
                new ListRow("update.advanced.optional", "Optional updates")
                {
                    From = "list", ReadLead = "The optional updates", Empty = "No optional updates right now", Keywords = "optional updates drivers",
                    Show = r => new Look { Items = UpdateKit.Items(r["list"].List("optional")) },
                }),
            new("Delivery Optimization",
                new StatusRow("update.advanced.delivery", "Allow downloads from other PCs")
                {
                    Help = "Delivery Optimization shares update downloads between PCs", From = "status", ReadLead = UpdateKit.Lead,
                    SearchLabel = "Delivery Optimization", Keywords = "download other pcs peer bandwidth delivery optimization", Uris = ["ms-settings:delivery-optimization"],
                    Show = r =>
                    {
                        var d = r["status"].At("delivery");
                        string? words = d.Text("words") is { Length: > 0 } w ? w : null;
                        return new Look
                        {
                            Value = words ?? "Not readable", Tone = words != null ? Tone.Info : Tone.None,
                            Reason = words != null ? null : d.Text("why") is { Length: > 0 } why ? why : "Windows did not say",
                            Info = "Read only here: " + (d.Text("readOnly") is { Length: > 0 } only ? only : "Windows keeps this"),
                        };
                    },
                }),
        ],
    };

    static string? Locked(Reading hours) => hours.Text("locked") is { Length: > 0 } l ? "Read only here: " + l : null;

    static ChoiceRow Hour(string id, string label, string search, string words, string key, int start) => new("update.advanced." + id, label)
    {
        From = "status", ReadLead = UpdateKit.Lead, Style = ChoiceStyle.Dropdown, SearchLabel = search, Keywords = words,
        Options = Enumerable.Range(0, 24).Select(h => new Option(h, UpdateKit.Hour(h))).ToArray(),
        Show = r =>
        {
            var h = r["status"].At("hours");
            return new Look
            {
                Value = h.Num(key) ?? start, Disabled = Locked(h) != null || h.Yes("auto"), Reason = Locked(h),
                Info = h.Yes("auto") && Locked(h) == null ? "Windows sets this while Adjust active hours is Automatically" : null,
            };
        },
        // Windows keeps the two together, so the other end goes along as it is
        Write = Write.Elevated("update.activeHours", HoursDoes, (p, v) => new JsonObject
        {
            ["start"] = key == "start" ? v.Node : (int)(p.Readings["status"].Num("hours.start") ?? 8),
            ["end"] = key == "end" ? v.Node : (int)(p.Readings["status"].Num("hours.end") ?? 17),
        }) with { AgainMs = [300] },
    };

    static StatusRow Flag(string key, string id, string label, string help) => new("update.advanced." + id, label)
    {
        Help = help, From = "status", ReadLead = UpdateKit.Lead, Keywords = "advanced update option",
        Show = r =>
        {
            var f = r["status"].At("flags." + key);
            return new Look { Value = f.Yes("on") ? "On" : "Off", Tone = f.Yes("on") ? Tone.Ok : Tone.None, Info = f.Yes("set") ? null : "Not set: Windows' default applies" };
        },
    };
}

/// <summary>Whether this PC is in the Windows Insider Program. Only Windows joins or leaves it.</summary>
[PageOf("update")]
public static class UpdateInsiderPage
{
    public static PageDef Page => new("insider", "Windows Insider Program")
    {
        Order = 40, Icon = "flask", Help = "Preview builds", Reads = [UpdateKit.Status],
        Groups =
        [
            new(null, new StatusRow("update.insider.state", "Windows Insider Program")
            {
                Help = "Preview builds of Windows before they are released", From = "status", ReadLead = UpdateKit.Lead,
                Keywords = "insider preview builds dev beta canary release preview", Uris = ["ms-settings:windowsinsider"],
                Show = r =>
                {
                    var i = r["status"].At("insider");
                    bool joined = i.Yes("joined");
                    return new Look
                    {
                        Value = joined ? "Joined" + (i.Text("channel") is { Length: > 0 } c ? ": " + c : "") : "Not joined", Tone = joined ? Tone.Info : Tone.None,
                        Info = "Read only here: " + (i.Text("why") is { Length: > 0 } w ? w : "only Windows' own Settings joins or leaves it"),
                    };
                },
            }),
        ],
    };
}
