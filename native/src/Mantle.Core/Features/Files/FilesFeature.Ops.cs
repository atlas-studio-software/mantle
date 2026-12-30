// FilesFeature.Ops.cs - file operations: they start here, run in the Windows helper (sidecar/FilesOps.cs, Windows' own
// copy engine), and end here, where what can be undone is remembered. Port of files.js startOp, opDone, step, transfer,
// clip and recycle. The rules themselves are FilesOps; this file only runs what they allow.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;
using static Mantle.Core.Features.Files.FilesArgs;

namespace Mantle.Core.Features.Files;

public sealed partial class FilesFeature
{
    const int OpWaitMs = 8000, ThereWaitMs = 5000, RoomWaitMs = 15000;
    /// The helper was asked and did not answer: it may still have started, so this never says "it did not run".
    public const string OpUnknownWords = "Windows did not answer in time, so it was told to stop; look in the folder before you try again";
    /// The same for one that replaces something: that one is not told to stop (NoStopWords says why).
    public const string OpUnknownLeftWords = "Windows did not answer in time; it may still be running and was not stopped, because that could cost what is being replaced; look in the folder before you try again";
    /// Why a running copy or move is not stopped: the copy engine takes the older file away before the new one is written,
    /// so one stopped in between leaves neither at the destination.
    public const string NoStopWords = "it is replacing something, and stopping now could lose what is being replaced, so it goes on to the end; undo or delete the result afterwards";

    sealed class OpInfo
    {
        public required string Op;
        public List<string> Dirs = new();
        public FilesStep? From;                  // the undo or redo step this job is running
        public bool Undo;                        // From came from the undo side (else the redo side)
        public Dictionary<string, FilesPaths.Kind>? There;   // what already had an item's name at the destination
        public bool ThereUnknown;                // that could not be checked in time: nothing of it is undoable
        public int Left;                         // of a paste or drop: how many had a path Mantle cannot use
        public bool MayReplace => ThereUnknown || There is { Count: > 0 };     // looked at only for "replace" and "ask"
    }

    FilesPaths.Sandbox _sandbox = new(null, "no sandbox was given");
    readonly List<FilesStep> _undo = new(), _redo = new();
    List<string> _clip = new();
    bool _clipCut, _clipOut;                     // _clipOut: Windows' clipboard holds what _clip holds
    // When Windows' clipboard could not be written: the older files it still holds (null: it could not be read either).
    // Those are not what the person copied last, so a paste never takes them.
    List<string>? _clipOld;
    bool _clipOldUnknown;
    // A cut whose name clash is being asked about; one that was pasted, which Windows' clipboard goes on holding, and what of it has moved.
    List<string>? _cutAsked, _cutPasted;
    readonly HashSet<string> _cutMoved = new(StringComparer.OrdinalIgnoreCase);
    // Not "in use": those words read as "a file is open in another app" further on.
    public const string ClipBusyWords = "Another app is using Windows' clipboard, so what is on it could not be read. Try again in a moment";
    public const string ClipUnsureWords = "Windows' clipboard was busy when you copied, so it is not known which files it holds now; copy them again";
    static bool SameList(List<string> a, List<string> b) => a.Count == b.Count && new HashSet<string>(a, StringComparer.OrdinalIgnoreCase).SetEquals(b);

    string? UndoLabel => _undo.Count == 0 ? null : _undo[^1].Label;
    string? RedoLabel => _redo.Count == 0 ? null : _redo[^1].Label;

    static void PushStep(List<FilesStep> stack, FilesStep s) { stack.Add(s); if (stack.Count > FilesOps.UndoMax) stack.RemoveAt(0); }
    void SendHistory() => ToAll("files.undo", new JsonObject { ["label"] = UndoLabel, ["redo"] = RedoLabel });

    string? Guard(IEnumerable<string?> paths) => FilesPaths.GuardWrite(_test, _sandbox, paths, _disk.Resolve);
    static CommandResult Refused(string why) => No(why, new JsonObject { ["refused"] = true });

