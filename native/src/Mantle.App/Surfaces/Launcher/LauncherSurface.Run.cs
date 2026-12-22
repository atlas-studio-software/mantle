using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Launcher;
using Mantle.Core.Features.LauncherIndex;
using Mantle.Core.Features.Run;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Mantle.App.Surfaces.Launcher;

/// <summary>
/// Run (Win+R) in the launcher's window (launcher.js openSpecial, runRows, queueRun, activateRun, runFailed; LAU-101..107).
/// Core's RunPage decides the rows and the words; this asks run.history, run.complete and run.exec and draws the answers.
/// What is typed here is private: no log line holds it outside --test (Say).
/// </summary>
internal sealed partial class LauncherSurface
{
    const string RunMode = LauncherMemory.Run;
    readonly RunPage _run = new();
    DispatcherQueueTimerLike? _runTimer;
    int _runSeq, _runOpen;

    /// Quick links and Run draw their own rows: no search, no files, nothing kept.
    bool Special => _mode is QuickMode or RunMode;

    /// Win+R (Core's RunFeature, on the host thread). Null = it is opening, else why it cannot.
    void RunCreate() => RunFeature.OpenLauncher = (mode, why) =>
        _ctx.Dispatcher.TryEnqueue(() => OpenIn(mode, null, why)) ? null : "the launcher's window is gone";

    void RunDestroy() { RunFeature.OpenLauncher = null; RunStop(); }

    /// Leaving Run or closing: a late answer has nowhere to land.
    void RunStop() { _runTimer?.Stop(); _runTimer = null; _runSeq++; _runOpen++; }

    /// The box, the note and the rows a Run open starts with (nothing is drawn yet).
    void RunStart(string box)
    {
        RunStop();
        _seq++;                                                            // a late apps answer is not Run's
        _getting?.Stop(); _getting = null;
        _userMoved = false;
        ClearFiles();
        var (text, note) = _run.Open(box);
        PutText(text);
        _note = note == null ? null : (RunPage.LineId, LauncherWords.Line(note), false);
        _view = _run.Rows(text);
        _sel = 0;
    }

    /// Show()'s rows in Run mode: what is known now at once, the history when it answers. False in the other modes.
    bool RunOpening()
    {
        if (_mode != RunMode) return false;
        RunDraw();
        int n = _view.Flat.Count;
        NextFrame(() => { LastOpenMs = Ms(_openTs); _ctx.Log.Line($"first frame with rows {LastOpenMs:0.0} ms after the open (run; {n} row(s))"); });
        return true;
    }

    /// Run over an open launcher: what is typed stays (OpenIn), an empty box gets the last line.
    void RunOver(string box)
    {
        SetMode(RunMode);
        RunStart(box);
        RunDraw();
        _q.SelectAll();
    }

    void RunDraw()
    {
        if (_scroll.VerticalOffset > 0) _scroll.ChangeView(null, 0, null, true);
        Render();
        Footer();
        RunHistory();
    }

