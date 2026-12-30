using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>Marks a static class with a <c>public static SectionDef Section</c>. The source generator finds it; there is no list to add it to.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SectionAttribute : Attribute { }

/// <summary>Marks a static class with a <c>public static PageDef Page</c> that belongs to the section with this id. One
/// file per page: a page lane adds a file and edits none.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PageOfAttribute : Attribute
{
    public PageOfAttribute(string section) { Section = section; }
    public string Section { get; }
}

/// What the generator finds: each is made on demand, so one page that throws while it is made is one page down.
public sealed record PageSource(string Id, Func<PageDef> Make);
public sealed record SectionSource(string Id, Func<SectionDef> Make, IReadOnlyList<PageSource> Pages);

public enum SectionGroup { Home, Windows, Mantle }

/// A place in Mantle Settings.
public sealed record Place(string Section, string? Page = null, string? Row = null);

public sealed record SectionDef(string Id, string Title)
{
    public SectionGroup Group { get; init; } = SectionGroup.Windows;
    public string? Icon { get; init; }
    /// The place in the sidebar, low first. Null = 500.
    public double? Order { get; init; }
    public string Help { get; init; } = "";
    public string Keywords { get; init; } = "";
    public IReadOnlyList<string> Uris { get; init; } = Array.Empty<string>();
    /// Filled from the [PageOf] classes. One page whose id is the section's = a section without sub-pages.
    public IReadOnlyList<PageDef> Pages { get; init; } = Array.Empty<PageDef>();
}

public sealed record PageDef(string Id, string Title)
{
    /// The place in the section's list, low first.
    public double Order { get; init; } = 500;
    public string? Icon { get; init; }
    public string Help { get; init; } = "";
    public IReadOnlyList<string> Uris { get; init; } = Array.Empty<string>();
    /// The section ids of before the categories that this page took over (<c>display</c>, <c>power</c>): links to them come here.
    public IReadOnlyList<string> Replaces { get; init; } = Array.Empty<string>();
    /// Run when the page is left: another page, a hidden or a closed window. For what only makes sense while it is looked at.
    public Func<PageRun, Task>? Left { get; init; }
    /// What the page needs to know. Nothing is read while the page is not on screen.
    public IReadOnlyList<Read> Reads { get; init; } = Array.Empty<Read>();
    public IReadOnlyList<GroupDef> Groups { get; init; } = Array.Empty<GroupDef>();
    /// The rows known without reading anything: the ones search can list.
    public IEnumerable<RowDef> Rows => Groups.SelectMany(g => g.Rows);
}

/// <summary>A card of rows under a title (null = no title). <see cref="Live"/> holds a place for cards made from what was read.</summary>
public sealed record GroupDef(string? Title, params RowDef[] Rows)
{
    public LiveGroups? Made { get; init; }

    /// <summary>Cards made from an answer: a card per app that plays sound, a slider per channel, the sidecar's own list of
    /// mouse settings. <paramref name="make"/> runs again at every answer. Rows are matched by id: one that comes back with
    /// the same id and kind keeps its control, its held value and what is being dragged or typed, so an id must name the
    /// thing (<see cref="Key"/>), never its place in the list. Until the read answers nothing is drawn; if it fails
    /// the place says why, under <paramref name="id"/>.</summary>
    public static GroupDef Live(string id, string from, Func<Readings, IEnumerable<GroupDef>> make, string readLead = "This list")
        => new((string?)null) { Made = new LiveGroups(id, from, make, readLead) };

    /// Any text as a part of a row id, the letters Electron's sections make of it (rowKey): <c>sound.mixer.</c> + Key(app).
    public static string Key(string text)
    {
        var k = string.Concat(text.ToLowerInvariant().Take(60).Select(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '+' or '-' ? c : '_'));
        return k.Length == 0 ? "_" : k;
    }
}
public sealed record LiveGroups(string Id, string From, Func<Readings, IEnumerable<GroupDef>> Make, string ReadLead);

/// <summary>One thing a page reads, under a name its rows use. It is read when the page opens, every
/// <see cref="Every"/> while it is on screen, after a change on a row that lives on it, and on each push in <see cref="On"/>.</summary>
public sealed record Read(string Name, Func<PageRun, Task<Reading>> Get)
{
    public TimeSpan? Every { get; init; }
    /// The pace when it depends on what was read (2 s while Windows looks for updates, else 60 s). Asked again after every
    /// answer and pick; null from it = not now. Wins over <see cref="Every"/>.
    public Func<Readings, TimeSpan?>? Pace { get; init; }
    /// False = not needed now: it is not asked and its answer is Waiting (the queue of the open printer, while none is open).
    public Func<Readings, bool>? When { get; init; }
    /// Set = this read asks nothing: it is made of the pushes in <see cref="On"/>, from the answer so far and the push.
    internal Func<Reading, Reading, Reading>? Fold { get; init; }
    /// Pushes that mean "read again": a sidecar event (<c>battery</c>) or a Mantle one (<c>settings.changed</c>).
    public IReadOnlyList<string> On { get; init; } = Array.Empty<string>();
    /// Quick settings' shared watch (<c>qs.watch</c>) is held while the page is on screen, so its pushes come.
    public bool QsWatch { get; init; }

