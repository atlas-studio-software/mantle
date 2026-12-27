using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

[PageOf("internet")]
public static class ProxyPage
{
    const string Script = "network.proxy.script", Manual = "network.proxy.manual";

    public static PageDef Page => new("proxy", "Proxy")
    {
        Order = 70, Icon = "proxy", Help = "Proxy server for web traffic",
        Reads = [Read.Verb("proxy", "netproxy.get", 6000)],
        Groups =
        [
            new("Automatic proxy setup",
                new ToggleRow("network.proxy.detect", "Automatically detect settings")
                {
                    From = "proxy", ReadLead = Lead, SearchLabel = "Automatically detect proxy settings", Keywords = "proxy wpad auto", Uris = ["ms-settings:network-proxy"],
                    Show = r => Look.Of(r["proxy"].Yes("autoDetect")), Write = Set((_, v) => new() { ["autoDetect"] = v.On }, r => r.Value("now.autoDetect")),
                },
                new ToggleRow(Script, "Use setup script")
                {
                    From = "proxy", ReadLead = Lead, Keywords = "pac proxy script", Show = r => Look.Of(r["proxy"].Yes("script.on")),
                    Write = Set((p, v) => new() { ["script"] = Some(("on", v.On), ("url", Typed(p, Script + ".url"))) }, r => r.Value("now.script.on")),
                },
                new TextRow(Script + ".url", "Script address")
                {
                    From = "proxy", ReadLead = Lead, Placeholder = "http://proxy.example/proxy.pac", Show = r => Look.Of(r["proxy"].Text("script.url") ?? ""), Write = Write.Keep(),
                },
                new ButtonRow(Script + ".save", "Save the script address")
                {
                    From = "proxy", ReadLead = Lead, Text = "Save", Tone = Tone.Info,
                    Write = Set((p, _) => new() { ["script"] = new JsonObject { ["on"] = p.Readings["proxy"].Yes("script.on"), ["url"] = p.Readings.ValueOf(Script + ".url").Text ?? "" } })
                        with { Clears = [Script + ".url"] },
                }),
            new("Manual proxy setup",
                new ToggleRow(Manual, "Use a proxy server")
                {
                    From = "proxy", ReadLead = Lead, Keywords = "manual proxy server port bypass", Show = r => Look.Of(r["proxy"].Yes("manual.on")),
                    Write = Set((p, v) => new() { ["manual"] = Some(("on", v.On), ("server", Typed(p, Manual + ".server")), ("port", Port(p) is > 0 and var n ? JsonValue.Create(n) : null)) }, r => r.Value("now.manual.on")),
                },
                new TextRow(Manual + ".server", "Proxy IP address") { From = "proxy", ReadLead = Lead, Placeholder = "proxy.example", Show = r => Look.Of(r["proxy"].Text("manual.server") ?? ""), Write = Write.Keep() },
                new NumberRow(Manual + ".port", "Port") { From = "proxy", ReadLead = Lead, Min = 1, Max = 65535, Show = r => Look.Of(r["proxy"].Num("manual.port") ?? 0), Write = Write.Keep() },
                new TextRow(Manual + ".bypass", "Don't use the proxy server for these addresses (separate with semicolons)")
                {
                    From = "proxy", ReadLead = Lead, Placeholder = "*.example.org; 10.*", Write = Write.Keep(),
                    Show = r => Look.Of(string.Join("; ", r["proxy"].List("manual.bypass").Select(x => x.Value("").ToString()))),
                },
                new ToggleRow(Manual + ".local", "Don't use the proxy server for local (intranet) addresses")
                {
                    From = "proxy", ReadLead = Lead, Show = r => Look.Of(r["proxy"].Yes("manual.local")), Write = Write.Keep(),
                },
                new ButtonRow(Manual + ".save", "Save the proxy server")
                {
                    From = "proxy", ReadLead = Lead, Text = "Save", Tone = Tone.Info,
                    Write = Set((p, _) => new()
                    {
                        ["manual"] = new JsonObject
                        {
                            ["on"] = p.Readings["proxy"].Yes("manual.on"), ["server"] = p.Readings.ValueOf(Manual + ".server").Text ?? "", ["port"] = Port(p),
                            ["bypass"] = new JsonArray(Split(p.Readings.ValueOf(Manual + ".bypass").Text).Select(s => (JsonNode?)s).ToArray()),
                            ["local"] = p.Readings.ValueOf(Manual + ".local").On,
                        },
                    }) with { Clears = [Manual + ".server", Manual + ".port", Manual + ".bypass", Manual + ".local"] },
                }),
        ],
    };

    const string Lead = "The proxy settings";
    static Write Set(Func<PageRun, Val, JsonObject> args, Func<Reading, Val>? back = null) => Write.Verb("netproxy.set", args, back, 8000);
    static string? Typed(PageRun p, string row) => p.Readings.ValueOf(row).Text is { Length: > 0 } s ? s : null;
    static long Port(PageRun p) => (long)(p.Readings.ValueOf(Manual + ".port").Number ?? 0);
    /// Only what there is: an address left out stays as Windows has it.
    static JsonObject Some(params (string Key, JsonNode? Value)[] parts)
    {
        var o = new JsonObject();
        foreach (var (k, v) in parts) if (v != null) o[k] = v;
        return o;
    }
}
