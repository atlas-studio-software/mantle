using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Windows pieces (ui/settings/sections/ramreclaim.js): the parts of Windows that Mantle replaces and can turn off to
/// save memory, the ones that are the person's own call, and the one that stays. The feature is
/// Features/RamReclaim; when its command is not there (it could not start), the page says so with the reason and draws no control.</summary>
[PageOf("ramreclaim")]
public static class WindowsPiecesPage
{
    internal const string Missing = "The part of Mantle that turns Windows pieces off did not start, so nothing can be changed here.";
    const string Id = "ramreclaim.", NotListed = "Mantle did not list this piece", Lead = "The Windows pieces";

    public static PageDef Page => new("ramreclaim", "Windows pieces")
    {
        Icon = "windows", Help = "Windows parts Mantle replaces, turned off to save memory",
        Reads = [new("list", ListAsync) { Every = TimeSpan.FromSeconds(10) }],
        Groups =
        [
            new(null,
                new NoteRow(Id + "missing", Missing) { Tone = Tone.Warn, Show = r => !NotInNative.Is(r["list"]) ? Look.Hide : new() { Label = Say.Words(r["list"], "why") is { } why ? $"{Missing} Why: {why}" : Missing } },
                Note("test", Tone.Info, r => r.Yes("test") ? "This is a test copy of Mantle: nothing is changed in Windows." : null),
                Note("off", Tone.Info, r => r.No("on") ? "Turning off Windows pieces is switched off in Mantle’s features, so Windows runs all of them." : null),
                Note("journal", Tone.Warn, r => Say.Words(r, "journalError") is { } why ? "Mantle could not read its undo record: " + why : null),
                Note("measure", Tone.Info, r => Say.Words(r, "measureReason")),
                new StatusRow(Id + "status", "Turned off by Mantle")
                {
                    From = "list", ReadLead = Lead, Keywords = "ram memory save free",
                    Help = "They take effect from your next sign-in. Everything is put back when you quit Mantle, switch a piece back on here, restore the Windows taskbar, or remove Mantle.",
                    Show = Status,
                }),
            new("Mantle turns these off",
                Switch("widgets-prelaunch", "Don’t load Windows’ Widgets board at sign-in", "widgets board preload memory"),
                Switch("search-highlights", "Turn off Windows’ search highlights", "search highlights pictures trending bing"),
                Switch("lockscreen-widgets", "Turn off widgets on the lock screen", "lock screen weather widgets")),
            new("Your call",
                new NoteRow(Id + "yours", "These need administrator rights, a policy or removing an app") { Show = r => Listed(r) ? new() : Look.Hide },
                Locked("search-window", "Turn off Windows’ search window", "searchhost search ui policy administrator"),
                Locked("widgets-all", "Turn off Windows’ Widgets completely", "widgets policy administrator news and interests"),
                Locked("widgets-package", "Remove Windows’ Widgets app", "web experience pack uninstall widgets")),
            new("Stays on",
                new StatusRow(Id + "start-menu", "Windows’ Start menu")
                {
                    From = "list", ReadLead = Lead, Keywords = "start menu memory",
                    Show = r => NotInNative.Is(r["list"]) ? Look.Hide : Piece(r, "start-menu") is { } p ? new() { Value = Memory(p), Help = Say.Words(p, "help") } : new() { Help = NotListed },
                }),
        ],
    };

    /// The feature's own list. Without the feature: what the host says stopped it, asked for only then.
    static async Task<Reading> ListAsync(PageRun p)
    {
        var r = await p.Road.CommandAsync("ramreclaim.list", null).ConfigureAwait(false);
        if (!NotInNative.Unknown(r)) return r;
        var all = await p.Road.CommandAsync("features.list", null).ConfigureAwait(false);
        var why = all.Ok ? all.List("").FirstOrDefault(f => f.Text("name") == "ramreclaim") is { } f ? Say.Words(f, "reason") : null : null;
        return Reading.Good(JsonDocument.Parse(new JsonObject { ["notYet"] = true, ["why"] = why }.ToJsonString()).RootElement);
    }

