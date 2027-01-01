using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>A row's value: on/off, a number, words, or nothing yet. Made by assignment (<c>Val v = 5;</c>).</summary>
public readonly record struct Val(object? Raw)
{
    public static implicit operator Val(bool v) => new(v);
    public static implicit operator Val(double v) => new(v);
    public static implicit operator Val(int v) => new((double)v);
    public static implicit operator Val(string? v) => new(v);

    public bool IsNone => Raw == null;
    /// True only for a true on/off value.
    public bool On => Raw is true;
    public double? Number => Raw as double?;
    public string? Text => Raw as string;
    /// For a sidecar or command argument. A whole number is written as one (60, never 60.0).
    public JsonNode? Node => Raw switch
    {
        bool b => JsonValue.Create(b),
        double d when d == Math.Floor(d) && Math.Abs(d) < 9e15 => JsonValue.Create((long)d),
        double d => JsonValue.Create(d),
        string s => JsonValue.Create(s),
        _ => null,
    };
    public override string ToString() => Raw switch { null => "", bool b => b ? "On" : "Off", double d => d.ToString(CultureInfo.InvariantCulture), _ => (string)Raw };

    public static Val Of(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.String => e.GetString(),
        _ => default,
    };
}

/// <summary>One answer from Windows or from Mantle: a read's result, or a part of it. Paths are dotted
/// (<c>r.Num("settings.sleep.ac.value")</c>); a missing part is false, null or an empty list, never a throw. The path "" is the answer itself (an item of a list of words).</summary>
public sealed record Reading(bool Ok, string? Reason, JsonElement Body)
{
    /// The read has not answered yet.
    public static readonly Reading Waiting = new(false, null, default);
    public bool IsWaiting => !Ok && Reason == null;
    public static Reading Fail(string reason) => new(false, string.IsNullOrWhiteSpace(reason) ? "no answer" : reason, default);
    /// The body is taken off its JsonDocument (free when it already is), so a reading may be kept for ever.
    public static Reading Good(JsonElement body) => new(true, null, Own(body));
    static JsonElement Own(JsonElement e) => e.ValueKind == JsonValueKind.Undefined ? e : e.Clone();

    /// A command's or verb's body: <c>ok:false</c> in it is a failure with its reason.
    public static Reading Of(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object) return Good(body);
        if (!body.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.False) return Good(body);
        var why = Str(body, "reason") ?? Str(body, "error") ?? "it said no without a reason";
        return new Reading(false, why, Own(body));   // the body stays: a refusal may carry needsAdmin or cancelled
    }

    static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    JsonElement Find(string path)
    {
        var at = Body;
        if (path.Length > 0) foreach (var k in path.Split('.'))
            if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(k, out at)) return default;
        return at;
    }

    /// The part at a path, as a reading of its own.
    public Reading At(string path) => this with { Body = Find(path) };
    public bool Has(string path) => Find(path).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
    public Val Value(string path) => Val.Of(Find(path));
    /// Exactly true. <see cref="No"/> is exactly false, so "not said" is neither.
    public bool Yes(string path) => Find(path).ValueKind == JsonValueKind.True;
    public bool No(string path) => Find(path).ValueKind == JsonValueKind.False;
    public double? Num(string path) => Value(path).Number;
    public string? Text(string path) => Value(path).Text;
    public IReadOnlyList<Reading> List(string path)
        => Find(path) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().Select(e => this with { Body = e.Clone() }).ToArray() : Array.Empty<Reading>();
}

/// <summary>How a change ended. <see cref="Value"/> is what Windows has now (null = what was asked for).</summary>
public sealed record Answer(bool Ok, string? Reason = null)
{
    public Val? Value { get; init; }
    /// A quiet line under the row after a change that took.
    public string? Note { get; init; }
    /// A test run: nothing was changed.
    public bool DryRun { get; init; }
    /// The person said no to the administrator prompt.
    public bool Cancelled { get; init; }
    /// Nothing changed, so nothing is read again (a question asked first, "Keep").
    public bool Same { get; init; }
    /// Where the window goes once it took (a list's "Properties" goes to the rows it filled in).
    public Place? Go { get; init; }

    public static readonly Answer Done = new(true);
    public static Answer Now(Val value, string? note = null) => new(true) { Value = value, Note = note };
    public static Answer No(string reason) => new(false, reason);
    /// The list's item is not there any more: said on the list itself, because the next read takes the item's own line away.
    public bool Gone { get; init; }
}

public enum Tone { None, Info, Ok, Warn, Bad }

public sealed record Option(Val Value, string Label)
{
    public string? Help { get; init; }
}

/// <summary>How a row looks for the readings there are now. A null member leaves that part as it is, except
/// <see cref="Disabled"/>, <see cref="Reason"/>, <see cref="Info"/> and <see cref="Hidden"/>, which are always taken.</summary>
public sealed record Look
{
    public Val? Value { get; init; }
    public bool Disabled { get; init; }
    /// Why the row cannot be used, in plain words (drawn under it).
    public string? Reason { get; init; }
    /// A quiet line under the row that is not a problem.
    public string? Info { get; init; }
    /// The same, but only while the row has no answer of its own to say ("Cleared 6 days" first, then "Nothing is kept yet").
    public string? Idle { get; init; }
    public bool Hidden { get; init; }
    public string? Label { get; init; }
    public string? Help { get; init; }
    /// A button's words ("Start test" becomes "Stop").
    public string? Text { get; init; }
    /// What the button says while a press on it is being done ("Updating…"); null = its own words stay.
    public string? Working { get; init; }
    public Tone? Tone { get; init; }
    public IReadOnlyList<Option>? Options { get; init; }
    public IReadOnlyList<ListItem>? Items { get; init; }
    /// What an empty list says now ("No app matches ..."); null = the row's own <see cref="ListRow.Empty"/>.
    public string? Empty { get; init; }
    /// What a named kind draws (displays, wallpapers, fonts, themes, a picture, a countdown).
    public RowData? Data { get; init; }

    public static Look Of(Val value) => new() { Value = value };
    public static Look Off(string reason) => new() { Disabled = true, Reason = reason };
    public static readonly Look Hide = new() { Hidden = true };
}
