using System;
using System.Collections.Generic;

namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>One line of a menu, or one button of the command bar's overflow. Plain data: pressing it hands
/// <see cref="Do"/> back to whoever made the menu.</summary>
public sealed record MenuItem(string Label, string Do)
{
    /// Shown at the right of the line: "Delete", "Ctrl+C".
    public string? Keys { get; init; }
    /// Greyed, and why (the tooltip). Null = it can be pressed.
    public string? Off { get; init; }
    public string? Tip { get; init; }
    public bool Danger { get; init; }
    /// Null = no mark at all.
    public bool? Checked { get; init; }
    /// The mark is a dot and not a tick.
    public bool Radio { get; init; }
    public IReadOnlyList<MenuItem> Items { get; init; } = Array.Empty<MenuItem>();
    public bool Line { get; private init; }

    /// The line between two parts of a menu.
    public static MenuItem Separator { get; } = new("", "") { Line = true };

    public bool CanPress => !Line && Off is null;
}

/// <summary>An open menu: which line is lit, and which part is open. The keys are Windows' own.</summary>
public sealed class MenuModel
{
    private readonly List<(IReadOnlyList<MenuItem> Items, int At)> _under = new();

    public MenuModel(IReadOnlyList<MenuItem> items) { Items = items; At = Next(-1, 1); }

    /// The part that has the keys: the menu, or the submenu that is open.
    public IReadOnlyList<MenuItem> Items { get; private set; }
    /// The lit line, -1 for none.
    public int At { get; private set; }
    public int Depth => _under.Count;
    public MenuItem? Lit => At >= 0 && At < Items.Count ? Items[At] : null;

    private int Next(int from, int step)
    {
        for (var i = 1; i <= Items.Count; i++)
        {
            var at = ((from + step * i) % Items.Count + Items.Count) % Items.Count;
            if (Items[at].CanPress) return at;
        }
        return -1;
    }

    public void Up() => At = Next(At < 0 ? 0 : At, -1);
    public void Down() => At = Next(At, 1);
    public void Home() => At = Next(-1, 1);
    public void End() => At = Next(Items.Count, -1);
    public void Point(int at) { if (at >= 0 && at < Items.Count && Items[at].CanPress) At = at; }

    /// Goes into the lit line's submenu. False when it has none.
    public bool In()
    {
        if (Lit is not { CanPress: true, Items.Count: > 0 } lit) return false;
        _under.Add((Items, At));
        Items = lit.Items;
        At = Next(-1, 1);
        return true;
    }

    /// Back out of a submenu. False when there was none: the menu itself closes.
    public bool Out()
    {
        if (_under.Count == 0) return false;
        (Items, At) = _under[^1];
        _under.RemoveAt(_under.Count - 1);
        return true;
    }

    /// The next line that starts with this letter, round and round.
    public bool Letter(char c)
    {
        for (var i = 1; i <= Items.Count; i++)
        {
            var at = (Math.Max(At, -1) + i) % Items.Count;
            var it = Items[at];
            if (!it.CanPress || it.Label.Length == 0 || char.ToLowerInvariant(it.Label[0]) != char.ToLowerInvariant(c)) continue;
            At = at;
            return true;
        }
        return false;
    }

    /// What Enter does: the lit line's action, or null when it opened a submenu or nothing is lit.
    public string? Press() => In() || Lit is not { CanPress: true } lit ? null : lit.Do;
}
