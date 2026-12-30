using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>
/// The task manager without its drawing: the rail and the pages, the search box, the keys, the menus, the notes, the
/// questions and the samples. Everything here runs on the host thread.
/// </summary>
public sealed partial class TaskShell
{
    public const double RailWidth = 900, NarrowTable = 720;
    public const string RunDo = "run", WindowsDo = "windowstm", ClearDo = "clearsearch", SetUpDo = "setup", MoreOwner = "more";
    public const string SearchHint = "Search (Ctrl+F)", NoSearchHint = "Search works on the list pages", ClearHint = "Clear search (Esc)",
        SearchWords = "Type a name, publisher, or PID to search";
    public const string PausedWords = "Updates are paused (Settings > Real time update speed). F5 refreshes once.",
        TestWords = "Test Mantle: every action only says what it would do.",
        SetUpWords = "Set up administrator access", SetUpTip = "One Windows prompt, once: Mantle then does admin tasks without asking again",
        MutedWords = "Mantle said no and gave no reason.";

    private static readonly PageCommand RunNew = new(RunDo, "Run new task", "M2.5 3.5h11v9h-11zM5 6.5l2 1.5-2 1.5M8.5 10h2.5");

    private sealed class Entry { public required string Id; public required TaskPage? Page; public required string Title; public string? Broken; }

    private readonly List<Entry> _pages = new();
    private readonly Dictionary<string, string> _notes = new(StringComparer.Ordinal);
    private Entry? _here;
    private string _search = "";
    private double _width = 1000;
    private bool _railSaved, _railOver;
    private OpAnswer? _said;

    internal TaskShellHost Host { get; }
    public World World { get; }
    public TaskCalls Calls { get; }
    public AskQueue Asks { get; } = new();
    public AppIcons Icons { get; }
    public TmSettings Settings { get; private set; }
    public bool Test => Host.Test;

    /// Something to draw again.
    public event Action<ShellPart>? Changed;
    internal void Tell(ShellPart part) => Changed?.Invoke(part);

    public TaskShell(TaskShellHost host) : this(host, Mantle.Generated.TaskPageCatalog.All) { }

    public TaskShell(TaskShellHost host, IReadOnlyList<TaskPageSource> pages)
    {
        Host = host;
        World = new World(new TaskMgrActs((verb, args) => host.Call(verb, args, TimeSpan.FromSeconds(12)), host.Test,
            () => host.Clock.Time.GetUtcNow().ToUnixTimeMilliseconds(), host.Log, host.MantlePid));
        Calls = new TaskCalls(host);
        Icons = new AppIcons(host, () => Tell(ShellPart.Numbers));
        Settings = TmSettings.Read(host.Load("tm"));
        if (host.TakeLast() is { } last) World.PutOld(last);
        _railSaved = Text(host.Load("rail")) != "closed";
        foreach (var source in pages)
        {
            TaskPage? page = null;
            try
            {
                page = source.Make();
                page.Attach(this, source.Id);
                Join(page);
                _pages.Add(new Entry { Id = source.Id, Page = page, Title = page.Title });
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                var title = page?.Title ?? char.ToUpperInvariant(source.Id[0]) + source.Id[1..];
                _pages.Add(new Entry { Id = source.Id, Page = null, Title = title, Broken = $"The {title} page did not build ({PlatformWords.Why(e)})." });
                host.Log($"task manager: a page did not build ({source.Id}, {e.GetType().Name})");
            }
        }
        // by place, then by order; a page that did not build keeps the place its id has in Windows' own order
        var windows = TmSettings.Pages;
        int At(Entry e) => e.Page?.Order ?? 10 * (windows.ToList().IndexOf(e.Id) + 1);
        PagePlace Place(Entry e) => e.Page?.Place ?? (e.Id == "settings" ? PagePlace.Foot : e.Id == "game" ? PagePlace.Apart : PagePlace.Main);
        _pages = _pages.OrderBy(Place).ThenBy(At).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
        _here = Entered(TmSettings.PageOf(Settings.StartPage));
    }

