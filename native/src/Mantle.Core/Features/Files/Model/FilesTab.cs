using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Files.Model;

/// <summary>Where a tab was: the folder, how far it was scrolled and the row the keys were on.</summary>
public sealed record FilesPlace(string Path, double Scroll, string? Focus);

/// <summary>
/// One tab of the Files window, PURE: where it is, its history, its rows and how they are shown. Port of ui/files/files.js
/// :237-442 (going, back, forward, up) and :469-604 (batches, refresh, arranging). The window asks files.list whenever
/// <see cref="Ask"/> changed, hands the answer and the batches in, and draws <see cref="Arr"/>. The clock is passed in (ms).
/// </summary>
public sealed class FilesTab
{
    public const long ArrangeMs = 150, WantMs = 8000, QuietMs = 300;
    const int EarlyMax = 20, HistoryMax = 200;

    public FilesTab(string id, string defaultView = "details") { Id = id; DefaultView = defaultView; }

    public string Id { get; }
    public string DefaultView { get; set; }
    /// <summary>Names for paths ("c:\" = "Local Disk (C:)"), lower case; for the path bar before the listing answers.</summary>
    public IReadOnlyDictionary<string, string>? Names { get; set; }

    // ---- where ------------------------------------------------------------------------------------------------------
    public string Path { get; private set; } = "";
    public string? Parent { get; private set; }
    public IReadOnlyList<Crumb> Crumbs { get; private set; } = Array.Empty<Crumb>();
    public string Kind => Path == FilesModel.Home ? "home" : Path == FilesModel.Recycle ? "recycle" : Path is FilesModel.ThisPc or FilesModel.Network ? "place" : "folder";
    readonly List<FilesPlace> _back = new(), _fwd = new();
    public bool CanBack => _back.Count > 0;
    public bool CanForward => _fwd.Count > 0;
    public bool CanUp => Searching || UpTarget != null;
    string? UpTarget => FilesModel.IsVirtual(Path) ? null : FilesModel.ParentOf(Path) ?? (Path.StartsWith(@"\\", StringComparison.Ordinal) ? FilesModel.Network : FilesModel.ThisPc);
    /// <summary>A change in one of these folders shows in this tab.</summary>
    public bool ShowsChangeIn(IEnumerable<string?> dirs) => dirs.Any(d => FilesModel.SamePath(d, Path) || (Kind == "place" && FilesModel.IsRoot(d)));
    public string Title => FilesModel.VirtualName(Path) ?? (Crumbs.Count > 0 ? Crumbs[^1].Label : FilesModel.BaseName(Path));

    // ---- how it is shown --------------------------------------------------------------------------------------------
    public string View { get; private set; } = "details";
    public string Size { get; private set; } = "medium";
    public string Sort { get; private set; } = "name";
    public bool Desc { get; private set; }
    public string Group { get; private set; } = "none";
    public List<FileCol> Cols { get; private set; } = FilesModel.ParseCols(null, "folder");
    public bool ShowHidden { get; set; }
    public FilesFilter? Filter { get; set; }
    public IReadOnlyDictionary<string, string>? Types { get; set; }
    public string ColKind => Searching ? (SearchContents ? "searchc" : "search") : Kind is "home" or "recycle" ? Kind : InCloud ? "cloud" : "folder";
    /// <summary>Whether this folder is inside a cloud folder (its rows then carry a status).</summary>
    public bool InCloud => Kind == "folder" && _cloud != null && Path.Length > 0 && (Path + "\\").StartsWith(_cloud + "\\", StringComparison.OrdinalIgnoreCase);
    string? _cloud;
    /// <summary>The folder kept in the cloud (OneDrive's), or null. It can be told after the rows came: they get their status then.</summary>
    public void CloudAt(string? root, long now)
    {
        bool was = InCloud;
        _cloud = FilesModel.NormPath(root)?.TrimEnd('\\');
        if (was == InCloud) return;
        foreach (var it in _items) it.Cloud = InCloud;
        if (_swap != null) foreach (var it in _swap) it.Cloud = InCloud;
        foreach (var e in _early) foreach (var it in e.Items) it.Cloud = InCloud;
        if (!Searching && Cols.SequenceEqual(FilesModel.ParseCols(null, was ? "cloud" : "folder"))) Cols = FilesModel.ParseCols(null, ColKind);   // columns someone chose stay
        if (_items.Count > 0) Arrange(now);
        Version++;
    }
    /// <summary>What may be cut, renamed, deleted or packed: the chosen files and folders, never a pinned folder on Home.</summary>
    public List<FileItem> Own => Kind is "folder" or "home" ? Sel.Items.Where(i => !i.Pin).ToList() : new();
    public bool AnyOwn => Sel.Count > 0 && (Kind == "folder" || Kind == "home" && Own.Count > 0);

