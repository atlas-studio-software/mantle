using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Files.Model;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace Mantle.App.Surfaces.Files;

/// The window's tabs and its talk with Core: lists asked for, batches handed to the tab they belong to, live refresh.
internal sealed partial class FilesWindow
{
    static readonly (string Key, string Label, string Glyph)[] Known =
    {
        ("desktop", "Desktop", "\uE7F4"), ("downloads", "Downloads", "\uE896"), ("documents", "Documents", "\uE8A5"), ("pictures", "Pictures", "\uE91B"),
        ("music", "Music", "\uE8D6"), ("videos", "Videos", "\uE8B2"), ("onedrive", "OneDrive", "\uE753"),
    };

    readonly List<FilesTab> _tabs = new();
    readonly Dictionary<string, int> _asked = new(StringComparer.Ordinal);
    int _active, _nextTab = 1;
    FilesTab Cur => _tabs[_active];

    bool _showHidden, _showExt = true, _compact, _checks, _contents;
    string _defaultView = "details", _homeDir = "";
    readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _known = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(string Path, string Label, bool Missing)> _pins = new();
    readonly List<Drive> _drives = new();
    readonly List<(string Label, string Path)> _network = new();
    string? _rootsWhy;
    readonly Dictionary<string, string> _types = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _typesAsked = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _iconWant = new(StringComparer.OrdinalIgnoreCase);
    bool _iconQueued, _iconWhySaid;
    DispatcherQueueTimer? _dueT, _readT, _tabsT, _changedT;
    readonly HashSet<string> _changedTabs = new(StringComparer.Ordinal);

    sealed record Drive(string Path, string Type, string Label, double? Free, double? Total, bool Ready, string? Why, string? Fs)
    {
        public string Name => (Label.Length > 0 ? Label : Type == "removable" ? "USB drive" : Type == "network" ? "Network drive" : Type == "cdrom" ? "Disc drive" : "Local Disk")
            + (Path.Length >= 2 && Path[1] == ':' ? $" ({Path[..2]})" : "");
        public string Tip => !Ready ? $"{Path} {Why ?? "is not ready"}" : Free is { } f && Total is { } t ? $"{Path} {FilesModel.FmtSize(f)} free of {FilesModel.FmtSize(t)}" : Path;
        public string Glyph => Type switch { "removable" => "\uE88E", "network" => "\uE8CE", "cdrom" => "\uE958", _ => "\uEDA2" };
    }

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    // ---- start ----

    /// <summary>The first tab at the window's folder, painted from the rows Core kept (if it has them) before anything is asked.</summary>
    void Start(JsonElement e)
    {
        var t = MakeTab();
        _tabs.Add(t);
        _active = 0;
        string? select = Str(e, "select");
        t.Go(Str(e, "path") ?? FilesModel.Home, Now(), push: false, select: select == null ? null : new[] { FilesModel.BaseName(select) });
        if (e.TryGetProperty("cache", out var c) && c.ValueKind == JsonValueKind.Object) t.ShowCache(c, Now());
        if (Str(e, "note") is { Length: > 0 } note) Toast(note);
        NavRender();
        Changed();
    }

    FilesTab MakeTab()
    {
        var t = new FilesTab("t" + _nextTab++, _defaultView) { Names = _names, Types = _types, ShowHidden = _showHidden };
        t.CloudAt(_known.GetValueOrDefault("onedrive"), Now());
        return t;
    }

