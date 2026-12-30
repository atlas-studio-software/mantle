// FilesOps.cs - the rules of a file operation, with nothing that touches a disk: what a window may ask for, what an
// undo would do, and which paths an operation reaches. Port of lib/features/_files-core.js (cleanSpec, inverseOf,
// historyLabel) and files.js (touched). FilesFeature.Ops.cs runs what these allow.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Mantle.Core.Features.Files.FilesArgs;

namespace Mantle.Core.Features.Files;

/// One thing an operation works on. Dest and Name are its own (a rename-many, or a move being undone).
public sealed record FilesItem(string Src, string? Dest = null, string? Name = null);

public sealed record FilesSpec(string Op)
{
    public IReadOnlyList<FilesItem> Items { get; init; } = Array.Empty<FilesItem>();
    public IReadOnlyList<string> Keys { get; init; } = Array.Empty<string>();
    public string? Dest { get; init; }
    public string? Name { get; init; }
    public string Conflict { get; init; } = "ask";
    public bool Confirmed { get; init; }
}

/// What one Ctrl+Z (or Ctrl+Y) would run, and the words on it.
public sealed record FilesStep(FilesSpec Spec, string What, int Count, string Label);

public static class FilesOps
{
    public const int MaxItems = 100_000, UndoMax = 30;
    public const string TooMany = "that is too many items at once (100,000 at most); select fewer and try again";
    public const string NotPath = "one of the items is not a file or folder Mantle Files can use";
    public const string BadDest = "the destination is not a folder Mantle Files can use";
    /// Some of a paste or a drop had no path this window can use (another app may offer anything).
    public static string LeftOut(int n) => $"{n} {(n == 1 ? "item was" : "items were")} left out: Mantle Files can't use {(n == 1 ? "its path" : "their paths")}";
    public const string SlipWords = "Windows cannot safely change an item whose name, or a folder in its path, ends with a dot or a space; Mantle Files left it alone";
    public const string IntoItself = "a folder cannot be moved or copied into itself";
    public const string AlreadyThere = "they are already in this folder";
    public const string NeedsConfirm = "a permanent delete needs the confirm first";

    public const string SameNames = "two of these items have the same name, so one would take the other's place; choose keep both, or do them one at a time";
    public const string NoRoom = "there is not enough room on that drive for all of it, and what is being replaced would be lost halfway, so nothing was changed; free up some space, or choose keep both";
    public const string RoomUnknown = "Mantle could not make sure in time that all of it fits there, and what is being replaced could be lost halfway, so nothing was changed; choose keep both, or replace fewer items at a time";
    public const string OwnParent = "an item cannot replace the folder it is in; choose keep both";
    public const string SamePlace = "two of these were deleted from the same folder with the same name, so one would take the other's place; restore them one at a time";

    /// Why a restore did not run: something new has the name in the old place.
    public static string PlaceTaken(IReadOnlyList<string> names) => names.Count == 1
        ? $"nothing was restored: something named \"{names[0]}\" is already in the place it came from; rename or move that first"
        : $"nothing was restored: {names.Count} of these have something with the same name in the place they came from (\"{names[0]}\" is one); rename or move those first";

    static readonly string[] Ops = { "copy", "move", "recycle", "delete", "rename", "newfolder", "newfile", "restore", "purge" };
    static readonly string[] Conflicts = { "replace", "keepboth", "skip", "ask" };

    /// What a failure calls it, and what an undo calls it.
    public static string Label(string op) => op switch
    {
        "recycle" => "delete", "delete" or "purge" => "permanent delete", "newfolder" => "new folder", "newfile" => "new file",
        "zip" => "compress", "unzip" => "extract", "empty" => "empty Recycle Bin", _ => op,
    };

    public static string History(string verb, string what, int n) =>
        what is "copy" or "move" or "delete" || n > 1 ? $"{verb} {what} ({n} {(n == 1 ? "item" : "items")})" : $"{verb} {what}";

