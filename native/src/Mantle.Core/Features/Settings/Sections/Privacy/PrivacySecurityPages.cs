using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>What the four pages below read. All of it is only shown: changes belong to the Windows Security app.</summary>
static class PrivacySecurity
{
    public static Read Get => Read.Verb("sec", "privacy.security", 30000);
    public const string Lead = "Windows Security";
    public static Tone? Ok(bool on) => on ? Tone.Ok : null;
}

/// <summary>Privacy &amp; security > Windows Security (ui/settings/sections/privacy.js renderSecurity).</summary>
[PageOf("privacy")]
public static class PrivacySecurityPage
{
    const string P = "privacy.security.";
    const string Only = "Read only here: only the Windows Security app changes this";

    public static PageDef Page => new("security", "Windows Security")
    {
        Order = 10, Icon = "shield", Help = "Antivirus, real-time and tamper protection, firewall",
        Reads = [PrivacySecurity.Get with { Every = System.TimeSpan.FromSeconds(30) }],
        Groups =
        [
            new("Virus & threat protection",
                new ListRow(P + "antivirus", "Virus & threat protection")
                {
                    From = "sec", ReadLead = PrivacySecurity.Lead, Keywords = "antivirus defender virus malware windows security", Uris = ["ms-settings:windowsdefender"], Empty = "Windows Security reports no antivirus",
                    Show = r => new Look { Items = r["sec"].List("antivirus").Select(Antivirus).ToArray(), Reason = r["sec"].List("antivirus").Count == 0 ? r["sec"].Text("antivirusWhy") : null },
                },
                Defender("realtime", "Real-time protection", "Scans files as they are opened", "defender real time scan", d => Switch(d, "realTime")),
                Defender("tamper", "Tamper protection", "Stops other programs from changing Windows Security", "defender tamper", d => Switch(d, "tamper")),
                Defender("definitions", "Security intelligence", "When Microsoft Defender last updated what it looks for", "definitions signatures updates defender",
                    d => d.Num("signaturesUpdated") is { } at and > 0 ? new Look { Value = "Updated " + ShortDate.Of(at), Tone = Tone.Ok } : Look.Of("Not reported"))),
            new("Firewall & network protection",
                new ListRow(P + "firewall", "Firewall & network protection")
                {
                    From = "sec", ReadLead = PrivacySecurity.Lead, Keywords = "firewall network defender", Empty = "The firewall could not be read",
                    Show = r => new Look { Items = [.. r["sec"].List("firewall.profiles").Select(Profile), .. r["sec"].List("firewall.products").Select(Product)] },
                }),
            new(null, new NoteRow(P + "why", "Read only here: changes belong to the Windows Security app (its tamper protection blocks every other program on purpose).")),
        ],
    };

    static StatusRow Defender(string id, string label, string help, string words, System.Func<Reading, Look> show) => new(P + id, label)
    {
        Help = help, From = "sec", ReadLead = PrivacySecurity.Lead, Keywords = words,
        Show = r => (r["sec"].Yes("defender.ok") ? show(r["sec"].At("defender"))
            : new Look { Value = "—", Reason = r["sec"].Text("defender.reason") ?? "Microsoft Defender did not report its status" }) with { Info = Only },
    };

    static Look Switch(Reading d, string key) => new() { Value = OnOff(d, key), Tone = d.Yes(key) ? Tone.Ok : Tone.Warn };
    static string OnOff(Reading d, string key) => d.Yes(key) ? "On" : d.No(key) ? "Off" : "Not reported";

    static ListItem Antivirus(Reading a, int i)
    {
        bool good = a.Yes("on") && a.Yes("upToDate");
        return new("a" + i, a.Text("name") ?? "Antivirus")
        {
            Help = (a.Yes("on") ? "On" : "Off") + " · " + (a.Yes("upToDate") ? "Up to date" : "Out of date") + (a.Yes("defender") ? " · Microsoft Defender" : ""),
            Value = good ? "Protected" : "Needs attention", Reason = good ? null : "Windows Security says this needs attention; open the Windows Security app to act on it",
        };
    }

    static ListItem Profile(Reading p) => new(p.Text("profile") ?? "", p.Text("profile") switch
    {
        "domain" => "Domain network", "private" => "Private network", "public" => "Public network", var other => other ?? "",
    })
    {
        Help = "Microsoft Defender Firewall" + (p.Yes("policy") ? " · set by a policy" : ""), Value = OnOff(p, "on"),
        Reason = p.Text("reason") ?? (p.No("on") ? "The firewall is off for this network type" : null),
    };

