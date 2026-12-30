using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Mantle.Core.Platform;
using static Mantle.Core.Features.GameMode.GameModeJson;

namespace Mantle.Core.Features.GameMode;

/// <summary>One thing game mode changed: what was there before, and what it set. Put back only while it is still <paramref name="Set"/>.</summary>
public sealed record GameChanged(string Kind, string Slot, string Was, string Set)
{
    public string Id => Kind + "|" + Slot;
}

/// <summary>What the restore file held. <paramref name="Unreadable"/>: why it could not be used; <paramref name="Note"/>: what an
/// older Mantle left in it that this one does not put back.</summary>
public sealed record GameRestoreRead(IReadOnlyList<GameChanged> Items, string? Unreadable = null, string? KeptAs = null, string? Note = null);

/// <summary>
/// The restore file: written BEFORE a change, dropped once everything is back, read at the next start after a crash.
/// It holds settings only, never a game's name. An unreadable one is kept aside, never deleted.
/// </summary>
public sealed class GameRestoreFile(string path, SafeFile? files, Func<long> nowMs, Action<string> log)
{
    const int Version = 2;
    const string Refused = "Windows would not let Mantle change its restore file";

    /// Words for the screen; what Windows called it goes to the log.
    string? Say(string? code) { if (code is null) return null; log($"the restore file: {code}"); return Refused; }

    public string Path { get; } = path;

    /// <summary>Null when it is on disk, else why not.</summary>
    public string? Save(IReadOnlyList<GameChanged> items)
    {
        if (items.Count == 0) return Drop();
        var o = new JsonObject
        {
            ["v"] = Version, ["at"] = nowMs(),
            ["items"] = new JsonArray(items.Select(i => (JsonNode?)new JsonObject { ["kind"] = i.Kind, ["slot"] = i.Slot, ["was"] = i.Was, ["set"] = i.Set }).ToArray()),
        };
        var bytes = Encoding.UTF8.GetBytes(o.ToJsonString());
        if (files is not null) return Say(files.WriteAtomic(Path, bytes, Path + ".tmp"));
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllBytes(Path + ".tmp", bytes);
            File.Move(Path + ".tmp", Path, true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return PlatformWords.Why(e); }
    }

    /// <summary>Null when the file is gone, else why not.</summary>
    public string? Drop()
    {
        if (!File.Exists(Path)) return null;
        if (files is not null) return Say(files.Remove(Path));
        try { File.Delete(Path); return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return PlatformWords.Why(e); }
    }

    public GameRestoreRead Read()
    {
        if (!File.Exists(Path)) return new([]);
        string text;
        // one that cannot be opened stays where it is: the next start tries again
        try { text = File.ReadAllText(Path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new([], PlatformWords.Why(e)); }
        try { return Parse(text); }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or ArgumentException) { return Aside("its contents are damaged"); }
    }

    GameRestoreRead Parse(string text)
    {
        if (JsonNode.Parse(text) is not JsonObject o) return Aside("its contents are damaged");
        var items = new List<GameChanged>();
        switch (Int(o["v"]))
        {
            case Version when o["items"] is JsonArray a:
                foreach (var n in a)
                {
                    if (n is not JsonObject i || Str(i["kind"]) is not { } kind || Str(i["slot"]) is not { } slot || Str(i["was"]) is not { Length: > 0 } was || Str(i["set"]) is not { Length: > 0 } set)
                        return Aside("its contents are damaged");
                    if (GameKinds.Find(kind) is null) return Aside("it holds a setting this version of Mantle does not know");
                    items.Add(new(kind, slot, was, set));
                }
                return new(items);
            case 1:   // the game mode before this one: its power values are put back the same way
                if (o["power"] is JsonObject power)
                    foreach (var slot in new[] { "ac", "battery" })
                        if (power[slot] is JsonObject p && Str(p["was"]) is { Length: > 0 } was && Str(p["set"]) is { Length: > 0 } set)
                            items.Add(new(GameKinds.Power.Key, slot, was, set));
                var left = new List<string>();
                if (o["saver"] is JsonObject) left.Add("Energy saver's turn-on level was changed by an older version of Mantle; check it in Settings > System > Power & battery");
                if (o["procs"] is JsonArray { Count: > 0 }) left.Add("apps an older version of Mantle slowed go back to normal when they restart");
                return new(items, Note: left.Count == 0 ? null : string.Join("; ", left));
            default: return Aside("another version of Mantle wrote it");
        }
    }

    GameRestoreRead Aside(string why)
    {
        var aside = Path + ".unreadable";
        if (File.Exists(aside)) aside += "-" + nowMs();
        string? not;
        if (files is not null) not = Say(files.MoveAside(Path, aside));
        else
        {
            try { File.Move(Path, aside); not = null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { not = PlatformWords.Why(e); }
        }
        return new([], why, not is null ? System.IO.Path.GetFileName(aside) : null);
    }
}
