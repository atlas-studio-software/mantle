using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>What the Network pages share: Electron's words for an adapter, its properties as rows, and the DNS editor.</summary>
public static class NetworkParts
{
    public const string None = "—";

    /// Electron's keyOf: a name or GUID as a hash, so that no row id or key carries a network's, device's or printer's name.
    public static string Key(string? s)
    {
        uint x = 5381;
        foreach (var ch in (s ?? "").EnumerateRunes()) x = unchecked((x * 33) ^ (uint)ch.Value);
        if (x == 0) return "k0";
        var t = "";
        for (; x > 0; x /= 36) t = "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(x % 36)] + t;
        return "k" + t;
    }

    public static string Bytes(double? bytes)
    {
        if (bytes is not { } n) return None;
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        var i = 0;
        while (n >= 1024 && i < 4) { n /= 1024; i++; }
        return n.ToString(i > 0 ? "0.0" : "0", CultureInfo.InvariantCulture) + " " + u[i];
    }

    public static string? Speed(double? bps) => bps is not { } b || b <= 0 ? null
        : b >= 1e9 ? (b / 1e9).ToString(b % 1e9 != 0 ? "0.0" : "0", CultureInfo.InvariantCulture) + " Gbps"
        : Math.Floor(b / 1e6 + 0.5).ToString("0", CultureInfo.InvariantCulture) + " Mbps";

    public static string? Kind(string? kind) => kind switch
    {
        "wifi" => "Wi-Fi", "ethernet" => "Ethernet", "bluetooth" => "Bluetooth network", "virtual" => "Virtual adapter", "other" => "Network adapter", _ => null,
    };

    public static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
    static IEnumerable<string> Texts(Reading a, string path) => a.List(path).Select(x => x.Value("").ToString()).Where(s => s.Length > 0);
    static string List(IEnumerable<string> a) => string.Join(", ", a) is { Length: > 0 } s ? s : None;

    public static Read Adapters => Read.Verb("adapters", "netadapt.list", 12000);

    /// <summary>One adapter's properties. <paramref name="pick"/> finds it in the readings; null from it = the rows are not drawn, so
    /// that the row above them says once why there are none.</summary>
    public static RowDef[] Props(string pre, Func<Readings, Reading?> pick, params (string Id, string Label, Func<Reading, string?> Value)[] first)
    {
        (string, string, Func<Reading, string?>)[] all =
        [
            .. first,
            ("ipv4", "IPv4 address", a => List(Texts(a, "addressing.ipv4"))),
            ("ipv6", "IPv6 address", a => List(Texts(a, "addressing.ipv6"))),
            ("gateway", "Default gateway", a => List(Texts(a, "addressing.gateway"))),
            ("dns", "DNS servers", a => List(Texts(a, "addressing.dns4").Concat(Texts(a, "addressing.dns6"))) + (a.Yes("addressing.dnsManual") ? " (typed in)" : " (automatic, from DHCP)")),
            ("assign", "IP assignment", a => a.No("addressing.dhcp") ? "Manual" : a.Yes("addressing.dhcp") ? "Automatic (DHCP)" : None),
            ("mac", "Physical address (MAC)", a => a.Text("addressing.mac")),
            ("driver", "Driver", a => Join(a.Text("driver.description") is { Length: > 0 } d ? d : a.Text("description"), a.Text("driver.provider"),
                a.Text("driver.version") is { Length: > 0 } v ? "version " + v : null, a.Text("driver.date"))),
            ("traffic", "Sent / received", a => a.Num("addressing.bytesIn") is { } n
                ? $"{Bytes(a.Num("addressing.bytesOut"))} sent · {Bytes(n)} received (since it was last turned on)" : None),
        ];
        return
        [
            .. all.Select(x => (RowDef)new StatusRow($"{pre}.{x.Item1}", x.Item2)
            {
                Show = r => pick(r) is { } a ? new Look { Value = x.Item3(a) is { Length: > 0 } s ? s : None, Tone = Tone.Info } : Look.Hide,
            }),
            new NoteRow(pre + ".note", "")
            {
                Show = r => pick(r)?.Text("addressing.reason") is { Length: > 0 } why ? new Look { Label = why } : Look.Hide,
            },
        ];
    }

    const string DnsAdmin = "change this adapter's DNS servers";

    /// The DNS servers of one adapter: an administrator change.
    public static RowDef[] Dns(string pre, string adapter, Func<Readings, Reading?> pick)
    {
        var edit = pre + ".dns.edit";
        Write Set(Func<PageRun, IEnumerable<string>> servers) => Write.Elevated("network.setDns", DnsAdmin,
            (p, _) => new() { ["adapter"] = adapter, ["servers"] = new JsonArray(servers(p).Select(s => (JsonNode?)s).ToArray()) }) with { Clears = [edit], AgainMs = [600] };
        return
        [
            new ButtonRow(pre + ".dns.save", "DNS server assignment")
            {
                Text = "Save", From = "adapters", ReadLead = "The adapters", Write = Set(p => Split(p.Readings.ValueOf(edit).Text)),
                Show = r => pick(r) is { } a ? new Look { Help = a.Yes("addressing.dnsManual") ? "Manual: " + List(Texts(a, "addressing.manualDns")) : "Automatic (from DHCP)" } : Look.Hide,
            },
            new TextRow(edit, "DNS servers (up to 4 IPv4 and 4 IPv6, separated by commas)")
            {
                Placeholder = "e.g. 1.1.1.1, 1.0.0.1", From = "adapters", ReadLead = "The adapters", Write = Write.Keep(),
                Show = r => pick(r) is { } a ? Look.Of(string.Join(", ", Texts(a, "addressing.manualDns"))) : Look.Hide,
            },
            new ButtonRow(pre + ".dns.auto", "Use automatic DNS (DHCP)")
            {
                Help = "Removes the typed-in servers", Text = "Automatic", From = "adapters", ReadLead = "The adapters", Write = Set(_ => []),
                Show = r => pick(r) is not { } a ? Look.Hide : a.Yes("addressing.dnsManual") ? new Look() : new Look { Disabled = true, Info = "This adapter already uses automatic DNS" },
            },
        ];
    }

    public static string[] Split(string? s) => (s ?? "").Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    /// A sentence for a test run of something the sidecar has no dry run for, so nothing is sent.
    public static Task<Answer> Dry(string would) => Task.FromResult(new Answer(true, "Test run, nothing changed: Mantle would " + would) { DryRun = true });

    /// One radio of the bar's own list (qs.get), the switch that Wi-Fi, Airplane mode and Bluetooth share.
    public static Write Radio(string part, string name) => new(async (p, v) =>
    {
        if (p.Road.Test) return await Dry($"turn {name} {(v.On ? "on" : "off")}").ConfigureAwait(true);
        var r = await p.Road.CommandAsync("qs.set", new JsonObject { ["part"] = part, ["value"] = v.On }).ConfigureAwait(true);
        if (!r.Ok) return Answer.No(r.Reason ?? Words.NoReason);
        return r.Has($"state.{part}.on") ? Answer.Now(r.Yes($"state.{part}.on")) : Answer.Now(r.Has("state.on") ? r.Yes("state.on") : v.On);
    });
}
