using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Updates;

/// <summary>What Mantle wrote down before it started its installer (pending.json).</summary>
public sealed partial record UpdatePending(string Id, string From, string To, string Tag, long At)
{
    [GeneratedRegex(@"^[0-9a-f]{16}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sixteen();

    public string ToText() => new JsonObject { ["id"] = Id, ["from"] = From, ["to"] = To, ["tag"] = Tag, ["at"] = At }.ToJsonString();

    /// null: it is not one Mantle wrote.
    public static UpdatePending? Read(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var o = doc.RootElement;
            string? Text(string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return o.ValueKind == JsonValueKind.Object && Text("id") is { } id && Sixteen().IsMatch(id)
                && Text("from") is { } from && UpdateVersion.Parse(from) is not null && Text("to") is { } to && UpdateVersion.Parse(to) is not null
                && Text("tag") is { } tag && UpdateVersion.SafeTag(tag) && o.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt64(out long ms)
                ? new(id, from, to, tag, ms) : null;
        }
        catch (JsonException) { return null; }
    }
}

public enum UpdateOutcome
{
    /// Nothing was under way.
    Nothing,
    /// The installer may still be at work: look again. Nothing may be cleared, and no other update may begin.
    Waiting,
    Updated, RolledBack, Refused, Broken,
    /// It ended with no result, as when the power went.
    CutOff,
}

/// <summary>What became of the update that was under way when this Mantle started. Only reads: saying it, and clearing the
/// folder, is <see cref="UpdatesFeature"/>'s work.</summary>
/// <param name="Why">The installer's reason, for Refused and Broken.</param>
/// <param name="Mine">This copy is the new one, so it is the one that has to say it is up.</param>
/// <param name="Left">There are files of it in the folder.</param>
public sealed partial record UpdateAfter(UpdateOutcome Kind, UpdatePending? Was = null, string? Why = null, bool Mine = false, bool Left = false)
{
    /// The installer is given this long; then no result means there will be none.
    public static readonly TimeSpan Over = TimeSpan.FromMinutes(10);
    const int MaxWhy = 200;

    [GeneratedRegex(@"[A-Za-z]:[\\/]|\\\\|://", RegexOptions.CultureInvariant)]
    private static partial Regex PathOrLink();

    /// <summary>Reads the disk: never on the host or a UI thread.</summary>
    /// <exception cref="IOException">The folder could not be read.</exception>
    public static UpdateAfter Read(IUpdateFolder folder, string version, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (folder.Read(UpdateFolder.Pending) is not { } text) return new(UpdateOutcome.Nothing);
        if (UpdatePending.Read(text) is not { } p) return new(UpdateOutcome.Nothing, Left: true);
        bool mine = Same(p.To, version), old = Same(p.From, version);
        string? result = folder.Read(UpdateFolder.ResultOf(p.Id))?.Trim();
        UpdateAfter Is(UpdateOutcome kind, string? why = null) => new(kind, p, why, mine, true);
        // Neither the old version nor the new one, or the new one after a failure: somebody ran an installer by hand since then.
        UpdateAfter Failed(UpdateOutcome kind, string? why = null) => old ? Is(kind, why) : Is(UpdateOutcome.Nothing);

        if (result == "ok") return mine ? Is(UpdateOutcome.Updated) : Is(UpdateOutcome.Nothing);
        if (result == "rolled-back") return Failed(UpdateOutcome.RolledBack);
        if (Reason(result, "refused:") is { } refused) return Failed(UpdateOutcome.Refused, refused);
        if (Reason(result, "broken:") is { } broken) return Failed(UpdateOutcome.Broken, broken);

        // No result (yet). A clock that was put back must not make this wait for ever, so the time counts both ways.
        bool over = Math.Abs(nowMs - p.At) > Over.TotalMilliseconds;
        // The new copy says itself that it is up. With that said and no installer left to add its "ok", the power went after the swap: it is in place.
        if (mine) return Is(over && folder.Read(UpdateFolder.UpOf(p.Id)) is not null ? UpdateOutcome.Updated : UpdateOutcome.Waiting);
        return over ? Failed(UpdateOutcome.CutOff) : Is(UpdateOutcome.Waiting);
    }

    static bool Same(string a, string b) => UpdateVersion.Parse(a) is { } x && UpdateVersion.Parse(b) is { } y && x.CompareTo(y) == 0;

    /// The installer's words, one line and never a path or a link.
    static string? Reason(string? result, string kind)
    {
        if (result is null || !result.StartsWith(kind, StringComparison.Ordinal)) return null;
        string why = new string(result[kind.Length..].Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        return why.Length is 0 or > MaxWhy || PathOrLink().IsMatch(why) ? "the installer gave no usable reason" : why;
    }
}
