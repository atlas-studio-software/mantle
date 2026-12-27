using System;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.Core.Data;

namespace Mantle.Core.Features.RamReclaim;

/// <summary>Where the undo record lives. Load and Save THROW when they cannot: no record, no change.</summary>
public interface IRamJournal
{
    /// The entries by piece id; an empty object when there is no file.
    JsonObject Load();
    void Save(JsonObject entries);
}

/// <summary>
/// <c>features\ramreclaim-journal.json</c>: <c>{ v:1, entries: { id: { hive, key, name, type, existed, data, target, at,
/// keptForSignOut?, dryRun? } } }</c>. The SAME file, in the same bytes, as Electron Mantle and tools/ramreclaim-undo.ps1: whoever
/// comes next can put Windows back from it. Entries stay as JSON, so a field this version does not know survives a save.
/// </summary>
public sealed class RamJournal : IRamJournal
{
    public const string FileName = "ramreclaim-journal.json";
    static readonly JsonSerializerOptions Js = new() { WriteIndented = true, IndentSize = 1, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly SafeFile _files;
    public string Path { get; }

    public RamJournal(string dataRoot, SafeFile files)
    {
        Path = System.IO.Path.Combine(dataRoot, "features", FileName);
        _files = files;
    }

    public JsonObject Load()
    {
        string raw;
        try { raw = File.ReadAllText(Path, Encoding.UTF8); }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
        return Parse(raw);
    }

    public void Save(JsonObject entries)
    {
        if (_files.Gate.Refusal(Path) != null) throw new RamRefused("another Mantle is using it");
        if (_files.EnsureFolder(System.IO.Path.GetDirectoryName(Path)!) != null
            || _files.WriteAtomic(Path, Encoding.UTF8.GetBytes(Text(entries)), Path + ".tmp") != null)
            throw new RamRefused("the file could not be saved");
    }

    /// Electron's JSON.stringify(j, null, 1), byte for byte.
    public static string Text(JsonObject entries) => new JsonObject { ["v"] = 1, ["entries"] = entries.DeepClone() }.ToJsonString(Js);

    /// <summary>A record in a shape this Mantle cannot read is an error, not an empty one: taking it for empty would let the
    /// next save throw the originals away.</summary>
    public static JsonObject Parse(string raw)
    {
        if (JsonNode.Parse(raw.TrimStart('\uFEFF')) is not JsonObject root) throw new FormatException();
        var entries = root["entries"];
        if (entries == null) return new();
        return entries is JsonObject o ? (JsonObject)o.DeepClone() : throw new FormatException();
    }

    public static string? Str(JsonObject e, string k) => e[k] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    public static bool True(JsonObject e, string k) => e[k] is JsonValue v && v.TryGetValue(out bool b) && b;
    public static uint? Num(JsonObject e, string k) => e[k] is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && double.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
        && d >= 0 && d <= uint.MaxValue && d == Math.Floor(d) ? (uint)d : null;
}

/// <summary>A test run over a data folder it may not write: its record stays in memory.</summary>
public sealed class DryRamJournal : IRamJournal
{
    JsonObject _j = new();
    public JsonObject Load() => (JsonObject)_j.DeepClone();
    public void Save(JsonObject entries) => _j = (JsonObject)entries.DeepClone();
}
