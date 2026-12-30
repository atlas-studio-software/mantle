using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>Everything a settings page may ask of the outside world. Tests give a fake, so no test reaches Windows.
/// No method throws: a failure is a <see cref="Reading"/> or <see cref="Answer"/> with its reason.</summary>
public interface ISettingsRoad
{
    /// True in a test run: nothing may change and no prompt may appear.
    bool Test { get; }
    /// A sidecar verb that only reads.
    Task<Reading> VerbAsync(string verb, JsonObject? args, int timeoutMs);
    /// A sidecar verb that changes Windows; a test run sends it with <c>dryRun</c>.
    Task<Reading> ChangeAsync(string verb, JsonObject args, int timeoutMs);
    /// A Mantle command.
    Task<Reading> CommandAsync(string command, JsonObject? args);
    /// One administrator prompt for one named action. A test run never prompts.
    Task<Reading> ElevateAsync(string action, JsonObject args, string section);
    /// The section's own saved choices.
    Reading Prefs(string section);
    Task<Answer> SetPrefAsync(string section, string key, Val value);
    /// Each push from now on of a sidecar event (<c>battery</c>) or a Mantle one (<c>settings.changed</c>), until disposed.
    IDisposable On(string ev, Action<Reading> push);
    /// Quick settings' shared watch, held for Mantle Settings until disposed.
    IDisposable HoldQs();
}

/// <summary>What a page's reads and writes are given: the road, where they are, and the last answers.</summary>
public sealed record PageRun(ISettingsRoad Road, string Section, string Page, Readings Readings);

/// <summary>The last answer of each read on the page, by name. One not answered yet is <see cref="Reading.Waiting"/>.</summary>
public sealed class Readings
{
    readonly Dictionary<string, Reading> _all = new(StringComparer.Ordinal);
    readonly Dictionary<string, string?> _open = new(StringComparer.Ordinal);
    readonly Dictionary<string, Val> _values = new(StringComparer.Ordinal);

    public Reading this[string name] => _all.TryGetValue(name, out var r) ? r : Reading.Waiting;
    /// What a row shows now: the screen chosen above, a form's kept fields.
    public Val ValueOf(string rowId) => _values.TryGetValue(rowId, out var v) ? v : default;

    /// The key of the item that is open in a list, or null.
    public string? OpenIn(string listRowId) => _open.GetValueOrDefault(listRowId);

    internal void SetOpen(string listRowId, string? key) => _open[listRowId] = key;
    internal void Set(string name, Reading r) => _all[name] = r;
    internal void SetValue(string rowId, Val v) => _values[rowId] = v;
}

/// <summary>The kit's own sentences, the same as Electron's (ui/settings/kit.js).</summary>
public static class Words
{
    public const string NoReason = "It did not take, and no reason came back";
    public const string Cancelled = "You said no to the administrator prompt; nothing changed.";
    public const string TestRun = "Test run: nothing was changed";
    public const string WaitingForAdmin = "Waiting for the administrator prompt…";
    public const string NoAnswer = "Windows gave no answer. Try again in a moment";
    /// What a list says while it is read: "The saved networks" makes "Reading the saved networks…".
    public static string ReadingList(string lead) => lead.StartsWith("The ", StringComparison.Ordinal) ? $"Reading t{lead[1..]}…" : "Reading…";
    public const string AskAdmin = "Windows will ask for administrator permission to ";
    /// What is said of a page of Windows Settings that did not open: the one place that puts words in front of its reason.
    public static string WindowsDidNotOpen(string? reason) => "Windows Settings did not open: " + PlainWords.Of(string.IsNullOrWhiteSpace(reason) ? NoReason : reason);
}
