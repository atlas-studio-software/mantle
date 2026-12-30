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

/// <summary>Bluetooth: the radio, the paired devices, a search for new ones and the pairing itself. The PIN of a pairing is on the page
/// only while Windows asks about it; a typed one goes through <see cref="Secrets"/>.</summary>
[PageOf("devices")]
public static class BluetoothPage
{
    const string Pin = "devices.bluetooth.pin", PinSecret = "bluetooth.pin";

    /// What the page remembers between two answers.
    sealed class State
    {
        public bool Searched;                                       // the sidecar keeps an old search; it is not shown as a new one
        public string? Pairing;
        public Reading? Answered;                                   // a question that was answered is gone, though Windows may ask another one
        public Reading? OldLate;                                    // a timeout that was about the pairing before
        public (string Device, string Why)? Failed;                 // the last pairing that did not work, said on that device
        public readonly HashSet<string> Paired = new();              // paired just now, so not a new device any more
        public bool Starting;                                       // a search was asked for and has not been answered
        public Reading? At; public bool AtRuns;                     // what is known since that list was read: a search runs, or was stopped
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Readings, State> States = new();
    static State Of(Readings r) => States.GetOrCreateValue(r);
    /// Whose page a found device is on: a press says "Pairing…" at once, before the first answer comes.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ListItem, Action> Start = new();

    public static PageDef Page => new("bluetooth", "Devices")
    {
        Order = 10, Icon = "bluetooth", Help = "Bluetooth, pair, connect and remove devices", Replaces = ["bluetooth"],
        Left = p =>
        {
            if (!Running(p.Readings)) return Task.CompletedTask;
            var s = Of(p.Readings);
            (s.Starting, s.At, s.AtRuns) = (false, p.Readings["found"], false);   // one stop, however often the page goes before the list is read again
            return p.Road.VerbAsync("devpair.scan", new() { ["on"] = false, ["leaseMs"] = 30000 }, 6000);
        },
        Reads =
        [
            Read.Command("qs", "qs.get") with { Every = TimeSpan.FromSeconds(5) },
            Read.Command("paired", "qs.bt.list") with { On = ["qs.btdevices"] },
            Read.Command("lease", "qs.bt.watch", _ => new() { ["on"] = true }) with { Every = TimeSpan.FromSeconds(30) },   // keeps the pushes above coming
            Read.Verb("found", "devpair.list") with { On = ["devpair"] },
            Read.Push("box", "devpair", (soFar, now) => now.Text("kind") switch { "confirm" => now, "ended" or "timeout" => Reading.Waiting, _ => soFar }),
            Read.Push("late", "devpair", (soFar, now) => now.Text("kind") switch { "timeout" => now, "confirm" => Reading.Waiting, _ => soFar }),
            new("options", async p =>
            {
                // One of the three that failed says so on its own row; the others still show.
                var r = await p.Road.VerbAsync("devpair.options", null, 8000).ConfigureAwait(true);
                return !r.Ok && r.List("options").Count > 0 ? Reading.Good(r.Body) : r;
            }),
        ],
        Groups =
        [
            new("Bluetooth", Radio),
            new("Paired devices", Paired),
            new("Add a device", Search, Found),
            GroupDef.Live("devices.bluetooth.pairing", "box", r => Question(r) is { } box ? [new("Pairing", Ceremony(box))] : []),
            new("Device settings",
                Option("swiftPair", "Show notifications to connect using Swift Pair", new ToggleRow("", ""), lead: true) with { SearchLabel = "Swift Pair notifications", Keywords = "swift pair quick pair notification" },
                Option("discoveryMode", "Bluetooth devices discovery", new ChoiceRow("", "")
                {
                    Style = ChoiceStyle.Dropdown, Options = [new("default", "Default"), new("advanced", "Advanced")],
                }),
                Option("meteredDownload", "Download over metered connections", new ToggleRow("", ""))),
        ],
    };