    // ---- the rows ---------------------------------------------------------------------------------------------------
    List<FileItem> _items = new();
    List<FileItem>? _swap;                                  // a refresh collects here and replaces the rows in one go
    string? _job;
    bool _asking;
    readonly List<(string Job, List<FileItem> Items, bool Done, string? Error)> _early = new();
    HashSet<string>? _want;
    string? _wantFocus;
    long _wantUntil, _arrangedAt = long.MinValue / 2;
    int _wantIdx = -1;
    bool _painted;

    public IReadOnlyList<FileItem> Items => _items;
    public Arranged Arr { get; private set; } = new(Array.Empty<FileItem>(), null);
    public FilesSelection Sel { get; } = new();
    /// <summary>Goes up when the rows or how they are arranged changed.</summary>
    public int Version { get; private set; }
    /// <summary>Goes up when files.list has to be asked for <see cref="Path"/>; the answer carries the number back.</summary>
    public int Ask { get; private set; }
    public bool Loading { get; private set; }
    public long LoadingSince { get; private set; }
    public string? Error { get; private set; }
    public bool FromCache { get; private set; }
    public long CacheAt { get; private set; }
    public string? WatchWhy { get; private set; }
    /// <summary>Why Windows' own recent files are missing from Home, or null.</summary>
    public string? RecentWhy { get; private set; }
    public double? BinBytes { get; private set; }
    /// <summary>The next moment rows that already arrived are to be shown (call <see cref="Due"/> then); 0 = none waiting.</summary>
    public long DueAt { get; private set; }
    /// <summary>How far the list is scrolled; the window keeps it up to date.</summary>
    public double Scroll { get; set; }
    /// <summary>The chosen row was in view when the window last went to another tab: on the way back it is in view again, also when the
    /// window has become smaller in between.</summary>
    public bool PickSeen { get; set; }
    double? _scrollTo;
    int _reveal = -1;
    string? _notice;
    public double? TakeScroll() { var s = _scrollTo; _scrollTo = null; return s; }
    public int TakeReveal() { int r = _reveal; _reveal = -1; return r; }
    public string? TakeNotice() { var n = _notice; _notice = null; return n; }
    /// <summary>"Reading..." shows only when the first rows take longer than this.</summary>
    public bool ShowReading(long now) => Loading && !_painted && now - LoadingSince >= QuietMs;

    /// <summary>The full path of a row (a Bin item answers where it came from).</summary>
    public string PathOf(FileItem it) => !string.IsNullOrEmpty(it.P) ? it.P : !string.IsNullOrEmpty(it.Orig) ? it.Orig : FilesModel.JoinPath(Path, it.N);

    // ---- going ------------------------------------------------------------------------------------------------------

    FilesPlace Here() => new(Path, Searching ? _folderScroll : Scroll, Sel.FocusId);

