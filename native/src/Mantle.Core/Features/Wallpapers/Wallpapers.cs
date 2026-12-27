using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Data;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>What the desktop shows. <paramref name="None"/> = Windows' own wallpaper, and the reason says why.</summary>
/// <param name="Item">also there when it cannot play (then only its id, title and type mean anything)</param>
public sealed record DeskWallpaper(bool Ok, bool None, string Reason, bool Paused, bool Unload, string PauseReason, DeskItem? Item);

/// <summary>The wallpaper to draw.</summary>
/// <param name="Type">picture, gif, video or web</param>
/// <param name="File">its file; for a web wallpaper the page</param>
/// <param name="StillFile">for a web wallpaper: the picture shown when its page cannot be; else null</param>
/// <param name="Props">what a web page is told</param>
public sealed record DeskItem(string Id, string Title, string Type, string File, WallpaperLook Look, bool Preset, string? StillFile = null,
    IReadOnlyList<KeyValuePair<string, JsonNode?>>? Props = null, bool SysInfo = false, bool Input = false);

/// <summary>What the desktop last said about a wallpaper: loading, playing, ready or error; the last notes of a web page.</summary>
public sealed record WallpaperRuntime(string State, string Reason, IReadOnlyList<string> Notes);

/// <summary>The one line for the desktop's "Needs attention" strip.</summary>
public sealed record WallpaperState(bool Ok, string? Id, string? Title, bool Paused, string Reason, bool RulesOk, string RulesReason);

/// <summary>The pick as look sync wants it. <paramref name="Type"/> is "builtin" for a built-in photo.</summary>
public sealed record WallpaperCurrent(string Id, string Title, string Type, string? File, string? Thumb, string? State, bool Ok, string Reason);

/// <summary>What came of something he asked for. <paramref name="Reason"/> is a sentence for the screen.</summary>
public sealed record WallpaperAnswer(bool Ok, string Reason = "", string? Id = null, string Title = "")
{
    public static WallpaperAnswer No(string reason) => new(false, reason);
}

/// <summary>One card in the picker, one of his or a built-in one.</summary>
public sealed record WallpaperCard(string Id, string Title, string Type, string TypeLabel, string? Thumb, string ThumbNote, bool NeedsThumb, string Origin,
    string OriginPath, string Desc, string Author, WallpaperHealth Health, WallpaperRuntime? Runtime, bool HasProps, bool SysInfo, bool Selected, bool Preset,
    string Category = "", string Credit = "", string CreditUrl = "");

/// <summary>Where the parts come from. Everything outside is given, so a test or a dry run never meets his files.</summary>
public sealed record WallpapersOptions
{
    /// The library's folder: <c>&lt;data root&gt;\wallpapers</c>.
    public required string Dir { get; init; }
    /// The only way anything here changes a file; its gate decides.
    public required SafeFile Files { get; init; }
    /// Mantle's own photos: <c>assets\backgrounds</c>.
    public required string PresetsDir { get; init; }
    /// Lively's folder (<see cref="LivelyLibrary.DefaultRoot"/> in a live run), or null.
    public string? LivelyRoot { get; init; }
    public int OwnPid { get; init; }
    /// This session is remote desktop (<see cref="WallpaperPause.IsRemote"/>).
    public bool Remote { get; init; }
    public Action<string>? Log { get; init; }
    public Func<DateTimeOffset>? Now { get; init; }
    /// Runs something once after a while.
    public Action<TimeSpan, Action>? Later { get; init; }
    /// A run that may not touch anything outside itself.
    public bool Test { get; init; }
    public ZipLimits? ZipLimits { get; init; }
    /// Between two tries at moving a folder Windows holds.
    public Action<int>? Sleep { get; init; }
}

/// <summary>
/// The wallpapers as one thing: what he picks, adds, removes and changes, and what the desktop shows of it. The desktop listens to
/// <see cref="DesktopChanged"/>, the picker to <see cref="LibraryChanged"/>. Events come on the thread that caused them.
/// <see cref="Add"/>, <see cref="Import"/>, <see cref="Remove"/> and <see cref="Undo"/> can be slow: call them off the UI thread.
/// </summary>
public sealed class Wallpapers
{
    public const int MaxThumb = 4 * 1024 * 1024;
    const string ThumbFile = "mantle-thumb.jpg";
    static readonly string[] States = { "loading", "playing", "ready", "error", "note" };

