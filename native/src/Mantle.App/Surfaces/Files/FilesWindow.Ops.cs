using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.Files.Model;
using Microsoft.UI.Dispatching;
using VK = Windows.System.VirtualKey;

namespace Mantle.App.Surfaces.Files;

/// What the window can do to files. Every one is a Core command; the window itself never writes to a disk. A job shows its
/// card after 400 ms (counted from the ask, so a slow check shows too), and says how it ended only when that is news.
internal sealed partial class FilesWindow
{
    const double CardAfterMs = 400;

    sealed class Job
    {
        public required string Label, Op;
        public string? Id, Item;
        public long Since;
        public double Done, Total, Items, ItemsTotal;
        public bool Up, Cancelling, Bytes;                                  // Bytes: Done and Total are bytes, not Windows' steps of work
        public Func<JsonElement, string>? Undo;                             // the words of its "undone with one press" toast
        public Action<JsonElement>? After;                                  // it ended (well or not)
        public DispatcherQueueTimer? Show;
        public JobCard? Card;                                               // FilesWindow.Cards.cs
    }

    readonly List<Job> _jobs = new();
    readonly Dictionary<string, JsonElement> _early = new();                // an end that overtook the answer which names its job
    readonly HashSet<string> _cut = new(StringComparer.OrdinalIgnoreCase);
    string? _undoLabel, _redoLabel;
    (string Id, long Until)? _renameNext;                                   // a new folder: named as soon as its row is there

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    static JsonArray Words(IEnumerable<string> paths) { var a = new JsonArray(); foreach (string p in paths) a.Add((JsonNode?)p); return a; }
    static string ItemsOf(int n) => FilesModel.Plural(n, "item");

    /// A place new things can be put in: a real folder on screen, not a result list.
    bool CanMakeHere => Cur is { Kind: "folder", Searching: false, Error: null } t && !FilesModel.IsVirtual(t.Path);
    bool InBin => Cur.Kind == "recycle" && !Cur.Searching;
    /// The chosen rows are files and folders something can be done to.
    bool CanTouch => Cur.Sel.Count > 0 && Cur.Kind is ("folder" or "home");
    /// Of them, what may be cut, renamed, deleted or packed: a pinned folder on Home is a shortcut, and stays as it is.
    List<string> OwnPaths() => Cur.Own.Select(Cur.PathOf).ToList();
    const string PinWhy = "This is a shortcut to the folder; open the folder to change it";
    List<FileItem> Chosen() => Cur.Sel.Items.ToList();
    List<string> ChosenPaths() => Chosen().Select(Cur.PathOf).ToList();
    string NameOf(string path) => _names.TryGetValue(FilesModel.NormPath(path).ToLowerInvariant(), out var n) ? n : FilesModel.IsVirtual(path) ? FilesModel.VirtualName(path) : FilesModel.BaseName(path);

    // ---- one job ----

    /// <summary>Asks Core for a job and follows it. False: it did not start, and why was said (or asked: a name clash,
    /// something the Recycle Bin can't take).</summary>
    async Task<bool> Run(string cmd, JsonObject args, Job j, string? dest = null)
    {
        j.Since = Now();
        _jobs.Add(j);
        j.Show = Once(CardAfterMs, () => { if (_jobs.Contains(j)) { j.Up = true; JobsRender(); } });
        j.Show.Start();
        args["hwnd"] = _hwnd.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var r = await Call(cmd, args);
        if (_closing) return false;
        var x = r.Result;
        if (Str(x, "job") is { } id)
        {
            j.Id = id;
            if (cmd is "undo" or "redo" && Str(x, "label") is { Length: > 0 } l) j.Label = l;
            if (!r.Ok) Toast($"{j.Label}: no answer yet", FilesModel.PlainReason(r.Error));
            if (_early.Remove(id, out var ev)) Ended(j, ev); else JobsRender();
            return true;
        }
        Gone(j);
        string? why = Str(x, "reason") ?? r.Error;
        if (Flag(x, "needPermanent"))
        {
            if (cmd is "undo" or "redo") { Toast(Cap(why ?? (cmd == "undo" ? "Not undone" : "Not redone"))); return false; }
            var all = Each(x, "items").Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList();
            await OfferPermanent(all, Cap(why ?? "The Recycle Bin can't take this."));
            return false;
        }
        if (Flag(x, "needConflict") && dest != null) { await Clash(x, j, dest); return false; }
        if (cmd is "undo" or "redo")
        {
            string none = cmd == "undo" ? "Nothing to undo" : "Nothing to redo";
            if (why != null && why.StartsWith("nothing to", StringComparison.OrdinalIgnoreCase)) Toast(none);
            else Fail(cmd == "undo" ? "Not undone" : "Not redone", FilesModel.PlainReason(why));
        }
        else if (cmd == "paste" && why != null && why.Contains("no files", StringComparison.OrdinalIgnoreCase)) Toast("Nothing to paste", "Copy or cut some files first.");
        else if (!r.Ok) Fail($"{j.Label} did not start", FilesModel.PlainReason(why));
        else if (Flag(x, "dryRun")) Toast(Str(x, "reason") ?? "test mode: nothing was done");
        else Fail(cmd == "paste" ? "Nothing was pasted" : "Nothing was done", why == null ? null : FilesModel.PlainReason(why));
        return false;
    }

