using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>System > About (system.js renderAbout): this PC's name, its parts, and the Windows on it.</summary>
[PageOf("system")]
public static class AboutPcPage
{
    public static PageDef Page => new("aboutpc", "About")
    {
        Order = 110, Icon = "about", Help = "Device specifications, rename PC, Windows specifications",
        Reads = [Read.Verb("about", "sysabout.get")],
        Groups =
        [
            new("Device specifications",
                new TextRow("system.about.name", "Device name")
                {
                    From = "about", ReadLead = "The device", Help = "Letters, numbers and hyphens, 1 to 15 characters. Takes effect after a restart",
                    Show = r => Look.Of(Shown(r["about"])) with
                    {
                        Info = r["about"].Text("device.pendingName") is { Length: > 0 }
                            ? $"Renamed: the new name takes effect after a restart. Until then this PC is still called {r["about"].Text("device.name")}" : null,
                    },
                    Write = Rename,
                    SearchLabel = "Rename this PC", Keywords = "device name computer name hostname", Uris = ["ms-settings:about"],
                },
                Part("processor", "Processor", a => a.Text("device.processor") is { Length: > 0 } p
                    ? a.Num("device.cores") is { } n ? $"{p} ({n:0} logical processors)" : p : null) with
                    { SearchLabel = "Device specifications", Keywords = "processor cpu ram memory specs" },
                Part("ram", "Installed RAM", a => a.Num("device.ramInstalledBytes") is > 0 and var all
                    ? a.Num("device.ramUsableBytes") is { } use ? $"{Say.Bytes(all)} ({Say.Bytes(use)} usable)" : Say.Bytes(all) : null),
                Part("storage", "Storage", a => a.Num("device.storageBytes") is { } b ? Say.Bytes(b) : null),
                Part("model", "Device", a => string.Join(" ", new[] { a.Text("device.manufacturer"), a.Text("device.model") }.Where(s => !string.IsNullOrWhiteSpace(s)))),
                Part("deviceId", "Device ID", a => a.Text("device.deviceId")),
                Part("productId", "Product ID", a => a.Text("device.productId")),
                Part("systemType", "System type", a => a.Text("device.systemType")),
                Part("penTouch", "Pen and touch", a => a.Text("device.penTouch"))),
            new("Windows specifications",
                Part("win.edition", "Edition", a => a.Text("windows.edition")),
                Part("win.version", "Version", a => a.Text("windows.version")) with { SearchLabel = "Windows specifications", Keywords = "version build edition winver" },
                Part("win.installed", "Installed on", a => a.Text("windows.installed")),
                Part("win.build", "OS build", a => a.Text("windows.build")),
                Part("win.experience", "Experience", a => a.Text("windows.experience"))),
        ],
    };

    static StatusRow Part(string key, string label, Func<Reading, string?> words)
        => SystemRows.Tells("system.about." + key, label, "about", "The device", a => Look.Of(SystemRows.OrDash(words(a))));

    /// The name a rename is waiting to give this PC, else the one it runs under.
    static string? Shown(Reading a) => a.Text("device.pendingName") is { Length: > 0 } p ? p : a.Text("device.name");

    /// No name, or the name it has already, never reaches the administrator prompt.
    static Write Rename
    {
        get
        {
            var ask = Write.Elevated("system.renamePc", "rename this PC", v => new JsonObject { ["name"] = v.Text }, a => a.Value("name"));
            return ask with
            {
                AgainMs = [300],   // the waiting name, read back from Windows
                Run = (p, v) =>
                {
                    var name = (v.Text ?? "").Trim();
                    var now = Shown(p.Readings["about"]);
                    if (name.Length == 0) return Task.FromResult(Answer.No("Type a name for this PC"));
                    return string.Equals(name, now, StringComparison.OrdinalIgnoreCase) ? Task.FromResult(Answer.Now(now)) : ask.Run(p, name);
                },
            };
        }
    }
}