    readonly WallpapersOptions _o;
    readonly Action<string> _log;
    readonly Action<TimeSpan, Action>? _later;
    readonly WallpaperAdder _adder;
    readonly WallpaperRemoval _removal;
    readonly Dictionary<string, WallpaperRuntime> _runtime = new(StringComparer.Ordinal);
    readonly object _lock = new();
    bool _pushing;
    (int Done, int Total)? _importing;

    public Wallpapers(WallpapersOptions o)
    {
        _o = o;
        _log = t => o.Log?.Invoke(WallpaperPaths.Scrub(t));
        _later = o.Later;
        Presets = WallpaperPresets.Load(o.PresetsDir);
        Library = new WallpaperLibrary(o.Dir, new WallpaperFiles(o.Files, o.Sleep, _log), o.Now, WallpaperPresets.IsId);
        Lively = new LivelyLibrary(o.LivelyRoot);
        Pause = new WallpaperPauser(Lively.ReadRules(), o.OwnPid, o.Remote, _log);
        _adder = new WallpaperAdder(Library, _log, o.ZipLimits);
        _removal = new WallpaperRemoval(Library, _log, o.Later);
        Pause.Changed += _ => { PauseChanged?.Invoke(Pause.Now); Push(); };
        Pause.TroubleChanged += Push;
    }

    public WallpaperLibrary Library { get; }
    public WallpaperPresets Presets { get; }
    public LivelyLibrary Lively { get; }
    public WallpaperPauser Pause { get; }
    /// The running import, or null.
    public (int Done, int Total)? Importing { get { lock (_lock) return _importing; } private set { lock (_lock) _importing = value; } }

    /// Another wallpaper, another look, or it cannot be shown after all.
    public event Action<DeskWallpaper>? DesktopChanged;
    /// Play, pause or unload the one on the desktop.
    public event Action<PauseDecision>? PauseChanged;
    /// One setting of the web wallpaper on the desktop: its id, the name and the value the page is told.
    public event Action<string, string, JsonNode?>? PropChanged;
    /// The cards, the state or the import moved on; at most once in 60 ms.
    public event Action? LibraryChanged;

    /// <summary>Read the library and clear what the last run left. True = an import from Lively should follow (<see cref="Import"/>).</summary>
    public bool Start()
    {
        _log(Presets.StartLine());
        if (Presets.Note != "") _log(Presets.Note);
        Library.Load();
        if (Library.LoadError != "") _log(Library.LoadError);
        if (Library.PurgeLeftovers() is string left) _log($"what was removed last time could not be deleted yet ({left}); it goes at the next start");
        var r = Pause.Rules;
        _log($"library: {Library.Count} wallpapers; rules from {(r.FromLively ? "lively" : "defaults")} (full screen: {r.Fullscreen}, focus: {r.Focus}, detection: {r.Algorithm})");
        Pause.PausedByUser(Library.UserPaused);
        Desk();
        return Library.Blocked == null && !LivelyLibrary.Imported(Library);
    }

    void Desk()
    {
        Pause.Pick(Library.Selected != null);
        DesktopChanged?.Invoke(Desktop());
        Push();
    }

    void Push()
    {
        if (_later == null) { LibraryChanged?.Invoke(); return; }
        lock (_lock) { if (_pushing) return; _pushing = true; }
        _later(TimeSpan.FromMilliseconds(60), () => { lock (_lock) _pushing = false; LibraryChanged?.Invoke(); });
    }

    WallpaperRuntime? Runtime(string id) { lock (_lock) return _runtime.GetValueOrDefault(id); }

    /// The pick: one of his, or a built-in (maybe a stand-in for one that is gone), or neither.
    (WallpaperItem? Item, WallpaperPreset? Preset) Pick() => Library.Selected is not string s ? (null, null) : WallpaperPresets.IsId(s) ? (null, Presets.Find(s)) : (Library.Get(s), null);

