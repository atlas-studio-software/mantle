using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

[PageOf("devices")]
public static class PrintersPage
{
    const string AddRow = "devices.printers.add", DriverRow = "devices.printers.addDriver", NameRow = "devices.printers.addName", QueueOf = "devices.printers.list";

    public static PageDef Page => new("printers", "Printers & scanners")
    {
        Order = 20, Icon = "apps", Help = "Default printer, print queue, add or remove",
        Reads =
        [
            Read.Verb("printers", "printers.list", 12000),
            Read.Verb("queue", "printers.queue", 8000, p => new() { ["printer"] = Chosen(p.Readings) }) with { Every = TimeSpan.FromSeconds(5), When = r => Chosen(r) != null },
            // A printer by its address needs a driver; this only asks which there are and says what is still missing (nothing is sent to the address).
            Plan with { When = IsAddress, Get = p => IsAddress(p.Readings) ? Plan.Get(p) : Task.FromResult(Reading.Waiting) },   // not once more for the emptied box
        ],
        Groups =
        [
            new("Printers", Manage, Printers),
            new("Print queue", Showing, Queue),
            new("Add a printer", Address, Driver, Name, AddGo),
            new("Scanners", Scanners),
        ],
    };

    static readonly ToggleRow Manage = new("devices.printers.manage", "Let Windows manage my default printer")
    {
        Help = "The default becomes the printer you used last at each location", From = "printers", ReadLead = "The printers", Keywords = "default printer",
        Show = r => new Look
        {
            Value = r["printers"].Yes("letWindowsManage"), Reason = r["printers"].Text("letWindowsManageReason"),
            Info = r["printers"].Yes("letWindowsManage") ? "While this is on, Windows can move the default back when you print elsewhere" : null,
        },
        Write = Write.Verb("printers.manage", v => new() { ["on"] = v.On }, r => r.Value("on"), 8000),
    };

    // ---- the printers and the queue of one of them
    static string? NameOf(Readings r, string? key) => r["printers"].List("printers").Select(p => p.Text("printer")).FirstOrDefault(p => p != null && Key(p) == key);
    static string? Chosen(Readings r) => r.ValueOf(QueueOf).Text is { } key ? NameOf(r, key) : null;

    static readonly ListRow Printers = new("devices.printers.list", "Printers")
    {
        From = "printers", ReadLead = "The printers", Empty = "No printers", Keywords = "printer default remove", Uris = ["ms-settings:printers"],
        Show = r => new Look
        {
            Items = r["printers"].List("printers").Select(p => new ListItem(Key(p.Text("printer")), p.Text("printer") ?? "")
            {
                Icon = "apps", Value = p.Yes("isDefault") ? "Default" : null, Reason = p.Text("reason"),
                Help = Join(p.Text("statusText"), p.Text("kind") == "connection" ? "Shared from another PC" : p.Yes("network") ? "Network" : "Local",
                    p.Num("jobs") is { } n and not 0 ? n + " in the queue" : null, p.Text("port")),
                Actions =
                [
                    .. p.Yes("isDefault") ? Array.Empty<ListAction>() : [new("default", "Set as default")],
                    new("queue", "Open queue"),
                    new("remove", "Remove")
                    {
                        Confirm = new("Remove", "Remove this printer?" + (p.Text("kind") == "local" ? " Windows will ask for administrator permission to remove this printer from this PC." : "")),
                    },
                ],
            }).ToArray(),
        },
        Act = (item, action) => action switch
        {
            "queue" => Write.Keep("queue") with { Go = new Place("devices", "printers", "devices.printers.queue") },   // it stands below, often out of sight
            "default" => One("printers.setDefault", item.Key, 12000),
            _ => One("printers.remove", item.Key, 20000),
        },
    };

    static Write One(string verb, string key, int ms) => new(async (p, _) => NameOf(p.Readings, key) is not { } printer ? Answer.No("that printer is not on this PC any more")
        : WriteMore.Take(await WriteMore.SendAsync(p, verb, new() { ["printer"] = printer }, ms).ConfigureAwait(true)));

    static readonly StatusRow Showing = new("devices.printers.queueOf", "Showing the queue of")
    {
        Show = r => new Look { Value = Chosen(r) ?? "no printer yet" },
    };

    /// The answer, when it is about the printer that is open now.
    static Reading? Jobs(Readings r) => r["queue"] is { Ok: true } q && Chosen(r) is { } printer && (q.Text("printer") ?? printer) == printer ? q : null;