    static ListItem Product(Reading p, int i) => new("p" + i, p.Text("name") ?? "Firewall") { Help = "Another firewall, registered with Windows Security", Value = p.Yes("on") ? "On" : "Off" };
}

/// <summary>Privacy &amp; security > Find my device.</summary>
[PageOf("privacy")]
public static class PrivacyFindMyDevicePage
{
    public static PageDef Page => new("find-my-device", "Find my device")
    {
        Order = 20, Icon = "location", Help = "Locate this PC if you lose it", Reads = [PrivacySecurity.Get],
        Groups =
        [
            new("Find my device",
                new StatusRow("privacy.find-my-device.state", "Find my device")
                {
                    Help = "Lets you locate this PC from your Microsoft account if you lose it", From = "sec", ReadLead = PrivacySecurity.Lead, Keywords = "lost stolen locate", Uris = ["ms-settings:findmydevice"],
                    Show = r =>
                    {
                        var x = r["sec"].At("findMyDevice");
                        return new Look
                        {
                            Value = x.Yes("on") ? "On" : x.No("on") ? "Off" : "Not set", Tone = PrivacySecurity.Ok(x.Yes("on")),
                            Reason = x.Text("reason") ?? (x.Yes("on") && x.No("locationOn") ? "Location is off for this PC, so Windows cannot say where it is" : null),
                            Info = "Read only here: Windows keeps Find my device for the whole PC with your Microsoft account; changing it needs an administrator and that account",
                        };
                    },
                }),
        ],
    };
}

/// <summary>Privacy &amp; security > Device encryption: only shown, on purpose (a mistake can lock the files away).</summary>
[PageOf("privacy")]
public static class PrivacyEncryptionPage
{
    public static PageDef Page => new("encryption", "Device encryption")
    {
        Order = 30, Icon = "lock", Help = "BitLocker and device encryption", Reads = [PrivacySecurity.Get],
        Groups =
        [
            new("Device encryption",
                new StatusRow("privacy.encryption.state", "Device encryption")
                {
                    Help = "Keeps your files unreadable to anyone who takes the drive out", From = "sec", ReadLead = PrivacySecurity.Lead, Keywords = "bitlocker encrypt drive", Uris = ["ms-settings:deviceencryption"],
                    Show = r =>
                    {
                        var x = r["sec"].At("encryption");
                        return new Look
                        {
                            Label = x.Text("kind") == "bitlocker" ? "BitLocker (system drive)" : "Device encryption",
                            Value = x.Text("words") is { Length: > 0 } w ? Say.Cap(w) : "Not reported", Tone = x.Yes("on") ? Tone.Ok : x.Has("state") ? Tone.Warn : null,
                            Reason = x.Text("reason") ?? (x.Yes("prevented") ? "Device encryption is turned off for this PC (PreventDeviceEncryption)" : null),
                            Info = "Read only here: turning encryption on or off needs an administrator and a recovery key saved first, and a mistake can lock your files away, so Mantle only shows it",
                        };
                    },
                }),
        ],
    };
}

/// <summary>Privacy &amp; security > Searching Windows: the indexer's state.</summary>
[PageOf("privacy")]
public static class PrivacyIndexerPage
{
    public static PageDef Page => new("searching-windows", "Searching Windows")
    {
        Order = 110, Icon = "search", Help = "The Windows Search indexer", Reads = [PrivacySecurity.Get],
        Groups =
        [
            new("Searching Windows",
                new StatusRow("privacy.searching.indexer", "Indexer status")
                {
                    Help = "The Windows Search service that indexes your files", From = "sec", ReadLead = PrivacySecurity.Lead, Keywords = "index indexing windows search service wsearch", Uris = ["ms-settings:cortana-windowssearch"],
                    Show = r =>
                    {
                        var x = r["sec"].At("indexer");
                        bool on = x.Yes("running");
                        return new Look
                        {
                            Value = on ? "Running" : x.Text("service") ?? "Not reported", Tone = on ? Tone.Ok : Tone.Warn,
                            Help = "Windows Search service" + (x.Text("startType") is { Length: > 0 } s ? " · starts " + s.ToLowerInvariant() : ""),
                            Reason = on ? null : x.Text("reason") ?? "The Windows Search service is not running",
                            Info = "Read only here: the indexer is a Windows service; starting it, stopping it or changing what it indexes needs an administrator. Mantle's own search reads its index when it runs",
                        };
                    },
                }),
        ],
    };
}
