using System.Text.Json;

namespace Mantle.Core.Features.Files.Model;

/// <summary>
/// One row of the Files window, the compact shape the listing sends ({ n, d, s, m, c, a }, + p for a search hit, + key/orig/del
/// for a Recycle Bin item). Port of the items ui/files/model.js works on. The window adds <see cref="Loc"/> (the Location
/// column), <see cref="Cloud"/> (inside a cloud folder) and the section fields of Home.
/// </summary>
public sealed class FileItem
{
    public string N = "";
    public bool D;
    public long S;
    /// <summary>modified, created: ms since 1970, 0 when unknown</summary>
    public long M, C;
    /// <summary>Win32 file attributes</summary>
    public int A;
    public string? P, Key, BinKey, Orig, Loc, Hit, Snippet;
    public long Del;
    /// <summary>Cloud: inside a cloud folder. Missing: a pinned folder that is gone.</summary>
    public bool Cloud, Missing;
    /// <summary>A pinned folder on Home: a shortcut. Deleting, renaming or moving the row would do it to the real folder, so nothing does.</summary>
    public bool Pin;
    public string? Grp;
    public int GrpRank;
    string? _nat;

    public string NatKey => _nat ??= FilesModel.NatKey(N);
    /// <summary>What a row is known by across refreshes and re-sorts: the bin key, else the full path, else the name.</summary>
    public string Id => !string.IsNullOrEmpty(Key) ? Key : !string.IsNullOrEmpty(P) ? P : N;
    public bool Hidden => (A & 2) != 0;

    public static FileItem From(JsonElement e) => new()
    {
        N = Str(e, "n") ?? "", D = Truthy(e, "d"), S = Num(e, "s"), M = Num(e, "m"), C = Num(e, "c"), A = (int)Num(e, "a"),
        P = Str(e, "p"), Key = Str(e, "key"), Orig = Str(e, "orig"), Del = Num(e, "del"), Hit = Str(e, "hit"), Snippet = Str(e, "snip"),
    };

    static string? Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static long Num(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number
        ? (v.TryGetInt64(out long l) ? l : (long)v.GetDouble()) : 0;
    static bool Truthy(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v)
        && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.Number && v.GetDouble() != 0));
}
