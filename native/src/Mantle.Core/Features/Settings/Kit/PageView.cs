using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>A page as it is drawn now: plain, finished words and values. The one renderer matches rows by
/// <see cref="RowView.Id"/> from one view to the next, and a row that did not change is the same object, so it can skip it.</summary>
public sealed record PageView(string Section, string Page, string Title, string Help, IReadOnlyList<CardView> Cards)
{
    /// Something drawn here could not be read: a "Try again" is drawn (<see cref="PageSession.Retry"/>). The rows say what and why.
    public bool Failed { get; init; }
    /// That second try is on its way.
    public bool Retrying { get; init; }
    /// Every row, those opened under a list item too.
    public IEnumerable<RowView> Rows => Cards.SelectMany(c => c.Rows).SelectMany(Under);
    static IEnumerable<RowView> Under(RowView r) => r.Items.SelectMany(i => i.Rows.SelectMany(Under)).Prepend(r);
    public RowView? Row(string id) => Rows.FirstOrDefault(r => r.Id == id);
}

public sealed record CardView(string? Title, IReadOnlyList<RowView> Rows);

/// <summary>One row now. What never changes (a slider's ends, a placeholder) is on <see cref="Def"/>, whose type says how to draw it.</summary>
public sealed record RowView(RowDef Def)
{
    public string Id => Def.Id;
    public string Label { get; init; } = "";
    public string? Help { get; init; }
    public Val Value { get; init; }
    public Tone Tone { get; init; }
    /// The first answer is not here yet.
    public bool Waiting { get; init; }
    /// Not to be used, reason under it. A busy row is not disabled: a press on it is dropped, so focus stays.
    public bool Disabled { get; init; }
    public bool Busy { get; init; }
    /// The problem lines (warning mark), and the quiet ones; more than one is split by a line break.
    public string? Reason { get; init; }
    public string? Info { get; init; }
    /// The administrator shield is drawn: never on a row that can not be pressed.
    public bool Shield { get; init; }
    /// A button's words now (a pressed Confirm's too).
    public string? Text { get; init; }
    /// The first press of a <see cref="Confirm"/> happened.
    public bool Asking { get; init; }
    public IReadOnlyList<Option> Options { get; init; } = Array.Empty<Option>();
    /// The choice is drawn side by side, not as a dropdown.
    public bool Segmented { get; init; }
    public IReadOnlyList<ItemView> Items { get; init; } = Array.Empty<ItemView>();
    /// A list without items says this.
    public string? Empty { get; init; }
    public RowData? Data { get; init; }
    /// A change waits to be kept: draw the two buttons.
    public bool KeepOrBack { get; init; }
    /// It went up = put <see cref="Value"/> into the control even while it is focused: the change did not take, or the field was emptied.
    public int Rev { get; init; }

    internal static bool Same(RowView a, RowView b)
        => SameDef(a.Def, b.Def) && a.Options.SequenceEqual(b.Options) && a.Items.Count == b.Items.Count && a.Items.Zip(b.Items).All(p => ItemView.Same(p.First, p.Second))
           && SameData(a.Data, b.Data) && a with { Def = b.Def, Options = b.Options, Items = b.Items, Data = b.Data } == b;
    /// A row made again from an answer has new functions but looks the same.
    static bool SameDef(RowDef a, RowDef b)
        => ReferenceEquals(a, b) || (a.GetType() == b.GetType() && Bare(a) == Bare(b));
    /// Without its functions; <see cref="RowView.Options"/> are compared on their own.
    static RowDef Bare(RowDef d)
    {
        d = d with { Show = null, Write = null, Uris = Array.Empty<string>() };
        return d switch
        {
            ChoiceRow c => c with { Options = Array.Empty<Option>() },
            SliderRow s => s with { Format = null },
            ListRow l => l with { Act = null },
            KeepRow k => k with { Keep = null, Back = null },
            _ => d,
        };
    }
    static bool SameData(RowData? a, RowData? b) => (a, b) switch
    {
        (DisplayMapData x, DisplayMapData y) => x.Screens.SequenceEqual(y.Screens),
        (FontListData x, FontListData y) => x.Fonts.SequenceEqual(y.Fonts),
        (TilesData x, TilesData y) => x.Tiles.Count == y.Tiles.Count && x.Tiles.Zip(y.Tiles).All(p => p.First.Colours.SequenceEqual(p.Second.Colours) && p.First with { Colours = p.Second.Colours } == p.Second),
        (ColumnsData x, ColumnsData y) => x.Columns.SequenceEqual(y.Columns),
        (HomeTilesData x, HomeTilesData y) => x.Tiles.SequenceEqual(y.Tiles),
        _ => Equals(a, b),
    };
}

/// <param name="Id"><c>&lt;list row&gt;.&lt;key&gt;</c>.</param>
public sealed record ItemView(string Id, ListItem Item)
{
    public bool Busy { get; init; }
    public string? Reason { get; init; }
    public string? Info { get; init; }
    public IReadOnlyList<ListAction> Actions { get; init; } = Array.Empty<ListAction>();
    /// The rows under it while it is open; empty = closed.
    public IReadOnlyList<RowView> Rows { get; init; } = Array.Empty<RowView>();

    internal static bool SameItem(ListItem a, ListItem b) => a with { Actions = b.Actions, Rows = b.Rows } == b;
    internal static bool Same(ItemView a, ItemView b)
        => SameItem(a.Item, b.Item) && a.Actions.SequenceEqual(b.Actions) && a.Rows.Count == b.Rows.Count && a.Rows.Zip(b.Rows).All(p => RowView.Same(p.First, p.Second))
           && a with { Item = b.Item, Actions = b.Actions, Rows = b.Rows } == b;
}
