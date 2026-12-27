using System;
using System.Text.Json;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;

/// <summary>A read of something Electron's Mantle has and this one may not have yet. A command nobody registered answers
/// <c>{notYet:true}</c>, so the page draws one plain sentence and none of the controls. The kit's words for an unknown
/// command ("needs a newer version of Mantle. Restart Mantle to finish updating it") would send a person round in circles
/// here. The day the feature is written the page works with no change.</summary>
static class NotInNative
{
    static readonly Reading NotYet = Reading.Good(JsonDocument.Parse("""{"notYet":true}""").RootElement);

    /// The bus's own words for a command nobody registered (CommandBus).
    internal static bool Unknown(Reading r) => !r.Ok && r.Reason?.Contains("Mantle has no command called", StringComparison.Ordinal) == true;

    internal static Read Command(string name, string command) => new(name, async p =>
    {
        var r = await p.Road.CommandAsync(command, null).ConfigureAwait(false);
        return Unknown(r) ? NotYet : r;
    });

    internal static bool Is(Reading r) => r.Yes("notYet");

    /// The page's one sentence: drawn only while the feature is missing.
    internal static NoteRow Note(string id, string read, string words) => new(id, words) { Show = r => Is(r[read]) ? new Look() : Look.Hide };
}
