using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>Where the window is: the place, back and forward, and the search typed over it (settings.js go, histPush,
/// histGo). The window draws <see cref="At"/>, or the results while <see cref="Searching"/>; it sets
/// <see cref="Scroll"/> as the page scrolls and puts it back when <see cref="Changed"/> says so.</summary>
public sealed class SettingsNav
{
    const int Most = 50;
    sealed class Stop(Spot at) { public Spot At = at; public double Scroll; }
    readonly List<Stop> _been = new() { new(Spot.Home) };
    int _here;

    public SettingsNav(SettingsMap map) { Map = map; }
    public SettingsMap Map { get; }
    public Spot At => _been[_here].At;
    /// How far this place is scrolled.
    public double Scroll { get => _been[_here].Scroll; set => _been[_here].Scroll = value; }
    /// What is typed in the search box.
    public string Query { get; private set; } = "";
    public bool Searching => SettingsSearch.Norm(Query).Length > 0;
    public bool CanBack => Searching || _here > 0;
    public bool CanForward => _here < _been.Count - 1;
    public event Action? Changed;

    /// A press in the sidebar, a card, a search result or a link on a page: it closes the search.
    public void Go(Place to) { Query = ""; Put(Map.Resolve(to)); Changed?.Invoke(); }

    /// <summary>What <c>settings.open</c> asked for (<see cref="SettingsModel.Nav"/>'s answer): a place, a search, or
    /// both (the search typed over that place). Nothing named = it stays where it is.</summary>
    public void Open(JsonObject nav)
    {
        string? S(string k) => nav[k] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        if (S("section") != null || S("row") != null) Put(Map.Resolve(S("section"), S("page"), S("row")));
        else if (string.IsNullOrEmpty(S("query"))) return;
        Query = S("query") ?? "";
        Changed?.Invoke();
    }

    public void Search(string text) { if (text == Query) return; Query = text; Changed?.Invoke(); }

    /// Back from the results closes the search and keeps the page it was typed over.
    public bool Back()
    {
        if (Searching) { Query = ""; Changed?.Invoke(); return true; }
        return Move(-1);
    }
    public bool Forward() => Move(1);

    bool Move(int step)
    {
        if (_here + step < 0 || _here + step >= _been.Count) return false;
        _here += step; Query = "";
        _been[_here].At = _been[_here].At with { Row = null };   // the row was marked the first time; now the scroll is put back
        Changed?.Invoke();
        return true;
    }

    // one entry per page: another row of the same page is not a step
    void Put(Spot at)
    {
        if (At.Section == at.Section && At.Page == at.Page) { _been[_here].At = at; return; }
        _been.RemoveRange(_here + 1, _been.Count - _here - 1);
        _been.Add(new(at));
        if (_been.Count > Most) _been.RemoveAt(0);
        _here = _been.Count - 1;
    }
}