    private void Join(TaskPage page)
    {
        page.Changed += () => { if (page == Page) Tell(ShellPart.Bar | ShellPart.State | ShellPart.Numbers); };
        if (page.Table is not { } table) return;
        var key = "tbl." + page.Id;
        table.Restore(TableSave.Read(Host.Load(key)));
        table.Kept += () => Keep(key, table.Saved.Write());
        string? chosen = table.Selected?.Key;
        table.Changed += _ =>
        {
            // what the buttons can do hangs on the chosen row: they follow it at once, not at the next sample
            bool other = table.Selected?.Key != chosen;
            chosen = table.Selected?.Key;
            if (page == Page) Tell(other ? ShellPart.Bar | ShellPart.State : ShellPart.State);
        };
    }

    private static string? Text(JsonNode? n) => n?.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : null;

    // ------------------------------------------------------------------ pages

    /// The page on screen. Null = it did not build, and <see cref="State"/> says so.
    public TaskPage? Page => _here?.Page;
    public string PageId => _here?.Id ?? "";
    public string Title => _here?.Title ?? "";

    public IReadOnlyList<RailEntry> Rail => _pages.Select(e => new RailEntry(e.Id, e.Title, e.Page?.Icon ?? "", e.Page?.Place ?? PagePlace.Main, e == _here)).ToArray();

    private Entry? Entered(string id) => _pages.Find(e => e.Id == id) ?? _pages.Find(e => e.Id == "processes") ?? (_pages.Count > 0 ? _pages[0] : null);

    /// <summary>The window is opened from outside. Without a page it is the start page of the settings.</summary>
    public void Open(string? page = null, PageArg? arg = null) => Go(string.IsNullOrEmpty(page) ? Settings.StartPage : page, arg);

    /// Another page, by its id ("apps" is Processes, and so is an id nobody has).
    public void Go(string id, PageArg? arg = null)
    {
        var to = Entered(id);
        if (to is null) return;
        var was = _here;
        CloseMenu();
        _railOver = false;
        if (was != to && Watching && was?.Page is { } old) Guard(was, old.Hidden);
        _here = to;
        if (was != to) Keep("lastView", JsonValue.Create(to.Id));
        Fit();
        if (Watching && to.Page is { } page) Guard(to, () => page.Shown(arg));
        else _arg = arg;
        ShowOld();
        Tell(ShellPart.All);
        if (Watching) { LeaveNet(); _ = SampleAsync(true); }
    }

    /// The next page (1) or the one before (-1), round and round.
    public void Step(int by)
    {
        if (_pages.Count == 0 || _here is null) return;
        var at = _pages.IndexOf(_here) + by;
        Go(_pages[(at % _pages.Count + _pages.Count) % _pages.Count].Id);
    }

    // the search and the width go with the person from page to page
    private void Fit()
    {
        if (Page?.Table is not { } t) return;
        t.Narrow = _width < NarrowTable;
        var find = Page.Search ? _search : "";
        if (t.Find != find) t.Find = find;
    }

    // ------------------------------------------------------------------ the rail, the width

    public double Width
    {
        get => _width;
        set
        {
            if (_width == value) return;
            var (rail, narrow) = (_width < RailWidth, _width < NarrowTable);
            _width = value;
            if (_width >= RailWidth) _railOver = false;
            Fit();
            if (rail != _width < RailWidth) Tell(ShellPart.Rail);
            if (narrow != _width < NarrowTable) Tell(ShellPart.Bar);
        }
    }

    public RailLook RailLook => _width < RailWidth ? _railOver ? RailLook.Over : RailLook.Icons : _railSaved ? RailLook.Open : RailLook.Icons;
    public string RailTip => RailLook == RailLook.Icons ? "Open navigation" : "Close navigation";

    /// The button above the rail. Over a narrow page it is not remembered.
    public void ToggleRail()
    {
        if (_width < RailWidth) _railOver = !_railOver;
        else { _railSaved = !_railSaved; Keep("rail", JsonValue.Create(_railSaved ? "open" : "closed")); }
        Tell(ShellPart.Rail);
    }

    /// A click beside the rail that lies over the page.
    public bool CloseRail()
    {
        if (!_railOver) return false;
        _railOver = false;
        Tell(ShellPart.Rail);
        return true;
    }

    // ------------------------------------------------------------------ the search box and the keys