    /// <summary>What the desktop shows now.</summary>
    public DeskWallpaper Desktop()
    {
        var p = Pause.Now;
        DeskWallpaper Is(bool ok, bool none, string reason, DeskItem? item) => new(ok, none, reason, p.Paused, p.Unload, p.Reason, item);
        if (!Library.Loaded) return Is(false, false, "the wallpaper library has not loaded yet", null);
        var (item, preset) = Pick();
        if (preset != null) {
            var h = WallpaperPresets.Health(preset);
            return Is(h.Ok, false, h.Ok ? "" : $"\"{preset.Title}\" can't play: {h.Reason}",
                new DeskItem(preset.Id, preset.Title, WallpaperKinds.Picture, preset.File, WallpaperLook.Plain, true));
        }
        if (item == null) {
            if (Importing is { } i) return Is(true, true, $"copying your Lively library into Mantle ({i.Done} of {i.Total})", null);
            return Is(true, true, Library.Count > 0 ? "no wallpaper is chosen, so the desktop shows Windows' own wallpaper: pick one in the Wallpapers window"
                : "the wallpaper library is empty, so the desktop shows Windows' own wallpaper: add one in the Wallpapers window", null);
        }
        var health = Library.Health(item);
        string file = Library.EntryPath(item) ?? "";
        if (!health.Ok) return Is(false, false, $"\"{item.Title}\" can't play: {health.Reason}", new DeskItem(item.Id, item.Title, item.Type, file, WallpaperLook.Plain, false));
        var set = WallpaperProps.For(item, Library.ItemDir(item.Id));
        bool web = item.Type == WallpaperKinds.Web;
        string? still = web ? Library.ThumbPath(item) : null;
        var desk = new DeskItem(item.Id, item.Title, item.Type, file, WallpaperProps.LookFor(item.Type, set.Values), false, still,
            web ? WallpaperProps.Sendable(set) : null, SysInfo(item), web && Pause.Rules.InputForward >= 1);
        return Is(true, false, "", desk);
    }

    static bool SysInfo(WallpaperItem i) => i.Args.Contains("--system-information", StringComparison.OrdinalIgnoreCase);

    /// <summary>The line for the desktop's strip.</summary>
    public WallpaperState State()
    {
        var d = Desktop();
        var rt = d.Item == null ? null : Runtime(d.Item.Id);
        bool ok = d.Ok;
        string reason = d.Reason;
        if (d is { Ok: true, Item: { } i }) {
            if (rt?.State == "error") { ok = false; reason = $"\"{i.Title}\" did not play: {rt.Reason}"; }
            else if (d.Paused) reason = $"\"{i.Title}\" is paused: {d.PauseReason}";
            else if (reason == "") reason = $"\"{i.Title}\" is {(rt?.State is "playing" or "ready" ? "playing" : "loading")}";
        }
        // While nothing asks for the window in front, an old answer about it says nothing about now.
        string trouble = Pause.WantsChecks ? Pause.Trouble : "";
        return new(ok, d.Item?.Id, d.Item?.Title, d.Paused, reason, trouble == "", trouble != "" ? trouble
            : Pause.WantsChecks ? "the pause rules are being checked once a second"
            : Pause.HasPick ? "it is held, so the window in front is not being checked" : "no wallpaper is chosen, so there is nothing to pause");
    }

    /// <summary>The pick for look sync, or null and why there is none.</summary>
    public (WallpaperCurrent? Item, string Reason) Current()
    {
        var d = Desktop();
        if (d.Item == null) return (null, d.Reason);
        var (item, preset) = Pick();
        var h = preset != null ? WallpaperPresets.Health(preset) : Library.Health(item);
        var rt = Runtime(d.Item.Id);
        return (new WallpaperCurrent(d.Item.Id, d.Item.Title, preset != null ? "builtin" : d.Item.Type, d.Item.Type == WallpaperKinds.Web || d.Item.File == "" ? null : d.Item.File,
            preset != null ? WallpaperPresets.Thumb(preset).File : item == null ? null : Library.ThumbPath(item), rt?.State, h.Ok, !h.Ok ? h.Reason : rt?.State == "error" ? rt.Reason : ""), "");
    }

    /// <summary>Is the wallpaper unloaded now (a game runs), and while what?</summary>
    public string? RestingWhy => Pause.Now.Unload ? Pause.Now.Reason : null;

    // ---- what he does ----

    /// The item, or the words for why there is none by that id.
    (WallpaperItem? Item, string Why) Need(string? id)
    {
        if (string.IsNullOrEmpty(id)) return (null, "that needs a \"id\"");
        if (WallpaperPresets.IsId(id)) return (null, $"\"{Presets.Find(id)!.Title}\" is one of Mantle's built-in wallpapers: it cannot be removed or changed, only picked");
        return Library.Get(id) is { } i ? (i, "") : (null, $"there is no wallpaper \"{WallpaperProps.Cut(id, 64)}\" in the library (it may have just been removed)");
    }

