using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>Time &amp; language > Speech (ui/settings/sections/time.js speechPage): what is installed. Nothing here is changed.</summary>
[PageOf("time")]
public static class SpeechPage
{
    const string P = "time.speech.", Lead = "The speech settings";

    public static PageDef Page => new("speech", "Speech")
    {
        Order = 40, Icon = "microphone", Help = "Speech language, voices, recognizers",
        Reads = [Read.Verb("lang", "syslang.get", 10000)],
        Groups =
        [
            new(null,
                new StatusRow(P + "language", "Speech recognition languages")
                {
                    From = "lang", ReadLead = Lead, SearchLabel = "Speech language", Keywords = "speech recognition language", Uris = ["ms-settings:speech"],
                    Show = r => new Look
                    {
                        Value = string.Join(", ", r["lang"].List("speech.recognizers").Select(Language).OfType<string>().Distinct()) is { Length: > 0 } all ? all : "None installed",
                        Reason = Why(r),
                    },
                },
                new StatusRow(P + "defaultVoice", "Default voice")
                {
                    From = "lang", ReadLead = Lead, Keywords = "narrator voice text to speech tts",
                    Show = r => new Look
                    {
                        Value = r["lang"].List("speech.voices").FirstOrDefault(v => v.Yes("isDefault"))?.Text("name") ?? r["lang"].Text("speech.defaultVoice") ?? "Not set",
                        Reason = @"Read only here: Mantle lists the voices but does not change the default voice yet (Windows keeps it in HKCU\Software\Microsoft\Speech_OneCore\Voices, DefaultTokenId)",
                    },
                }),
            new("Installed voices",
                new ListRow(P + "voices", "Installed voices") { From = "lang", ReadLead = Lead, Keywords = "voices text to speech", Empty = "No voices are installed", Show = r => Items(r["lang"].List("speech.voices")) }),
            new("Speech recognizers",
                new ListRow(P + "recognizers", "Speech recognizers") { From = "lang", ReadLead = Lead, Keywords = "speech recognition dictation", Empty = "No speech recognizers are installed", Show = r => Items(r["lang"].List("speech.recognizers")) },
                new NoteRow(P + "why", "") { From = "lang", ReadLead = Lead, Show = r => Why(r) is { } why ? new Look { Label = why } : Look.Hide }),
        ],
    };

    static string? Why(Readings r) => r["lang"].Text("speech.reason") is { Length: > 0 } why ? "Read only here: " + why : null;
    static string? Language(Reading v) => v.Text("languageName") is { Length: > 0 } n ? n : v.Text("language");
    static Look Items(IReadOnlyList<Reading> all) => new()
    {
        Items = all.Select(v => new ListItem(HashKey.Of(v.Text("source") + v.Text("token")), v.Text("name") ?? "")
        {
            Value = v.Yes("isDefault") ? "Default" : null, Help = string.Join(" · ", new[] { Language(v), v.Text("gender"), v.Text("source") }.Where(s => !string.IsNullOrEmpty(s))),
        }).ToArray(),
    };
}
