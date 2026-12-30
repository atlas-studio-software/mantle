using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Settings.Kit;

/// One line of the sidebar. <paramref name="Dot"/> is the warning beside it, as words, or null.
public sealed record SideItem(string Id, string Title, string Icon, SectionGroup Group, string? Dot);

/// A page of a section that has several, as a line of the section's own page.
public sealed record PageLink(string Section, string Page, string Title, string Help, string Icon, string? Down);

/// <summary>Everything the Settings window draws, finished. A new one for every change; a part that did not change is the same
/// object, so the window redraws only what did.</summary>
public sealed record WindowView
{
    public required Spot At { get; init; }
    public required IReadOnlyList<SideItem> Side { get; init; }
    public IReadOnlyList<string> Crumb { get; init; } = Array.Empty<string>();
    public string Title { get; init; } = "";
    public string Help { get; init; } = "";
    public bool CanBack { get; init; }
    public bool CanForward { get; init; }
    /// The section's pages, when the place is a section with several and none is chosen.
    public IReadOnlyList<PageLink> Links { get; init; } = Array.Empty<PageLink>();
    public PageView? Page { get; init; }
    /// Why nothing of this place is drawn, or null.
    public string? Down { get; init; }
    public IReadOnlyList<MoreLink> More { get; init; } = Array.Empty<MoreLink>();
    public string Query { get; init; } = "";
    /// The results, while something is typed.
    public Found? Found { get; init; }
    /// What the search could not look through, and why.
    public string? NotSearched { get; init; }
    /// How far to scroll when <see cref="Turn"/> is a new one.
    public double Scroll { get; init; }
    /// Goes up each time another place (or the results) is drawn, and when a link names a row again.
    public int Turn { get; init; }
    /// The row to bring into view and mark, for this <see cref="Turn"/>.
    public string? Mark { get; init; }
    /// A line of the window's own: a link that led nowhere, a refusal. Null = none.
    public string? Said { get; init; }
}

/// <summary>The Settings window without its drawing (ui/settings/settings.js: go, back, search, waitForRow): where it is, what
/// the page there says, the search and the sidebar's dots. Host thread only; <see cref="View"/> is plain finished data that may
/// be handed to the window's thread. While it is not <see cref="Shown"/> nothing is read, timed or held; the last pages stay
/// as they were, so the next opening draws at once and reads again behind it.</summary>
public sealed class SettingsWindowModel : IDisposable
{
    /// How many pages keep their last answers.
    public const int Kept = 8;
    const int RowTries = 25, RowMs = 100;
    public const string DownLead = "This section is down, so nothing of it is drawn";
    public const string NoRow = "That setting is not on this page right now: Mantle did not report it";

    readonly Func<SettingsMap> _make;
    readonly ISettingsRoad _road;
    readonly HostClock _clock;
    readonly IReadOnlyList<string[]> _windows;
    readonly Action<string>? _log;
    readonly List<(string Key, PageSession Page)> _pages = new();   // the newest last
    SettingsMap _map;
    SettingsNav _nav;
    PageSession? _page;
    SettingsSearch? _search;
    Reading _mantle = Reading.Waiting;
    IDisposable? _told, _wait;
    string? _said, _broken, _mark;
    Spot? _drawn;
    bool _wasSearching, _shown, _dead, _asking, _askAgain, _quiet;
    int _turn;

    /// <param name="make">Makes the map (<c>new SettingsMap(SettingsMap.Real, log)</c>); asked again by "Try again" on a section that is down.</param>
    /// <param name="windows">Windows Settings' own pages for the search (<c>SettingsTable.Pages</c>).</param>
    public SettingsWindowModel(Func<SettingsMap> make, ISettingsRoad road, HostClock clock, IReadOnlyList<string[]> windows, Action<string>? log = null)
    {
        _make = make; _road = road; _clock = clock; _windows = windows; _log = log;
        _map = make();
        _nav = NewNav();
        View = new WindowView { At = _nav.At, Side = Array.Empty<SideItem>() };
        Turned();
    }

    public WindowView View { get; private set; }
    /// <see cref="View"/> is a new one.
    public event Action? Changed;
    public bool Shown => _shown;

    SettingsNav NewNav() { var n = new SettingsNav(_map); n.Changed += Turned; return n; }

    // ---- open, hide, close ----