    /// <summary>Goes to a folder. False = that is not a folder path (nothing changed). <paramref name="select"/>: rows to select
    /// when they appear.</summary>
    public bool Go(string? path, long now, bool push = true, IEnumerable<string>? select = null, string? focus = null, double scroll = 0)
    {
        if (FilesModel.NormPath(path) is not { } p) return false;
        if (push && Path.Length > 0 && !FilesModel.SamePath(p, Path))
        {
            _back.Add(Here());
            if (_back.Count > HistoryMax) _back.RemoveAt(0);
            _fwd.Clear();
        }
        LeaveSearch();
        Path = p;
        Parent = FilesModel.ParentOf(p);
        Crumbs = FilesModel.Crumbs(p, Names);
        _items = new();
        Filter = null;
        Arr = new(Array.Empty<FileItem>(), null);
        Sel.Forget();
        FromCache = false; CacheAt = 0; Error = null; WatchWhy = null; RecentWhy = null; BinBytes = null;
        Loading = true; LoadingSince = now; _painted = false; DueAt = 0; _wantIdx = -1;
        _arrangedAt = long.MinValue / 2;
        Want(select, now, focus);
        Scroll = 0;
        _scrollTo = scroll;
        _pressed = default;
        ApplyView(default);
        Reask();
        Version++;
        return true;
    }
    void Reask() { _swap = null; _job = null; _early.Clear(); _asking = true; Ask++; }

    public bool Back(long now)
    {
        if (_back.Count == 0) return false;
        var e = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        _fwd.Add(Here());
        return Go(e.Path, now, push: false, select: e.Focus != null ? new[] { e.Focus } : null, focus: e.Focus, scroll: e.Scroll);
    }
    public bool Forward(long now)
    {
        if (_fwd.Count == 0) return false;
        var e = _fwd[^1];
        _fwd.RemoveAt(_fwd.Count - 1);
        _back.Add(Here());
        return Go(e.Path, now, push: false, scroll: e.Scroll);
    }
    /// <summary>One folder up, with the folder it came from selected; out of the results first when searching.</summary>
    public bool Up(long now)
    {
        if (Searching) { EndSearch(now); return true; }
        if (UpTarget is not { } to) return false;
        string from = Path;
        return Go(to, now, select: new[] { FilesModel.IsVirtual(to) ? "drv|" + from.ToLowerInvariant() : FilesModel.BaseName(from) });
    }
    public IReadOnlyList<FilesPlace> BackList => _back;
    public IReadOnlyList<FilesPlace> ForwardList => _fwd;

    /// <summary>Selects these rows as soon as they are there; given up after 8 s.</summary>
    public void Want(IEnumerable<string>? ids, long now, string? focus = null)
    {
        _want = ids == null ? null : new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
        if (_want is { Count: 0 }) _want = null;
        _wantFocus = focus;
        _wantUntil = now + WantMs;
    }
    /// <summary>The selected rows are about to go: the row that takes their place is selected after the refresh.</summary>
    public void WantNeighbour(long now) { _wantIdx = Sel.Indexes.Take(1).DefaultIfEmpty(-1).First(); _wantUntil = now + WantMs; }

    /// <summary>Asks for the folder again; the rows stay until the new ones are complete. False: nothing to ask now.</summary>
    public bool Refresh(long now)
    {
        if (Path.Length == 0 || Searching || (_asking && Loading)) return false;
        if (Loading && !FromCache) return false;
        if (Error != null) { Error = null; Loading = true; LoadingSince = now; _painted = false; Reask(); Version++; return true; }
        Reask();
        _swap = new();
        return true;
    }

    /// <summary>The saved first rows, shown at once while the real listing is on its way.</summary>
    public void ShowCache(JsonElement cache, long now)
    {
        if (!Loading || _painted || !FilesModel.SamePath(Str(cache, "path"), Path) || !cache.TryGetProperty("items", out var rows) || rows.ValueKind != JsonValueKind.Array) return;
        _items = rows.EnumerateArray().Select(Row).ToList();
        if (cache.TryGetProperty("view", out var v)) ApplyView(v);
        FromCache = true;
        CacheAt = (long)(Num(cache, "at") ?? 0);
        _swap ??= new();
        Arrange(now);
    }

    // ---- the listing ------------------------------------------------------------------------------------------------

