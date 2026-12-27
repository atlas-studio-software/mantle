using System;
using System.Collections.Generic;
using System.Linq;

namespace Mantle.Core.Features.Wallpapers.Window;

public sealed partial class WallpapersWindow
{
    static readonly string[] NoLines = Array.Empty<string>();
    const string Broke = "something went wrong inside Mantle. Try again; if it keeps happening, restart Mantle.";

    WallpaperNotice? _notice;
    DateTimeOffset _undoUntil;
    int _undoTurn, _adding;
    string? _setting, _removing;
    bool _shuffling, _pausing, _importAsked;
    int _drag;

    // ---- news ----

    void Say(string strong, string text, bool bad, IReadOnlyList<string>? lines = null, WallpaperUndo? undo = null)
    {
        _undoTurn++;           // an Undo that was counting stops with its notice
        _notice = new(strong, text, lines ?? NoLines, bad, undo);
        Draw();
    }

    /// "Could not set "X": …". A reason that already names the wallpaper is a sentence of its own.
    void Fail(string what, string reason) => Say(what + ":", WallpaperWords.Sentence(reason, cap: false), true);

    public void DismissNotice() { if (_notice == null) return; _undoTurn++; _notice = null; Draw(); }

    // ---- the desktop ----

    /// <summary>Enter, a double-click or the button: put it on the desktop.</summary>
    public void Set(string id)
    {
        if (Card(id) is not { } c || _setting == id) return;
        if (!c.Health.Ok) {
            Say($"Can't use \"{c.Title}\":", WallpaperWords.Sentence(c.Health.Reason == "" ? "its file is missing" : c.Health.Reason, cap: false), true);
            return;
        }
        if (c.Selected) return;
        _setting = id;
        string what = $"Could not set \"{c.Title}\"";
        Work(_lanes.Quick, () => _shelf.Set(id), a => {
            if (_setting == id) _setting = null;
            if (!a.Ok) Fail(what, WallpaperWords.After(a.Reason, c.Title)); else Refresh();
        }, () => { if (_setting == id) _setting = null; Fail(what, Broke); });
    }

    /// <summary>Another built-in photo from the chip he is on.</summary>
    public void Shuffle()
    {
        if (_shuffling || _list is not { BuiltInOk: true }) return;
        _shuffling = true;
        Draw();
        string? from = _chip == WallpaperPresets.All ? null : _chip;
        // Read in the same job: the answer names a card, and it must be ticked when it gets the focus.
        Work(_lanes.Quick, () => { var a = _shelf.Shuffle(from); return (Answer: a, Now: a.Ok ? Look() : default); }, r => {
            _shuffling = false;
            if (!r.Answer.Ok) { Fail("Could not shuffle", r.Answer.Reason); return; }
            Take(r.Now);
            if (r.Answer.Id is { } id) FocusOn(id, keyboard: false);
        }, () => { _shuffling = false; Fail("Could not shuffle", Broke); });
    }

    /// <summary>Pause or Play: his own hold, kept over a restart.</summary>
    public void TogglePause()
    {
        if (_pausing || _list is not { } l) return;
        bool on = !l.UserPaused;
        string what = on ? "Could not pause it" : "Could not play it";
        _pausing = true;
        Draw();
        Work(_lanes.Quick, () => { var a = _shelf.SetPaused(on); return (Answer: a, Now: a.Ok ? Look() : default); }, r => {
            _pausing = false;
            if (r.Answer.Ok) Take(r.Now); else Fail(what, r.Answer.Reason);
        }, () => { _pausing = false; Fail(what, Broke); });
    }

    /// <summary>The photographer line of a built-in photo.</summary>
    public void OpenCredit(string id) => Work(_lanes.Quick, () => _shelf.CreditPage(id), p => {
        if (p.Url != null) OpenPage?.Invoke(p.Url);
        else Say("", WallpaperWords.Sentence(p.Reason == "" ? "Test run, nothing opened" : p.Reason), false);
    }, () => PageFailed(Broke));

    /// <summary>The view could not open the page.</summary>
    public void PageFailed(string reason) => Fail("Could not open the photo's page", reason);

    // ---- remove and undo ----

    /// <summary>Remove one of his at once; the notice can bring it back.</summary>
    /// <param name="keyboardInGrid">The keyboard was on a card, so it goes to the next one instead of getting lost</param>
    public void Remove(string id, bool keyboardInGrid = false)
    {
        if (Card(id) is not { } c || _removing == id) return;
        if (c.Preset) {
            Say($"\"{c.Title}\" is built in:", "it ships with Mantle, so it cannot be removed. It only shows on your desktop while you pick it.", false);
            return;
        }
        _removing = id;
        string what = $"Could not remove \"{c.Title}\"";
        Work(_lanes.Quick, () => {
            var from = _lanes.Now();      // before the library starts its own 20 seconds: the button never offers what is already gone
            var a = _shelf.Remove(id);
            return (Answer: a, From: from, Now: a.Ok ? Look() : default);
        }, r => {
            _removing = null;
            if (!r.Answer.Ok) { Fail(what, WallpaperWords.After(r.Answer.Reason, c.Title)); return; }
            var own = _list!.Own.Select(x => x.Id).ToList();
            int at = own.IndexOf(id);
            string? next = own.ElementAtOrDefault(at + 1) ?? (at > 0 ? own[at - 1] : null);
            bool was = Focused == id;
            Take(r.Now);
            if (was && next != null) FocusOn(next, keyboardInGrid);
            _undoUntil = r.From + WallpaperRemoval.UndoTime;
            Say($"Removed \"{c.Title}\".", "", false, undo: new(id, Left(), true));
            Count(_undoTurn);
        }, () => { _removing = null; Fail(what, Broke); });
    }