    static readonly ListRow Queue = new("devices.printers.queue", "Print queue")
    {
        Keywords = "jobs cancel print",
        Show = r => Chosen(r) == null ? new Look { Items = [], Info = "Choose \"Open queue\" on a printer" }
            : r["queue"] is { Ok: false, IsWaiting: false } bad ? new Look { Items = [], Reason = "The queue could not be read: " + bad.Reason }
            : Jobs(r) is not { } q ? new Look { Items = [], Info = "Reading…" }
            : new Look
            {
                Info = q.List("jobs").Count == 0 ? "Nothing is printing" : null,
                Items = q.List("jobs").Select(j => new ListItem("j" + j.Value("job"), j.Text("document") is { Length: > 0 } d ? d : "Untitled")
                {
                    Reason = j.Text("reason"), Actions = [new("cancel", "Cancel")],
                    Help = Join(j.Text("statusText"), j.Text("owner"), j.Num("pages") is { } n and not 0 ? n + " pages" : null, j.Text("submitted")),
                }).ToArray(),
            },
        Empty = "",
        Act = (item, _) => Write.Verb("printers.cancelJob", (p, _) => new()
        {
            ["printer"] = Chosen(p.Readings), ["job"] = Jobs(p.Readings)?.List("jobs").Select(j => j.Value("job")).FirstOrDefault(j => "j" + j == item.Key).Node,
        }, null, 10000) with { Reads = ["queue"] },
    };

    // ---- adding one
    static string Typed(Readings r) => (r.ValueOf(AddRow).Text ?? "").Trim();
    static bool IsShare(string s) => s.StartsWith(@"\\", StringComparison.Ordinal);
    static Read Plan => Read.Verb("plan", "printers.addNetwork", 60000, p => new() { ["address"] = Typed(p.Readings), ["dryRun"] = true });
    static bool IsAddress(Readings r) => Typed(r) is { Length: > 0 } s && !IsShare(s);

    static readonly TextRow Address = new(AddRow, "Add a printer")
    {
        Help = @"A shared printer (\\server\printer) or a network printer's address (192.0.2.40)", Placeholder = @"\\server\printer", Keywords = "network shared printer add",
        Write = Write.Keep("plan"),
    };
    static readonly ChoiceRow Driver = new(DriverRow, "Driver")
    {
        Style = ChoiceStyle.Dropdown, Help = "Which of the printer drivers on this PC it uses", Write = Write.Keep(),
        Show = r => !IsAddress(r) ? Look.Hide : r["plan"].IsWaiting ? new Look { Disabled = true, Info = "Reading the drivers…" }
            : r["plan"].Ok ? new Look { Options = r["plan"].List("drivers").Select(d => new Option(d.Value(""), d.Value("").ToString())).ToArray() }
            : Look.Off("Windows did not take this address: " + r["plan"].Reason),
    };
    static readonly TextRow Name = new(NameRow, "Printer name")
    {
        Help = "Leave it empty to use the driver's name", Write = Write.Keep(), Show = r => IsAddress(r) && r["plan"].Ok ? new Look() : Look.Hide,
    };
    static readonly ButtonRow AddGo = new("devices.printers.addGo", "Add it for your account")
    {
        Text = "Add printer", Tone = Tone.Info,
        Show = r => IsAddress(r) ? new Look { Label = "Add it to this PC", Info = "Windows will ask for administrator permission to add a printer by its address" } : new Look(),
        Write = WriteMore.VerbOrAdmin("printers.addNetwork", (p, _) =>
        {
            var typed = Typed(p.Readings);
            if (IsShare(typed)) return new() { ["path"] = typed };
            var send = new JsonObject { ["address"] = typed };
            if (p.Readings.ValueOf(DriverRow).Text is { Length: > 0 } driver) send["driver"] = driver;
            if (p.Readings.ValueOf(NameRow).Text?.Trim() is { Length: > 0 } name) send["name"] = name;
            return send;
        }, null, 60000) with { Clears = [AddRow, DriverRow, NameRow], Reads = ["printers"] },
    };

    static readonly ListRow Scanners = new("devices.printers.scanners", "Scanners")
    {
        From = "printers", ReadLead = "The scanners", Empty = "No scanners", Keywords = "scanner scan",
        Show = r => new Look
        {
            Info = r["printers"].List("scanners").Count == 0 ? r["printers"].Text("scannersReason") : null,
            Items = r["printers"].List("scanners").Select(s => new ListItem(Key(s.Text("scanner") is { Length: > 0 } id ? id : s.Text("name")), s.Text("name") ?? "")
            {
                Icon = "apps", Help = Join(s.No("enabled") ? "Disabled" : null, s.Yes("isDefault") ? "Default" : null),
            }).ToArray(),
        },
    };
}