    /// <summary>The answer of files.list. False: it was for an earlier question.</summary>
    public bool OnList(int ask, bool ok, string? error, JsonElement r, long now)
    {
        if (ask != Ask) return false;
        _asking = false;
        if (!ok) { Fail(error, now); _early.Clear(); return true; }
        Path = Str(r, "path") ?? Path;
        Parent = Str(r, "parent");
        if (r.TryGetProperty("crumbs", out var cr) && cr.ValueKind == JsonValueKind.Array)
            Crumbs = cr.EnumerateArray().Select(c => new Crumb(Str(c, "label") ?? "", Str(c, "path") ?? "")).ToList();
        WatchWhy = Str(r, "watchWhy");
        if (_swap == null || FromCache) ApplyView(r.TryGetProperty("view", out var v) ? v : default);
        _pressed = default;
        if (Kind == "recycle")
        {
            BinBytes = Num(r, "bytes");
            var rows = new List<FileItem>();
            if (r.TryGetProperty("recycle", out var bin) && bin.ValueKind == JsonValueKind.Array)
                foreach (var e in bin.EnumerateArray())
                {
                    var it = FileItem.From(e);
                    it.BinKey = it.Key;
                    it.Key = "bin|" + it.Key;
                    it.M = it.Del;
                    it.Loc = it.Orig != null ? FilesModel.ParentOf(it.Orig) : null;
                    rows.Add(it);
                }
            Whole(rows, now);
        }
        else if (Kind == "place") Whole(Places(r), now);
        else if (Kind == "folder")
        {
            _job = Str(r, "job");
            foreach (var e in _early.ToArray()) if (e.Job == _job) Batch(e.Items, e.Done, e.Error, now);
        }
        _early.Clear();
        Version++;
        return true;
    }

    /// <summary>The answer of files.home: the pinned folders, then the recent files.</summary>
    public bool OnHome(int ask, bool ok, string? error, JsonElement r, long now)
    {
        if (ask != Ask || Kind != "home") return false;
        if (!ok) { Fail(error, now); return true; }
        var rows = new List<FileItem>();
        void Take(string field, string prefix, string group, int rank)
        {
            if (!r.TryGetProperty(field, out var a) || a.ValueKind != JsonValueKind.Array) return;
            foreach (var e in a.EnumerateArray())
            {
                if (Str(e, "path") is not { Length: > 0 } path) continue;
                rows.Add(new FileItem
                {
                    N = Str(e, "label") ?? Str(e, "n") ?? FilesModel.BaseName(path), D = rank == 0 || Num(e, "d") is > 0 || True(e, "d"), M = (long)(Num(e, "m") ?? 0), P = path,
                    Key = prefix + path.ToLowerInvariant(), Loc = FilesModel.ParentOf(path), Missing = True(e, "missing"), Grp = group, GrpRank = rank, Pin = rank == 0,
                });
            }
        }
        Take("pins", "pin|", "Pinned", 0);
        Take("recent", "rec|", "Recent", 1);
        RecentWhy = Str(r, "recentWhy");
        Whole(rows, now);
        return true;
    }

    /// Drives, the user's folders and network places as rows in sections.
    List<FileItem> Places(JsonElement r)
    {
        var rows = new List<FileItem>();
        void Take(string field, string group, int rank, Func<JsonElement, string, string> name)
        {
            if (!r.TryGetProperty(field, out var a) || a.ValueKind != JsonValueKind.Array) return;
            foreach (var e in a.EnumerateArray())
            {
                if (Str(e, "path") is not { Length: > 0 } path) continue;
                rows.Add(new FileItem { N = name(e, path), D = true, P = path, Key = "drv|" + path.ToLowerInvariant(), Grp = group, GrpRank = rank, Loc = DriveWords(e), S = (long)(Num(e, "size") ?? Num(e, "total") ?? 0) });
            }
        }
        string Named(JsonElement e, string path) => Names != null && Names.TryGetValue(path.ToLowerInvariant(), out var n) ? n
            : Str(e, "label") is { Length: > 0 } l ? path.Length <= 3 ? $"{l} ({path[..2]})" : l : path.Length <= 3 ? path[..2] : FilesModel.BaseName(path);
        if (Path == FilesModel.ThisPc) { Take("known", "Folders", 0, Named); Take("drives", "Drives", 1, Named); }
        Take("network", "Network", 2, Named);
        return rows;
    }
    static string? DriveWords(JsonElement e) => Num(e, "free") is { } free && (Num(e, "size") ?? Num(e, "total")) is { } size && size > 0
        ? string.Create(CultureInfo.InvariantCulture, $"{FilesModel.FmtSize(free)} free of {FilesModel.FmtSize(size)}") : null;

