using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Wallpapers.Window;

public sealed partial class WallpapersWindow
{
    const string Licence = "free under the Unsplash License";

    WallpapersShow Build()
    {
        if (_list is not { } l)
            return _failed != "" ? new() {
                Notice = _notice, Dropping = _drag > 0,
                Empty = new("The library could not be read", WallpaperWords.Sentence(_failed) + " Close this window and open it again; if that does not help, restart Mantle."),
            } : new() { Subtitle = "Loading the library…", Waiting = WaitingCards, Notice = _notice, Dropping = _drag > 0 };

        bool builtIn = View == WallpaperView.BuiltIn, photos = builtIn && l.BuiltInOk;
        var shown = Shown();
        var warn = new List<string>();
        if (_failed != "") warn.Add("What is shown here may be out of date: " + WallpaperWords.Sentence(_failed, cap: false));
        if (l.LoadError != "") warn.Add(WallpaperWords.Sentence(l.LoadError));
        if (l.SaveError != "" && l.SaveError != l.LoadError) warn.Add(WallpaperWords.Sentence(l.SaveError) + " What you see now is forgotten when Mantle restarts.");
        // A built-in photo that is gone has no card, so nothing else would say why the desktop is empty.
        if (l.Current is { Health.Ok: false } gone && l.Own.Concat(l.BuiltIn).All(c => c.Id != gone.Id)) warn.Add($"\"{gone.Title}\" can't be shown on your desktop: {WallpaperWords.Sentence(gone.Health.Reason, cap: false)}");
        return new() {
            Subtitle = Subtitle(l), Warnings = warn,
            Tabs = new WallpaperTab[] {
                new(WallpaperView.Library, $"Your library {l.Own.Count}", "", !builtIn),
                new(WallpaperView.BuiltIn, l.BuiltInOk ? $"Built-in {l.BuiltIn.Count}" : "Built-in !", l.BuiltInOk ? "Helm's photos, " + Licence : "Can't read them: " + WallpaperWords.Sentence(l.BuiltInReason, cap: false), builtIn),
            },
            Chips = !photos ? Array.Empty<WallpaperChip>() : l.Categories.Prepend(WallpaperPresets.All).Distinct().Select(c => new WallpaperChip(c, c == _chip)).ToArray(),
            Shuffle = !photos ? null : new("Shuffle", _chip == WallpaperPresets.All ? "Use a random built-in photo" : $"Use a random {_chip} photo", !_shuffling),
            ViewNote = photos ? WallpaperWords.Sentence(l.BuiltInNote) : "",
            Credit = !photos ? null : l.Current is { Preset: true } on ? Credit(on, named: true)
                : new($"Photos from Unsplash, {Licence}. Pick one to use it; its photographer is credited here.", null, ""),
            GridName = !builtIn ? "Your wallpapers" : _chip == WallpaperPresets.All ? "Built-in wallpapers" : "Built-in wallpapers, " + _chip,
            Tiles = shown.Select((c, i) => Tile(c, c.Id == Focused, Focused == null ? i == 0 : c.Id == Focused, l)).ToArray(),
            Empty = shown.Count > 0 ? null : Nothing(l, builtIn),
            Details = Details(l, Card(Focused)),
            Pauses = Pauses(l), Lively = LivelySide(l),
            Notice = _notice, Dropping = _drag > 0,
        };
    }

    string Subtitle(WallpaperListing l)
    {
        var bits = new List<string> { $"{l.Own.Count} in your library" };
        if (_adding > 0) bits.Add($"adding {_adding}");
        if (l.Importing is { } i) bits.Add(i.Total > 0 ? $"copying from Lively {i.Done}/{i.Total}" : "copying from Lively");
        if (l.Current is { } on) bits.Add((!Plays(on, l) ? "can't play: " : l.State.Paused ? "paused: " : "on your desktop: ") + on.Title + (on.Preset ? " (built in)" : ""));
        if (l.Test) bits.Add("test run");
        return string.Join(" · ", bits);
    }