    /// A window whose first view broke says so; it never just stays blank.
    async Task BootSafely()
    {
        try { await BootAsync(); }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            Log($"boot failed: {Mantle.Core.Platform.PlatformWords.Kind(x)}" + (_ctx.Test ? " " + x.StackTrace : ""));
            if (!_closing) Fail("This window could not finish opening", FilesModel.PlainReason(Mantle.Core.Platform.PlatformWords.Why(x)) + " Close it and open Mantle Files again.");
        }
    }

    /// <summary>The settings, pins and names of the window, then the places at its side. The list is already on its way.</summary>
    async Task BootAsync()
    {
        var roots = Call("roots");
        var r = await Call("boot");
        if (_closing) return;
        if (r.Ok)
        {
            var b = r.Result;
            _homeDir = Str(b, "home") ?? "";
            Options(b);
            TakeNames(b);
            TakePins(b);
            TakeUndo(b);
            if (Str(b, "notice") is { Length: > 0 } n) Toast(n);
            if (_noIcon) Toast("The Mantle Files icon is missing, so the bar shows the default one.", "icons\\mantle-files.ico is not in Mantle's folder.");
            if (b.TryGetProperty("cache", out var c) && c.ValueKind == JsonValueKind.Object && _tabs.Count > 0 && Cur.Items.Count == 0) Cur.ShowCache(c, Now());
        }
        else Fail("Your Files settings could not be read", r.Error);
        await TakeRoots(await roots);
        if (_closing) return;
        Changed();
    }

    async Task Roots(bool fresh) => await TakeRoots(await Call("roots", new JsonObject { ["fresh"] = fresh }));

    Task TakeRoots(CommandResult r)
    {
        if (_closing) return Task.CompletedTask;
        _rootsWhy = r.Ok ? null : r.Error;
        if (!r.Ok) { Fail("Drives and folders could not be listed", r.Error); NavRender(); return Task.CompletedTask; }
        _drives.Clear(); _network.Clear();
        foreach (var d in Each(r.Result, "drives"))
            if (Str(d, "path") is { } p)
                _drives.Add(new Drive(p, Str(d, "type") ?? "unknown", Str(d, "label") ?? "", Num(d, "free"), Num(d, "total"), Flag(d, "ready"), Str(d, "why"), Str(d, "fs")));
        foreach (var k in Each(r.Result, "known"))
            if (Str(k, "key") is { } key && Str(k, "path") is { } p)
            {
                _known[key] = p;
                foreach (var (kk, label, _) in Known) if (kk == key) _names.TryAdd(p.ToLowerInvariant(), label);
            }
        foreach (var t in _tabs) t.CloudAt(_known.GetValueOrDefault("onedrive"), Now());
        foreach (var n in Each(r.Result, "network")) if (Str(n, "path") is { } p) _network.Add((Str(n, "label") ?? p, p));
        TakePins(r.Result);
        NavRender();
        return Task.CompletedTask;
    }

    static IEnumerable<JsonElement> Each(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToArray() : Array.Empty<JsonElement>();

    void TakePins(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("pins", out var a) || a.ValueKind != JsonValueKind.Array) return;
        _pins.Clear();
        foreach (var p in a.EnumerateArray())
            if (Str(p, "path") is { } path) _pins.Add((path, Str(p, "label") ?? FilesModel.BaseName(path), Flag(p, "missing")));
    }

    void TakeNames(JsonElement e)
    {
        if (!e.TryGetProperty("names", out var n) || n.ValueKind != JsonValueKind.Object) return;
        foreach (var x in n.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.String) _names[x.Name.ToLowerInvariant()] = x.Value.GetString()!;
    }

    void Options(JsonElement e)
    {
        if (!e.TryGetProperty("options", out var o) || o.ValueKind != JsonValueKind.Object) return;
        _showHidden = Flag(o, "showHidden"); _showExt = !o.TryGetProperty("showExtensions", out var x) || x.ValueKind != JsonValueKind.False;
        _compact = Flag(o, "compact"); _checks = Flag(o, "checkboxes"); _contents = Flag(o, "searchContents");
        _defaultView = Str(o, "defaultView") ?? "details";
        foreach (var t in _tabs) { t.DefaultView = _defaultView; if (t.ShowHidden != _showHidden) { t.ShowHidden = _showHidden; t.Arrange(Now()); } }
        _forceFill = true;
    }

    // ---- the pump ----

    /// <summary>After anything that touched a tab: ask Core for what it now wants, arm its timer, draw what changed.</summary>
    void Changed()
    {
        if (_closing || _win == null || _tabs.Count == 0) return;
        Pump();
        Render();                                                           // FilesWindow.Chrome.cs
    }

    void Pump()
    {
        long now = Now(), due = 0;
        FindSweep();
        foreach (var t in _tabs.ToArray())
        {
            if (!_asked.TryGetValue(t.Id, out int a) || a != t.Ask) { _asked[t.Id] = t.Ask; _ = AskList(t, t.Ask); }
            if (t.DueAt != 0 && (due == 0 || t.DueAt < due)) due = t.DueAt;
        }
        if (due != 0)
        {
            _dueT ??= Once(50, () => { foreach (var t in _tabs) t.Due(Now()); Changed(); });
            _dueT.Interval = TimeSpan.FromMilliseconds(Math.Max(1, due - now));
            Again(_dueT);
        }
        if (Cur.Loading) { _readT ??= Once(FilesTab.QuietMs + 10, Render); if (!_readT.IsRunning) _readT.Start(); }   // "Reading X…" only when it is slow
    }

    async Task AskList(FilesTab t, int ask)
    {
        var r = await Call("list", new JsonObject { ["tab"] = t.Id, ["path"] = t.Path });
        if (_closing || !_tabs.Contains(t)) return;
        bool pressed = t.ViewPressedEarly;
        if (t.OnList(ask, r.Ok, r.Error, r.Result, Now()) && pressed && r.Ok) SaveView(t);
        if (r.Ok && t.Kind == "home" && t.Ask == ask)
        {
            var h = await Call("home");
            if (_closing || !_tabs.Contains(t)) return;
            if (h.Ok) TakePins(h.Result);
            t.OnHome(ask, h.Ok, h.Error, h.Result, Now());
            NavRender();
        }
        Changed();
    }

    /// Every files.* event for this window (FilesSurface has already matched its win).
    public void OnEvent(string name, JsonElement e)
    {
        if (_closing || _win == null) return;
        try { Take(name, e); }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            Log($"files.{name} was not taken: {Mantle.Core.Platform.PlatformWords.Kind(x)}" + (_ctx.Test ? " " + x.StackTrace : ""));
            if (!_closing) Fail("Part of the window did not update", name == "opdone"
                ? "The operation itself is over. If the list looks out of date, press F5. The details are in Mantle's log."
                : "Press F5 to refresh. If it keeps happening, restart Mantle.");
        }
    }

    void Take(string name, JsonElement e)
    {
        string? job = Str(e, "job");
        switch (name)
        {
            case "items":
                if (Tab(e) is not { } it) return;
                it.OnItems(job, e.TryGetProperty("items", out var rows) ? rows : default, Flag(e, "done"), Str(e, "error"), Now());
                break;
            case "found":
                if (!Found(e)) return;                                      // FilesWindow.Find.cs
                break;
            case "changed": FolderChanged(e); return;
            case "size": SizeEvent(e); return;                              // FilesWindow.Side.cs
            case "nav":
                if (Str(e, "path") is { } p) { GoTo(p, Str(e, "select")); Front(); }
                return;
            case "notice": if (Str(e, "text") is { } text) Toast(text); return;
            case "pins": TakePins(e); NavRender(); if (Cur.Kind == "home") Cur.Refresh(Now()); break;
            case "opts": Options(e); break;
            default: OpEvent(name, e); return;                              // FilesWindow.Ops.cs
        }
        Changed();
    }

    FilesTab? Tab(JsonElement e) { string? id = Str(e, "tab"); return _tabs.Find(t => t.Id == id); }

    /// <summary>Something changed in a folder on show: its tabs are read again 200 ms after the last word. The list keeps its
    /// selection and its scroll (FilesTab swaps the rows in one step).</summary>
    void FolderChanged(JsonElement e)
    {
        if (Str(e, "tab") is { } id) _changedTabs.Add(id);
        else
        {
            var dirs = Each(e, "dirs").Where(d => d.ValueKind == JsonValueKind.String).Select(d => d.GetString()).ToArray();
            foreach (var t in _tabs) if (t.ShowsChangeIn(dirs)) _changedTabs.Add(t.Id);
        }
        if (_changedTabs.Count == 0) return;
        _changedT ??= Once(200, () =>
        {
            foreach (var t in _tabs) if (_changedTabs.Contains(t.Id)) t.Refresh(Now());
            if (_tabs.Any(t => t.Kind == "place" && _changedTabs.Contains(t.Id))) _ = Roots(true);      // the room left on each drive
            _changedTabs.Clear();
            Changed();
        });
        Again(_changedT);
    }

    // ---- going places ----

    void GoTo(string path, string? select = null)
    {
        Leaving();
        Cur.Go(path, Now(), select: select == null ? null : new[] { FilesModel.BaseName(select) });
        CloseMenus();
        Moved();
    }
    void Back() { Leaving(); if (Cur.Back(Now())) Moved(); }
    void Forward() { Leaving(); if (Cur.Forward(Now())) Moved(); }
    void Up() { Leaving(); if (Cur.Up(Now())) Moved(); }
    void RefreshNow() { if (Cur.Searching) { _ = Find(Cur, Cur.SearchText); return; } ThumbsAnew(); Cur.Refresh(Now()); _ = Roots(true); Changed(); }

    void Moved()
    {
        Changed();
        ReportTabs();
        FocusListSoon();
    }

    /// Core keeps the watchers and the last folder by this; told 300 ms after the last change.
    void ReportTabs() => Again(_tabsT ??= Once(300, async () =>
    {
        var a = new JsonArray();
        foreach (var t in _tabs) a.Add((JsonNode)new JsonObject { ["tab"] = t.Id, ["path"] = t.Path });
        var r = await Call("tabs", new JsonObject { ["tabs"] = a, ["active"] = _active });
        if (!r.Ok && !_closing) Toast("Your tabs were not remembered", FilesModel.PlainReason(r.Error));
    }));

    void NewTab(string path, bool behind = false)
    {
        var t = MakeTab();
        Leaving();
        _tabs.Insert(_active + 1, t);
        t.Go(path, Now(), push: false);
        if (!behind) _active++;
        _forceFill = true;
        Moved();
    }

    void CloseTab(int i)
    {
        if (i < 0 || i >= _tabs.Count) return;
        if (_tabs.Count == 1) { CloseNow("its last tab was closed", told: false); return; }
        Leaving();
        _asked.Remove(_tabs[i].Id);
        _tabs.RemoveAt(i);
        if (_active > i || _active >= _tabs.Count) _active--;
        _forceFill = true;
        _scrollBack = true;
        Moved();
    }

    void ToTab(int i)
    {
        if (i == _active || i < 0 || i >= _tabs.Count) return;
        Leaving();
        _active = i;
        _forceFill = true;
        _scrollBack = true;
        Moved();
    }

    async Task NewWindow()
    {
        var r = await Call("newwindow", new JsonObject { ["path"] = Cur.Path });
        if (!r.Ok) Toast("No new window", r.Error);
    }

    /// <summary>What a typed address means: a folder to go to, or a reason in words.</summary>
    void GoTyped(string text)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry v in Environment.GetEnvironmentVariables()) env[(string)v.Key] = v.Value as string ?? "";
        var r = FilesModel.ResolveTyped(text, new TypedContext(FilesModel.IsVirtual(Cur.Path) ? null : Cur.Path, _homeDir, _known, env));
        if (r.Path is { } p) GoTo(p);
        else Toast("That address can't be opened", r.Reason);
    }

    void OpenItem(int i, bool newTab = false)
    {
        var t = Cur;
        if (i < 0 || i >= t.Arr.Shown.Count) return;
        var it = t.Arr.Shown[i];
        if (t.Kind == "recycle" && !t.Searching) { OpenPane("properties"); return; }     // it can't be opened from the Bin
        string path = t.PathOf(it);
        if (it.D) { if (newTab) NewTab(path, behind: true); else GoTo(path); return; }
        _ = OpenFile(path, it.N);
    }

    async Task OpenFile(string path, string name)
    {
        var r = await Call("open", new JsonObject { ["path"] = path });
        if (!r.Ok && !_closing) Fail($"{name} could not be opened", r.Error);
        else if (r.Ok && Str(r.Result, "path") is { } to && Flag(r.Result, "folder")) GoTo(to);
        else if (r.Ok && Flag(r.Result, "dryRun") && !_closing) Toast($"{name} was not opened", Str(r.Result, "reason"));
    }

    void OpenSelected(bool newTab)
    {
        var at = Cur.Sel.Indexes.ToList();
        if (at.Count == 0 && Cur.Sel.Focus >= 0) at.Add(Cur.Sel.Focus);
        var files = at.Where(i => !Cur.Arr.Shown[i].D).ToList();
        var dirs = at.Where(i => Cur.Arr.Shown[i].D).ToList();
        if (files.Count > 15) { Toast("That is a lot to open at once", $"{FilesModel.Plural(files.Count, "file")} are selected. Pick 15 or fewer."); return; }
        var t = Cur;
        foreach (int i in files) OpenItem(i);
        if (dirs.Count == 1 && !newTab) { OpenItem(dirs[0]); return; }
        foreach (string p in dirs.Take(15).Select(i => t.PathOf(t.Arr.Shown[i])).ToArray()) NewTab(p, behind: true);
    }

    void SortBy(string sort)
    {
        Cur.SortBy(sort, Now());
        SaveView();
        Changed();
    }

    void SetView(string view, string? size = null)
    {
        KeepScroll();
        Cur.SetView(view, size, Now());
        SaveView();
        Changed();
        int f = Cur.Sel.Focus;
        if (f >= 0) Reveal(f);
    }

    void SaveView() => SaveView(Cur);
    void SaveView(FilesTab t)
    {
        if (t.Searching || t.ViewPressedEarly) return;                        // pressed too early: kept once the folder's own view is known
        _ = Save();
        async Task Save()
        {
            var r = await Call("setview", t.ViewArgs());
            if (!r.Ok && !_closing) Toast("This folder's view was not remembered", r.Error);
        }
    }

    // ---- icons and type names, asked for in one batch after the rows that need them are up ----

    int IconPx(double dip) { double px = dip * _scale; return px <= 16 ? 16 : px <= 32 ? 32 : px <= 48 ? 48 : 256; }

    ImageSource? IconOf(FileItem it, int px)
    {
        string key = it.D ? "folder" : FilesModel.ExtOf(it.N);
        if (!it.D && key.Length > 0 && key[0] != '.') key = "." + key;
        if (_icons.TryGetValue(px + key, out var img)) return img;
        _iconWant.Add(px + "|" + key);
        if (!_iconQueued) { _iconQueued = true; _ctx.Dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => { _iconQueued = false; _ = AskIcons(); }); }
        return null;
    }

    async Task AskIcons()
    {
        if (_closing) return;
        var want = _iconWant.Select(w => w.Split('|', 2)).GroupBy(w => w[0]).Select(g => (Px: g.Key, Keys: g.Select(w => w[1]).ToArray())).ToArray();
        _iconWant.Clear();
        foreach (var (px, keys) in want)
        {
            foreach (string k in keys) _icons[px + k] = null;               // asked once; a miss keeps the drawn glyph
            var a = new JsonArray();
            foreach (string k in keys) a.Add((JsonNode?)k);
            var r = await Call("icons", new JsonObject { ["exts"] = a, ["px"] = int.Parse(px, System.Globalization.CultureInfo.InvariantCulture) });
            if (_closing) return;
            string? why = r.Ok ? Str(r.Result, "why") : r.Error;
            if (why != null && !_iconWhySaid) { _iconWhySaid = true; Log("some file icons are drawn glyphs: " + why); Toast("Some icons are missing", FilesModel.PlainReason(why)); }
            if (!r.Ok || !r.Result.TryGetProperty("icons", out var got) || got.ValueKind != JsonValueKind.Object) continue;
            foreach (var x in got.EnumerateObject())
            {
                var img = await Mantle.App.Surfaces.Bar.Notifications.BarLook.Pic(x.Value.GetString(), Log);
                if (img != null) _icons[px + x.Name] = img;
            }
            if (_closing) return;
            IconsArrived();                                                 // FilesWindow.List.cs
        }
    }

    /// Windows' own names for the kinds on show ("PNG File"); the rows say a plain one until they come.
    void WantTypes(FilesTab t)
    {
        var ask = new List<string>();
        foreach (var it in t.Arr.Shown)
        {
            if (it.D) continue;
            string x = FilesModel.ExtOf(it.N);
            if (x.Length > 0 && _typesAsked.Add(x)) ask.Add(x);
        }
        if (ask.Count > 0) _ = Ask();
        async Task Ask()
        {
            var a = new JsonArray();
            foreach (string x in ask) a.Add((JsonNode?)x);
            var r = await Call("types", new JsonObject { ["exts"] = a });
            if (_closing || !r.Ok || !r.Result.TryGetProperty("types", out var got) || got.ValueKind != JsonValueKind.Object) return;
            foreach (var x in got.EnumerateObject()) if (x.Value.ValueKind == JsonValueKind.String) _types[x.Name] = x.Value.GetString()!;
            if (_tabs.Contains(t) && (t.Sort == "type" || t.Group == "type")) t.Arrange(Now());
            _forceFill = true;
            Changed();
        }
    }
}