    void Whole(List<FileItem> rows, long now)
    {
        _items = rows;
        _swap = null;
        Loading = FromCache = false;
        Error = null;
        Arrange(now);
    }

    /// <summary>A batch of files.items for this tab. Batches may come before the files.list answer: kept until the job is known.</summary>
    public void OnItems(string? job, JsonElement items, bool done, string? error, long now)
    {
        if (job == null || Searching) return;
        var rows = items.ValueKind == JsonValueKind.Array ? items.EnumerateArray().Select(Row).ToList() : new();
        if (job == _job) { Batch(rows, done, error, now); return; }
        if (_asking && _early.Count < EarlyMax) _early.Add((job, rows, done, error));
    }
    FileItem Row(JsonElement e) { var it = FileItem.From(e); it.Cloud = InCloud; return it; }

    void Batch(List<FileItem> rows, bool done, string? error, long now)
    {
        if (done) _job = null;
        if (done && error != null) { Fail(error, now); return; }
        if (_swap != null)
        {
            _swap.AddRange(rows);
            if (!done) return;
            _items = _swap;
            _swap = null;
            Loading = FromCache = false;
            Arrange(now);
            return;
        }
        _items.AddRange(rows);
        if (done) { Loading = false; Arrange(now); }
        else if (!_painted || now - _arrangedAt >= ArrangeMs) Arrange(now);
        else if (DueAt == 0) DueAt = _arrangedAt + ArrangeMs;
    }
    /// <summary>Shows the rows that waited for the 150 ms between two arrangements.</summary>
    public void Due(long now) { if (DueAt != 0 && now >= DueAt) Arrange(now); }

    void Fail(string? error, long now)
    {
        string why = FilesModel.PlainReason(error);
        bool refresh = _swap != null && !FromCache;
        _swap = null; _job = null;
        if (refresh) { _notice = $"{Title} could not be refreshed. {why}"; Version++; return; }
        Loading = FromCache = false;
        Error = why;
        _items = new();
        Arrange(now);
    }

    // ---- arranging --------------------------------------------------------------------------------------------------