    /// <summary>One real path, checked against the spelling the caller really gave: Norm keeps "note." as it is, but the
    /// Windows calls behind it would reach "note", another file.</summary>
    public static (string? Path, string? Why) OnePath(string? raw, string why = NotPath)
    {
        if (FilesPaths.Real(raw) is not { } p) return (null, why);
        return FilesPaths.Slips(raw!.TrimStart().Trim('"')) || FilesPaths.Slips(p) ? (null, SlipWords) : (p, null);
    }

    /// <summary>Every entry a real path (else the reason).</summary>
    public static (List<string>? Paths, string? Why) PathList(JsonElement a, string key, int max = MaxItems)
    {
        if (!Get(a, key, out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() == 0) return (null, "nothing selected");
        if (v.GetArrayLength() > max) return (null, max == MaxItems ? TooMany : $"that is too many items at once ({max.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} at most); select fewer and try again");
        var all = new List<string>(v.GetArrayLength());
        foreach (var x in v.EnumerateArray())
        {
            var (p, why) = OnePath(x.ValueKind == JsonValueKind.String ? x.GetString() : null);
            if (p == null) return (null, why);
            all.Add(p);
        }
        return (all, null);
    }

    /// <summary>What a window asked for, as an operation that may run, or the reason it may not.</summary>
    public static (FilesSpec? Spec, string? Why) Clean(JsonElement a)
    {
        string? op = Str(a, "op");
        if (op == null || !Ops.Contains(op)) return (null, "unknown file operation");
        var s = new FilesSpec(op) { Confirmed = Is(a, "confirmed") };
        if (Get(a, "conflict", out var c) && c.ValueKind != JsonValueKind.Null)
        {
            if (Str(a, "conflict") is not { } word || !Conflicts.Contains(word)) return (null, "that is not a choice for a name clash (replace, keep both, skip or ask)");
            s = s with { Conflict = word };
        }
        if (Get(a, "name", out var n) && n.ValueKind != JsonValueKind.Null)
        {
            if (n.ValueKind != JsonValueKind.String) return (null, "a name must be text");
            if (FilesPaths.BadName(n.GetString()) is { } bad) return (null, bad);
            s = s with { Name = n.GetString() };
        }
        if (Get(a, "dest", out var d) && d.ValueKind != JsonValueKind.Null)
        {
            var (p, why) = OnePath(Str(a, "dest"), BadDest);
            if (p == null) return (null, why);
            s = s with { Dest = p };
        }
        switch (op)
        {
            case "restore" or "purge": return Keyed(a, s);
            case "newfolder" or "newfile":
                if (s.Dest == null) return (null, "a new item needs a folder to go in");
                return s.Name == null ? (null, "a name cannot be empty") : (s, null);
        }
        if (!Get(a, "items", out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() == 0) return (null, "nothing selected");
        if (v.GetArrayLength() > MaxItems) return (null, TooMany);
        var items = new List<FilesItem>(v.GetArrayLength());
        bool many = op == "rename" && v[0].ValueKind == JsonValueKind.Object;
        foreach (var x in v.EnumerateArray())
        {
            if (x.ValueKind != (many ? JsonValueKind.Object : JsonValueKind.String)) return (null, NotPath);
            var (p, why) = OnePath(many ? Str(x, "src") : x.GetString());
            if (p == null) return (null, why);
            if (!many) { items.Add(new FilesItem(p)); continue; }
            if (FilesPaths.BadName(Str(x, "name")) is { } bad) return (null, bad);
            items.Add(new FilesItem(p, null, Str(x, "name")));
        }
        s = s with { Items = items };
        return Check(s) is { } no ? (null, no) : (s, null);
    }

    static (FilesSpec?, string?) Keyed(JsonElement a, FilesSpec s)
    {
        if (!Get(a, "keys", out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() == 0) return (null, "no Recycle Bin items given");
        if (v.GetArrayLength() > MaxItems) return (null, TooMany);
        var keys = new List<string>(v.GetArrayLength());
        foreach (var x in v.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.String || x.GetString() is not { Length: >= 1 and <= 1024 } k) return (null, "those Recycle Bin items are not valid; press F5 and try again");
            keys.Add(k);
        }
        s = s with { Keys = keys };
        return Check(s) is { } no ? (null, no) : (s, null);
    }

    /// <summary>The rules that hold for an undo's own operation too.</summary>
    public static string? Check(FilesSpec s)
    {
        if (s.Op is "delete" or "purge" && !s.Confirmed) return NeedsConfirm;
        if (s.Op is "restore" or "purge") return s.Keys.Count == 0 ? "no Recycle Bin items given" : null;
        if (s.Op is "newfolder" or "newfile") return null;
        if (s.Items.Count == 0) return "nothing selected";
        if (s.Op == "rename")
        {
            if (s.Items[0].Name == null) return s.Items.Count != 1 || s.Name == null ? "rename one item at a time, or give each item its own new name" : null;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in s.Items) if (!seen.Add(Target(s, it) ?? "")) return "two items would get the same name";
            return null;
        }
        if (s.Op is not ("copy" or "move")) return s.Items.Any(i => FilesPaths.IsRoot(i.Src)) ? "a whole drive cannot be deleted" : null;
        foreach (var it in s.Items)
        {
            string? dest = it.Dest ?? s.Dest;
            if (dest == null) return "a copy or move needs a folder to go to";
            if (FilesPaths.IsInside(it.Src, dest)) return IntoItself;
        }
        if (s.Conflict is not ("replace" or "skip")) return null;
        // the answer was given for what is in the destination, never for two picked items that would land on each other
        var land = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in s.Items)
        {
            string t = Target(s, it)!;
            if (!land.Add(t)) return SameNames;
            if (s.Conflict == "replace" && !FilesPaths.Same(t, it.Src) && FilesPaths.IsInside(t, it.Src)) return OwnParent;
        }
        return null;
    }

