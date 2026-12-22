using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Launcher;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Search;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// The launcher's files (launcher.js queueFiles / runFiles): asked 150 ms after the last keystroke, never on the open path;
/// an answer to an older question is dropped; the last answer's rows stay while their names still match what is typed.
/// </summary>
internal sealed partial class LauncherSurface
{
    List<LauncherRow> _files = [];
    string _fileQ = "";
    FileState _fileState = new("idle");
    bool _filePending;
    int _fileSeq;
    DispatcherQueueTimerLike? _fileTimer;

    void QueueFiles()
    {
        _fileTimer?.Stop();
        _filePending = LauncherFiles.Wants(_q.Text);
        // nothing to ask and nothing to clear: no timer (every plain open)
        if (!_filePending && _files.Count == 0 && _fileState.Status == "idle") { _fileTimer = null; _fileSeq++; return; }
        _fileTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, LauncherFiles.DebounceMs, RunFiles);
    }

    void ClearFiles()
    {
        _fileTimer?.Stop(); _fileTimer = null;
        _fileSeq++;
        _files = []; _fileQ = ""; _filePending = false; _fileState = new("idle");
    }

    async void RunFiles()
    {
        _fileTimer = null;
        string q = _q.Text.Trim();
        if (!_shown || _mode == QuickMode) return;
        if (!LauncherFiles.Wants(q)) { ClearFiles(); Merge(); return; }
        int mine = ++_fileSeq;
        var r = await Call("search.files", new JsonObject { ["q"] = q });
        if (mine != _fileSeq) return;                                        // a newer question is on its way
        _filePending = false;
        if (r.Ok && Bool(r.Result, "superseded")) { if (_shown) Merge(); return; }
        if (r.Ok && Bool(r.Result, "ok"))
        {
            _files = r.Result.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
                ? items.EnumerateArray().Select(e => new LauncherRow(ItemOf(e), e.TryGetProperty("score", out var s) && s.TryGetInt32(out int n) ? n : null)).ToList() : [];
            _fileQ = q.ToLowerInvariant();
            _fileState = new("ok", Str(r.Result, "reason") ?? "");
        }
        else
        {
            _files = []; _fileQ = "";
            string? why = r.Ok ? Str(r.Result, "reason") : r.RequestFailed ? "the file search request failed: " + r.Error : r.Error;
            _fileState = new("error", string.IsNullOrEmpty(why) ? "the file search failed and gave no reason" : why);
        }
        if (_ctx.Test) _ctx.Log.Line($"files: {_fileState.Status}, {_files.Count} row(s)");
        if (_shown && _mode != QuickMode) Merge();
    }

    IEnumerable<LauncherRow> FilesFor(string typed)
    {
        string q = typed.Trim().ToLowerInvariant();
        return q.Length < LauncherGroups.FileMin ? [] : _fileQ == q ? _files : _files.Where(f => LauncherFiles.StillMatches(f.Item.Name, q));
    }
}