    /// <summary>The window is up and can be seen (or, false, it is minimised): the page reads only while it is.</summary>
    public void Show(bool on)
    {
        if (_dead || on == _shown) return;
        _shown = on;
        if (on)
        {
            _told = _road.On(SettingsFeature.ChangedEvent, _ => _clock.Post(AskMantle));
            AskMantle();
            _page?.Show();
            WaitForRow();
        }
        else
        {
            _told?.Dispose(); _told = null;
            _wait?.Dispose(); _wait = null;
            _page?.Hide();
        }
        Draw();
    }

    /// The window went away. What was typed or picked and not saved is forgotten; what Windows said is kept for the next time.
    public void Closed()
    {
        Show(false);
        _said = null;
        foreach (var (_, p) in _pages) p.Forget();
    }

    public void Dispose()
    {
        if (_dead) return;
        Show(false);
        _dead = true;
        Changed = null;
        foreach (var (_, p) in _pages) p.Dispose();
        _pages.Clear();
    }

    // ---- going places ----

    /// What settings.open asked for (<see cref="SettingsModel.Nav"/>'s answer).
    public void Open(JsonObject nav) { _said = null; _nav.Open(nav); }
    public void Go(Place to) { _said = null; _nav.Go(to); }
    public void Back() { _said = null; _nav.Back(); }
    public void Forward() { _said = null; _nav.Forward(); }
    public void Search(string text) => _nav.Search(text.Length > SettingsModel.QueryMax ? text[..SettingsModel.QueryMax] : text);
    /// <summary>Enter in the field before the window has drawn the results for what it says: the first one for exactly that.
    /// Nothing found: the field's search stands, and the page says so.</summary>
    public void FollowFirst(string text)
    {
        Search(text);
        if (_nav.Searching && _search?.For(_nav.Query).All.FirstOrDefault() is { } x) Follow(x.To, x.Uri);
    }
    /// The window scrolled; Back puts it there again.
    public void Scrolled(double y) { if (!_nav.Searching) _nav.Scroll = Math.Max(0, y); }

    /// A result, a "Related settings" link: Mantle's own place, or a page only Windows has.
    public void Follow(Place? to, string? uri)
    {
        if (to != null) Go(to);
        else if (uri != null) OpenWindows(uri);
    }

    /// <summary>A page of Windows Settings: Mantle's own when it has one (nothing opens Windows Settings where a page of
    /// Mantle's covers it), else Windows'.</summary>
    public async void OpenWindows(string uri)
    {
        if (_map.ClaimOf(uri) is { } own) { Go(own); return; }
        Reading r;
        try { r = await _road.CommandAsync("settings.openWindows", new JsonObject { ["uri"] = uri }).ConfigureAwait(false); }
        catch (Exception e) { r = Reading.Fail(PlainWords.Broken); _log?.Invoke($"settings: a Windows page did not open: {Mantle.Core.Platform.PlatformWords.Kind(e)}"); }
        _clock.Post(() => { if (!_dead) Say(r.Ok ? null : Words.WindowsDidNotOpen(r.Reason)); });
    }

    // ---- the page ----

    public void Change(string row, Val v) => _page?.Change(row, v);
    public void Press(string row, string? action = null, string? item = null) => _page?.Press(row, action, item);
    public void Hold(string row, bool on) => _page?.Hold(row, on);
    public void Arrange(string row, string key, double x, double y) => _page?.Arrange(row, key, x, y);

    /// <summary>"Try again": what failed on this page is read again; a section that is down is loaded again.</summary>
    public void Retry()
    {
        if (View.Down == null) { _page?.Retry(); return; }
        var at = _nav.At;
        foreach (var (_, p) in _pages) { p.Changed -= Draw; p.Dispose(); }
        _pages.Clear(); _page = null; _drawn = null; _search = null; _broken = null;
        _map = _make();
        _nav.Changed -= Turned;
        _nav = NewNav();
        _nav.Go(new Place(at.Section, at.Page, at.Row));
    }

    /// The window's own line goes.
    public void Hush() { if (_said != null) Say(null); }

    void Say(string? words) { _said = words; Draw(); }

    // ---- inside ----

    void Turned()
    {
        var at = _nav.At;
        bool moved = _drawn == null || _drawn.Section != at.Section || _drawn.Page != at.Page;
        if (moved || _nav.Searching != _wasSearching || at.Row != null && !_nav.Searching) _turn++;
        _mark = null;
        _drawn = at; _wasSearching = _nav.Searching;
        if (moved) Enter(at);
        if (_nav.Searching) _search ??= new SettingsSearch(_map, _mantle, _windows);
        WaitForRow();
        Draw();
    }