    async void RunHistory()
    {
        int open = _runOpen;
        var r = await Call("run.history");
        if (open != _runOpen || !_shown || _mode != RunMode) return;       // closed, or another open, since
        if (r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            string text = _run.History(items.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!), _q.Text);
            if (text != _q.Text) { PutText(text); _q.SelectAll(); }
        }
        else _run.NoHistory(r.Error);
        _ctx.Log.Line(_run.Problem == null ? "run: the history is in" : "run: the history could not be read");
        RunRedraw();
        Footer();
    }

    /// The rows for the box as it is. The selection stays on its row once the user has moved it, else it is the first.
    void RunRedraw()
    {
        string? keep = _userMoved && _view.Flat.Count > _sel ? _view.Flat[_sel].Item.Id : null;
        _view = _run.Rows(_q.Text);
        _sel = LauncherKeys.Keep(keep, _view.Flat);
        if (_note is { } n && !_view.Flat.Any(x => x.Item.Id == n.Id)) _note = null;
        Render();
    }

    /// The box changed: rows at once, a folder's entries 60 ms after the last key.
    void RunTyped(string text)
    {
        _memory.Typed();
        _userMoved = false;
        _hideTimer?.Stop(); _hideTimer = null;
        _note = null;
        if (_scroll.VerticalOffset > 0) _scroll.ChangeView(null, 0, null, true);
        bool ask = _run.Typed(text);
        RunRedraw();
        _runTimer?.Stop(); _runTimer = null;
        int seq = ++_runSeq;
        if (ask) _runTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, RunPage.DebounceMs, () => { _runTimer = null; _ = RunComplete(text, seq); });
    }

    async Task RunComplete(string text, int seq)
    {
        var r = await Call("run.complete", new JsonObject { ["typed"] = text });
        if (seq != _runSeq || !_shown || _mode != RunMode) return;         // a newer text, or a close, since
        _run.Paths(r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Select(x => new RunPath(Str(x, "text") ?? "", Bool(x, "dir"))).Where(p => p.Text.Length > 0) : []);
        if (!r.Ok) _ctx.Log.Line("run: a folder could not be listed");
        RunRedraw();
    }

    /// OnKey's ask in Run mode: Enter (Ctrl+Shift = as administrator), and Tab, which puts a row's line in the box. True = handled.
    bool RunKey(KeyRoutedEventArgs e)
    {
        if (_mode != RunMode) return false;
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) RunActivate(Held(VirtualKey.Control) && Held(VirtualKey.Shift));   // a held Enter is ignored (LAU-052)
            return true;
        }
        if (e.Key != VirtualKey.Tab || Held(VirtualKey.Shift)) return false;
        e.Handled = true;
        if (_view.Flat.Count > _sel && _view.Flat[_sel].Item is { Kind: not "runline" } it)
        {
            _q.Text = it.Path;                                             // its change event asks for the rows
            _q.Select(it.Path.Length, 0);
            if (_ctx.Test) _ctx.Log.Line("run: Tab put " + Say(it) + " in the box");
        }
        return true;
    }

    /// Activate()'s ask in Run mode: a row by Enter or a click. True = handled.
    bool RunActivate(bool admin)
    {
        if (_mode != RunMode) return false;
        _hideTimer?.Stop(); _hideTimer = null;
        if (_view.Flat.Count > _sel) RunGo(_view.Flat[_sel].Item, admin);
        return true;
    }

    async void RunGo(LauncherItem it, bool admin)
    {
        string line = it.Path, action = admin ? "runas" : "run";
        if (!_fire.Take(it.Id, action, NowMs)) { if (_ctx.Test) _ctx.Log.Line("Enter on " + Say(it) + ": held back, it is already going"); return; }
        if (it.Kind != "runline") PutText(line);
        long open = _openTs;
        var r = await Call("run.exec", new JsonObject { ["line"] = line, ["admin"] = admin });
        _fire.Done(it.Id, action);
        bool ok = r.Ok && Bool(r.Result, "ok"), dry = ok && Bool(r.Result, "dryRun");
        string? why = r.Ok ? Str(r.Result, "reason") : r.Error;
        _ctx.Log.Line($"run: Enter on {Say(it)}{(admin ? " as administrator" : "")}: {(ok ? dry ? "dry run" : "ok" : "FAILED")}{(_ctx.Test && !string.IsNullOrWhiteSpace(why) ? " (" + why + ")" : "")}");
        if (!ok) { RunFailed(line, RunPage.Failed(why, !r.Ok)); return; }
        _run.Ran(line);
        _memory.Acted();
        if (!_shown || open != _openTs || _mode != RunMode) return;        // closed, or another open, since: it ran, and that is all
        if (!dry && string.IsNullOrWhiteSpace(why)) { Hide("launched"); return; }
        SetNote(it.Id, string.IsNullOrWhiteSpace(why) ? "a dry run: nothing was opened" : why, true);
        if (!dry) _hideTimer = DispatcherQueueTimerLike.After(_ctx.Dispatcher, RunPage.NoteMs, () => { _hideTimer = null; if (open == _openTs) Hide("launched"); });
    }

    /// Said under the line, which is back in the box. When the launcher closed meanwhile (Windows' administrator prompt took the
    /// screen) it opens again with it; when it is up for something else, the next Run shows it.
    void RunFailed(string line, string words)
    {
        if (_shown && _mode == RunMode)
        {
            PutText(line);
            _userMoved = false;
            _run.Typed(line);
            RunRedraw();
            SetNote(RunPage.LineId, words, false);
            return;
        }
        _run.Keep(line, words);
        if (_shown) _ctx.Log.Line("run: it did not run; the next Run says why");
        else OpenIn(RunMode, null, "it did not run");
    }
}