    static readonly ToggleRow Radio = new("bluetooth.radio", "Bluetooth")
    {
        Icon = "bluetooth", Help = "Reading the radio…", From = "qs", ReadLead = "The radio", Keywords = "bt radio wireless on off", Uris = ["ms-settings:bluetooth"],
        Show = r =>
        {
            var b = r["qs"].At("bluetooth");
            if (!r["qs"].Has("bluetooth")) return Look.Off("The radio could not be read");
            if (b.No("ok")) return new Look { Disabled = true, Help = "", Reason = b.Text("reason") };
            if (b.No("present")) return new Look { Value = false, Disabled = true, Help = "", Reason = "This PC has no Bluetooth radio" };
            return new Look { Value = b.Yes("on"), Help = b.Yes("on") ? "Paired devices can connect" : "Paired devices cannot connect" };
        },
        Write = Write.Verb("bluetooth", v => new() { ["on"] = v.On }, r => r.Value("on"), 12000) with { AgainMs = [800] },
    };

    // ---- the paired devices
    static string? DeviceOf(Readings r, string key) => r["paired"].List("devices").Select(d => d.Text("id")).FirstOrDefault(id => id != null && Key(id) == key);

    static readonly ListRow Paired = new("bluetooth.devices", "Paired devices")
    {
        From = "paired", ReadLead = "The paired devices", Empty = "No paired devices",
        Keywords = "bt headphones earbuds connect disconnect battery remove unpair", Uris = ["ms-settings:connecteddevices"],
        Show = r => new Look
        {
            Items = r["paired"].List("devices").Select(d => new ListItem(Key(d.Text("id")), d.Text("name") is { Length: > 0 } n ? n : "Unnamed device")
            {
                Icon = "bluetooth",
                Help = Join(KindOf(d), d.Yes("connected") ? "Connected" : "Not connected", d.Yes("connected") && d.Num("battery") is { } b ? $"Battery {b}%" : null),
                Actions =
                [
                    d.Yes("canConnect") ? d.Yes("connected") ? new("disconnect", "Disconnect") : new("connect", "Connect")
                        : new("connect", d.Yes("connected") ? "Connected" : "Connect") { Disabled = true, Reason = d.Text("connectWhy") is { Length: > 0 } why ? why : "Windows connects this device itself when it is used" },
                    new("remove", "Remove device") { Confirm = new("Remove", "Remove this device? It has to be paired again to use it.") },
                ],
            }).ToArray(),
        },
        Act = (item, action) => new Write(async (p, _) =>
        {
            if (DeviceOf(p.Readings, item.Key) is not { } device) return Answer.No("that device is not paired any more");
            if (action == "remove") return WriteMore.Take(await p.Road.ChangeAsync("devpair.unpair", new() { ["device"] = device }, 20000).ConfigureAwait(true));
            if (p.Road.Test) return await Dry($"{action} this device through its audio driver").ConfigureAwait(true);   // the sidecar has no dry run for this
            return WriteMore.Take(await p.Road.VerbAsync("btdevices", new() { ["op"] = action, ["device"] = device }, 25000).ConfigureAwait(true));
        }) with { AgainMs = action == "remove" ? [400] : [] },
    };
    static string KindOf(Reading d) => d.Text("kind") is { Length: > 0 } k ? DeviceParts.Capital(k) : "Device";

    // ---- searching
    static bool Scanning(Readings r) => r["found"].Yes("scanning");
    /// Is there a search to stop? The list is one answer behind a search that was just started or stopped.
    static bool Running(Readings r) { var s = Of(r); return s.Starting || (s.At is { } a && ReferenceEquals(a, r["found"]) ? s.AtRuns : Scanning(r)); }

    static readonly ButtonRow Search = new("devices.bluetooth.add", "Add a device")
    {
        Icon = "bluetooth", Help = "Searches for Bluetooth devices that are ready to pair (put the device in pairing mode first)", Text = "Search", Tone = Tone.Info,
        Keywords = "pair new bluetooth device search discover pin",
        Show = r => Scanning(r) ? new Look { Text = "Stop", Info = "Searching for about 30 seconds" }
            : new Look { Text = "Search", Info = r["late"].Ok && !ReferenceEquals(r["late"], Of(r).OldLate) ? "The device did not answer in time, so it was not paired" : Of(r).Searched ? r["found"].Text("reason") : null },
        Write = new Write(async (p, _) =>
        {
            var on = !Scanning(p.Readings);
            var s = Of(p.Readings);
            (s.Starting, s.At, s.AtRuns) = (on, on ? null : p.Readings["found"], false);
            var r = await p.Road.VerbAsync("devpair.scan", new() { ["on"] = on, ["leaseMs"] = 30000 }, 6000).ConfigureAwait(true);   // a search changes nothing, so a test run may do it
            if (!on && !r.Ok) s.At = null;                                                       // it did not stop: leaving the page tries again
            if (on && r.Ok && s.Starting) (s.At, s.AtRuns) = (p.Readings["found"], true);        // not when the page was left meanwhile: that stopped it
            s.Starting = false;
            if (r.Ok && on) { Of(p.Readings).Searched = true; Of(p.Readings).Paired.Clear(); }
            return r.Ok ? Answer.Done : Answer.No(r.Reason ?? Words.NoReason);
        }) with { Clears = ["late"], Reads = ["found"] },
    };