    static bool Plays(WallpaperCard on, WallpaperListing l) => on.Health.Ok && on.Runtime?.State != "error" && (l.State.Ok || l.State.Id != on.Id);

    static WallpaperEmpty Nothing(WallpaperListing l, bool builtIn)
    {
        if (builtIn) return l.BuiltInOk ? new("No built-in wallpapers", "This copy of Mantle came without them. Your own library is not affected.")
            : new("The built-in wallpapers could not be read", WallpaperWords.Sentence(l.BuiltInReason) + " Your own library is not affected.");
        if (l.Importing is { } i) return new("Copying your Lively wallpapers…", (i.Total > 0 ? $"{i.Done} of {i.Total} so far. " : "") + "They appear here as they arrive.");
        return new("No wallpapers yet", "Add a video, GIF or picture, or drop files on this window.", AddText, l.BuiltIn.Count > 0 ? "Or pick one of the built-in photos" : null);
    }

    static WallpaperCredit Credit(WallpaperCard c, bool named)
    {
        string t = named ? c.Title + " · " : "";
        if (c.Credit == "") return new(t + "Photographer not listed", null, "");
        return new(t + By(c), c.CreditUrl == "" ? null : c.Id, c.CreditUrl == "" ? "" : "Open the photo's page: " + c.CreditUrl);
    }
    static string By(WallpaperCard c) => $"Photo by {c.Credit} on Unsplash";

    // ---- one card ----

    static bool Moves(WallpaperCard c) => c.Type is WallpaperKinds.Video or WallpaperKinds.Gif;

    (string Text, bool Bad) Line(WallpaperCard c, WallpaperListing l)
    {
        if (!c.Health.Ok) return (WallpaperWords.Cap(c.Health.Reason == "" ? "its file is missing" : c.Health.Reason), true);
        if (c.Runtime?.State == "error") return ("Did not play: " + c.Runtime.Reason, true);
        if (Making(c) && !c.Selected) return ("Making a thumbnail…", false);
        if (!c.Selected) return (c.Preset ? c.Category != "" ? c.Category : "Built in" : c.Origin, false);
        if (l.State.Paused && (Moves(c) || l.UserPaused)) return ("On your desktop, paused", false);
        if (c.Runtime?.State is not ("playing" or "ready")) return ("On your desktop, loading", false);
        return (Moves(c) ? "On your desktop, playing" : "On your desktop", false);      // a still photo does not "play"
    }

    /// It is being drawn or will be; one that was tried and gave nothing is not promised again.
    bool Making(WallpaperCard c) => c.NeedsThumb && (_thumb?.Id == c.Id || !_thumbTried.Contains(c.Id));
    string Holder(WallpaperCard c) => c.NeedsThumb && _thumb?.Id == c.Id ? "Making a thumbnail…" : c.Type == WallpaperKinds.Video ? "No thumbnail" : "No thumbnail picture";

    WallpaperTile Tile(WallpaperCard c, bool focused, bool stop, WallpaperListing l)
    {
        var (line, bad) = Line(c, l);
        var tip = new List<string> { c.Title };
        if (c.Preset && c.Credit != "") tip.Add(By(c));
        if (c.Selected) tip.Add("On your desktop"); else if (c.Health.Ok) tip.Add("Double-click or press Enter to set as wallpaper");
        if (c.ThumbNote != "") tip.Add(c.ThumbNote);
        return new(c.Id, c.Title, c.Thumb, Holder(c), c.Preset ? "Photo" : c.TypeLabel, line, bad, c.Selected, focused, stop,
            c.Title + (c.Preset ? ", built-in photo" : "") + (c.Selected ? ", on your desktop" : "") + (bad ? ", " + line : ""), string.Join("\n", tip));
    }

    // ---- the side ----