    /// Where this item ends up, when nothing with that name is in the way.
    public static string? Target(FilesSpec s, FilesItem it)
    {
        string? dir = s.Op == "rename" ? FilesPaths.Parent(it.Src) : it.Dest ?? s.Dest;
        return dir == null ? null : FilesPaths.Join(dir, it.Name ?? (s.Op == "rename" ? s.Name : null) ?? FilesPaths.Name(it.Src));
    }

    /// <summary>Every path the operation reads or changes (what the test guard has to allow).</summary>
    public static IEnumerable<string?> Touched(FilesSpec s)
    {
        if (s.Dest != null) yield return s.Dest;
        if (s.Op is "newfolder" or "newfile") { yield return FilesPaths.Join(s.Dest!, s.Name!); yield break; }
        foreach (var it in s.Items)
        {
            yield return it.Src;
            if (it.Dest != null) yield return it.Dest;
            if (s.Op is "copy" or "move" or "rename") yield return Target(s, it);
        }
    }

    /// <summary>An item already in the destination, asked to replace itself or to move to where it is: nothing to do, and
    /// nothing the copy engine should ever be asked to try.</summary>
    public static FilesSpec WithoutSelves(FilesSpec s) => s.Op == "move" || (s.Op == "copy" && s.Conflict == "replace")
        ? s with { Items = s.Items.Where(i => !FilesPaths.Same(i.Src, Target(s, i))).ToArray() } : s;

    /// <summary>One result of a finished operation.</summary>
    public sealed record Result(string? Src, string? Dst, bool Ok, bool Skipped, string? Key, bool Broke = false);

    /// Windows gave this item an error of its own, other than "the user cancelled".
    static bool Broke(JsonElement r) => IsFalse(r, "ok") && Num(r, "hr") is < 0 and >= int.MinValue and var hr && (uint)(int)hr is not (0x80270000 or 0x800704C7 or 0x80004004);