    /// <summary>Put one on the desktop, his own or a built-in one.</summary>
    public WallpaperAnswer Set(string? id)
    {
        string title, kind;
        WallpaperHealth h;
        if (WallpaperPresets.IsId(id)) {
            var p = Presets.Find(id)!;
            (title, kind, h) = (p.Title, "built-in picture", WallpaperPresets.Health(p));
            if (p.Gone != "") return WallpaperAnswer.No($"\"{title}\" cannot be used: {p.Gone}");
        } else {
            var (item, why) = Need(id);
            if (item == null) return WallpaperAnswer.No(why);
            (title, kind, h) = (item.Title, item.Type, Library.Health(item));
        }
        if (!h.Ok) return WallpaperAnswer.No($"\"{title}\" cannot play: {h.Reason}");
        string? unsaved = Library.Change(d => { if (WallpaperPresets.IsId(id) || Library.Live(id!) != null) d["selected"] = id; });
        if (Library.Selected != id) return WallpaperAnswer.No($"\"{title}\" cannot play: it has just been removed");
        lock (_lock) _runtime.Remove(id!);
        _log($"set to {id} ({kind})");
        Desk();
        return new(true, unsaved ?? "", id, title);
    }

    /// <summary>Another built-in photo of a category.</summary>
    public WallpaperAnswer Shuffle(string? category, double? random = null)
    {
        var (pick, why) = Presets.Shuffle(category, Library.Selected, random ?? Random.Shared.NextDouble());
        return pick == null ? WallpaperAnswer.No(why) : Set(pick.Id);
    }

    /// <summary>The web page of a built-in photo, from Mantle's own list. A test run is told what would open, and must not open it.</summary>
    public (string? Url, string Reason) CreditPage(string? id)
    {
        var p = Presets.Find(id);
        if (p == null || p.Gone != "") return (null, "only a built-in wallpaper has a photo page");
        if (p.CreditUrl == "") return (null, $"\"{p.Title}\" has no photo page in Mantle's list");
        return _o.Test ? (null, $"Test run, nothing opened: Mantle would open {p.CreditUrl}") : (p.CreditUrl, "");
    }

    public IReadOnlyList<WallpaperAdded> Add(IReadOnlyList<string?> paths, Func<bool>? stop = null) => _adder.Add(paths, _ => Push(), stop);

    /// <summary>Remove one of his. The desktop is moved off it first; <see cref="Undo"/> can bring it back for 20 seconds.</summary>
    public WallpaperAnswer Remove(string? id)
    {
        var (item, why) = Need(id);
        if (item == null) return WallpaperAnswer.No(why);
        string? no = _removal.Remove(item.Id, Desk);
        if (no == null) lock (_lock) _runtime.Remove(item.Id);
        Push();
        return no == null ? new(true, Library.SaveError, item.Id, item.Title) : WallpaperAnswer.No(no);
    }

    public WallpaperAnswer Undo(string? id)
    {
        if (string.IsNullOrEmpty(id)) return WallpaperAnswer.No("that needs a \"id\"");
        string? no = _removal.UndoRemove(id);
        if (Library.Get(id) is not { } item) return WallpaperAnswer.No(no ?? "it could not be put back");
        if (Library.Selected == id) Desk(); else Push();
        return new(true, no ?? "", id, item.Title);
    }

    /// <summary>Copy in what Lively has. <paramref name="force"/> also brings back what he removed.</summary>
    public LivelyReport Import(bool force = false, Func<bool>? stop = null)
    {
        lock (_lock) {
            if (_importing != null) return new("", false, "an import is already running", Array.Empty<LivelyLine>(), null);
            _importing = (0, 0);
        }
        LivelyReport report;
        try {
            _log($"importing from Lively ({(force ? "asked, including removed ones" : LivelyLibrary.Imported(Library) ? "asked" : Library.Count > 0 ? "the last import never finished" : "first run")})");
            bool had = Library.Selected != null;
            Desk();
            report = Lively.Import(Library, force, (done, total, line) => {
                Importing = (done, total);
                _log($"  {done}/{total} {(line.Ok ? line.Skipped ? "skipped (removed before)" : "ok" : "failed")}");
                if (!had && done == 1 && Library.Selected != null) Desk(); else Push();
            }, stop);
        } catch (Exception e) {
            report = new(WallpaperItem.Iso(Library.Now()), false, "the import failed: " + Library.Files.Why(e, "the import"), Array.Empty<LivelyLine>(), null);
            Library.Change(d => d["lively"] = new JsonObject { ["importedAt"] = null, ["report"] = LivelyLibrary.ToJson(report, _o.LivelyRoot) });
        } finally { Importing = null; }
        _log("import done: " + report.Reason);
        Desk();
        return report;
    }