    void OpCommands()
    {
        _sandbox = _h.Sandbox ?? _sandbox;
        Cmd("op", async (a, w) =>
        {
            var (spec, why) = FilesOps.Clean(a);
            if (spec == null) return No(why!);
            var r = await StartOpAsync(w, spec, left: (int)Math.Clamp(Num(a, "left") ?? 0, 0, FilesOps.MaxItems)).ConfigureAwait(true);
            // the answer to a name clash of a cut that was pasted: the cut is used up here
            if (spec.Op == "move" && Str(r.Result, "job") != null && _cutAsked is { } cut && spec.Items.All(i => cut.Any(p => FilesPaths.Same(p, i.Src)))) CutUsed(cut);
            return r;
        });
        Cmd("conflicts", async (a, _) =>
        {
            var (dest, bad) = FilesOps.OnePath(Str(a, "dest"), FilesOps.BadDest);
            if (dest == null) return No(bad!);
            var (items, why) = FilesOps.PathList(a, "items");
            if (items == null) return No(why!);
            var r = await ConflictsAsync(items, dest).ConfigureAwait(true);
            return r.Ok ? Yes(Node(r.Result) as JsonObject) : No($"the destination could not be checked: {r.Error}");
        });
        Cmd("undo", (_, w) => StepAsync(w, undo: true));
        Cmd("redo", (_, w) => StepAsync(w, undo: false));
        Cmd("clip", async (a, _) =>
        {
            var (paths, why) = FilesOps.PathList(a, "paths");
            if (paths == null) return No(why!);
            bool cut = Str(a, "op") == "cut";
            _clip = paths; _clipCut = cut; _clipOut = false; _cutAsked = _cutPasted = null;
            ClipEvent(paths, cut);
            var o = new JsonObject { ["count"] = paths.Count, ["cut"] = cut };
            if (_test) { o["internal"] = true; return Yes(o); }
            var r = await Send("files.clip.set", new JsonObject { ["paths"] = PathsJson(paths), ["cut"] = cut }, 4000).ConfigureAwait(true);
            if (r.Ok) { if (ReferenceEquals(_clip, paths)) { _clipOut = true; _clipOld = null; _clipOldUnknown = false; } return Yes(o); }
            var old = await WindowsClipAsync().ConfigureAwait(true);
            if (ReferenceEquals(_clip, paths)) { _clipOld = old?.Paths; _clipOldUnknown = old == null; }
            o["internal"] = true;
            o["note"] = $"Windows' clipboard was not written ({r.Error}); paste works inside Mantle Files only";
            return Yes(o);
        });
        Cmd("clipinfo", async (_, _) =>
        {
            var c = await ClipAsync().ConfigureAwait(true);
            return Yes(new JsonObject { ["count"] = c.Paths.Count, ["cut"] = c.Cut, ["from"] = c.From });
        });
        Cmd("paste", async (a, w) =>
        {
            var c = await ClipAsync().ConfigureAwait(true);
            if (c.From == "unsure") return No(ClipUnsureWords);
            if (c.From == "busy") return No(ClipBusyWords);
            if (c.Paths.Count == 0) return No("the clipboard has no files");
            var r = await TransferAsync(w, c.Paths, a, c.Cut ? "move" : "copy").ConfigureAwait(true);
            if (r.Ok && c.Cut && Str(r.Result, "job") != null) CutUsed(c.Paths);
            else if (c.Cut && Is(r.Result, "needConflict")) _cutAsked = c.Paths;
            return r;
        });
        Cmd("drop", async (a, w) =>
        {
            if (!Get(a, "paths", out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() == 0) return No("only files and folders can be dropped here");
            if (v.GetArrayLength() > FilesOps.MaxItems) return No(FilesOps.TooMany);
            var paths = v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
            string? op = Str(a, "effect");
            if (op is not ("copy" or "move"))
            {
                var real = paths.Select(FilesPaths.Real).Where(p => p != null).ToList();
                op = FilesPaths.Real(Str(a, "dest")) is { } d && real.Count > 0 && real.All(p => FilesOps.Volume(p!) == FilesOps.Volume(d)) ? "move" : "copy";
            }
            return await TransferAsync(w, paths, a, op).ConfigureAwait(true);
        });
        Cmd("recycle", async (a, w) =>
        {
            string? op = Str(a, "op");
            if (op is "restore" or "purge")
            {
                var (spec, why) = FilesOps.Clean(a);
                return spec == null ? No(why!) : await StartOpAsync(w, spec).ConfigureAwait(true);
            }
            if (op != "empty") return No("unknown Recycle Bin action");
            if (_test) return Refused("test mode: emptying the Recycle Bin is never allowed");
            if (!Is(a, "confirmed")) return No("emptying the Recycle Bin needs the confirm first");
            var j = NewOp(w, "empty");
            j.Op!.Dirs.Add(FilesPaths.Recycle);
            var r = await Send("files.recycle.empty", new JsonObject { ["owner"] = w.Hwnd, ["confirmed"] = true, ["job"] = j.Id }, OpWaitMs).ConfigureAwait(true);
            if (r.Ok) return Yes(new JsonObject { ["job"] = j.Id });
            return NotStarted(j, r, "the Recycle Bin was not emptied: ");
        });
    }

    static JsonArray PathsJson(IEnumerable<string> paths) { var a = new JsonArray(); foreach (string p in paths) a.Add((JsonNode?)JsonValue.Create(p)); return a; }
    void ClipEvent(List<string> paths, bool cut) => ToAll("files.clip", new JsonObject { ["count"] = paths.Count, ["cut"] = cut, ["paths"] = PathsJson(paths) });
    ValueTask<PlatformReply> ConflictsAsync(IEnumerable<string> items, string dest) => Send("files.conflicts", new JsonObject { ["items"] = PathsJson(items), ["dest"] = dest }, 6000);

    /// <summary>Windows' clipboard first. Mantle's own list only stands in when Windows' could not be written, never
    /// when the user has copied something else since (a cut from before would then move files nobody asked to move).</summary>
    async Task<(List<string> Paths, bool Cut, string From)> ClipAsync()
    {
        if (_test && _h.ClipHolds == null) return (_clip.ToList(), _clipCut, "mantle");                 // a test run leaves a person's clipboard alone
        if (await WindowsClipAsync().ConfigureAwait(true) is { } win)
        {
            if (win.Cut && _cutPasted != null && SameList(win.Paths, _cutPasted)) return (win.Paths.Where(p => !_cutMoved.Contains(p)).ToList(), true, "windows");
            bool old = _clipOld != null && SameList(win.Paths, _clipOld);
            if (win.Paths.Count > 0 && _clipOldUnknown) return (new(), false, "unsure");
            if ((win.Paths.Count > 0 && !old) || _clipOut) return (win.Paths, win.Cut, "windows");
        }
        else if (_clip.Count == 0 || _clipOut) return (new(), false, "busy");                            // not "no files", and not what may have been copied over
        return (_clip.ToList(), _clipCut, "mantle");
    }

    const int ClipTries = 4, ClipAgainMs = 150;

    /// Whether Windows' clipboard holds files (CF_HDROP). It is not opened for this, so an app that holds it is no hindrance.
    public static bool ClipHoldsFiles() => IsClipboardFormatAvailable(15);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);