    public string Search => _search;
    public bool CanSearch => Page?.Search == true;
    public string SearchTip => CanSearch ? SearchHint : NoSearchHint;

    public void SetSearch(string? text)
    {
        text ??= "";
        if (_search == text) return;
        _search = text;
        Fit();
        Tell(ShellPart.Search | ShellPart.State);
    }

    /// Down or Enter in the search box: the list's first row.
    public ShellAsk SearchDown()
    {
        if (Page?.Table is not { Items.Count: > 0 } t) return ShellAsk.None;
        t.Press(TableKey.Home, 1);
        return ShellAsk.FocusTable;
    }

    /// Esc in the search box: empty it, or leave it when it is.
    public ShellAsk SearchEscape()
    {
        if (_search.Length == 0) return ShellAsk.FocusTable;
        SetSearch("");
        return ShellAsk.Handled;
    }

    /// <summary>A key anywhere in the window. A question on screen has the keys to itself.</summary>
    public ShellAsk Press(KeyPress k)
    {
        if (Asks.Now is { } ask)
        {
            if (k.Key != "Escape") return ShellAsk.None;
            ask.Cancel();
            return ShellAsk.Handled;
        }
        switch (k)
        {
            case { Key: "F", Ctrl: true, Alt: false, Shift: false } or { Key: "F3", Ctrl: false, Alt: false, Shift: false }:
                return CanSearch ? ShellAsk.FocusSearch : ShellAsk.Handled;
            case { Key: "Tab", Ctrl: true, Alt: false }: Step(k.Shift ? -1 : 1); return ShellAsk.FocusTable;
            case { Key: "F5" }: _ = RefreshAsync(); return ShellAsk.Handled;
            case { Key: "E", Alt: true, Ctrl: false }: _ = EndTaskAsync(); return ShellAsk.Handled;
            case { Key: "Escape" }:
                if (Menu is not null) { CloseMenu(); return ShellAsk.Handled; }
                if (Page?.Press(k) == true) return ShellAsk.Handled; // a question on a row
                if (CloseRail()) return ShellAsk.Handled;
                if (_search.Length == 0) return ShellAsk.None;
                SetSearch("");
                return ShellAsk.Handled;
            default: return Page?.Press(k) == true ? ShellAsk.Handled : ShellAsk.None;
        }
    }

    // ------------------------------------------------------------------ the bar and the menus

    /// The bar's buttons, "Run new task" first.
    public IReadOnlyList<PageCommand> Commands => new[] { RunNew }.Concat(Page is null ? Array.Empty<PageCommand>() : Page.Commands.Where(c => !c.More)).ToArray();

    /// What the "..." menu ("See more") holds. Empty = no such button.
    public IReadOnlyList<MenuItem> More => Page is null ? Array.Empty<MenuItem>() : Page.Commands.Where(c => c.More)
        .Select(c => new MenuItem(c.Label, c.Do) { Keys = c.Keys, Off = c.Off, Tip = c.Tip, Checked = c.Checked, Items = c.Menu }).ToArray();

    public ShellMenu? Menu { get; private set; }

    /// Opens a menu. The same one again closes it. The list keeps its order while it is open.
    public void ShowMenu(string owner, IReadOnlyList<MenuItem> items, TableItem? row = null)
    {
        var same = Menu is { } m && m.Owner == owner && owner is not ("row" or "head");
        CloseMenu();
        if (same || items.Count == 0) return;
        Menu = new ShellMenu(owner, new MenuModel(items), row);
        if (Page?.Table is { } t) t.Held = true;
        Tell(ShellPart.Menu);
    }

    /// The menu of a row; it becomes the chosen one.
    public void ShowRowMenu(string key)
    {
        if (Page?.Table is not { } t || !t.Select(key) || t.Selected is not { } row) return;
        ShowMenu("row", Page.RowMenu(row), row);
    }

    public void ShowHeadMenu() { if (Page?.Table is { } t) ShowMenu("head", t.HeadMenu()); }

    public void CloseMenu()
    {
        if (Menu is null) return;
        Menu = null;
        if (Page?.Table is { } t) t.Held = false;
        Tell(ShellPart.Menu);
    }