    /// <summary>The pause button; kept over a restart.</summary>
    public WallpaperAnswer SetPaused(bool paused)
    {
        string? unsaved = Library.Change(d => d["userPaused"] = paused);
        Pause.PausedByUser(paused);
        return new(true, unsaved ?? "");
    }

    /// <summary>One wallpaper's settings and their values, and the files each folder choice offers.</summary>
    public (WallpaperPropSet? Set, IReadOnlyDictionary<string, IReadOnlyList<string>> Options, string Reason) Props(string? id)
    {
        var options = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var (item, why) = Need(id);
        if (item == null) return (null, options, why);
        string dir = Library.ItemDir(item.Id);
        var set = WallpaperProps.For(item, dir);
        foreach (var p in set.Props) if (p.Type == "folderDropdown") options[p.Name] = WallpaperProps.FolderOptions(dir, p);
        return (set, options, set.Reason);
    }

    /// <summary>Change one setting. <paramref name="save"/> false = he is still dragging: the desktop follows, nothing is written.</summary>
    public WallpaperAnswer SetProp(string? id, string? name, JsonNode? value, bool save = true)
    {
        var (item, why) = Need(id);
        if (item == null) return WallpaperAnswer.No(why);
        if (string.IsNullOrEmpty(name)) return WallpaperAnswer.No("that needs a \"name\"");
        string dir = Library.ItemDir(item.Id);
        var prop = WallpaperProps.For(item, dir).Props.FirstOrDefault(p => p.Name == name);
        if (prop == null) return WallpaperAnswer.No($"\"{item.Title}\" has no property called \"{WallpaperProps.Cut(name, 80)}\"");
        var (v, refusal) = WallpaperProps.Coerce(prop, value, dir);
        if (refusal != null) return WallpaperAnswer.No(refusal);
        string? unsaved = null;
        if (prop.Type != "button") {
            lock (Library.Sync) {
                if (Library.Live(item.Id) is not { } live) return WallpaperAnswer.No(Need(id).Why);
                if (live["values"] is not JsonObject values) live["values"] = values = new JsonObject();
                values[name] = v?.DeepClone();
                if (save) unsaved = Library.Save();
            }
        }
        if (Library.Selected == item.Id) {
            if (item.Type != WallpaperKinds.Web) DesktopChanged?.Invoke(Desktop());
            else {
                var one = WallpaperProps.Sendable(new WallpaperPropSet(new[] { prop }, new JsonObject { [name] = v?.DeepClone() }, ""));
                PropChanged?.Invoke(item.Id, name, one.Count > 0 ? one[0].Value : v);
            }
        }
        return new(true, unsaved ?? "", item.Id, item.Title);
    }

    public WallpaperAnswer ResetProps(string? id)
    {
        var (item, why) = Need(id);
        if (item == null) return WallpaperAnswer.No(why);
        string? unsaved = Library.Change(_ => { if (Library.Live(item.Id) is { } live) live["values"] = new JsonObject(); });
        if (Library.Selected == item.Id) DesktopChanged?.Invoke(Desktop());
        Push();
        return new(true, unsaved ?? "", item.Id, item.Title);
    }