    /// <summary>Sorts, groups and filters again, keeping the selection by row.</summary>
    public void Arrange(long now)
    {
        DueAt = 0;
        _arrangedAt = now;
        if (_items.Count > 0) _painted = true;
        Arr = FilesModel.Arrange(_items, new ArrangeSpec(Sort, Desc, Group, ShowHidden || Kind != "folder", Types, Filter, now, Kind == "recycle" ? "del" : "m"));
        Sel.Rows(Arr.Shown);
        Version++;
        if (_want != null)
        {
            var there = _want.Select(Same).Where(id => Sel.IndexOf(id) >= 0).Distinct().ToList();
            int first = there.Count > 0 ? Sel.Keys(there) : -1;            // none of them there yet: the selection stays as it is
            if (first >= 0)
            {
                if (_scrollTo is null or 0) _reveal = first;
                if (_wantFocus != null && Sel.IndexOf(_wantFocus) is >= 0 and var f) Sel.FocusOn(f);
            }
            if (there.Count == _want.Count || now > _wantUntil) _want = null;
        }
        else if (_wantIdx >= 0 && now > _wantUntil) _wantIdx = -1;
        else if (_wantIdx >= 0 && !Loading && Sel.Count == 0 && Arr.Shown.Count > 0) { Sel.Only(Math.Min(_wantIdx, Arr.Shown.Count - 1)); _reveal = Sel.Focus; _wantIdx = -1; }
        // A name typed in another case (or handed over by another app) is still the row Windows means.
        string Same(string id) => Sel.IndexOf(id) >= 0 ? id : Arr.Shown.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(x.N, id, StringComparison.OrdinalIgnoreCase))?.Id ?? id;
    }

    static bool DescFirst(string sort) => sort is "date" or "size" or "created" or "deleted";
    void ApplyView(JsonElement v)
    {
        string kind = Kind;
        View = kind is "home" or "recycle" ? "details" : kind == "place" ? "grid" : DefaultView;
        Size = "medium"; Group = "none";
        Sort = kind == "recycle" ? "deleted" : kind == "home" ? "date" : "name";
        Desc = kind is "recycle" or "home";
        List<string>? cols = null;
        if (v.ValueKind == JsonValueKind.Object)
        {
            View = Str(v, "view") ?? View;
            Size = Str(v, "size") ?? Size;
            Sort = Str(v, "sort") ?? Sort;
            Desc = Str(v, "dir") is { } d ? d == "desc" : Desc;
            Group = Str(v, "group") ?? Group;
            if (v.TryGetProperty("cols", out var c) && c.ValueKind == JsonValueKind.Array) cols = c.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
        }
        Cols = FilesModel.ParseCols(cols, ColKind);
        if (_pressed.View != null) View = _pressed.View;
        if (_pressed.Size != null) Size = _pressed.Size;
        if (_pressed.Sort != null) (Sort, Desc) = (_pressed.Sort, _pressed.Desc);
        if (_pressed.Group != null) Group = _pressed.Group;
        if (_pressed.Cols != null) Cols = _pressed.Cols;
    }
    /// What was pressed while the folder was still being read: the saved view that comes with the answer does not undo it.
    (string? View, string? Size, string? Sort, bool Desc, string? Group, List<FileCol>? Cols) _pressed;
    bool Early => _asking && !Searching;
    /// <summary>A view was pressed before the folder's saved one was known: what is on screen is not yet the whole of it.</summary>
    public bool ViewPressedEarly => _pressed != default;
    /// <summary>A click on a column: the same one turns round; dates and sizes start with the newest and biggest.</summary>
    public void SortBy(string sort, long now)
    {
        Desc = sort == Sort ? !Desc : DescFirst(sort);
        SetSort(sort, Desc, now);
    }
    public void SetSort(string sort, bool desc, long now) { Sort = sort; Desc = desc; if (Early) { _pressed.Sort = sort; _pressed.Desc = desc; } Arrange(now); }
    public void SetGroup(string group, long now) { Group = group; if (Early) _pressed.Group = group; Arrange(now); }
    public void SetView(string view, string? size, long now) { View = view; if (size != null) Size = size; if (Early) { _pressed.View = view; _pressed.Size = size ?? _pressed.Size; } Arrange(now); }
    public void SetCols(IEnumerable<FileCol> cols) { Cols = cols.ToList(); if (Early) _pressed.Cols = Cols; Version++; }
    /// <summary>What files.setview keeps for this folder.</summary>
    public JsonObject ViewArgs() => new()
    {
        ["path"] = Path, ["view"] = View, ["size"] = Size, ["sort"] = Sort, ["dir"] = Desc ? "desc" : "asc", ["group"] = Group,
        ["cols"] = new JsonArray(FilesModel.EncodeCols(Cols).Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
    };

    // ---- searching --------------------------------------------------------------------------------------------------

    public bool Searching { get; private set; }
    public bool SearchContents { get; private set; }
    public bool SearchDone { get; private set; }
    public string SearchText { get; private set; } = "";
    public bool Capped { get; private set; }
    public double Denied { get; private set; }
    /// <summary>Files a contents search did not read (binary, or too big).</summary>
    public double Skipped { get; set; }
    public string? SearchError { get; private set; }
    double _folderScroll;
    string? _searchJob;
    (string View, string Size, string Sort, bool Desc, string Group, List<FileCol> Cols) _folderView;

    /// <summary>Shows results instead of the folder until <see cref="EndSearch"/>. False: only a real folder can be searched.</summary>
    public bool StartSearch(string text, bool contents, long now)
    {
        if (Kind != "folder" || Path.Length == 0) return false;
        if (!Searching) { _folderScroll = Scroll; _folderView = (View, Size, Sort, Desc, Group, Cols); }
        Reask();
        _asking = false; _pressed = default;
        Searching = true; SearchContents = contents; SearchText = text; SearchDone = false; Capped = false; Denied = 0; Skipped = 0; SearchError = null; _searchJob = null;
        _items = new(); Error = null; Loading = true; LoadingSince = now; _painted = false; FromCache = false; _want = null; _wantIdx = -1;
        Sel.Forget();
        View = _folderView.View == "grid" ? "grid" : "details"; Group = "none"; Sort = "name"; Desc = false;
        Cols = FilesModel.ParseCols(null, ColKind);
        _scrollTo = 0;
        Arrange(now);
        return true;
    }
    /// <summary>The answer of files.search: its job, or why it did not start.</summary>
    public void SearchStarted(string? job, string? error, long now)
    {
        if (!Searching) return;
        _searchJob = job;
        if (job != null) return;
        Loading = false; SearchDone = true; SearchError = FilesModel.PlainReason(error);
        Version++;
    }
    /// <summary>A batch of files.found. Results may come before the search's own answer, so a tab without a job yet takes it.</summary>
    public void OnFound(string? job, JsonElement items, bool done, bool capped, double denied, string? error, long now)
    {
        if (!Searching || SearchDone || (_searchJob != null && job != _searchJob)) return;
        _searchJob ??= job;
        if (items.ValueKind == JsonValueKind.Array)
            foreach (var e in items.EnumerateArray())
            {
                var it = FileItem.From(e);
                it.Loc = it.P != null ? FilesModel.ParentOf(it.P) : null;
                _items.Add(it);
            }
        if (done) { Loading = false; SearchDone = true; Capped = capped; Denied = denied; SearchError = error == null ? null : FilesModel.PlainReason(error); Arrange(now); }
        else if (!_painted || now - _arrangedAt >= ArrangeMs) Arrange(now);
        else if (DueAt == 0) DueAt = _arrangedAt + ArrangeMs;
    }
    /// <summary>These paths are gone (deleted or moved): their rows leave the results.</summary>
    public void Drop(HashSet<string> gone, long now)
    {
        if (Searching && _items.RemoveAll(i => i.P != null && gone.Contains(i.P)) > 0) Arrange(now);
    }
    /// <summary>A result got a new name: the row stays, chosen, under its new path.</summary>
    public void Renamed(string path, string to, long now)
    {
        if (!Searching || _items.Find(i => string.Equals(i.P, path, StringComparison.OrdinalIgnoreCase)) is not { } it) return;
        _items[_items.IndexOf(it)] = new FileItem { N = FilesModel.BaseName(to), D = it.D, S = it.S, M = it.M, C = it.C, A = it.A, P = to, Loc = it.Loc, Hit = it.Hit, Snippet = it.Snippet, Cloud = it.Cloud };
        Want(new[] { to }, now, to);
        Arrange(now);
    }
    void LeaveSearch() { Searching = SearchContents = SearchDone = false; SearchText = ""; SearchError = null; Capped = false; Denied = 0; _searchJob = null; }
    /// <summary>Back to the folder's own rows, view and scroll.</summary>
    public void EndSearch(long now)
    {
        if (!Searching) return;
        LeaveSearch();
        (View, Size, Sort, Desc, Group, Cols) = _folderView;
        _items = new();
        Sel.Forget();
        Loading = true; LoadingSince = now; _painted = false;
        _scrollTo = _folderScroll;
        Reask();
        // the folder's own view stays: the answer applies what is saved, which setview keeps the same
        Arrange(now);
    }

    static string? Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double? Num(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    static bool True(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
}
