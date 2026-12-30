using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>Time &amp; language > Typing (ui/settings/sections/time.js typingPage).</summary>
[PageOf("time")]
public static class TypingPage
{
    const string P = "time.typing.", Lead = "The typing settings";

    static readonly (string Key, string Label, string Words)[] Switches =
    [
        ("touchSuggestions", "Show text suggestions when typing on the touch keyboard", "text prediction suggestions touch keyboard"),
        ("hwSuggestions", "Show text suggestions when typing on the physical keyboard", "text prediction hardware keyboard"),
        ("multilingual", "Multilingual text suggestions", "languages suggestions"),
        ("autocorrect", "Autocorrect misspelled words", "autocorrect spelling"),
        ("highlight", "Highlight misspelled words", "spellcheck spelling underline"),
        ("hwAutocorrect", "Autocorrect misspelled words I type on the physical keyboard", "autocorrect hardware keyboard"),
        ("spaceAfter", "Add a space after I choose a text suggestion", "space suggestion"),
        ("doubleTapPeriod", "Add a period after I double-tap the Spacebar", "period full stop spacebar"),
        ("insights", "Typing insights", "typing statistics insights"),
    ];

    public static PageDef Page => new("typing", "Typing")
    {
        Order = 30, Icon = "keyboard", Help = "Text suggestions, autocorrect, input methods",
        Reads = [Read.Verb("lang", "syslang.get", 10000), SystemRows.Mantle],
        Groups =
        [
            new("Text suggestions and autocorrect", [.. Switches.Select(s => new ToggleRow(P + s.Key, s.Label)
            {
                From = "lang", ReadLead = Lead, Keywords = s.Words, Uris = s.Key == "touchSuggestions" ? ["ms-settings:typing"] : [],
                Show = r => r["lang"].List("typing").FirstOrDefault(x => x.Text("key") == s.Key) is { } x
                    ? new Look { Value = x.Yes("on"), Info = x.Text("info"), Help = x.Text("registry") } : Look.Hide,
                Write = Write.Verb("syslang.setTyping", v => new JsonObject { ["key"] = s.Key, ["value"] = v.On }, r => r.Value("now")),
            })]),
            new("Emoji",
                SystemRows.Feature(P + "emoji", "emoji", "Mantle's emoji panel (Win+.)", "Win+. shows Mantle's emoji. Off, it shows Windows' own") with
                    { SearchLabel = "Mantle's emoji panel", Keywords = "win+. win+; emoji picker smiley symbols" },
                SystemRows.FeatureChoice(P + "emojiClose", "emoji", "closeAfterInsert", "Close after picking", "The panel closes when you pick an emoji. Off, it stays open so you can pick more") with
                    { Keywords = "emoji panel stay open" }),
            new("Advanced keyboard settings",
                new StatusRow(P + "defaultInput", "Override for default input method")
                {
                    From = "lang", ReadLead = Lead, Keywords = "input method keyboard layout default", Uris = ["ms-settings:keyboard"],
                    Show = r => ReadOnly(r["lang"].At("keyboard.defaultInput"), s => s),
                },
                new ToggleRow(P + "perApp", "Let me use a different input method for each app window")
                {
                    From = "lang", ReadLead = Lead, Keywords = "input method per app",
                    Show = r =>
                    {
                        var k = r["lang"].At("keyboard.perAppInput");
                        return new Look { Value = k.Yes("on"), Disabled = !k.Yes("on") && !k.No("on"), Reason = k.Text("reason") };
                    },
                    Write = Write.Verb("syslang.setPerAppInput", v => new JsonObject { ["on"] = v.On }, r => r.Value("now")),
                },
                new StatusRow(P + "languageBar", "Language bar")
                {
                    From = "lang", ReadLead = Lead, Keywords = "desktop language bar input indicator",
                    Show = r => ReadOnly(r["lang"].At("keyboard.languageBar"), Say.Cap),
                }),
        ],
    };

    static Look ReadOnly(Reading k, System.Func<string, string> say) => new()
    {
        Value = k.Text("text") is { Length: > 0 } t ? say(t) : "—", Reason = "Read only here: " + (k.Text("reason") is { Length: > 0 } why ? why : "no reason came back"),
    };
}