    /// <summary>A small picture made from a video's own frames.</summary>
    public WallpaperAnswer SetThumb(string? id, byte[] jpeg)
    {
        var (item, why) = Need(id);
        if (item == null) return WallpaperAnswer.No(why);
        if (jpeg.Length > MaxThumb) return WallpaperAnswer.No("that thumbnail is too big");
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8 || jpeg[2] != 0xFF) return WallpaperAnswer.No("the thumbnail did not arrive as a JPEG");
        string to = Path.Combine(Library.ItemDir(item.Id), ThumbFile);
        if (_o.Files.WriteAtomic(to, jpeg, to + ".tmp", new[] { 50, 100 }) is string no) return WallpaperAnswer.No("the thumbnail was not saved: " + Library.Files.Why(no, "saving a thumbnail"));
        string? unsaved = Library.Change(_ => { if (Library.Live(item.Id) is { } live) { live["thumb"] = ThumbFile; live.Remove("error"); } });
        Push();
        return new(true, unsaved ?? "", item.Id, item.Title);
    }

    /// <summary>No picture could be made from a video: it cannot be played, and its card says so. One that has a picture is left alone.</summary>
    public WallpaperAnswer ThumbFailed(string? id, string? error)
    {
        var (item, why) = Need(id);
        if (item == null) return WallpaperAnswer.No(why);
        if (item.Thumb != "") return new(true, "", item.Id, item.Title);
        string? unsaved = Library.SetError(item.Id, "Mantle can't play this video: " + WallpaperProps.Cut(WallpaperPaths.Scrub(error), 300));
        _log($"{item.Id}: its video could not be decoded");
        if (Library.Selected == item.Id) Desk(); else Push();
        return new(true, unsaved ?? "", item.Id, item.Title);
    }

    /// <summary>The desktop's word on what it draws: loading, playing, ready, error (with the reason) or note.</summary>
    public WallpaperAnswer Status(string? id, string? state, string? reason = null)
    {
        if (string.IsNullOrEmpty(state)) return WallpaperAnswer.No("that needs a \"state\"");
        if (!States.Contains(state)) return WallpaperAnswer.No($"\"{WallpaperProps.Cut(state, 40)}\" is not a wallpaper state");
        if (!(WallpaperPresets.IsId(id) && Presets.Find(id)!.Gone == "") && Need(id) is { Item: null } none) return WallpaperAnswer.No(none.Why);
        string text = WallpaperProps.Cut(WallpaperPaths.Scrub(reason), 500);
        lock (_lock) {
            var was = _runtime.GetValueOrDefault(id!) ?? new WallpaperRuntime("", "", Array.Empty<string>());
            _runtime[id!] = state == "note" ? was with { Notes = was.Notes.Append(text).TakeLast(5).ToArray() }
                : new WallpaperRuntime(state, text, state == "loading" ? Array.Empty<string>() : was.Notes);
        }
        if (state == "error") _log($"the desktop could not play {id}");
        Push();
        return new(true, "", id);
    }

    // ---- what the picker shows ----

    /// <summary>His wallpapers as cards, in the library's order.</summary>
    public IReadOnlyList<WallpaperCard> Cards()
    {
        string? selected = Library.Selected;
        return Library.Items.Select(i => {
            var h = Library.Health(i);
            string? thumb = Library.ThumbPath(i);
            bool web = i.Type == WallpaperKinds.Web;
            return new WallpaperCard(i.Id, i.Title, i.Type, WallpaperKinds.Label(i.Type), thumb, "", i.Type == WallpaperKinds.Video && thumb == null && h.Ok,
                i.OriginFrom == "lively" ? "Imported from Lively" : "Added " + LocalDay(i.AddedAt), i.OriginPath, i.Desc, i.Author, h, Runtime(i.Id),
                !web || WallpaperProps.For(i, Library.ItemDir(i.Id)).Props.Count > 0, SysInfo(i), i.Id == selected, false);
        }).ToArray();
    }

    /// <summary>The built-in photos as cards.</summary>
    public IReadOnlyList<WallpaperCard> PresetCards() => Presets.Items.Select(p => PresetCard(p, Library.Selected)).ToArray();

    WallpaperCard PresetCard(WallpaperPreset p, string? selected)
    {
        var (thumb, note) = WallpaperPresets.Thumb(p);
        return new(p.Id, p.Title, WallpaperKinds.Picture, WallpaperKinds.Label(WallpaperKinds.Picture), thumb, note, false, "Built in", "", "", "",
            WallpaperPresets.Health(p), Runtime(p.Id), false, false, p.Id == selected, true, p.Category, p.Credit, p.CreditUrl);
    }

    /// <summary>The card of what is on the desktop; for a built-in photo that is gone, a card that says so. Null = nothing picked.</summary>
    public WallpaperCard? CurrentCard()
    {
        var (item, preset) = Pick();
        return preset != null ? PresetCard(preset, preset.Id) : item == null ? null : Cards().FirstOrDefault(c => c.Id == item.Id);
    }

    internal static string LocalDay(string iso)
        => DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "on an unknown day";
}
