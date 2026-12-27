using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>Keyboard shortcuts (settings.js V.shortcuts): every key Mantle can own, what it does, whether Mantle has it right
/// now and why not, and the switch of the part that owns it.</summary>
[PageOf("shortcuts")]
public static class ShortcutsPage
{
    const string Lead = "Mantle's keyboard shortcuts";

    public static PageDef Page => new("shortcuts", "Keyboard shortcuts")
    {
        Icon = "keyboard", Help = "Every key Mantle owns",
        Reads = [Read.Command("mantle", "settings.mantle") with { On = ["settings.changed"] }],
        Groups =
        [
            new("Every key Mantle owns",
                new StatusRow("shortcuts.list", "Keyboard shortcuts")
                {
                    From = "mantle", ReadLead = Lead, Keywords = "hotkeys keys chords shortcuts rebinding",
                    Show = r => r["mantle"].List("shortcuts") is var all ? new()
                    {
                        Label = $"{Say.Plural(all.Count, "key")} Mantle can own · {all.Count(s => s.Yes("live"))} live now",
                        Help = "Rebinding is not available yet. A key that is off, or not live, goes to Windows as usual.",
                    } : null,
                }),
            GroupDef.Live("shortcuts.keys", "mantle", Keys, Lead),
        ],
    };

    static IEnumerable<GroupDef> Keys(Readings r)
    {
        var rows = r["mantle"].List("shortcuts").Where(s => Say.Words(s, "keys") != null).Select(Key).ToArray();
        if (rows.Length > 0) yield return new(null, rows);
    }

    static RowDef Key(Reading s)
    {
        string keys = s.Text("keys")!, what = Say.Words(s, "what") ?? keys;
        var owner = Say.Words(s, "ownerLabel") ?? Say.Words(s, "owner");
        bool on = s.Yes("on"), live = s.Yes("live");
        var state = live ? "Mantle has it" : Say.Cap(Say.Words(s, "why") ?? (on ? "Not live, and no reason came back" : "Off"));
        Write? write = s.Text("toggle.kind") switch
        {
            "feature" when Say.Words(s, "toggle.feature") is { } f => Write.Feature(f) with { Reads = ["mantle"] },
            "switcher" when Say.Words(s, "toggle.key") is { } k => MantlePage.SwitcherWrite(k),
            _ => null,
        };
        return new ToggleRow(SettingsSearch.ShortcutRow(keys), keys)
        {
            Help = owner != null && owner != what ? $"{what}\nPart of {owner}" : what, Write = write,
            Show = _ => new()
            {
                Value = on, Disabled = write == null, Tone = live ? Tone.Ok : on ? Tone.Warn : Tone.None,
                Reason = on && !live ? state : null, Info = on && !live ? null : state,
            },
        };
    }
}