    static readonly string[] Switches = ["widgets-prelaunch", "search-highlights", "lockscreen-widgets"];

    static bool Listed(Readings r) => r["list"].Ok && !NotInNative.Is(r["list"]);
    static Reading? Piece(Readings r, string id) => r["list"].List("pieces").FirstOrDefault(p => p.Text("id") == id);

    static NoteRow Note(string id, Tone tone, Func<Reading, string?> words) => new(Id + "note." + id, "Windows pieces")
        { Tone = tone, Show = r => Listed(r) && words(r["list"]) is { } said ? new() { Label = said } : Look.Hide };

    static Look Status(Readings r)
    {
        if (NotInNative.Is(r["list"])) return Look.Hide;
        var off = Switches.Select(id => Piece(r, id)).Where(p => p?.Text("state") == "applied").ToArray();
        // still in memory from before it was turned off; a noted piece shares its memory with Windows' search
        var loaded = off.Where(p => p!.Yes("ram.running") && Say.Words(p!, "ramNote") == null).Sum(p => p!.Num("ram.mb") ?? 0);
        return new() { Value = Say.Plural(off.Length, "piece"), Info = loaded > 0 ? $"Still loaded from before: {Mb(loaded)}. It goes at your next sign-in." : null };
    }

    static ToggleRow Switch(string id, string label, string keywords) => new(Id + id, label)
    {
        From = "list", ReadLead = Lead, Keywords = keywords,
        Show = r =>
        {
            if (NotInNative.Is(r["list"])) return Look.Hide;
            if (Piece(r, id) is not { } p) return Look.Off(NotListed);
            var bad = p.Text("state") is "error" or "drift";
            var state = bad ? null : State(p);
            return new()
            {
                Value = p.Yes("wanted"), Help = $"{p.Text("help")} Turning it off: {p.Text("breaks")}",
                Reason = bad ? Say.Cap(Say.Words(p, "reason") ?? "Mantle gave no reason") : null, Info = Memory(p) + (state != null ? ". " + state : ""),
            };
        },
        Write = Write.Command("ramreclaim.set", v => new JsonObject { ["id"] = id, ["on"] = v.On }),
    };

    /// Off and locked, with how a person does it: Mantle never takes this step by itself.
    static ToggleRow Locked(string id, string label, string keywords) => new(Id + id, label)
    {
        From = "list", ReadLead = Lead, Keywords = keywords,
        Show = r => NotInNative.Is(r["list"]) ? Look.Hide : Piece(r, id) is not { } p ? Look.Off(NotListed) : new()
        {
            Value = false, Disabled = true, Help = $"{p.Text("help")} If it is done: {p.Text("breaks")}",
            Info = $"{Memory(p)}. Off and locked: {p.Text("why")} How: {p.Text("how")}",
        },
    };

    static string Mb(double n) => n.ToString("0.#", CultureInfo.InvariantCulture) + " MB";

    static string Memory(Reading p)
    {
        if (!p.Has("ram")) return "Memory not shown right now";
        var (running, mb) = (p.Yes("ram.running"), Mb(p.Num("ram.mb") ?? 0));
        return Say.Words(p, "ramNote") is { } note ? $"{note} (Windows’ search {(running ? $"uses {mb} now" : "not running now")})" : running ? $"Uses {mb} now" : "Not running now";
    }

    static string? State(Reading p) => p.Text("state") switch
    {
        "applied" => p.Yes("keptForSignOut") ? "Kept off through your last sign-out, so Windows skipped it at sign-in"
            : Say.Words(p, "reason") ?? $"Off since {When(p.Text("since"))}. Saves memory from your {Say.Words(p, "effect") ?? "next sign-in"}",
        "already" => "Windows already has this off: nothing to change",
        "paused" => "Saved as on, but turning off Windows pieces is switched off in Mantle’s features, so Windows runs it",
        "off" => Say.Words(p, "reason") ?? "Windows runs it",
        _ => null,
    };

    /// "Oct 12, 3:04 PM"
    static string When(string? iso) => DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
        ? d.LocalDateTime.ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture) : "an unknown time";
}
