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

using static DeviceParts;

[PageOf("devices")]
public static class AutoPlayPage
{
    const string NotChosen = "Not chosen (ask with a notification)";

    public static PageDef Page => new("autoplay", "AutoPlay")
    {
        Order = 80, Icon = "apps", Help = "What happens when you plug in a drive or card", Reads = [Read.Verb("autoplay", "autoplay.get"), Always],
        Groups =
        [
            new(null, new ToggleRow("devices.autoplay.enabled", "Use AutoPlay for all media and devices")
            {
                From = "autoplay", ReadLead = "AutoPlay", SearchLabel = "Use AutoPlay", Keywords = "autoplay autorun removable drive memory card", Uris = ["ms-settings:autoplay"],
                Show = r => new Look { Value = r["autoplay"].Yes("enabled"), Reason = r["autoplay"].Text("reason") },
                Write = Write.Verb("autoplay.enable", v => new() { ["on"] = v.On }, r => r.Value("now"), 8000),
            }),
            GroupDef.Live("devices.autoplay.media", "always", r => !r["autoplay"].Ok ? [] :
            [
                new("Choose AutoPlay defaults", Media(r["autoplay"], m => m.Text("page") == "settings")),
                new("More kinds of media", Media(r["autoplay"], m => m.Text("page") != "settings")),
            ]),
        ],
    };

    static RowDef[] Media(Reading a, Func<Reading, bool> which) => a.List("media").Where(which).Select(RowDef (m) =>
    {
        var media = m.Text("media");
        return new ChoiceRow("devices.autoplay." + Key(media), m.Text("label") ?? "")
        {
            Style = ChoiceStyle.Dropdown, From = "autoplay", ReadLead = "AutoPlay",
            Options = [new("", NotChosen), .. m.List("choices").Select(c => new Option(c.Text("handler"), c.Text("label") ?? c.Text("handler") ?? ""))],
            Show = r => new Look
            {
                Value = r["autoplay"].List("media").FirstOrDefault(x => x.Text("media") == media)?.Text("chosen") ?? "",
                Disabled = !r["autoplay"].Yes("enabled"), Info = r["autoplay"].Yes("enabled") ? null : "AutoPlay is off for everything",
            },
            Write = Choose(media),
        };
    }).ToArray();

    static Write Choose(string? media)
    {
        var send = Write.Verb("autoplay.choose", v => new() { ["media"] = media, ["handler"] = v.Text }, r => r.Value("now"), 8000);
        return new((p, v) => v.Text is { Length: > 0 } ? send.Run(p, v) : Task.FromResult(Answer.No("Pick one of the actions; Windows has no way to go back to \"not chosen\"")));
    }
}