    void Enter(Spot at)
    {
        _broken = null;
        _page?.Hide(); _page = null;
        if (_map.PageAt(at) is not { } def) return;
        var key = at.Section + "/" + def.Id;
        var i = _pages.FindIndex(p => p.Key == key);
        PageSession page;
        if (i >= 0) { page = _pages[i].Page; _pages.RemoveAt(i); }
        else
            try { page = new PageSession(def, at.Section, _road, _clock, Go, _log); page.Changed += Draw; }
            catch (Exception e)   // one page that breaks never takes the window down
            { _broken = PlainWords.Broken; _log?.Invoke($"settings page {key} broke: {e.GetType().Name}"); return; }
        _pages.Add((key, page));
        if (_pages.Count > Kept) { _pages[0].Page.Dispose(); _pages.RemoveAt(0); }
        _page = page;
        if (_shown) { _quiet = true; try { page.Show(); } finally { _quiet = false; } }
    }

    /// <summary>A link may name a row that is only there once its page has been read: 25 looks, 100 ms apart, then it says so.</summary>
    void WaitForRow(int tries = 0)
    {
        _wait?.Dispose(); _wait = null;
        if (_nav.At.Row is not { } row || _nav.Searching || _page == null || _mark == row) return;
        if (_page.View.Row(row) != null) { _mark = row; if (tries > 0) { _turn++; Draw(); } return; }
        if (!_shown) return;
        if (tries >= RowTries) { Say(NoRow); return; }
        _wait = _clock.Later(TimeSpan.FromMilliseconds(RowMs), () => WaitForRow(tries + 1));
    }

    async void AskMantle()
    {
        if (!_shown) return;
        if (_asking) { _askAgain = true; return; }
        _asking = true;
        Reading r;
        try { r = await _road.CommandAsync("settings.mantle", null).ConfigureAwait(false); }
        catch (Exception e) { r = Reading.Fail(PlainWords.Broken); _log?.Invoke($"settings: its features did not come: {e.GetType().Name}"); }
        _clock.Post(() =>
        {
            _asking = false;
            if (_dead) return;
            _mantle = r;
            _search = _nav.Searching ? new SettingsSearch(_map, _mantle, _windows) : null;
            Draw();
            if (_askAgain) { _askAgain = false; AskMantle(); }
        });
    }

    IReadOnlyList<SideItem> Side()
    {
        int sick = (int)(_mantle.Num("notHealthy") ?? 0);
        var side = _map.Sections.Select(s => new SideItem(s.Id, s.Title, s.Def.Icon ?? "", s.Def.Group, _map.Dot(s, sick))).ToArray();
        return side.SequenceEqual(View.Side) ? View.Side : side;
    }

    void Draw()
    {
        if (_dead || _quiet) return;
        var at = _nav.At;
        var s = _map.Section(at.Section);
        var def = _map.PageAt(at);
        var why = at.Down ?? _broken ?? (_map.Sections.Count == 0 ? SettingsMap.Nothing : null);
        var turned = _turn != View.Turn;
        var v = new WindowView
        {
            At = at, Side = Side(), Crumb = turned || View.Crumb.Count == 0 ? _map.Crumb(at) : View.Crumb,
            Title = def?.Title ?? s?.Title ?? "Home",
            Help = def?.Help ?? s?.Def.Help ?? "",
            CanBack = _nav.CanBack, CanForward = _nav.CanForward,
            Links = !turned ? View.Links : s is { Down: null, Single: false } && at.Page == null
                ? s.Pages.Select(p => new PageLink(s.Id, p.Def.Id, p.Def.Title, p.Def.Help, p.Def.Icon ?? s.Def.Icon ?? "", p.Down == null ? null : PlainWords.Of(p.Down))).ToArray()
                : Array.Empty<PageLink>(),
            Page = why == null ? _page?.View : null,
            Down = why == null ? null : DownLead + ". " + PlainWords.Of(why),
            More = turned ? _map.More(at) : View.More,
            Query = _nav.Query,
            Found = !_nav.Searching || _search == null ? null : _nav.Query == View.Query && ReferenceEquals(_search, _searched) ? View.Found : _search.For(_nav.Query),
            NotSearched = _nav.Searching && _mantle is { Ok: false, IsWaiting: false } ? "Mantle's features and shortcuts are not searched: " + PlainWords.Of(_mantle.Reason) : null,
            Scroll = _nav.Searching ? 0 : _nav.Scroll,
            Turn = _turn, Mark = _mark, Said = _said,
        };
        _searched = _search;
        if (v == View) return;
        View = v;
        Changed?.Invoke();
    }
    SettingsSearch? _searched;
}
