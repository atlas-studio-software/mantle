using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>One row of a page, as plain data. The id is a contract: <c>&lt;section&gt;.&lt;page&gt;.&lt;name&gt;</c>, the same
/// letters as Electron's (its older ids included), because links, the launcher and tests name rows by it.</summary>
public abstract record RowDef(string Id, string Label)
{
    /// The grey line under the name.
    public string? Help { get; init; }
    public string? Icon { get; init; }
    /// The read this row lives on. Until it answers the row waits; if it fails the row is greyed with why.
    public string? From { get; init; }
    /// The lead-in of that failure: "&lt;lead&gt; could not be read: why".
    public string ReadLead { get; init; } = "This setting";
    /// How the row looks for what was read. Null from it = leave the row alone.
    public Func<Readings, Look?>? Show { get; init; }
    /// What a change does. Null = nothing to change here.
    public Write? Write { get; init; }
    /// Search words. Null = search does not list the row.
    public string? Keywords { get; init; }
    /// The name search shows, when it is not <see cref="Label"/>.
    public string? SearchLabel { get; init; }
    /// The <c>ms-settings:</c> pages this row stands for.
    public IReadOnlyList<string> Uris { get; init; } = Array.Empty<string>();
    /// The value before the first answer.
    public Val Start { get; init; }
}

public sealed record ToggleRow(string Id, string Label) : RowDef(Id, Label);

public enum ChoiceStyle { Auto, Segmented, Dropdown }

/// Auto: side by side when there are at most 4 options of at most 14 letters, else a dropdown.
public sealed record ChoiceRow(string Id, string Label) : RowDef(Id, Label)
{
    public IReadOnlyList<Option> Options { get; init; } = Array.Empty<Option>();
    public ChoiceStyle Style { get; init; }
}

public sealed record SliderRow(string Id, string Label) : RowDef(Id, Label)
{
    public double Min { get; init; }
    public double Max { get; init; } = 100;
    public double Step { get; init; } = 1;
    public string Unit { get; init; } = "";
    public Func<double, string>? Format { get; init; }
    /// Send while it is dragged (volume, brightness), one call at a time, the newest value next. Else on letting go.
    public bool Live { get; init; }
}

public sealed record TextRow(string Id, string Label) : RowDef(Id, Label)
{
    public string? Placeholder { get; init; }
    /// A password or key: drawn as dots, never logged, and emptied after its own change, or, when it is a kept
    /// field of a form, once the Apply that names it in <see cref="Write.Clears"/> took (a refusal leaves it to be corrected).
    public bool Secret { get; init; }
}

public sealed record NumberRow(string Id, string Label) : RowDef(Id, Label)
{
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double Step { get; init; } = 1;
    public string? Unit { get; init; }
}

/// Words only (its value), with a tone.
public sealed record StatusRow(string Id, string Label) : RowDef(Id, Label);

/// <summary>Asks before something that cannot be taken back, as Electron's Network reset does: the first press changes the
/// button to <paramref name="Text"/> ("Yes, reset") with <paramref name="Warning"/> under it ("Every saved Wi-Fi password is
/// removed. Press again to confirm."); the second press does it. Hiding or leaving the page takes the question back.</summary>
public sealed record Confirm(string Text, string Warning);

/// <summary>A button. It does its <see cref="RowDef.Write"/>, or goes somewhere: <see cref="Go"/> (a row in Mantle
/// Settings) or <see cref="Windows"/> (an <c>ms-settings:</c> page).</summary>
public sealed record ButtonRow(string Id, string Label) : RowDef(Id, Label)
{
    public string Text { get; init; } = "Go";
    public Place? Go { get; init; }
    public string? Windows { get; init; }
    /// Set = the first press only asks; the second does it.
    public Confirm? Confirm { get; init; }
    public Tone Tone { get; init; }
}