    static readonly ListRow Found = new("devices.bluetooth.found", "Devices found")
    {
        Empty = "",
        Show = r =>
        {
            var (d, state) = (r["found"], Of(r));
            if (!d.Ok && !d.IsWaiting) return new Look { Items = [], Reason = "The devices found could not be read: " + d.Reason };
            var items = !state.Searched && !Scanning(r) ? [] : d.List("devices").Where(x => !state.Paired.Contains(x.Text("device") ?? ""))
                .OrderByDescending(x => x.Num("signal") ?? -999).Select(x => new ListItem(Key(x.Text("device")), x.Text("name") ?? "")
                {
                    Icon = "bluetooth", Reason = x.No("canPair") ? "Windows says this device cannot be paired right now" : state.Failed is { } f && f.Device == x.Text("device") ? f.Why : null,
                    Help = Join(KindOf(x), x.Text("protocol") == "le" ? "Bluetooth LE" : "Bluetooth", x.Num("signal") is { } dbm ? $"Signal {dbm} dBm" : null),
                    Actions = [new("pair", state.Pairing != null && state.Pairing == x.Text("device") ? "Pairing…" : "Pair")
                    {
                        Tone = Tone.Info, Disabled = x.No("canPair") || (state.Pairing != null && state.Pairing != x.Text("device")),
                    }],
                }).ToArray();
            foreach (var i in items)
                Start.Add(i, () =>
                {
                    state.Pairing ??= d.List("devices").Select(x => x.Text("device")).FirstOrDefault(x => x != null && Key(x) == i.Key);
                    (state.Failed, state.OldLate) = (null, r["late"]);   // what the pairing before ended with
                });
            return new Look
            {
                Items = items,
                Info = items.Length > 0 ? null : Scanning(r) ? "Searching… (put the device in pairing mode)" : !state.Searched ? "Nothing found yet"
                    : "Nothing found. Press Search with the device in pairing mode." + (d.Num("nameless") is { } n and > 0 ? $" ({n} nameless device{(n == 1 ? "" : "s")} hidden, as Windows hides them)" : ""),
            };
        },
        Act = (item, _) =>
        {
            if (Start.TryGetValue(item, out var start)) start();
            return new Write((p, _) => PairAsync(p, item.Key)) with { Clears = ["box"], Reads = ["found", "paired"] };
        },
    };

    static async Task<Answer> PairAsync(PageRun p, string key)
    {
        var state = Of(p.Readings);
        if (state.Pairing != null && Key(state.Pairing) != key) return Answer.No("another device is being paired");
        try
        {
            if (p.Readings["found"].List("devices").Select(d => d.Text("device")).FirstOrDefault(d => d != null && Key(d) == key) is not { } device) return Answer.No("that device is not in range any more");
            state.Pairing = device; state.Answered = null;
            var r = await p.Road.ChangeAsync("devpair.pair", new() { ["device"] = device }, 190000).ConfigureAwait(true);
            var a = WriteMore.Take(r);
            if (a.DryRun || a.Cancelled) return a;
            if (!a.Ok) return No(a.Reason ?? Words.NoReason);
            if (r.Text("status") is { Length: > 0 } status and not ("Paired" or "AlreadyPaired")) return No(r.Text("reason") ?? r.Text("words") ?? status);
            state.Paired.Add(device);
            return a;

            // The kit drops an item's note when the item changes, and "Pairing…" goes back to "Pair" here: so the reason is kept with the device.
            Answer No(string why) { state.Failed = (device, PlainWords.Of(why) ?? why); return Answer.No(why); }
        }
        finally { state.Pairing = null; Secrets.Drop(p.Readings, PinSecret); }
    }

    // ---- the question Windows asks while it pairs
    static Reading? Question(Readings r)
    {
        var box = r["box"];
        if (box.Ok && !ReferenceEquals(box, Of(r).Answered)) return box;
        Secrets.Drop(r, PinSecret);
        return null;
    }