    WallpaperDetails Details(WallpaperListing l, WallpaperCard? c)
    {
        if (c == null) return new() { Hint = Shown().Count == 0 ? "" : "Pick a wallpaper to see it here. Double-click one to put it on the desktop." };
        var (line, bad) = Line(c, l);
        // The type and origin are in the line above it already.
        if (!bad && !c.Selected && !Making(c)) line = "";
        var notes = new List<string>();
        if (c.ThumbNote != "") notes.Add(c.ThumbNote);
        if (c.SysInfo) notes.Add("Its GPU and network charts read 0: Mantle feeds it CPU and memory only (the same numbers as the System pane).");
        return new() {
            Id = c.Id, Title = c.Title, Thumb = c.Thumb, Placeholder = Holder(c),
            Meta = c.Preset ? "Built-in photo" + (c.Category != "" ? " · " + c.Category : "") : c.TypeLabel + " · " + c.Origin + (c.Author != "" ? " · by " + c.Author : ""),
            Credit = c.Preset ? Credit(c, named: false) : null, Desc = c.Desc, Line = line, Bad = bad,
            Trouble = c.Runtime is { State: "ready", Reason: not "" } r ? WallpaperWords.Sentence(r.Reason) : "",
            Notes = notes, PageNotes = c.Runtime?.Notes ?? Array.Empty<string>(),
            Set = c.Selected ? new("On your desktop", "", false) : new("Set as wallpaper", "Enter", c.Health.Ok),
            Pause = c.Preset || !c.Selected ? null : l.UserPaused ? new("Play", "Play the wallpaper again", !_pausing) : new("Pause", "Stop the wallpaper moving until you press Play", !_pausing),
            Remove = c.Preset ? null : new("Remove", "Delete (you can undo it)", _removing != c.Id),
        };
    }

    WallpaperPauseSide Pauses(WallpaperListing l)
    {
        var notes = new List<string>();
        if (l.RulesFromLively) notes.Add("Carried over from Lively. Where Mantle cannot apply a rule, the line says so.");
        if (!l.State.RulesOk) notes.Add(WallpaperWords.Sentence(l.State.RulesReason));
        if (l.LivelySettings != "" && l.LivelyInstalled) notes.Add($"Lively's settings could not be read ({l.LivelySettings.TrimEnd('.')}), so these are Lively's defaults.");
        return new(_pausesOpen, l.State.Reason == "" ? "Nothing reported yet." : WallpaperWords.Sentence(l.State.Reason), notes, l.Rules);
    }

    WallpaperLivelySide LivelySide(WallpaperListing l)
    {
        bool busy = l.Importing != null || _importAsked;
        string text = l.Importing is { Total: > 0 } i ? $"Copying from Lively: {i.Done} of {i.Total}…" : busy ? "Copying from Lively…"
            : l.Report is { } r ? (WallpaperWords.When(r.At) is { Length: > 0 } at ? $"Last import {at}: " : "Last import: ") + WallpaperWords.Sentence(r.Reason, cap: false)
                + (l.LivelyInstalled ? "" : " Lively is no longer installed; every wallpaper above is Mantle's own copy.")
            : l.LivelyInstalled ? "Nothing imported yet." : "Lively is not installed, so there is nothing to import.";
        var lines = busy || l.Report == null ? Array.Empty<WallpaperLivelyLine>() : l.Report.Lines
            .Select(x => new WallpaperLivelyLine(x.Title, x.Skipped ? "removed, not copied" : x.Ok ? "ok" : "not imported: " + x.Reason, !x.Ok)).ToArray();
        return new(_livelyOpen, text, lines, l.LivelyInstalled ? new("Copy anything new", "", !busy) : null,
            l.LivelyInstalled ? new("Restore removed ones", "Also copies wallpapers you removed from Mantle", !busy) : null, "Mantle's library: " + l.Dir);
    }
}