/// "Choose..." opens the folder dialog; the picked folder is the change. Value = the folder, or none.
public sealed record FolderRow(string Id, string Label) : RowDef(Id, Label)
{
    public string Empty { get; init; } = "No folder chosen";
}

/// A plain line that explains something (kit.reason).
public sealed record NoteRow(string Id, string Label) : RowDef(Id, Label)
{
    public Tone Tone { get; init; } = Tone.Info;
}

public sealed record ListAction(string Id, string Text)
{
    public Tone Tone { get; init; }
    public bool Disabled { get; init; }
    public string? Reason { get; init; }
    public Confirm? Confirm { get; init; }
    /// What the administrator prompt is for; set = the shield is drawn.
    public string? Admin { get; init; }
    /// It opens and closes the item's own rows (<see cref="ListItem.Rows"/>) and does nothing else; while they are open it reads "Close".
    public bool Opens { get; init; }
}

public sealed record ListItem(string Key, string Label)
{
    public string? Help { get; init; }
    public string? Icon { get; init; }
    public string? Value { get; init; }
    public string? Reason { get; init; }
    public bool Mono { get; init; }
    /// A <c>data:</c> address of a small picture, drawn where the icon would be; the icon comes back when it can not be drawn.
    public string? Picture { get; init; }
    /// 0..1: a thin bar under the name, how much of the whole this item is. Null = no bar.
    public double? Share { get; init; }
    /// That bar for a screen reader: "12% of today".
    public string? ShareName { get; init; }
    public IReadOnlyList<ListAction> Actions { get; init; } = Array.Empty<ListAction>();
    /// <summary>The rows drawn under the item while it is open (a password box and Connect, a printer's queue). One item of
    /// a list is open at a time; an action with <see cref="ListAction.Opens"/> does it, the page only gives the rows. A
    /// read that is only for the open item asks <see cref="Readings.OpenIn"/> which one that is.</summary>
    public Func<Readings, IEnumerable<RowDef>>? Rows { get; init; }
}

/// Items with their own buttons. <see cref="Act"/> answers a press (item, action id).
public sealed record ListRow(string Id, string Label) : RowDef(Id, Label)
{
    public string Empty { get; init; } = "Nothing here";
    public Func<ListItem, string, Write>? Act { get; init; }
}

// ---- named kinds: rows whose picture needs its own drawing; the page gives only the data ----

public abstract record RowData;

public sealed record MapScreen(string Key, string Label, double X, double Y, double Width, double Height, bool Primary);
public sealed record DisplayMapData(IReadOnlyList<MapScreen> Screens) : RowData;
/// The screens to scale. Value = the chosen screen's key. A drag is <see cref="Arrange"/>'s change (key, x, y).
public sealed record DisplayMapRow(string Id, string Label) : RowDef(Id, Label)
{
    public Func<string, double, double, Write>? Arrange { get; init; }
}

/// Sample words at the value's percent (Accessibility > Text size), above the slider it follows.
public sealed record TextPreviewRow(string Id, string Label) : RowDef(Id, Label)
{
    public string Sample { get; init; } = "Sample text";
    /// The slider whose value (held ones too) the sample follows.
    public string? Follows { get; init; }
}

/// <param name="Label">Under the column; empty = nothing there.</param>
/// <param name="Name">The whole name, for a screen reader: "Mon 16 Nov, 2 h 10 min".</param>
/// <param name="Share">0..1 of the tallest column.</param>
/// <param name="Value">The worded value, under the label. Null = none drawn.</param>
public sealed record Column(string Key, string Label, string Name, double Share, string? Value = null);
public sealed record ColumnsData(IReadOnlyList<Column> Columns) : RowData;
/// <summary>A small row of columns side by side, left to right (the hours of a day, the days of a week). With a
/// <see cref="RowDef.Write"/> one is picked (value = its key); without one they are only shown, and the row's
/// <see cref="RowDef.Help"/> says in words what they show.</summary>
public sealed record ColumnsRow(string Id, string Label) : RowDef(Id, Label);

