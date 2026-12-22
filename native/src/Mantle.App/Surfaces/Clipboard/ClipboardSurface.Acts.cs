using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Clipboard;

namespace Mantle.App.Surfaces.Clipboard;

/// <summary>
/// What a row and the head can do (clipboard.js act()): paste, pin or unpin, delete, Clear all. Each is one command of
/// Core's feature; pin, delete and clear answer with the fresh list. A refusal is a notice in the panel with its reason; a
/// failed paste has the feature's own notice (the panel is gone by then, so the feature brings it back for it).
/// Clear all acts on the click, as Electron's does: pinned items stay, and there is no second question.
/// PRIVACY: the log says which act and why it failed, never what the item holds.
/// </summary>
internal sealed partial class ClipboardSurface
{
    readonly HashSet<string> _acting = new();                              // items with a pin or a delete on its way
    bool _pasting, _clearing;

    async void PasteAt(int i)
    {
        if (_pasting || i < 0 || i >= _visible.Count) return;              // one paste for each open: a double click is not two
        _pasting = true;
        int before = _hostNotices;
        var r = await _ctx.CallAsync("clipboard.paste", new JsonObject { ["item"] = _visible[i].Id });
        if (!r.Ok) _pasting = false;                                       // after one that worked it stays until the panel is up again
        if (!r.Ok && _hostNotices == before) Failed("paste", r.Error);     // refused before the feature could say so
    }

    async void PinAt(int i)
    {
        if (i < 0 || i >= _visible.Count) return;
        var it = _visible[i];
        if (!_acting.Add(it.Id)) return;
        var r = await _ctx.CallAsync("clipboard.pin", new JsonObject { ["item"] = it.Id, ["pinned"] = !it.Pinned });
        _acting.Remove(it.Id);
        if (!r.Ok) { Failed(it.Pinned ? "unpin" : "pin", r.Error); return; }
        if (_win != null) Apply(r.Result, null, Current, true);
    }

    async void DeleteAt(int i)
    {
        if (i < 0 || i >= _visible.Count) return;
        string id = _visible[i].Id;
        if (!_acting.Add(id)) return;
        var r = await _ctx.CallAsync("clipboard.delete", new JsonObject { ["item"] = id });
        _acting.Remove(id);
        if (!r.Ok) { Failed("delete", r.Error); return; }
        if (_win != null) Apply(r.Result, null, Current is { } c && c != id ? c : null, true);   // the chosen one gone: the row that takes its place
    }

    async void ClearAll()
    {
        if (_clearing || _items.All(x => x.Pinned)) return;
        _clearing = true;
        var r = await _ctx.CallAsync("clipboard.clear", new JsonObject());
        _clearing = false;
        if (_shown && (!_ctx.Test || _takeKeys)) FocusFilter();
        if (!r.Ok) { Failed("clear", r.Error); return; }
        if (_win != null) Apply(r.Result, null, Current, true);
    }

    string? Current => _sel >= 0 && _sel < _visible.Count ? _visible[_sel].Id : null;

    void Failed(string what, string? why)
    {
        string reason = string.IsNullOrWhiteSpace(why) ? ClipWords.NoAnswer : why;
        _ctx.Log.Line(what + " did not work: " + reason);
        Notice(ClipWords.DidNotWork, ClipWords.Sentence(reason), OwnNoticeMs);
    }
}