    /// Enter, Space or a click on the lit line: into its submenu, or it is done.
    public ValueTask<OpAnswer> PressMenuAsync()
    {
        if (Menu is not { } m || m.Model.Lit is not { CanPress: true } it) return new(OpAnswer.Yes);
        if (it.Items is { Count: > 0 }) { m.Model.In(); Tell(ShellPart.Menu); return new(OpAnswer.Yes); }
        CloseMenu();
        return PickAsync(it.Do ?? "", m.Row);
    }

    /// <summary>A button or a menu line by its name. What came of it is said on the note line, unless the page showed it itself.</summary>
    public async ValueTask<OpAnswer> PickAsync(string id, TableItem? row = null)
    {
        OpAnswer a;
        try
        {
            a = id switch
            {
                RunDo => await RunNewAsync().ConfigureAwait(true),
                WindowsDo => await WindowsAsync().ConfigureAwait(true),
                SetUpDo => await SetUpAsync().ConfigureAwait(true),
                ClearDo => Did(() => SetSearch("")),
                _ when id == TableDo.Columns => await ColumnsAsync().ConfigureAwait(true),
                _ when id.StartsWith(TableDo.Column, StringComparison.Ordinal) => Did(() => Toggle(id[TableDo.Column.Length..])),
                _ => Page is { } p ? await p.DoAsync(id, row).ConfigureAwait(true) : OpAnswer.No(TaskCalls.NoCommand(id)),
            };
        }
        catch (Exception e) when (e is not OutOfMemoryException) { a = OpAnswer.No($"That did not work ({PlatformWords.Why(e)})."); }
        Say(a);
        return a;
    }

    private static OpAnswer Did(Action what) { what(); return OpAnswer.Yes; }
    private void Toggle(string column) { if (Page?.Table is { } t) t.SetShown(column, !t.IsShown(column)); }

    private async ValueTask<OpAnswer> ColumnsAsync()
    {
        if (Page?.Table is not { } t) return OpAnswer.No("This page has no columns to choose.");
        var body = new ColumnsBody(t.Choices());
        var a = await Asks.AskAsync(new Question("Select columns", "Choose the columns to show in the list.") { Body = body }).ConfigureAwait(true);
        if (a.Yes) t.Choose(body.On);
        return a.Yes ? OpAnswer.Yes : OpAnswer.Cancel;
    }

    /// Delete on the list, Alt+E and the bar's End task.
    public async ValueTask<OpAnswer> EndTaskAsync()
    {
        if (Page is not { } page) return OpAnswer.Yes;
        OpAnswer a;
        try { a = page.EndTask() is { } end ? await end.ConfigureAwait(true) : OpAnswer.Yes; }
        catch (Exception e) when (e is not OutOfMemoryException) { a = OpAnswer.No($"That did not work ({PlatformWords.Why(e)})."); }
        Say(a);
        return a;
    }

    /// Enter or a double click on the chosen row.
    public async ValueTask<OpAnswer> EnterAsync()
    {
        if (Page is not { Table.Selected: { } row } page) return OpAnswer.Yes;
        OpAnswer a;
        try { a = page.Enter(row) is { } go ? await go.ConfigureAwait(true) : OpAnswer.Yes; }
        catch (Exception e) when (e is not OutOfMemoryException) { a = OpAnswer.No($"That did not work ({PlatformWords.Why(e)})."); }
        Say(a);
        return a;
    }

    // ------------------------------------------------------------------ the notes and the state

    /// <summary>Says what came of something: a no stays until the next yes; a yes says nothing.</summary>
    public void Say(OpAnswer a, string? head = null)
    {
        if (a.Cancelled || a.Told) return;
        var said = a.Quiet ? null : a;
        if (said is { Ok: false, NeedsAdmin: false } && head is not null) said = said with { Reason = $"{head}: {said.Reason ?? MutedWords}" };
        if (said is null && _said is null) return;
        _said = said;
        Tell(ShellPart.Notes);
    }

    /// A line of the app's own ("wallpaper", "glass", "icons"); null takes it away.
    public void SetNote(string id, string? text)
    {
        if (text is null ? !_notes.Remove(id) : _notes.TryGetValue(id, out var was) && was == text) return;
        if (text is not null) _notes[id] = text;
        Tell(ShellPart.Notes);
    }

