using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Look;

namespace Mantle.App.Surfaces.Files;

/// <summary>
/// Mantle's Files, App half: the windows. Several can be open, so this is only the router: files.window makes a
/// <see cref="FilesWindow"/>, and every other event goes to the window it names (its "win"), or to all of them.
/// FUNCTION from Electron's ui/files; every read and write is a Core command (files.*), a window never touches the disk.
/// Nothing exists, and nothing runs, while no window is open; only with "Keep Files ready" on is one kept hidden (.Keep.cs).
/// </summary>
[Mantle.App.Shell.Surface("files", AtStart = true)]
internal sealed partial class FilesSurface : Mantle.App.Shell.ISurface
{
    Mantle.App.Shell.ISurfaceContext _ctx = null!;
    readonly List<IDisposable> _subs = new();
    readonly Dictionary<string, FilesWindow> _wins = new(StringComparer.Ordinal);
    bool _dark = true;

    public bool Shown => _wins.Count > 0;

    public void Create(Mantle.App.Shell.ISurfaceContext ctx)
    {
        _ctx = ctx;
        _subs.Add(ctx.On<ThemePayload>("theme", t =>
        {
            bool d = t.View.Theme == "dark";
            if (d == _dark) return;
            _dark = d;
            foreach (var w in _wins.Values.ToArray()) w.Theme(d);
            _spare?.Theme(d);
        }));
        _subs.Add(ctx.On<JsonElement>("files.window", Open));
        // to one window
        One("files.focus", (w, _) => w.Front());
        One("files.close", (w, e) => w.CloseNow(FilesWindow.Str(e, "why") ?? "Core closed it", told: true));
        One("files.winop", (w, e) => w.WinOp(FilesWindow.Str(e, "op")));
        // to one, or to every window when it names none
        foreach (string n in new[] { "nav", "notice", "changed", "items", "found", "size", "pins", "opts", "progress", "opdone", "undo", "clip" })
        {
            string name = n;
            One("files." + name, (w, e) => w.OnEvent(name, e));
        }
        _subs.Add(ctx.On<JsonElement>("files.off", _ => DropSpare("Mantle Files is switched off")));
        _live = this;
        ctx.Log.Line("listening for files.window; no window until the first open");
    }

    void One(string ev, Action<FilesWindow, JsonElement> act) => _subs.Add(_ctx.On<JsonElement>(ev, e =>
    {
        if (FilesWindow.Str(e, "win") is { } id) { if (_wins.TryGetValue(id, out var w)) act(w, e); return; }
        foreach (var w in _wins.Values.ToArray()) act(w, e);
    }));

    void Open(JsonElement e)
    {
        string? id = FilesWindow.Str(e, "win");
        if (id == null) { _ctx.Log.Line("files.window came without its win: nothing was opened"); return; }
        if (_wins.TryGetValue(id, out var again)) { again.Front(); again.TellShown(true, null); return; }
        var w = TakeSpare(id) ?? NewWindow(id);
        _wins[id] = w;
        if (!w.Open(e)) _wins.Remove(id);
        if (_keep) Used?.Invoke();                                          // the next one, once this one has had a moment
    }

    FilesWindow NewWindow(string id) => new(id, _ctx, _dark, x => { if (_wins.TryGetValue(x.Id, out var y) && ReferenceEquals(x, y)) _wins.Remove(x.Id); });

    public void Show(string why) => _ = _ctx.CallAsync("files.open", new JsonObject { ["via"] = why });
    public void Hide(string why) { foreach (var w in _wins.Values.ToArray()) w.CloseNow(why, told: false); }

    public void Destroy(string why)
    {
        foreach (var s in _subs) s.Dispose();
        _subs.Clear();
        _live = null;
        DropSpare(why);
        foreach (var w in _wins.Values.ToArray()) w.Drop(why);
        _wins.Clear();
    }
}