    int Left() => Math.Max(0, (int)Math.Ceiling((_undoUntil - _lanes.Now()).TotalSeconds));

    void Count(int turn) => _lanes.Later(TimeSpan.FromSeconds(1), () => {
        if (_gone || turn != _undoTurn || _notice?.Undo is not { } u) return;
        if (Left() == 0) { DismissNotice(); return; }
        _notice = _notice with { Undo = u with { SecondsLeft = Left() } };
        Draw();
        Count(turn);
    });

    /// <summary>The notice's Undo.</summary>
    public void Undo()
    {
        if (_notice is not { Undo: { Enabled: true } u } n) return;
        int turn = ++_undoTurn;      // it stops counting: his press was in time
        _notice = n with { Undo = u with { Enabled = false } };
        Draw();
        Work(_lanes.Quick, () => { var a = _shelf.Undo(u.Id); return (Answer: a, Now: a.Ok ? Look() : default); }, r => {
            if (!r.Answer.Ok) { Fail("Could not undo", r.Answer.Reason); return; }
            if (turn == _undoTurn) DismissNotice();
            Take(r.Now);
            FocusOn(u.Id, keyboard: true);
        }, () => Fail("Could not undo", Broke));
    }

    // ---- add ----

    /// <summary>What the file dialog gave back; nothing = he closed it.</summary>
    public void Add(IReadOnlyList<string?> paths)
    {
        if (paths.Count == 0) return;
        _adding += paths.Count;
        Draw();
        Work(_lanes.Slow, () => (Results: _shelf.Add(paths), Now: Look()), r => {
            _adding -= paths.Count;
            Take(r.Now);
            if (r.Results.Count == 0) return;
            var ok = r.Results.Where(x => x.Ok).ToArray();
            var bad = r.Results.Where(x => !x.Ok).Select(x => x.Path == "" ? WallpaperWords.Sentence(x.Reason) : $"{WallpaperWords.FileName(x.Path)}: {x.Reason}").ToArray();
            if (ok.LastOrDefault()?.Id is { } last) FocusOn(last, keyboard: false);
            string added = ok.Length == 0 ? "" : $"Added {ok.Length}:", titles = ok.Length == 0 ? "" : string.Join(", ", ok.Select(x => x.Title)) + ".";
            int missed = r.Results.Count(x => !x.Ok && x.Path != "");
            string failed = missed == 0 ? "" : $"{missed} could not be added:";
            Say(added != "" ? added : failed, added != "" ? $"{titles} {failed}".Trim() : "", bad.Length > 0, bad);
        }, () => { _adding -= paths.Count; Fail("Adding failed", Broke); });
    }

    /// <summary>The view could not open the box to choose files or a folder in.</summary>
    public void AddFailed(string reason) => Fail("Nothing was added", reason);

    /// <summary>Something is dragged onto the window, or onto another part of it. <paramref name="files"/> false = nothing Mantle can add, so nothing is shown.</summary>
    public void DragEnter(bool files) { if (files && ++_drag == 1) Draw(); }
    public void DragLeave() { if (_drag > 0 && --_drag == 0) Draw(); }

    /// <summary>It is dropped.</summary>
    /// <param name="paths">The files and folders it was</param>
    /// <param name="files">It did hold files, even if where they are could not be read</param>
    public void Drop(IReadOnlyList<string?> paths, bool files)
    {
        bool was = _drag > 0;
        _drag = 0;
        if (paths.Count > 0) { Add(paths); return; }
        if (was) Draw();
        Say("Nothing was added:", files ? "Mantle could not read where the dropped files are on disk. Drop files or folders from File Explorer."
            : "only files and folders can be dropped here.", true);
    }

    // ---- Lively ----

    /// <summary>"Copy anything new", or with <paramref name="removedToo"/> "Restore removed ones".</summary>
    public void Import(bool removedToo)
    {
        if (_importAsked || _list is not { LivelyInstalled: true, Importing: null }) return;
        _importAsked = true;
        Draw();
        Work(_lanes.Slow, () => (Report: _shelf.Import(removedToo), Now: Look()), r => {
            _importAsked = false;
            Take(r.Now);
            string text = WallpaperWords.Sentence(r.Report.Reason, cap: false);
            Say("From Lively:", removedToo && r.Report.Ok && text != "" ? text[..^1] + ", including any you had removed." : text, !r.Report.Ok);
        }, () => { _importAsked = false; Fail("The import failed", Broke); });
    }