    static RowDef[] Ceremony(Reading q)
    {
        var how = q.Text("how");
        StatusRow Says(string label, string value) => new(Pin, label) { Show = _ => new Look { Value = value, Tone = Tone.Info, Info = q.Text("reason") } };
        ButtonRow Yes(string label, string text) => new(Pin + ".yes", label) { Text = text, Tone = Tone.Info, Write = Respond(true, how == "providePin") };
        ButtonRow No(string label, string text) => new(Pin + ".no", label) { Text = text, Write = Respond(false, false) };
        var pin = q.Text("pin") is { Length: > 0 } s ? s : "(no PIN came back)";
        return how switch
        {
            "confirmPinMatch" => [Says("Does this PIN match the one on the device?", pin), Yes("It matches", "Yes, pair"), No("It does not match", "No")],
            // The sidecar said yes to this one already: the PIN is typed on the other device.
            "displayPin" => [Says("Type this PIN on the device, then press Enter there", pin),
                new ButtonRow(Pin + ".no", "Stop pairing") { Text = "Cancel", Write = Send("devpair.cancel", (_, session) => new() { ["session"] = session }) }],
            "providePin" => [new TextRow(Pin, "Type the PIN the device shows (often 0000 or 1234)") { Secret = true, Show = r => Secrets.Box(r, PinSecret, "Pair"), Write = Secrets.Hold(PinSecret) },
                Yes("Send the PIN", "Pair"), No("Stop pairing", "Cancel")],
            _ when q.No("needsAnswer") => [Says("Windows asked for a kind of pairing Mantle cannot do", "")],
            _ => [Says("Pair with this device?", ""), Yes("Allow it", "Pair"), No("Stop pairing", "Cancel")],
        };
    }

    static Write Respond(bool accept, bool withPin) => Send("devpair.respond", (p, session) =>
    {
        var pin = Secrets.Take(p.Readings, PinSecret);
        var a = new JsonObject { ["session"] = session, ["accept"] = accept };
        if (withPin) a["pin"] = pin ?? "";
        return a;
    });

    /// <summary>An answer to the question. The sidecar's "cancelled" means here that the pairing was stopped as asked, and its note is about
    /// the pairing, so neither is shown. The question goes once it was taken; a refused answer leaves it, with the reason.</summary>
    static Write Send(string verb, Func<PageRun, string, JsonObject> args) => new(async (p, _) =>
    {
        var box = p.Readings["box"];
        if (box.Text("session") is not { } session) return Answer.No("the pairing is over");
        var r = await p.Road.ChangeAsync(verb, args(p, session), 8000).ConfigureAwait(true);
        if (!r.Ok) return Answer.No(r.Reason ?? Words.NoReason);
        Of(p.Readings).Answered = box;
        return Answer.Done;
    });

    // ---- the page's own switches
    /// <paramref name="kind"/> says which control it is; the sidecar's label wins over ours.
    static RowDef Option(string key, string label, RowDef kind, bool lead = false) => kind with
    {
        Id = "devices.bluetooth." + key, Label = label,
        Show = r =>
        {
            var d = r["options"];
            if (d.IsWaiting) return new Look { Disabled = true };
            if (!d.Ok) return lead ? Look.Off("These settings could not be read: " + d.Reason) : Look.Hide;
            var all = d.List("options");
            if (all.Count == 0) return lead ? new Look { Disabled = true, Info = "Windows offered no Bluetooth settings to read" } : Look.Hide;
            if (all.FirstOrDefault(o => o.Text("key") == key) is not { } o) return Look.Hide;
            var why = o.Text("reason");
            var fine = why?.StartsWith("no value stored", StringComparison.Ordinal) == true;   // Windows' default holds; that is not a fault
            return new Look { Label = o.Text("label"), Value = o.Value("value"), Help = o.Text("help"), Reason = fine ? null : why, Info = fine ? why : null, Disabled = !fine && why != null && !o.Has("value") };
        },
        Write = WriteMore.VerbOrAdmin("devpair.setOption", (_, v) => new() { ["key"] = key, ["value"] = v.Node }, r => r.Value("value"), 8000)
            with { Admin = key == "meteredDownload" ? "change whether devices download their software over metered connections" : null, Reads = ["options"] },
    };
}
