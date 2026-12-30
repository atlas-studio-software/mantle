using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Pages;

// What the App history page does: Switch to, and starting Mantle's own record again.
public sealed partial class AppHistoryPage
{
    private const int NoteMs = 15_000;
    private const string
        Trash = "M2.8 4.2h10.4M6.2 4.2V2.8h3.6v1.4M4.2 4.2l.7 9h6.2l.7-9M6.8 6.8v4.2M9.2 6.8v4.2",
        NoFileWhy = "Windows did not say where its file is, so Properties cannot open";

    /// Busy notes have no end of their own: they stay until what they tell of is over.
    private sealed record Local(RowNote Note, double At, bool Stays);

    private readonly Dictionary<string, Local> _notes = new(StringComparer.Ordinal);
    private readonly HashSet<(string Key, string Action)> _busy = new();
    private (HistoryLine Line, double At)? _cleared;
    private bool _clearing;

    private double Now => Shell.Host.Clock.Time.GetUtcNow().ToUnixTimeMilliseconds();

    // ------------------------------------------------------------------ the button and the menu

    public override IReadOnlyList<PageCommand> Commands => new[]
    {
        new PageCommand("clear", "Delete usage history", Trash)
        {
            Tip = Theirs ? "Deletes Mantle's own record. Windows keeps its own." : "Mantle's own record starts again from now",
            Off = _clearing ? "Usage history is being deleted" : null,
        },
    };

    public override IReadOnlyList<MenuItem> RowMenu(TableItem row) => row is not TableItem<AppHistoryRow> { Row: { } r } ? Array.Empty<MenuItem>() : new[]
    {
        new MenuItem("Switch to", "switch") { Keys = "Enter" },
        MenuItem.Separator,
        new MenuItem("Search online", "search"),
        new MenuItem("Properties", "properties") { Off = string.IsNullOrEmpty(r.Path) ? r.PathWhy ?? NoFileWhy : null },
    };

    public override ValueTask<OpAnswer>? Enter(TableItem row) => DoAsync("switch", row);

    public override async ValueTask<OpAnswer> DoAsync(string id, TableItem? row)
    {
        if (id == "clear") return await ClearAsync().ConfigureAwait(true);
        if ((row ?? _table.Selected) is not TableItem<AppHistoryRow> { Row: { } r }) return OpAnswer.No("Choose an app first.");
        switch (id)
        {
            case "switch": return await OnRow(r, id, () => SwitchAsync(r)).ConfigureAwait(true);
            case "search":
                return await OnRow(r, id, () => Shell.OutsideAsync(Outside.Url, "https://www.bing.com/search?q=" + Uri.EscapeDataString(r.Name.Length > 200 ? r.Name[..200] : r.Name), "The search did not open")).ConfigureAwait(true);
            case "properties" when string.IsNullOrEmpty(r.Path): return OpAnswer.No((r.PathWhy ?? NoFileWhy) + ".");
            case "properties":
                return await OnRow(r, id, () => Shell.OpAsync(new Op("taskmgr.properties", new JsonObject { ["path"] = r.Path }) { Head = "Properties did not open" })).ConfigureAwait(true);
        }
        return OpAnswer.No(TaskCalls.NoCommand(id));
    }

    // ------------------------------------------------------------------ Delete usage history

    /// What came of the last delete, for a while.
    public HistoryLine? DeleteLine => !Attached ? null : _clearing ? new("Deleting usage history...")
        : _cleared is { } c && Now - c.At <= NoteMs ? c.Line : null;