    // ---- the editor ----

    void Edit(bool again = false)
    {
        var c = Card(Focused);
        string? want = c is { Preset: false, HasProps: true } ? c.Id : null;
        if (!again && want == _editing) return;
        Editor?.Leave();
        Editor = null;
        _editing = want;
        int turn = ++_editTurn;
        if (want == null) return;
        void Put(WallpaperEditor e) { if (turn != _editTurn) return; Editor = e; Draw(); }
        Work(_lanes.Quick, () => _shelf.Props(want), p => Put(new(want, p.Set, p.Options, p.Reason, _shelf, _lanes, Refresh, () => Reset(want))),
            () => Put(new(want, null, null, "Its settings could not be read: " + Broke, _shelf, _lanes, Refresh, () => Reset(want))));
    }
    string? _editing;
    int _editTurn;

    void Reset(string id)
    {
        if (Editor is not { Resetting: false } e || e.Id != id) return;
        e.Drop();                       // a value still on its way must not land after the reset
        e.Resetting = true;
        Draw();
        Work(_lanes.Quick, () => _shelf.ResetProps(id), a => {
            e.Resetting = false;
            if (!a.Ok) { Fail("Reset failed", a.Reason); return; }
            if (Editor == e) Edit(again: true);
            Refresh();
        }, () => { e.Resetting = false; Fail("Reset failed", Broke); });
    }

    // ---- pictures of videos ----

    /// Draw a frame of this video, then call <see cref="ThumbDone"/> or <see cref="ThumbFailed"/>. One at a time; give up on the old one when a new one comes.
    public event Action<WallpaperThumbJob>? ThumbWanted;
    readonly HashSet<string> _thumbTried = new(StringComparer.Ordinal);
    WallpaperThumbJob? _thumb;

    void NextThumb()
    {
        if (_gone || _thumb != null || ThumbWanted == null || _list?.Own.FirstOrDefault(c => c.NeedsThumb && c.Health.Ok && !_thumbTried.Contains(c.Id)) is not { } c) return;
        _thumbTried.Add(c.Id);
        var job = _thumb = new(c.Id, "");
        Work(_lanes.Quick, () => _shelf.VideoFile(c.Id), file => {
            if (_thumb != job) return;
            if (file == null) { _thumb = null; NextThumb(); Draw(); return; }
            job = _thumb = job with { File = file };
            _lanes.Later(WallpaperThumbJob.Limit, () => { if (_thumb == job && !_gone) End(job, WallpaperThumbJob.TooSlow); });
            ThumbWanted?.Invoke(job);
        }, () => { if (_thumb == job) _thumb = null; NextThumb(); Draw(); });
    }

    public void ThumbDone(string id, byte[] jpeg)
    {
        if (_thumb?.Id != id) return;
        _thumb = null;
        Work(_lanes.Quick, () => _shelf.SetThumb(id, jpeg), a => { if (!a.Ok) _lanes.Log?.Invoke($"{id}: its picture was not kept"); Refresh(); NextThumb(); }, () => { NextThumb(); Draw(); });
    }

    public void ThumbFailed(string id, WallpaperThumbTrouble why) { if (_thumb is { } job && job.Id == id) End(job, WallpaperThumbJob.Why(why)); }

    void End(WallpaperThumbJob job, string why)
    {
        _thumb = null;
        Work(_lanes.Quick, () => _shelf.ThumbFailed(job.Id, why), _ => { Refresh(); NextThumb(); }, () => { NextThumb(); Draw(); });
    }
}

public enum WallpaperThumbTrouble { Damaged, Format, Unreadable, NotDrawn }

/// <summary>One video that needs a small picture, and how it is made.</summary>
public sealed record WallpaperThumbJob(string Id, string File)
{
    public const int Width = 480, Height = 270;
    public const double Quality = 0.84;
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);
    internal const string TooSlow = "it did not produce a frame within 15 seconds";

    /// <summary>Which moment to draw: a second in, or a tenth of a short video. The first frame is often black.</summary>
    public static TimeSpan At(TimeSpan length) => length <= TimeSpan.Zero ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(1, length.TotalSeconds / 10));

    /// <summary>The part of a frame that fills the picture without stretching: its middle.</summary>
    public static GlassRect Crop(int w, int h)
    {
        double k = Math.Min(w / (double)Width, h / (double)Height);
        int cw = Math.Clamp((int)Math.Round(Width * k), 1, Math.Max(1, w)), ch = Math.Clamp((int)Math.Round(Height * k), 1, Math.Max(1, h));
        return new((w - cw) / 2, (h - ch) / 2, cw, ch);
    }

    internal static string Why(WallpaperThumbTrouble t) => t switch {
        WallpaperThumbTrouble.Damaged => "the video is damaged, or Windows has nothing that can decode it",
        WallpaperThumbTrouble.Format => "its format is not one Windows can play",
        WallpaperThumbTrouble.Unreadable => "the video could not be read",
        _ => "no picture could be taken from it",
    };
}
