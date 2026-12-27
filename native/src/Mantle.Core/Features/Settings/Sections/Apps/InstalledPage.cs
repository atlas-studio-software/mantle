using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Apps > Installed apps (applist.js renderInstalled). Uninstall and Modify first ask Windows what they would run and
/// show it; only the app's key is ever sent, so what runs is what Windows has on record for it.</summary>
[PageOf("applist")]
public static class InstalledPage
{
    const string P = "apps.installed", Lead = "The installed apps";
    static readonly TimeSpan Soon = TimeSpan.FromSeconds(3);
    /// 2 minutes of looking again after an uninstall started.
    const int Looks = 40;

    /// The question under one app, and how long to keep looking after a yes. One per open page.
    sealed class Ask
    {
        public string? Key;
        public bool Modify;
        public string? Would, Refuse;
        public int Watch;
    }
    static readonly ConditionalWeakTable<Readings, Ask> Asks = new();
    /// The item the question is drawn on, so its "yes" and "no" can take the question away before the busy state is drawn.
    static readonly ConditionalWeakTable<ListItem, Ask> Asked = new();

    public static PageDef Page => new("installed", "Installed apps")
    {
        Order = 10, Icon = "apps", Help = "Uninstall and modify apps, sizes and drives", Replaces = ["apps"],
        Reads = [new Read("installed", ReadAsync) { Pace = r => r["installed"].Yes("sizing") || r["installed"].Yes("removal.running") || Asks.GetOrCreateValue(r).Watch > 0 ? Soon : null }],
        Groups =
        [
            new((string?)null,
                new StatusRow(P + ".count", "Installed apps")
                {
                    From = "installed", ReadLead = Lead, Show = Count, SearchLabel = "How many apps are installed", Keywords = "count total size",
                },
                new TextRow(P + ".search", "Search apps") { Placeholder = "Name or publisher", Write = Write.Keep(), SearchLabel = "Search installed apps", Keywords = "find app" },
                new ChoiceRow(P + ".sort", "Sort by")
                {
                    Style = ChoiceStyle.Dropdown, Start = "name", Write = Write.Keep(), SearchLabel = "Sort apps", Keywords = "sort name size install date publisher",
                    Options = [new("name", "Name (A to Z)"), new("size", "Size (largest first)"), new("date", "Install date (newest first)"), new("publisher", "Publisher")],
                },
                new ChoiceRow(P + ".drive", "Filter by drive")
                {
                    Style = ChoiceStyle.Dropdown, Start = "all", Write = Write.Keep(), SearchLabel = "Filter apps by drive", Keywords = "drive disk c: d: filter",
                    Options = [new("all", "All drives")],
                    Show = r => new Look { Options = [new("all", "All drives"), .. r["installed"].List("drives").Select(d => d.Text("") ?? "").Where(d => d.Length > 0).Select(d => new Option(d, d + " drive"))] },
                }),
            new("Apps",
                new ListRow(P, "Installed apps")
                {
                    From = "installed", ReadLead = Lead, Empty = "No apps on this drive", Show = List, Act = Press,
                    Keywords = "uninstall remove programs apps and features add or remove software", Uris = ["ms-settings:appsfeatures"],
                }),
        ],
    };

    static async Task<Reading> ReadAsync(PageRun p)
    {
        var a = Asks.GetOrCreateValue(p.Readings);
        if (a.Watch > 0) a.Watch--;
        return await p.Road.VerbAsync("apps.installed", new() { ["sizes"] = true }, 60000).ConfigureAwait(true);
    }

    static string Pick(Readings r, string row, string none) => r.ValueOf(P + row).Text is { Length: > 0 } s ? s : none;
    static string Name(Reading a) => a.Text("name") ?? "";

    static Reading[] Shown(Readings r)
    {
        var q = Pick(r, ".search", "").Trim();
        var drive = Pick(r, ".drive", "all");
        var hit = r["installed"].List("items").Where(a => (drive == "all" || a.Text("drive") == drive)
            && (q.Length == 0 || (Name(a) + " " + a.Text("publisher")).Contains(q, StringComparison.OrdinalIgnoreCase)));
        var names = StringComparer.CurrentCultureIgnoreCase;
        return [.. Pick(r, ".sort", "name") switch
        {
            "size" => hit.OrderByDescending(a => a.Num("size") ?? -1).ThenBy(Name, names),
            "date" => hit.OrderByDescending(a => a.Num("installed") ?? 0).ThenBy(Name, names),
            "publisher" => hit.OrderBy(a => a.Some("publisher") == null).ThenBy(a => a.Text("publisher"), names).ThenBy(Name, names),
            _ => hit.OrderBy(Name, names),
        }];
    }

