using System;
using System.Collections.Generic;
using System.Linq;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Mantle.Core.Features.Search;

namespace Mantle.Core.Features.Launcher;

/// <summary>
/// The launcher's Run mode (Win+R) without its window (ui/launcher/launcher.js openSpecial, runRows, queueRun, activateRun,
/// runFailed): what the box starts with, the rows for a text, what a run's answer does to them. A row's line is its Path.
/// </summary>
public sealed class RunPage
{
    public const int DebounceMs = 60, NoteMs = 1400;
    public const string LineId = "run:line";
    public const string Empty = "Type the name of a program, folder, document or website, and Windows opens it.";
    public const string Silent = "It didn't run, and no reason came back.";
    public const string RequestFailed = "The run request failed: ";

    IReadOnlyList<string> _history = [];
    IReadOnlyList<RunPath> _paths = [];
    (string Line, string Note)? _kept;

    /// The box holds the last line, put there by the open: not a filter until something is typed.
    public bool Prefilled { get; private set; }
    /// The footer's words when the history could not be read (LAU-107).
    public string? Problem { get; private set; }

    public static bool Is(string kind) => kind is "runline" or "hist" or "path";

    /// An open. The text for a box that holds <paramref name="box"/>, and the note of a run that failed while the launcher was closed (LAU-106).
    public (string Text, string? Note) Open(string box)
    {
        Problem = null; _paths = []; Prefilled = false;
        if (_kept is { } k) { _kept = null; return (k.Line, k.Note); }
        return (Prefill(box), null);
    }

    /// The history came. The box's text: the last line when the box is still empty and there was no history to start with.
    public string History(IEnumerable<string> items, string box)
    {
        bool first = _history.Count == 0;
        _history = items.ToArray();
        Problem = null;
        return first ? Prefill(box) : box;
    }

    string Prefill(string box)
    {
        if (box.Length > 0 || _history.Count == 0) return box;
        Prefilled = true;
        return _history[0];
    }

    public void NoHistory(string? reason) =>
        Problem = "Your Run history could not be read, so only what you type can run. (" + (string.IsNullOrWhiteSpace(reason) ? "no reason given" : reason) + ")";

    /// The box was typed in, or a row was copied into it. True: ask run.complete for what it names.
    public bool Typed(string text)
    {
        Prefilled = false;
        if (text.Contains('\\')) return true;
        _paths = [];
        return false;
    }

    public void Paths(IEnumerable<RunPath> paths) => _paths = paths.ToArray();

    /// A line that ran goes to the front.
    public void Ran(string line) => _history = RunLine.Remember(_history, line);

    /// A run failed after the launcher closed (Windows' administrator prompt took the screen): the next open shows it.
    public void Keep(string line, string note) => _kept = (line, note);

    public LauncherGroups.Result Rows(string typed)
    {
        string t = typed.Trim();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { t };
        var groups = new List<LauncherGroup>();
        void Add(string key, string label, IEnumerable<LauncherRow> rows)
        {
            var list = rows.ToArray();
            if (list.Length > 0) groups.Add(new LauncherGroup(key, label, list, null));
        }
        if (t.Length > 0) Add("run", "Run", [Row("runline", LineId, t, "", "command")]);
        // cut to eight before the doubles go, as launcher.js matchHist does
        Add("recent", "Recent", RunLine.Complete(_history, Prefilled ? "" : t).Where(seen.Add).Select(h => Row("hist", "run:h:" + h.ToLowerInvariant(), h, "", "command")));
        Add("paths", "In this folder", _paths.Where(p => p.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && seen.Add(p.Text))
            .Select(p => Row("path", "run:p:" + p.Text.ToLowerInvariant(), p.Text, p.Dir ? "Folder" : "File", p.Dir ? "folder" : "file")));
        return new LauncherGroups.Result(groups, groups.SelectMany(g => g.Rows).ToArray());
    }

    static LauncherRow Row(string kind, string id, string line, string sub, string glyph) =>
        new(new LauncherItem { Id = id, Kind = kind, Name = line, Path = line, Subtitle = sub, Glyph = glyph }, null);

    /// The footer's keys (LAU-103).
    public static List<(string Key, string Word)> Hint(LauncherItem? item)
    {
        var keys = new List<(string, string)>();
        if (item != null)
        {
            keys.Add(("Enter", item.Kind == "path" ? "Open" : "Run"));
            keys.Add(("Ctrl+Shift+Enter", "As administrator"));
            if (item.Kind != "runline") keys.Add(("Tab", "Complete"));
        }
        keys.Add(("Esc", "Close"));
        return keys;
    }

    /// What a run that failed says (LAU-105).
    public static string Failed(string? reason, bool requestFailed) =>
        requestFailed ? RequestFailed + (string.IsNullOrWhiteSpace(reason) ? "no reason given" : reason) : string.IsNullOrWhiteSpace(reason) ? Silent : reason;
}
