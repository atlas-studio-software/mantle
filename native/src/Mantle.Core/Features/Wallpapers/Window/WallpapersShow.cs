using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Wallpapers.Window;

public enum WallpaperView { Library, BuiltIn }

/// <summary>Everything the window draws, every word in it final. A new one comes with each <see cref="WallpapersWindow.Changed"/>.</summary>
public sealed record WallpapersShow
{
    public string Subtitle { get; init; } = "";
    /// How many empty cards to draw while the library is being read; 0 = it has been.
    public int Waiting { get; init; }
    /// Lines that stay under the head for as long as they are true: a damaged library file, a change that was not saved.
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public IReadOnlyList<WallpaperTab> Tabs { get; init; } = Array.Empty<WallpaperTab>();
    /// Empty = no chips and no Shuffle in this view.
    public IReadOnlyList<WallpaperChip> Chips { get; init; } = Array.Empty<WallpaperChip>();
    /// Null = no Shuffle button.
    public WallpaperButton? Shuffle { get; init; }
    /// A line under the chips about the built-in photos, "" = none.
    public string ViewNote { get; init; } = "";
    /// The photographer line under the built-in photos; null in his own library.
    public WallpaperCredit? Credit { get; init; }
    /// What a screen reader calls the grid.
    public string GridName { get; init; } = "";
    public IReadOnlyList<WallpaperTile> Tiles { get; init; } = Array.Empty<WallpaperTile>();
    /// Instead of the grid when there is nothing to show.
    public WallpaperEmpty? Empty { get; init; }
    public WallpaperDetails Details { get; init; } = new();
    public WallpaperPauseSide? Pauses { get; init; }
    public WallpaperLivelySide? Lively { get; init; }
    public WallpaperNotice? Notice { get; init; }
    /// He is dragging files over the window: draw <see cref="WallpapersWindow.DropTitle"/> over it.
    public bool Dropping { get; init; }
}

public sealed record WallpaperTab(WallpaperView View, string Text, string Tip, bool On);
public sealed record WallpaperChip(string Name, bool On);
public sealed record WallpaperButton(string Text, string Tip, bool Enabled);

/// <summary>"Dunes · Photo by A. Person on Unsplash". <paramref name="Id"/> null = nothing to open.</summary>
public sealed record WallpaperCredit(string Text, string? Id, string Tip);

/// <summary>One card.</summary>
/// <param name="Thumb">The picture's file; null = draw <paramref name="Placeholder"/></param>
/// <param name="Line">The line under the title, <paramref name="Bad"/> when something is wrong with it</param>
/// <param name="Tick">It is the one picked for the desktop</param>
/// <param name="Focused">The details are about this one</param>
/// <param name="TabStop">The one card Tab goes to; the arrows do the rest</param>
/// <param name="Name">For a screen reader</param>
public sealed record WallpaperTile(string Id, string Title, string? Thumb, string Placeholder, string Chip, string Line, bool Bad, bool Tick, bool Focused, bool TabStop,
    string Name, string Tip);

/// <summary>What an empty view says. <paramref name="Add"/> = its button adds wallpapers; <paramref name="Link"/> goes to the built-in photos (<see cref="WallpapersWindow.EmptyLink"/>).</summary>
public sealed record WallpaperEmpty(string Title, string Text, string? Add = null, string? Link = null);

/// <summary>The side about the focused card. <see cref="Id"/> null = only <see cref="Hint"/>.</summary>
public sealed record WallpaperDetails
{
    public string? Id { get; init; }
    public string Hint { get; init; } = "";
    public string Title { get; init; } = "";
    public string? Thumb { get; init; }
    public string Placeholder { get; init; } = "";
    /// "Video · Added 2026-03-01 · by A. Person"
    public string Meta { get; init; } = "";
    /// Null for his own.
    public WallpaperCredit? Credit { get; init; }
    public string Desc { get; init; } = "";
    /// "" = nothing to say.
    public string Line { get; init; } = "";
    public bool Bad { get; init; }
    /// A second thing that went wrong while it plays.
    public string Trouble { get; init; } = "";
    /// Things worth knowing, one paragraph each.
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
    /// What the wallpaper's own page said, under <see cref="WallpapersWindow.PageNotesTitle"/>.
    public IReadOnlyList<string> PageNotes { get; init; } = Array.Empty<string>();
    public WallpaperButton? Set { get; init; }
    public WallpaperButton? Pause { get; init; }
    public WallpaperButton? Remove { get; init; }
}

/// <summary>"When it pauses".</summary>
/// <param name="Now">What the desktop does now, and why</param>
/// <param name="Notes">Paragraphs above the rules</param>
public sealed record WallpaperPauseSide(bool Open, string Now, IReadOnlyList<string> Notes, IReadOnlyList<WallpaperRuleLine> Rules);

/// <summary>"From Lively".</summary>
/// <param name="CopyNew">Null = no buttons: Lively is not installed</param>
public sealed record WallpaperLivelySide(bool Open, string Text, IReadOnlyList<WallpaperLivelyLine> Lines, WallpaperButton? CopyNew, WallpaperButton? Restore, string Where);
public sealed record WallpaperLivelyLine(string Title, string Text, bool Bad);

/// <summary>The one strip of news. A new one takes the old one's place.</summary>
/// <param name="Strong">The words in bold, before <paramref name="Text"/></param>
/// <param name="Lines">A list under it</param>
public sealed record WallpaperNotice(string Strong, string Text, IReadOnlyList<string> Lines, bool Bad, WallpaperUndo? Undo = null)
{
    /// Everything at once, for a screen reader.
    public string Words => string.Join(" ", new[] { Strong, Text }.Concat(Lines).Where(w => w != ""));
}

/// <summary>The Undo button in the notice. The seconds count down in place: do not read them out each time.</summary>
public sealed record WallpaperUndo(string Id, int SecondsLeft, bool Enabled)
{
    public string Text => $"Undo ({SecondsLeft} s)";
    /// The button's name for a screen reader; it does not change while it counts.
    public string Name => "Undo";
}