    static Look Count(Readings r)
    {
        var i = r["installed"];
        int all = i.List("items").Count;
        var shown = Shown(r);
        double total = shown.Sum(a => a.Num("size") ?? 0);
        return new Look
        {
            Value = shown.Length == all ? Say.Plural(all, "app") : shown.Length + " of " + Say.Plural(all, "app"),
            Help = (i.Num("win32") ?? 0) + " desktop and " + (i.Num("store") ?? 0) + " Store apps" + (total > 0 ? " · " + AppsText.Size(total) + " shown" : ""),
            Info = i.Yes("sizing") ? "Adding up the Store apps' folders (Windows keeps no size for them)…" : null,
            Reason = string.Join("; ", i.List("problems").Select(x => x.Text(""))) is { Length: > 0 } s ? s : null,
        };
    }

    static Look List(Readings r)
    {
        var q = Pick(r, ".search", "").Trim();
        var ask = Asks.GetOrCreateValue(r);
        return new Look
        {
            Empty = q.Length > 0 ? "No app matches \"" + q + "\"" : null,
            Items = [.. Shown(r).Select(a => Item(a, r["installed"].At("removal"), ask))],
        };
    }

    static ListItem Item(Reading a, Reading removal, Ask ask)
    {
        string key = a.Text("key") ?? "", name = Name(a);
        bool mine = removal.Text("key") == key, going = mine && removal.Yes("running");
        var item = new ListItem(key, name)
        {
            Icon = "apps", Value = AppsText.Size(a.Num("size")) ?? "—",
            Help = going ? "Removing it…" : AppsText.Dots(a.Text("publisher"), a.Some("version") is { } v ? "Version " + v : null,
                AppsText.Day(a.Num("installed")) is { } d ? "Installed " + d : null,
                a.Text("kind") == "store" ? "Store app" : a.Text("scope") == "user" ? "For you only" : null,
                a.Some("drive") is { } at ? at + " drive" : null),
        };
        if (ask.Key == key)
        {
            string verb = ask.Modify ? "Modify" : "Uninstall";
            item = item with
            {
                Reason = ask.Refuse != null ? verb + " cannot run: " + ask.Refuse
                    : (ask.Modify ? "Modify " + name + "? " : a.Text("kind") == "store" ? "Remove " + name + " and its data from your account? " : "Uninstall " + name + "? ") + "Mantle will " + ask.Would + ".",
                Actions = ask.Refuse != null ? [new("no", "OK")] : [new("yes", verb) { Tone = Tone.Info }, new("no", "Keep")],
            };
            Asked.Add(item, ask);
            return item;
        }
        bool can = !a.No("canUninstall");
        return item with
        {
            Reason = mine && removal.Some("error") is { } e ? "It was not removed: " + e : can ? null : a.Some("uninstallWhy"),
            Actions =
            [
                .. a.Yes("canModify") ? new[] { new ListAction("modify", "Modify") { Disabled = going } } : [],
                new("uninstall", "Uninstall") { Disabled = going || !can, Reason = can ? null : a.Some("uninstallWhy") },
            ],
        };
    }

    static Write Press(ListItem item, string action)
    {
        if (action is "uninstall" or "modify") return new((p, _) => PlanAsync(p, item.Key, action == "modify"));
        if (!Asked.TryGetValue(item, out var ask) || ask.Key != item.Key)
            return new((_, _) => Task.FromResult(action == "no" ? new Answer(true) { Same = true } : Answer.No("Nothing to confirm: press Uninstall or Modify first")));
        bool modify = ask.Modify;
        ask.Key = null;
        return action == "no" ? new((_, _) => Task.FromResult(new Answer(true) { Same = true })) : new(async (p, _) =>
        {
            var a = Steps.Take(await p.Road.ChangeAsync(modify ? "apps.modify" : "apps.uninstall", new() { ["key"] = item.Key }, 20000).ConfigureAwait(true));
            if (Steps.Took(a)) ask.Watch = Looks;
            return a;
        }) { AgainMs = [1500] };
    }

    /// What Windows would run for it. It changes nothing; it only puts the question under the app.
    static async Task<Answer> PlanAsync(PageRun p, string key, bool modify)
    {
        if (p.Readings["installed"].List("items").All(a => a.Text("key") != key)) return Answer.No("That app is no longer in the list");
        var r = await p.Road.VerbAsync(modify ? "apps.modify" : "apps.uninstall", new() { ["key"] = key, ["dryRun"] = true }, 20000).ConfigureAwait(true);
        if (!r.Ok) return Answer.No(r.Reason ?? Words.NoReason);
        var ask = Asks.GetOrCreateValue(p.Readings);
        (ask.Key, ask.Modify, ask.Would, ask.Refuse) = (key, modify, r.Some("would") ?? "run it", r.Some("wouldRefuse"));
        return new Answer(true) { Same = true };
    }
}