    public IReadOnlyList<ShellNote> Notes
    {
        get
        {
            var list = new List<ShellNote>();
            if (_said is { } a)
            {
                var setUp = a.NeedsAdmin && !Calls.HasAdmin && Host.SetUpAdmin is not null;
                list.Add(new ShellNote("said", a.Ok ? a.Reason ?? "Test Mantle: nothing was done."
                    : a.Reason ?? (a.NeedsAdmin ? "Windows needs administrator rights for this." : MutedWords))
                { Quiet = a.Ok, Do = setUp ? SetUpDo : null, DoLabel = setUp ? SetUpWords : null, DoTip = setUp ? SetUpTip : null });
            }
            if (_here?.Broken is { } broken) list.Add(new ShellNote("page", broken));
            // the rows on screen are older than they look: the list could not be read this time
            if (Main is { State: ReadState.Failed, Why: { } why } && Page?.Table is { Count: > 0 }) list.Add(new ShellNote("read", why));
            foreach (var n in _notes) list.Add(new ShellNote(n.Key, n.Value));
            if (Settings.UpdateSpeed == "paused") list.Add(new ShellNote("paused", PausedWords) { Quiet = true });
            if (Test) list.Add(new ShellNote("test", TestWords) { Quiet = true });
            return list;
        }
    }

    private ReadLook Main => Page is not { } p ? ReadLook.Ready : p.Main switch { null => _list, "" => ReadLook.Ready, var name => ReadOf(name) };

    /// What the page's middle shows.
    public PageState State
    {
        get
        {
            if (_here is null) return new(StateKind.Failed, "This Mantle has no task manager pages.");
            if (Page is not { } p) return new(StateKind.Failed, _here.Broken);
            var main = Main;
            var has = p.Table is { Count: > 0 };
            if (!has && main.State == ReadState.Waiting) return new(StateKind.Reading, "Reading...");
            if (!has && main.State == ReadState.TooOld)
                return new(StateKind.TooOld, main.Why ?? "This Mantle doesn't read this page yet: its helper needs updating.", WindowsDo, "Open Windows Task Manager");
            if (!has && main.State == ReadState.Failed) return new(StateKind.Failed, main.Why ?? "Mantle could not read this list.");
            if (_here.Broken is { } b && !has) return new(StateKind.Failed, b);
            if (p.Table is not { } t) return PageState.Ready;
            if (t.Count == 0) return new(StateKind.Empty, p.Empty);
            if (t.Found == 0 && p.Search && _search.Trim().Length > 0) return new(StateKind.NoResults, $"No results for “{_search.Trim()}”.", ClearDo, "Clear search");
            return PageState.Ready;
        }
    }

    // ------------------------------------------------------------------ what is kept

    /// A saved choice of a page's own ("proc.group").
    public JsonNode? Load(string key) => Host.Load(key);

    /// Saves a choice. A failure is on the note line: the choice holds until the window closes.
    public void Keep(string key, JsonNode value) => _ = KeepAsync(key, value);

    private async Task<bool> KeepAsync(string key, JsonNode value)
    {
        string? why;
        try { why = await Host.Save(key, value).ConfigureAwait(true); }
        catch (Exception e) when (e is not OutOfMemoryException) { why = PlatformWords.Why(e); }
        if (why is not null) Say(OpAnswer.No($"not saved: {why}"));
        return why is null;
    }

    /// One of the task manager's settings. Nothing changes when it cannot be saved.
    public async ValueTask<OpAnswer> SetAsync(string key, JsonNode? value)
    {
        var (next, why) = Settings.With(key, value);
        if (next is null) return OpAnswer.No(why!);
        if (!await KeepAsync("tm", next.Write()).ConfigureAwait(true)) return OpAnswer.No(_said?.Reason ?? "not saved") with { Told = true };
        Settings = next;
        if (Page is { } p) Guard(_here!, p.Sampled);
        Arm();
        Tell(ShellPart.Settings | ShellPart.Notes | ShellPart.State | ShellPart.Bar);
        return OpAnswer.Yes;
    }
}