/// A picture beside its words (the account picture). Value = the words ("Set", "Default").
public sealed record PictureRow(string Id, string Label) : RowDef(Id, Label)
{
    /// A wide picture under its words (a wallpaper), 16 to 9 with small round corners; else a round one at the right (a face).
    public bool Wide { get; init; }
}
/// A picture file, or a <c>data:</c> address of one. Null = the drawn stand-in.
public sealed record PictureData(string? Source) : RowData;
/// A round spot of the colour Mantle accents with now, before a segmented choice.
public sealed record AccentData : RowData;

/// <summary>"Keep these display settings?": a change that goes back by itself unless it is kept. Nothing waiting (no
/// <see cref="PendingData"/>) = no buttons, and no row either unless it has a value ("Put back"). The row only counts down and sends the answer. Whoever made the change
/// (the sidecar, for displays) holds the timer that takes it back, so it goes back when this page is hidden, its
/// window is closed or Mantle dies. Never write a page that must be alive to take something back.</summary>
public sealed record KeepRow(string Id, string Label) : RowDef(Id, Label)
{
    public string KeepText { get; init; } = "Keep";
    public string BackText { get; init; } = "Go back";
    /// Given the change's token.
    public Func<string, Write>? Keep { get; init; }
    public Func<string, Write>? Back { get; init; }
}
/// The change that waits and how long it had when it was read. The same token again never starts the count over.
public sealed record PendingData(string Token, double LeftMs) : RowData;

public sealed record Tile(string Key, string Label)
{
    /// The chip it is under (<see cref="WallpaperGridRow"/>).
    public string? Category { get; init; }
    /// Who took it; drawn under the grid for the chosen one, a link when the row has <see cref="WallpaperGridRow.Credit"/>.
    public string? Credit { get; init; }
    /// Why it cannot be picked: drawn faded with a warning mark, and these words when it is focused or pressed.
    public string? Reason { get; init; }
    /// A picture file to draw small, if there is one.
    public string? Picture { get; init; }
    /// Colours as #rrggbb (a theme card's window, accent and text).
    public IReadOnlyList<string> Colours { get; init; } = Array.Empty<string>();
}
public sealed record TilesData(IReadOnlyList<Tile> Tiles) : RowData
{
    /// The chips above the grid: "All", then each category in the order it first comes. None when no tile has one.
    public IReadOnlyList<string> Categories
        => Tiles.Any(t => t.Category != null) ? Tiles.Select(t => t.Category).OfType<string>().Distinct().Prepend("All").ToArray() : Array.Empty<string>();
}
/// Value = the chosen tile's key. Which chip is pressed is the drawing's own business.
public sealed record WallpaperGridRow(string Id, string Label) : RowDef(Id, Label)
{
    /// The Shuffle button. Null = none.
    public Write? Shuffle { get; init; }
    /// Opens the page of the photo's maker (value = the tile's key).
    public Write? Credit { get; init; }
}
/// Value = the chosen tile's key.
public sealed record ThemeCardsRow(string Id, string Label) : RowDef(Id, Label);

public sealed record FontFamily(string Name, int Faces);
public sealed record FontListData(IReadOnlyList<FontFamily> Fonts) : RowData;
/// Each family drawn in itself, with a filter box.
public sealed record FontListRow(string Id, string Label) : RowDef(Id, Label)
{
    public string Sample { get; init; } = "The quick brown fox";
}

/// One reading at a glance, and the place it opens. <see cref="Text"/> is the line under the value (a warning when
/// <see cref="Warn"/>); <see cref="Tip"/> its full words when it is only a count.
public sealed record HomeTile(string Icon, string Title, string Value, string? Text, bool Warn, Place Go, string? Tip = null);
public sealed record HomeTilesData(IReadOnlyList<HomeTile> Tiles) : RowData;
/// Home's cards.
public sealed record HomeTilesRow(string Id, string Label) : RowDef(Id, Label);