    /// Only Mantle's record can be deleted: Windows has no door for its own. As in Windows, no question first.
    private async ValueTask<OpAnswer> ClearAsync()
    {
        if (_clearing) return OpAnswer.Cancel;
        if (Shell.Test) return Cleared(new("Test Mantle: usage history was not deleted."));
        _clearing = true;
        Redraw();
        string? why;
        try
        {
            var fresh = AppRecord.Read(Shell.Load(AppRecord.SaveKey), Now);
            fresh.Clear(Now);
            why = await Shell.Host.Save(AppRecord.SaveKey, fresh.Write()).ConfigureAwait(true);
            if (why is null) _own = fresh;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { why = PlatformWords.Why(e); }
        _clearing = false;
        var a = Cleared(why is not null ? new($"Usage history was not deleted: {why.TrimEnd('.')}.", Bad: true)
            : Theirs ? new("Mantle's own usage history deleted. The list shows Windows' history, which Mantle cannot delete.") : new("Usage history deleted."));
        Sampled();
        return a;

        OpAnswer Cleared(HistoryLine line)
        {
            _cleared = (line, Now);
            Shell.Host.Clock.Later(TimeSpan.FromMilliseconds(NoteMs + 50), Redraw);
            Redraw();
            // the line over the list says it, good or bad
            return new OpAnswer(!line.Bad, line.Text) { Told = true };
        }
    }

    // ------------------------------------------------------------------ Switch to

    private async ValueTask<OpAnswer> SwitchAsync(AppHistoryRow r)
    {
        var wait = TimeSpan.FromSeconds(4);
        Write(r, new RowNote($"Opening {r.Name}..."), stays: true);
        var list = await Shell.Calls.AskAsync("layouts.windows", new JsonObject(), wait, retry: false).ConfigureAwait(true);
        if (!list.Ok) return No($"Mantle could not list the windows ({list.Reason})");
        if (WindowOf(r, Json.Rows(list.Result, "windows").ToArray()) is not { } hwnd) return No($"{r.Name} is not running (no window of it is open on this desktop).");
        var a = await Shell.Calls.AskAsync("taskview.activate", new JsonObject { ["hwnd"] = hwnd, ["dry"] = Shell.Test, ["dryRun"] = Shell.Test }, wait, retry: false).ConfigureAwait(true);
        if (!a.Ok)
        {
            if (a.NeedsAdmin) return a;
            if (!await LateSwitch.CameAfterAll(hwnd.ToString(), a.Reason, a.TimedOut, Shell.Host.InFront, Shell.Host.Clock, Shell.Test).ConfigureAwait(true)) return No(a.Reason);
            a = OpAnswer.Yes;
        }
        Unwrite(r);
        if (Shell.Test) return new OpAnswer(true, $"Test Mantle: {r.Name} was not opened.") { DryRun = true };
        if (Shell.Settings.MinimizeOnUse) Shell.Host.Minimize();
        return a;

        OpAnswer No(string? why) => OpAnswer.No($"{r.Name} did not open: {why ?? "Windows gave no reason"}");
    }

    /// The app's own window: by its package, else its file, else the file's name, else the name it shows. The first way that
    /// finds one is the one that counts.
    private static JsonNode? WindowOf(AppHistoryRow r, JsonElement[] windows)
    {
        static string Low(string? s) => (s ?? "").Trim().ToLowerInvariant();
        static string Base(string s) => s[(s.LastIndexOf('\\') + 1)..];
        var package = AppPaths.PackageKey(r.Identity) ?? AppPaths.PackageOf(r.Path ?? r.Identity);
        var full = Low(r.Path ?? (AppRecord.IsPath(r.Identity) ? r.Identity : null));
        var file = full.Length > 0 ? Base(full) : r.Identity.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? Low(r.Identity[5..])
            : AppPaths.Tail(r.Identity) is { } tail ? Base(Low(tail)) : "";
        var name = Low(r.Name);
        var ways = new Func<JsonElement, bool>?[]
        {
            package is null ? null : w => AppPaths.PackageKey(Json.Str(w, "aumid")) == package,
            full.Length == 0 ? null : w => Low(Json.Str(w, "exe")) == full,
            file.Length == 0 ? null : w => Base(Low(Json.Str(w, "exe"))) == file,
            name.Length == 0 ? null : w => Low(Json.Str(w, "name")) == name || Low(Json.Str(w, "desc")) == name,
        };
        foreach (var way in ways.OfType<Func<JsonElement, bool>>())
            foreach (var w in windows)
                if (way(w) && w.TryGetProperty("hwnd", out var h) && h.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    return h.ValueKind == JsonValueKind.String ? JsonValue.Create(h.GetString()) : JsonValue.Create(h.GetInt64());
        return null;
    }

    // ------------------------------------------------------------------ what came of it, on the row

    private async ValueTask<OpAnswer> OnRow(AppHistoryRow r, string action, Func<ValueTask<OpAnswer>> go)
    {
        if (!_busy.Add((r.Key, action))) return OpAnswer.Cancel;
        try
        {
            Unwrite(r);
            return Tell(r, await go().ConfigureAwait(true));
        }
        finally { _busy.Remove((r.Key, action)); }
    }

    private OpAnswer Tell(AppHistoryRow r, OpAnswer a)
    {
        if (a.Cancelled || a.Told || (a.Ok && !a.DryRun)) return a;
        // no row to write it on: the page says it
        if (_table[r.Key] is null) { Unwrite(r); return a; }
        var setUp = a.NeedsAdmin && !Shell.Calls.HasAdmin && Shell.Host.SetUpAdmin is not null;
        Write(r, a.Ok
            ? new RowNote(a.Reason ?? "Test Mantle: nothing was done.")
            : new RowNote(a.Reason ?? "It did not work, and no reason came back.", NoteLook.Bad, setUp ? TaskShell.SetUpDo : null, setUp ? TaskShell.SetUpWords : null));
        return a with { Told = true };
    }

    private void Unwrite(AppHistoryRow r) { if (_notes.Remove(r.Key)) _table.Again(); }

    private void Write(AppHistoryRow r, RowNote note, bool stays = false)
    {
        _notes[r.Key] = new Local(note, Now, stays);
        _table.Again();
        if (!stays) Shell.Host.Clock.Later(TimeSpan.FromMilliseconds(NoteMs + 50), () => _table.Again());
    }

    private RowNote? NoteOf(AppHistoryRow r)
    {
        if (!Attached || !_notes.TryGetValue(r.Key, out var own)) return null;
        if (own.Stays || Now - own.At <= NoteMs) return own.Note;
        _notes.Remove(r.Key);
        return null;
    }

    /// Notes of rows that are gone go with them.
    private void Forget() { foreach (var k in _notes.Keys.Where(k => _table[k] is null && !_notes[k].Stays).ToArray()) _notes.Remove(k); }
}