    /// The helper says a skipped item in words only ("skipped", "skipped: already exists") and calls it not ok.
    static bool Skipped(JsonElement r) => IsFalse(r, "ok") && Str(r, "why") is { } w && (w == "skipped" || w.StartsWith("skipped:", StringComparison.Ordinal));

    public static List<Result> Results(JsonElement m)
    {
        var all = new List<Result>();
        if (Get(m, "results", out var v) && v.ValueKind == JsonValueKind.Array)
            foreach (var r in v.EnumerateArray())
                if (r.ValueKind == JsonValueKind.Object) all.Add(new Result(Str(r, "src"), Str(r, "dst"), !IsFalse(r, "ok"), Is(r, "skipped") || Skipped(r), Str(r, "key"), Broke(r)));
        return all;
    }

    /// <summary>What takes a finished operation back, or null when nothing can (a permanent delete). Only what WORKED is
    /// taken back, and <paramref name="there"/> names what was already at the destination: undoing a copy that merged into
    /// a folder must not throw the user's older files in it away, so those are left out.</summary>
    public static (FilesSpec Spec, int Count)? Inverse(string op, IEnumerable<Result> results, Func<string, bool>? there = null)
    {
        var ok = results.Where(r => r.Ok && !r.Skipped).ToList();
        List<FilesItem> Made() => ok.Where(r => r.Dst != null && there?.Invoke(r.Dst) != true).Select(r => new FilesItem(r.Dst!)).ToList();
        (FilesSpec, int)? Of(string o, List<FilesItem> items) => items.Count == 0 ? null : (new FilesSpec(o) { Items = items }, items.Count);
        var both = ok.Where(r => r.Src != null && r.Dst != null && FilesPaths.Real(r.Src) != null).ToList();
        switch (op)
        {
            case "copy" or "newfolder" or "newfile" or "zip" or "unzip" or "restore": return Of("recycle", Made());
            case "move":
                return Of("move", both.Where(r => there?.Invoke(r.Dst!) != true && FilesPaths.Parent(r.Src) != null)
                    .Select(r => new FilesItem(r.Dst!, FilesPaths.Parent(FilesPaths.Norm(r.Src)), FilesPaths.Name(FilesPaths.Norm(r.Src)))).ToList());
            case "rename":
                if (both.Count == 1) return (new FilesSpec("rename") { Items = new[] { new FilesItem(both[0].Dst!) }, Name = FilesPaths.Name(FilesPaths.Norm(both[0].Src)) }, 1);
                return Of("rename", both.Select(r => new FilesItem(r.Dst!, null, FilesPaths.Name(FilesPaths.Norm(r.Src)))).ToList());
            case "recycle":
                var keys = ok.Where(r => !string.IsNullOrEmpty(r.Key)).Select(r => r.Key!).ToArray();
                return keys.Length == 0 ? null : (new FilesSpec("restore") { Keys = keys }, keys.Length);
            default: return null;
        }
    }

    /// The items as the helper takes them: a plain path, or one with its own destination or name.
    public static JsonArray ItemsJson(FilesSpec s)
    {
        var a = new JsonArray();
        foreach (var it in s.Items)
        {
            if (it.Dest == null && it.Name == null) { a.Add((JsonNode?)JsonValue.Create(it.Src)); continue; }
            var o = new JsonObject { ["src"] = it.Src };
            if (it.Dest != null) o["dest"] = it.Dest;
            if (it.Name != null) o["name"] = it.Name;
            a.Add((JsonNode?)o);
        }
        return a;
    }

    /// Two items on one drive or one share: what a plain drag decides move or copy by.
    public static string Volume(string p)
    {
        if (!p.StartsWith(@"\\", StringComparison.Ordinal)) return p[..2].ToUpperInvariant();
        var parts = p[2..].Split('\\');
        return (@"\\" + parts[0] + "\\" + (parts.Length > 1 ? parts[1] : "")).ToUpperInvariant();
    }
}