    void Gone(Job j) { j.Show?.Stop(); if (j.Show != null) _timers.Remove(j.Show); _jobs.Remove(j); JobsRender(); }

    void OpEvent(string name, JsonElement e)
    {
        switch (name)
        {
            case "undo":
                TakeUndo(e);
                return;
            case "clip":
                _cut.Clear();
                if (Flag(e, "cut")) foreach (var p in Each(e, "paths")) if (p.GetString() is { } path) _cut.Add(path);
                _forceFill = true;
                Render();
                return;
            case "progress":
                if (_jobs.Find(j => j.Id != null && j.Id == Str(e, "job")) is { } on)
                {
                    on.Done = Num(e, "done") ?? 0; on.Total = Num(e, "total") ?? 0; on.Items = Num(e, "items") ?? 0; on.ItemsTotal = Num(e, "itemsTotal") ?? 0;
                    on.Item = Str(e, "item") ?? on.Item;
                    on.Bytes = Str(e, "op") is "zip" or "unzip";
                    CardRender(on);
                }
                return;
            case "opdone":
                if (Str(e, "job") is not { } id) return;
                if (_jobs.Find(j => j.Id == id) is { } done) { Ended(done, e); return; }
                if (_early.Count > 16) _early.Clear();
                _early[id] = e.Clone();                                     // its own answer is still on the way, or it is another window's
                return;
        }
    }

    void TakeUndo(JsonElement e)
    {
        _undoLabel = Bare(Label("undo") ?? Str(e, "label"), "Undo ");
        _redoLabel = Bare(Label("redo") ?? Str(e, "redo"), "Redo ");
        BarRender();
        string? Label(string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var u) && u.ValueKind == JsonValueKind.Object ? Str(u, "label") : null;
    }