    /// What Windows' clipboard holds; null when it could not be read. The helper tries again while another app holds the
    /// clipboard, but one that takes it halfway leaves an empty list: with files on it, that is asked again, never taken as "none".
    async Task<(List<string> Paths, bool Cut)?> WindowsClipAsync()
    {
        for (int go = 1; ; go++)
        {
            var r = await Send("files.clip.get", new JsonObject(), 4000).ConfigureAwait(true);
            if (!r.Ok) return null;
            var paths = Get(r.Result, "paths", out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : new List<string>();
            if (paths.Count > 0 || _h.ClipHolds?.Invoke() != true) return (paths, Is(r.Result, "cut"));
            if (go == ClipTries) return null;
            await Task.Delay(TimeSpan.FromMilliseconds(ClipAgainMs), _clock.Time).ConfigureAwait(true);
        }
    }

    /// <summary>A cut is pasted once. Windows' clipboard goes on holding it, so what of it has moved is remembered: a second
    /// paste does not move a file made since under the same name, only what could not be moved the first time. An undo gives it all back.</summary>
    void CutUsed(List<string> cut)
    {
        _cutAsked = null;
        if (_cutPasted == null || !cut.All(_cutPasted.Contains)) { _cutPasted = cut; _cutMoved.Clear(); }
        _clip = new(); _clipCut = false; _clipOut = false;
        ClipEvent(_clip, false);
    }

    /// <summary>Paste and drop: a name clash is asked of the window first (its own dialog), then the operation runs.</summary>
    async Task<CommandResult> TransferAsync(Win w, List<string> given, JsonElement a, string op)
    {
        var (dest, bad) = FilesOps.OnePath(Str(a, "dest"), "files can only go into a real folder");
        if (dest == null) return No(bad!);
        if (given.Count > FilesOps.MaxItems) return No(FilesOps.TooMany);
        var items = new List<string>();
        int left = 0;
        foreach (string g in given)
        {
            var (p, why) = FilesOps.OnePath(g);
            if (p != null) items.Add(p);
            else if (why == FilesOps.SlipWords) return No(why);     // another app may offer a path Mantle cannot use (left out, and said); this one is a real file
            else left++;
        }
        if (items.Count == 0) return No("nothing to paste");
        if (items.Any(p => FilesPaths.IsInside(p, dest))) return No(FilesOps.IntoItself);
        bool same = items.All(p => FilesPaths.Same(FilesPaths.Parent(p), dest));
        if (same && op == "move") return Yes(new JsonObject { ["started"] = false, ["reason"] = FilesOps.AlreadyThere });
        var ask = new JsonObject { ["op"] = op, ["items"] = PathsJson(items), ["dest"] = dest, ["conflict"] = Str(a, "conflict") ?? (same ? "keepboth" : null) };
        if (ask["conflict"] == null)
        {
            var r = await ConflictsAsync(items, dest).ConfigureAwait(true);
            if (r.Ok && Arr(r.Result, "conflicts") is { Count: > 0 } clashes)
            {
                ask.Remove("conflict");
                ask["started"] = false; ask["needConflict"] = true; ask["conflicts"] = clashes; ask["left"] = left;
                return Yes(ask);
            }
            ask["conflict"] = "ask";
        }
        var (spec, no) = FilesOps.Clean(El(ask));
        if (spec == null) return No(no!);
        var s = await StartOpAsync(w, spec, left: left).ConfigureAwait(true);
        if (!s.Ok || Str(s.Result, "job") == null) return s;
        var o = (JsonObject)Node(s.Result)!;
        o["count"] = items.Count;
        return Yes(o);
    }

    Job NewOp(Win w, string op) { var j = new Job { Id = NewJob("op"), Kind = "op", Win = w.Key, At = Now(), Op = new OpInfo { Op = op } }; _jobs[j.Id] = j; return j; }

    /// The helper's answer was not a yes. "No answer" is not "it did not run": the job stays, and is told to stop.
    CommandResult NotStarted(Job j, PlatformReply r, string say)
    {
        if (r.Outcome != PlatformOutcome.TimedOut) { _jobs.Remove(j.Id); return No(say + r.Error); }
        bool left = j.Op!.MayReplace;
        _ctx.Log($"{j.Op.Op}: no answer from the helper; {(left ? "left alone, it may be replacing something" : "told it to stop")}");
        if (left) return No(say + OpUnknownLeftWords, new JsonObject { ["job"] = j.Id });
        _ = Send("files.cancel", new JsonObject { ["job"] = j.Id }, 3000);
        return No(say + OpUnknownWords, new JsonObject { ["job"] = j.Id });
    }

    async Task<CommandResult> StartOpAsync(Win w, FilesSpec spec, FilesStep? from = null, bool undo = false, int left = 0)
    {
        if (FilesOps.Check(spec) is { } no) return No(no);
        string op = spec.Op;
        bool bin = op is "restore" or "purge";
        if (bin)
        {
            var (testNo, noRoom) = await CheckKeysAsync(op, spec.Keys).ConfigureAwait(true);
            if (testNo != null) return Refused(testNo);
            if (noRoom != null) return No(noRoom);
        }
        else if (Guard(FilesOps.Touched(spec)) is { } refused) return Refused(refused);
        spec = FilesOps.WithoutSelves(spec);
        if (!bin && op is "copy" or "move" && spec.Items.Count == 0) return Yes(new JsonObject { ["started"] = false, ["reason"] = FilesOps.AlreadyThere });

        var j = NewOp(w, op);
        var info = j.Op!;
        info.From = from; info.Undo = undo; info.Left = left;
        if (spec.Dest != null) info.Dirs.Add(spec.Dest);
        foreach (var it in spec.Items) { if (FilesPaths.Parent(it.Src) is { } p) info.Dirs.Add(p); if (it.Dest != null) info.Dirs.Add(it.Dest); }
        if (op is "copy" or "move" && spec.Conflict is "ask" or "replace") await SeeWhatIsThereAsync(info, spec).ConfigureAwait(true);
        if ((info.There is { Count: > 0 } || (info.ThereUnknown && spec.Conflict == "replace")) && await NoRoomAsync(spec).ConfigureAwait(true) is { } full)
        {
            _jobs.Remove(j.Id);
            return No(full);
        }
        if (op == "recycle" && await NotForTheBinAsync(spec).ConfigureAwait(true) is { } stays)
        {
            _jobs.Remove(j.Id);
            return stays;
        }
        if (_stopped) { _jobs.Remove(j.Id); return No(StoppedWords); }

        var args = bin
            ? new JsonObject { ["keys"] = PathsJson(spec.Keys) }
            : new JsonObject { ["op"] = op, ["items"] = FilesOps.ItemsJson(spec), ["dest"] = spec.Dest, ["name"] = spec.Name, ["conflict"] = spec.Conflict };
        args["owner"] = w.Hwnd; args["job"] = j.Id; args["confirmed"] = spec.Confirmed;
        var r = await Send(bin ? "files.recycle." + op : "files.op", args, OpWaitMs).ConfigureAwait(true);
        return r.Ok ? Yes(new JsonObject { ["job"] = j.Id, ["op"] = op }) : NotStarted(j, r, $"the {FilesOps.Label(op)} did not start: ");
    }

    /// <summary>What already has an item's name at the destination, seen before anything changes. An undo leaves those
    /// alone: the copy may have merged into a folder that held the user's own files.</summary>
    async Task SeeWhatIsThereAsync(OpInfo info, FilesSpec spec)
    {
        info.There = await LookAsync(spec.Items.Select(i => FilesOps.Target(spec, i)).OfType<string>().ToArray()).ConfigureAwait(true);
        info.ThereUnknown = info.There == null;
    }

    /// <summary>What is at these paths now (nothing for a path with nothing there); null when the drive did not say in time.</summary>
    async Task<Dictionary<string, FilesPaths.Kind>?> LookAsync(string[] targets)
    {
        var disk = _disk;
        var stop = new CancellationTokenSource();
        var look = Task.Run(() =>
        {
            var there = new Dictionary<string, FilesPaths.Kind>(StringComparer.OrdinalIgnoreCase);
            foreach (string t in targets)
            {
                if (stop.IsCancellationRequested) return null;
                if (disk.Kind(t) is var k && k != FilesPaths.Kind.Gone) there[t] = k;
            }
            return there;
        });
        await Task.WhenAny(look, Task.Delay(TimeSpan.FromMilliseconds(ThereWaitMs), _clock.Time)).ConfigureAwait(true);
        if (look.IsCompletedSuccessfully) return look.Result;
        stop.Cancel();
        return null;
    }

    /// <summary>Why a delete to the Bin may not be sent (FilesBin): Windows would ask about it in a box of its own, and the
    /// operation would hang on that. Mantle never makes a permanent delete of it by itself: the window asks, then sends "delete".</summary>
    async Task<CommandResult?> NotForTheBinAsync(FilesSpec spec)
    {
        var disk = _disk;
        var items = spec.Items.Select(i => i.Src).ToArray();
        var stop = new CancellationTokenSource();
        var look = Task.Run(() => disk.Bin(items, stop.Token));
        await Task.WhenAny(look, Task.Delay(TimeSpan.FromMilliseconds(RoomWaitMs), _clock.Time)).ConfigureAwait(true);
        var v = new FilesBin.Verdict(FilesBin.Why.Unknown, items.Length == 1 ? items[0] : null);
        if (look.IsCompletedSuccessfully) v = look.Result; else stop.Cancel();
        if (v.Fits) return null;
        string why = v.Why.ToString();
        return No(FilesBin.Words(v)!, new JsonObject
        {
            ["refused"] = true, ["needPermanent"] = true, ["why"] = char.ToLowerInvariant(why[0]) + why[1..], ["item"] = v.Item, ["items"] = PathsJson(items),
        });
    }

    /// <summary>Why a replace may not be sent: the copy engine takes the older file away before the new one is written, so
    /// when the drive fills up neither is there (FilesRoom). Nothing is replaced unless all of it is known to fit.</summary>
    async Task<string?> NoRoomAsync(FilesSpec spec)
    {
        var disk = _disk;
        bool move = spec.Op == "move";
        var items = new List<(string, string)>();
        foreach (var it in spec.Items) if (FilesOps.Target(spec, it) is { } to) items.Add((it.Src, to));
        var stop = new CancellationTokenSource();
        var look = Task.Run(() => disk.Room(items, move, stop.Token));
        await Task.WhenAny(look, Task.Delay(TimeSpan.FromMilliseconds(RoomWaitMs), _clock.Time)).ConfigureAwait(true);
        stop.Cancel();
        return (look.IsCompletedSuccessfully ? look.Result : FilesRoom.Answer.Unknown) switch
        {
            FilesRoom.Answer.Fits => null,
            FilesRoom.Answer.Short => FilesOps.NoRoom,
            _ => FilesOps.RoomUnknown,
        };
    }

    static Func<string, bool> WasThere(OpInfo info) => dst =>
    {
        if (info.ThereUnknown) return true;
        if (info.There == null || info.There.Count == 0) return false;
        for (string? p = FilesPaths.Norm(dst); p != null; p = FilesPaths.Parent(p))
            if (info.There.TryGetValue(p, out var k)) return info.Op != "move" || k != FilesPaths.Kind.File;    // a moved FILE is wholly the one moved
        return false;
    };

    /// <summary>Before a restore: the copy engine writes over whatever has the item's name in its old place without asking,
    /// so nothing is restored while something is there (Explorer asks; this says what to do). In a test, only items that
    /// came from inside the sandbox may be restored or purged.</summary>
    async Task<(string? Test, string? NoRoom)> CheckKeysAsync(string op, IReadOnlyList<string> keys)
    {
        if (!_test && op != "restore") return (null, null);
        var r = await Send("files.recycle.list", new JsonObject(), 10000).ConfigureAwait(true);
        if (!r.Ok) return _test ? ($"test mode: the Recycle Bin could not be read to check those items ({r.Error})", null)
                                : (null, $"the Recycle Bin could not be read, so nothing was restored: {r.Error}");
        var from = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Get(r.Result, "items", out var v) && v.ValueKind == JsonValueKind.Array)
            foreach (var x in v.EnumerateArray())
                if (Str(x, "key") is { } k) from[k] = (Str(x, "orig") ?? "").TrimEnd('\\') + "\\" + (Str(x, "n") ?? "");
        var paths = new List<string>();
        foreach (string k in keys)
            if (from.TryGetValue(k, out string? p)) paths.Add(p);
            else if (_test) return ("test mode: an item is not in the Recycle Bin, refused", null);
        if (_test && Guard(paths) is { } no) return (no, null);
        if (op != "restore" || paths.Count == 0) return (null, null);            // gone from the Bin: the engine says so, item by item
        if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Count) return (null, FilesOps.SamePlace);
        var there = await LookAsync(paths.ToArray()).ConfigureAwait(true);
        if (there == null) return (null, "the place they came from did not answer in time, so nothing was restored");
        if (there.ContainsValue(FilesPaths.Kind.Unreachable)) return (null, "the place they came from could not be read, so nothing was restored");
        return there.Count == 0 ? (null, null) : (null, FilesOps.PlaceTaken(paths.Where(there.ContainsKey).Select(FilesPaths.Name).ToArray()));
    }

    async ValueTask<CommandResult> StepAsync(Win w, bool undo)
    {
        var stack = undo ? _undo : _redo;
        if (stack.Count == 0) return No(undo ? "nothing to undo" : "nothing to redo");
        var top = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        var r = await StartOpAsync(w, top.Spec, top, undo).ConfigureAwait(true);
        string? job = Str(r.Result, "job");
        if (job != null) _cutPasted = null;                         // what was cut may be back where it was
        if (job == null) PushStep(stack, top);                      // it did not start: still there to try again
        SendHistory();
        if (!r.Ok || job == null)
            return No($"{top.Label} did not work: {r.Error ?? Str(r.Result, "reason")}", Node(r.Result) as JsonObject ?? new JsonObject());     // what to ask next stays with it
        return Yes(new JsonObject { ["job"] = job, ["label"] = top.Label });
    }

    /// The results as they came, with the skipped ones marked (the window counts by that).
    static JsonArray Marked(JsonArray raw, List<FilesOps.Result> read)
    {
        int i = 0;
        foreach (var n in raw) if (n is JsonObject o && i < read.Count && read[i++].Skipped) o["skipped"] = true;
        return raw;
    }

    /// <summary>An operation ended, or was lost with the helper: what worked becomes undoable, and every window is told.</summary>
    void OpDone(Job j, JsonElement m)
    {
        if (!_jobs.Remove(j.Id) || j.Op is not { } info) return;
        var results = FilesOps.Results(m);
        int done = results.Count(r => r.Ok && !r.Skipped), failed = results.Count(r => !r.Ok && !r.Skipped);
        var back = done == 0 ? null : FilesOps.Inverse(info.Op, results, WasThere(info));
        FilesStep? undo = null;
        if (info.From is { } from)
        {
            // An undo that did something can be redone (and a redo undone again); one that did nothing is still there to try.
            var other = info.Undo ? _redo : _undo;
            if (back is { } b)
            {
                var step = new FilesStep(b.Spec, from.What, b.Count, FilesOps.History(info.Undo ? "Redo" : "Undo", from.What, b.Count));
                PushStep(other, step);
                if (!info.Undo) undo = step;
            }
            else if (done == 0) PushStep(info.Undo ? _undo : _redo, from);
        }
        else
        {
            if (back is { } b)
            {
                string what = FilesOps.Label(info.Op);
                PushStep(_undo, undo = new FilesStep(b.Spec, what, b.Count, FilesOps.History("Undo", what, b.Count)));
            }
            if (done > 0) _redo.Clear();
        }
        // Windows also calls it aborted when files failed and nobody was asked. "Cancelled" would hide them: it is that only
        // when no item broke by itself, or when the user did cancel it.
        bool aborted = Is(m, "aborted") && (Str(m, "reason") == "cancelled" || !results.Any(r => r.Broke && !r.Skipped));
        // an item the user chose to skip is not a failure, though the helper counts one skipped in Windows' own dialog as one
        bool ok = failed == 0 && !aborted && (!IsFalse(m, "ok") || (results.Any(r => r.Skipped) && (Num(m, "hr") ?? 0) >= 0));
        if (info.Op == "move" && _cutPasted != null) foreach (var x in results) if (x is { Ok: true, Skipped: false, Src: { } src }) _cutMoved.Add(src);
        string? note = Str(m, "note");
        if (info.Left > 0) note = FilesOps.LeftOut(info.Left) + (note == null ? "" : ". " + note);
        Push(j.Win, "files.opdone", new JsonObject
        {
            ["job"] = j.Id, ["op"] = info.Op, ["ok"] = ok, ["hr"] = Node(m, "hr"), ["reason"] = ok ? null : Str(m, "reason"),
            ["aborted"] = aborted, ["results"] = Marked(Arr(m, "results"), results), ["undoable"] = undo != null, ["undoLabel"] = undo?.Label,
            ["wasUndo"] = info.From != null && info.Undo, ["wasRedo"] = info.From != null && !info.Undo, ["note"] = note,
        });
        SendHistory();
        var dirs = new HashSet<string>(info.Dirs, StringComparer.OrdinalIgnoreCase);
        foreach (var r in results)
        {
            if (FilesPaths.Parent(FilesPaths.Real(r.Src)) is { } s) dirs.Add(s);
            if (FilesPaths.Parent(FilesPaths.Real(r.Dst)) is { } d) dirs.Add(d);
        }
        if (info.Op is "recycle" or "restore" or "purge" or "delete" or "empty") dirs.Add(FilesPaths.Recycle);
        ToAll("files.changed", new JsonObject { ["dirs"] = PathsJson(dirs) });
        _ctx.Log($"{(info.From == null ? "" : info.Undo ? "undo " : "redo ")}{info.Op}: {done} ok, {failed} failed{(aborted ? ", cancelled" : "")} in {Now() - j.At} ms{(undo != null ? "; undoable" : "")}");
    }
}
