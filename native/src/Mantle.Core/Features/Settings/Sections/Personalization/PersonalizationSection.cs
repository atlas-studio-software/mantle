using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>Personalization (ui/settings/sections/personalization.js).</summary>
[Section]
public static class PersonalizationSection
{
    public static SectionDef Section => new("personalization", "Personalization")
    {
        Icon = "palette", Order = 40, Help = "Background, colours, lock screen, fonts",
        Keywords = "personalize personalization appearance look wallpaper theme dark mode",
    };
}

/// <summary>What the Personalization pages share: how they read and change, and Electron's small words.</summary>
static class Perso
{
    /// Windows does part of a change a moment after it answers, so the page looks again.
    static readonly int[] Later = [300];

    public static JsonObject Pair(string key, Val v) => new() { ["key"] = key, ["value"] = v.Node };

    /// One <c>perso.set</c> key. <paramref name="to"/> turns the row's value into Windows', <paramref name="back"/> the answer's into the row's.
    public static Write Set(string key, Func<Val, Val>? to = null, Func<Val, Val>? back = null)
        => Write.Verb("perso.set", v => Pair(key, to == null ? v : to(v)), r => r.Value("now") is { IsNone: false } now && back != null ? back(now) : r.Value("now"), 15000) with { AgainMs = Later };

    public static async Task<Answer> SetAsync(PageRun p, string key, Val v)
        => Steps.Take(await p.Road.ChangeAsync("perso.set", Pair(key, v), 15000).ConfigureAwait(true));

    /// A typed box: nothing typed changes nothing.
    public static Write Typed(string verb, Func<string, JsonObject> args, int timeoutMs = 30000)
        => new(async (p, v) => v.Text?.Trim() is { Length: > 0 } s
            ? Steps.Take(await p.Road.ChangeAsync(verb, args(s), timeoutMs).ConfigureAwait(true))
            : Answer.Done) { AgainMs = Later };

    public static Write Again(Func<PageRun, Val, Task<Answer>> run) => new(run) { AgainMs = Later };

    public static string Base(string path) => path.Split('\\', '/').LastOrDefault(x => x.Length > 0) ?? path;

    /// The key of a list item whose name is a path or a font (personalization.js keyOf).
    public static string KeyOf(string s)
    {
        uint x = 5381;
        foreach (var r in s.EnumerateRunes()) x = unchecked(x * 33) ^ (uint)r.Value;
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        var k = "";
        do { k = digits[(int)(x % 36)] + k; x /= 36; } while (x > 0);
        return "k" + k;
    }

    public static string ReadOnly(string? why) => "Read only here: " + (why ?? NoReason);
    public const string NoReason = "no reason came back";

    /// A sentence without its full stop, to be joined with others.
    public static string? Said(string? s) => s?.Trim() is { Length: > 0 } t ? t.TrimEnd('.', ' ', '\t', '\n') : null;
    public static string? Join(params string?[] parts) => string.Join(". ", parts.Where(p => !string.IsNullOrEmpty(p))) is { Length: > 0 } s ? s : null;

    public static Read More => Read.Verb("more", "perso.more", 10000);
    public const string MoreLead = "These settings";

    /// A line of Windows' that Mantle only shows.
    public static StatusRow Told(string id, string label, Func<Reading, string> value, Func<Reading, string?> why, string? keywords, string? searchLabel = null, params string[] uris)
        => new(id, label)
        {
            From = "more", ReadLead = MoreLead, Keywords = keywords, SearchLabel = searchLabel, Uris = uris,
            Show = r => new Look { Value = value(r["more"]), Info = ReadOnly(why(r["more"])) },
        };
}