    /// A sidecar verb that only reads (<c>syspower.get</c>).
    public static Read Verb(string name, string verb, int timeoutMs = 8000, Func<PageRun, JsonObject>? args = null)
        => new(name, p => p.Road.VerbAsync(verb, args?.Invoke(p), timeoutMs));
    /// A Mantle command that only reads (<c>powermode.get</c>, <c>settings.mantle</c> for features and options).
    public static Read Command(string name, string command, Func<PageRun, JsonObject>? args = null)
        => new(name, p => p.Road.CommandAsync(command, args?.Invoke(p)));
    /// <summary>What pushes said (a pairing's step, a microphone's level): Waiting until the first, then the last one, or
    /// what <paramref name="fold"/> makes of the answer so far and the new push. <see cref="Write.Clears"/> empties it.</summary>
    public static Read Push(string name, string ev, Func<Reading, Reading, Reading>? fold = null)
        => new(name, _ => Task.FromResult(Reading.Waiting)) { On = new[] { ev }, Fold = fold ?? ((_, now) => now) };
    /// The section's own saved choices (<c>sections.&lt;id&gt;</c> in Mantle Settings' file).
    public static Read Prefs(string name) => new(name, p => Task.FromResult(p.Road.Prefs(p.Section)));
}

/// <summary>What a change does. Make one with the static methods; the kit runs it, so a page never touches busy states,
/// springing back, test runs or prompts.</summary>
public sealed record Write(Func<PageRun, Val, Task<Answer>> Run)
{
    /// Set = Windows asks for an administrator to "&lt;Admin&gt;" ("turn hibernation on or off"); the shield is drawn.
    public string? Admin { get; init; }
    /// Kept rows (by row id) and pushed reads (by name) to empty: a row once the change took, a pushed read as soon as it ended.
    public IReadOnlyList<string> Clears { get; init; } = Array.Empty<string>();
    /// Read the page again this many ms after it took, for what Windows does a moment later.
    public IReadOnlyList<int> AgainMs { get; init; } = Array.Empty<int>();
    /// Reads (by name) to read again once it ended, besides the one its row lives on.
    public IReadOnlyList<string> Reads { get; init; } = Array.Empty<string>();
    /// The value stays on the page (<see cref="Keep"/>).
    public bool Keeps { get; internal init; }
    /// Where a kept press goes: what it opened stands somewhere else on the page.
    public Place? Go { get; init; }

    /// <summary>A sidecar verb that changes Windows. A test run sends it as a dry run. <paramref name="args"/> is given the
    /// page too (<c>p.Readings.ValueOf("...")</c> for kept rows). <paramref name="back"/> picks the value Windows has now
    /// out of the answer (none = what was asked for).</summary>
    public static Write Verb(string verb, Func<PageRun, Val, JsonObject> args, Func<Reading, Val>? back = null, int timeoutMs = 20000)
        => new(async (p, v) => Take(await p.Road.ChangeAsync(verb, args(p, v), timeoutMs).ConfigureAwait(true), back));
    public static Write Verb(string verb, Func<Val, JsonObject> args, Func<Reading, Val>? back = null, int timeoutMs = 20000)
        => Verb(verb, (_, v) => args(v), back, timeoutMs);

    /// A Mantle command that changes something (<c>powermode.set</c>); the command itself knows a test run.
    public static Write Command(string command, Func<PageRun, Val, JsonObject> args, Func<Reading, Val>? back = null)
        => new(async (p, v) => Take(await p.Road.CommandAsync(command, args(p, v)).ConfigureAwait(true), back));
    public static Write Command(string command, Func<Val, JsonObject> args, Func<Reading, Val>? back = null)
        => Command(command, (_, v) => args(v), back);

    /// One administrator prompt for one named action (sidecar/ELEVATE.md). <paramref name="does"/> finishes "Windows will ask for administrator permission to ...".
    public static Write Elevated(string action, string does, Func<PageRun, Val, JsonObject> args, Func<Reading, Val>? back = null)
        => new(async (p, v) => Take(await p.Road.ElevateAsync(action, args(p, v), p.Section).ConfigureAwait(true), back)) { Admin = does };
    public static Write Elevated(string action, string does, Func<Val, JsonObject> args, Func<Reading, Val>? back = null)
        => Elevated(action, does, (_, v) => args(v), back);

    /// A feature's switch.
    public static Write Feature(string feature) => Command("settings.enable",
        v => new JsonObject { ["feature"] = feature, ["on"] = v.On }, r => r.Has("feature.enabled") ? r.Yes("feature.enabled") : default);
    /// A feature's option.
    public static Write FeatureOption(string feature, string key) => Command("settings.option",
        v => new JsonObject { ["feature"] = feature, ["key"] = key, ["value"] = v.Node }, r => r.Value("option.value"));
    /// One of the section's own saved choices.
    public static Write Pref(string key) => new((p, v) => p.Road.SetPrefAsync(p.Section, key, v));
    /// <summary>Changes nothing: the value stays on the page, for <see cref="Readings.ValueOf"/>. For "which screen" pickers
    /// and for forms: every field keeps, one button writes them all and names them in <see cref="Clears"/>. A kept value wins
    /// over every later answer until it is cleared, the page is closed, or a choice loses that option.
    /// <paramref name="reads"/> are the reads that depend on it, read again at once.</summary>
    public static Write Keep(params string[] reads) => new((p, v) => Task.FromResult(Answer.Now(v))) { Keeps = true, Reads = reads };

    internal static Answer Take(Reading r, Func<Reading, Val>? back) => Steps.Take(r, back);
}