    /// "Undo delete (1 item)" is what the job was called; the toast has already said "Undone".
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(label))]
    static string? Bare(string? label, string verb) => label != null && label.StartsWith(verb, StringComparison.Ordinal) && label.Length > verb.Length ? char.ToUpperInvariant(label[verb.Length]) + label[(verb.Length + 1)..] : label;

    void Ended(Job j, JsonElement e)
    {
        Gone(j);
        var res = Results(e);
        var bad = FilesModel.FailLines(res);
        string? note = Str(e, "note");
        if (Flag(e, "aborted"))
        {
            int n = res.Count(x => x.Ok);
            string? why = Str(e, "reason") is { } w && w != "cancelled" ? FilesModel.PlainReason(w) : null;      // the helper ended in the middle of it
            Toast($"{j.Label}: cancelled" + (n > 0 ? " after " + ItemsOf(n) : ""), note ?? why);
        }
        else if (!Flag(e, "ok"))
        {
            if (bad.Count > 0)
            {
                Fail(res.Count == 1 ? $"{j.Label} failed" : $"{j.Label}: {FilesModel.FmtCount(bad.Count)} of {ItemsOf(res.Count)} failed", FilesModel.FailWords(bad, note));
            }
            else Fail($"{j.Label} failed", FilesModel.PlainReason(Str(e, "reason") ?? (Num(e, "hr") is { } hr ? "0x" + ((uint)(int)hr).ToString("x") : null)));
        }
        else if (Flag(e, "wasRedo")) Toast("Redone: " + Bare(j.Label, "Redo "), note);
        else if (Flag(e, "wasUndo")) Toast("Undone: " + Bare(j.Label, "Undo "), note);
        else if (j.Undo != null && Flag(e, "undoable")) Toast(j.Undo(e), note, ("Undo", Undo));
        else if (note != null) Toast(j.Label, note);
        if (!Flag(e, "wasUndo") && !Flag(e, "wasRedo") && Str(e, "op") is "recycle" or "delete" or "move")
        {
            var gone = new HashSet<string>(res.Where(x => x.Ok && x.Src != null).Select(x => x.Src!), StringComparer.OrdinalIgnoreCase);
            if (gone.Count > 0) foreach (var t in _tabs) if (t.Searching) t.Drop(gone, Now());
        }
        j.After?.Invoke(e);
        Changed();
    }

    static List<OpResult> Results(JsonElement e) => Each(e, "results")
        .Select(x => new OpResult(Str(x, "src"), Str(x, "dst"), !x.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.False, Str(x, "why"), (int)(long)(Num(x, "hr") ?? 0))).ToList();

    async void Cancel(Job j)
    {
        if (j.Cancelling || j.Id == null) return;
        j.Cancelling = true;
        CardRender(j);
        var r = await Call("cancel", new JsonObject { ["job"] = j.Id });
        if (r.Ok || _closing || !_jobs.Contains(j)) return;                 // ended meanwhile: its own end has been said
        j.Cancelling = false;                                               // it goes on, and so does its card
        CardRender(j);
        Fail("It could not be cancelled", FilesModel.PlainReason(r.Error));
    }

    /// The rows a job put in the folder on screen are the ones chosen next.
    Action<JsonElement> PickNew(string dest, bool rename = false) => e =>
    {
        if (!Flag(e, "ok") && !rename && !Results(e).Any(x => x.Ok)) return;
        if (Cur.Searching || !FilesModel.SamePath(Cur.Path, dest)) return;
        var names = Results(e).Where(x => x.Ok && !string.IsNullOrEmpty(x.Dst)).Select(x => FilesModel.BaseName(x.Dst!)).ToList();
        if (names.Count == 0) return;
        Cur.Want(names, Now(), names[0]);
        if (rename) _renameNext = (names[0], Now() + 8000);
        Cur.Refresh(Now());
        FocusListSoon();
    };

    // ---- the commands ----

    void MakeFolder() => _ = Make("newfolder", "New folder", "Creating a folder");
    void MakeText() => _ = Make("newfile", "New Text Document.txt", "Creating a text document");
    async Task Make(string op, string name, string label)
    {
        if (!CanMakeHere) { Toast("Nothing can be created here", "Open a folder first."); return; }
        string dest = Cur.Path;
        await Run("op", new JsonObject { ["op"] = op, ["dest"] = dest, ["name"] = name }, new Job { Label = label, Op = op, After = PickNew(dest, rename: true) });
    }

    async void Clip(bool cut)
    {
        if (!CanTouch) return;
        if (cut && !Cur.AnyOwn) { Toast("A pinned folder can't be cut", PinWhy + "."); return; }
        var r = await Call("clip", new JsonObject { ["op"] = cut ? "cut" : "copy", ["paths"] = Words(cut ? OwnPaths() : ChosenPaths()) });
        if (_closing) return;
        if (!r.Ok) Fail(cut ? "Not cut" : "Not copied", FilesModel.PlainReason(r.Error));
        else if (Str(r.Result, "note") is { Length: > 0 } n) Toast(Cap(n));
    }

    void Paste() => PasteInto(Cur.Path);
    void PasteInto(string dest)
    {
        if (FilesModel.IsVirtual(dest) || Cur.Kind is not ("folder" or "home")) { Toast("Nothing can be pasted here", "Open a folder first."); return; }
        _ = Run("paste", new JsonObject { ["dest"] = dest }, new Job { Label = $"Pasting into “{NameOf(dest)}”", Op = "paste", Undo = MovedWords(dest), After = PickNew(dest) }, dest);
    }

    Func<JsonElement, string> MovedWords(string dest) => e =>
    {
        int n = Results(e).Count(x => x.Ok);
        return (Str(e, "op") == "move" ? "Moved " : "Copied ") + $"{ItemsOf(n)} to “{NameOf(dest)}”";
    };

    void Undo() => _ = Run("undo", new JsonObject(), new Job { Label = "Undoing", Op = "undo" });
    void Redo() => _ = Run("redo", new JsonObject(), new Job { Label = "Redoing", Op = "redo" });

    void Delete()
    {
        if (Cur.Sel.Count == 0) return;
        if (InBin) { _ = Purge(); return; }
        if (!CanTouch) return;
        if (!Cur.AnyOwn) { Toast("A pinned folder can't be deleted from Home", PinWhy + "."); return; }
        // Core first looks whether the Bin takes it all, for up to 15 s: a second press shows that, and does not ask twice.
        if (_jobs.Find(x => x.Op == "recycle" && x.Id == null) is { } busy) { busy.Up = true; JobsRender(); return; }
        var paths = OwnPaths();
        int n = paths.Count;
        var t = Cur;
        _ = Run("op", new JsonObject { ["op"] = "recycle", ["items"] = Words(paths) }, new Job
        {
            Label = $"Moving {ItemsOf(n)} to the Recycle Bin", Op = "recycle",
            Undo = e => $"Moved {ItemsOf(Results(e).Count(x => x.Ok))} to the Recycle Bin", After = _ => Neighbour(t),
        });
    }

    void Neighbour(FilesTab t) { if (t.Sel.Count > 0) t.WantNeighbour(Now()); t.Refresh(Now()); }

    void DeleteForGood()
    {
        if (Cur.Sel.Count == 0) return;
        if (InBin) { _ = Purge(); return; }
        if (!CanTouch) return;
        if (!Cur.AnyOwn) { Toast("A pinned folder can't be deleted from Home", PinWhy + "."); return; }
        _ = Permanent(OwnPaths());
    }

    /// The Recycle Bin can't take it. Nothing was deleted; say why, and let the user choose.
    async Task OfferPermanent(List<string> paths, string why)
    {
        if (paths.Count == 0) { Toast("Nothing was deleted", why); return; }
        if (await Ask("nobin", "Nothing was deleted", why, "Delete permanently") && !_closing) await Permanent(paths);
    }

    async Task Permanent(List<string> paths)
    {
        var t = Cur;
        string what = paths.Count == 1 ? $"\"{FilesModel.BaseName(paths[0])}\"" : ItemsOf(paths.Count);
        if (!await Ask("permanent", $"Delete {what} permanently?", "This skips the Recycle Bin. It cannot be undone.", "Delete permanently") || _closing) return;
        await Run("op", new JsonObject { ["op"] = "delete", ["items"] = Words(paths), ["confirmed"] = true },
            new Job { Label = $"Deleting {ItemsOf(paths.Count)} permanently", Op = "delete", After = _ => Neighbour(t) });
    }

    // ---- the Recycle Bin ----

    async Task Purge()
    {
        var rows = Chosen();
        if (rows.Count == 0) return;
        var t = Cur;
        string what = rows.Count == 1 ? $"\"{rows[0].N}\"" : ItemsOf(rows.Count);
        if (!await Ask("purge", $"Delete {what} for good?", rows.Count == 1 ? "It leaves the Recycle Bin and cannot be restored." : "They leave the Recycle Bin and cannot be restored.", "Delete permanently") || _closing) return;
        await Run("recycle", new JsonObject { ["op"] = "purge", ["keys"] = Keys(rows), ["confirmed"] = true },
            new Job { Label = $"Deleting {ItemsOf(rows.Count)} for good", Op = "purge", After = _ => Neighbour(t) });
    }
    static JsonArray Keys(IEnumerable<FileItem> rows) => Words(rows.Select(i => i.BinKey ?? i.Key ?? "").Where(k => k.Length > 0));

    void Restore(bool all)
    {
        var rows = all ? Cur.Items.ToList() : Chosen();
        if (!InBin || rows.Count == 0) return;
        var t = Cur;
        _ = Run("recycle", new JsonObject { ["op"] = "restore", ["keys"] = Keys(rows) }, new Job
        {
            Label = $"Restoring {ItemsOf(rows.Count)}", Op = "restore", Undo = e => $"Restored {ItemsOf(Results(e).Count(x => x.Ok))}", After = _ => Neighbour(t),
        });
    }

    async Task EmptyBin()
    {
        var t = Cur;
        bool here = InBin;                  // the nav pane empties it from any folder, where the rows on show are something else
        int n = here ? t.Items.Count : 0;
        if (here && n == 0 && !t.Loading && t.Error == null) { Toast("The Recycle Bin is already empty"); return; }
        // the size of what goes with it, and every drive: "empty" is wider than the rows on screen may look
        string body = FilesModel.EmptyWords(n, t.BinBytes, whole: !t.Loading && t.Error == null);
        if (!await Ask("empty", "Empty the Recycle Bin?", body, "Empty the Recycle Bin") || _closing) return;
        await Run("recycle", new JsonObject { ["op"] = "empty", ["confirmed"] = true }, new Job { Label = "Emptying the Recycle Bin", Op = "empty", After = _ => { if (here) t.Refresh(Now()); } });
    }

    // ---- small ones ----

    async void CopyPath(List<string> paths)
    {
        if (paths.Count == 0) return;
        var r = await Call("copypath", new JsonObject { ["paths"] = Words(paths) });
        if (_closing) return;
        if (!r.Ok) Fail("The path was not copied", FilesModel.PlainReason(r.Error));
        else if (Flag(r.Result, "dryRun")) Toast(paths.Count == 1 ? "The path was not copied" : "The paths were not copied", Str(r.Result, "reason"));
        else Toast(paths.Count == 1 ? "Path copied" : FilesModel.Plural(paths.Count, "path") + " copied");
    }

    async void Pin(string path, bool on)
    {
        var r = await Call("pin", new JsonObject { ["path"] = path, ["on"] = on });
        if (_closing) return;
        if (!r.Ok) { Fail(on ? "Not pinned" : "Not unpinned", FilesModel.PlainReason(r.Error)); return; }
        TakePins(r.Result);
        NavRender();
        if (Cur.Kind == "home") Cur.Refresh(Now());
        Changed();
    }

    async void SetOpt(string key, JsonNode value)
    {
        var r = await Call("setopt", new JsonObject { ["key"] = key, ["value"] = value });
        if (_closing) return;
        if (!r.Ok) { Fail("That setting was not changed", FilesModel.PlainReason(r.Error)); return; }
        Options(r.Result);
        Changed();
    }

    /// A name clash: the user says what to do with each, then one job per answer.
    async Task Clash(JsonElement x, Job j, string dest)
    {
        string op = Str(x, "op") ?? j.Op;
        if (op is not ("copy" or "move")) op = j.Op == "move" ? "move" : "copy";
        var items = Each(x, "items").Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToList();
        var clash = Each(x, "conflicts").ToList();
        var each = await AskClash(op, items.Count, NameOf(Str(x, "dest") ?? dest), clash);      // FilesWindow.Cards.cs
        if (_closing) return;
        string did = op == "move" ? "moved" : "copied";
        if (each == null) { Toast($"Nothing was {did}"); return; }
        var groups = FilesModel.ConflictGroups(items, clash.Select(c => Str(c, "src") ?? "").Where(s => s.Length > 0), null, each);
        if (groups.Count == 0) { Toast($"Nothing was {did}", "Every item was skipped."); return; }
        double left = Num(x, "left") ?? 0;                                  // what could not be taken at all: said with the first of them
        foreach (var (how, some) in groups)
            _ = Run("op", new JsonObject { ["op"] = op, ["items"] = Words(some), ["dest"] = dest, ["conflict"] = how, ["left"] = how == groups[0].Conflict ? left : 0 }, new Job
            {
                Label = $"{(op == "move" ? "Moving" : "Copying")} {ItemsOf(some.Count)} to “{NameOf(dest)}”", Op = op, Undo = MovedWords(dest), After = PickNew(dest),
            });
    }

    // ---- keys ----

    /// <summary>The keys that do something to files. Only the list hears Delete (<paramref name="list"/>), so a press meant
    /// for a button never deletes.</summary>
    bool OpKey(VK key, bool ctrl, bool shift, bool list = true)
    {
        Action? act = (key, ctrl, shift) switch
        {
            (VK.X, true, false) => () => Clip(cut: true),
            (VK.C, true, false) => () => Clip(cut: false),
            (VK.C, true, true) => () => CopyPath(Cur.Sel.Count == 0 && !FilesModel.IsVirtual(Cur.Path) ? new() { Cur.Path } : ChosenPaths()),   // nothing chosen: the folder's own
            (VK.V, true, false) => Paste,
            (VK.Z, true, false) => Undo,
            (VK.Z, true, true) or (VK.Y, true, false) => Redo,
            (VK.N, true, true) => MakeFolder,
            (VK.F2, false, false) => Rename,
            (VK.Delete, false, false) when list => Delete,
            (VK.Delete, false, true) when list => DeleteForGood,
            _ => null,
        };
        act?.Invoke();
        return act != null;
    }
}
