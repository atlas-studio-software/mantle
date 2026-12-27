using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

using Look = Mantle.Core.Features.Settings.Kit.Look;
using static NetworkParts;

/// What the input pages (mouse, touchpad, keyboard, pen) share: one read, one write, and rows by the sidecar's key.
public static class DeviceParts
{
    /// Every value the mouse, touchpad, keyboard and pen pages show, in one answer.
    public static Read Input => Read.Verb("input", "devinput.get", 6000);

    /// <summary>For rows that come out of an answer (<see cref="GroupDef.Live"/>) under a row that already says a failed read: this one is
    /// always there, so the page draws nothing in their place instead of saying the failure a second time.</summary>
    public static Read Always => new("always", _ => Task.FromResult(Reading.Good(default)));

    public static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// One value. The keys have a dot in them, so a path would not find them.
    public static Val Value(Readings r, string key, bool touchpad = false)
        => r["input"].At(touchpad ? "touchpad.values" : "values").Body is { ValueKind: System.Text.Json.JsonValueKind.Object } o && o.TryGetProperty(key, out var v) ? Val.Of(v) : default;

    /// Why a value is not there: Windows' own reason for that one, or that it was not reported.
    static string Missing(Readings r, string key) => r["input"].List("problems").Select(p => p.Value("").Text).FirstOrDefault(p => p != null && p.StartsWith(key, StringComparison.Ordinal))
        ?? "Windows did not report this value";

    /// <summary>The look of one input row. A value Windows did not report locks only its own row. When the whole read failed the page's
    /// first row says so and the others are not drawn (<paramref name="lead"/> = this row says it).</summary>
    public static Look Row(Readings r, string key, Func<Val, Look>? look = null, bool touchpad = false, string? lead = null)
    {
        var d = r["input"];
        if (d.IsWaiting) return new Look { Disabled = true };
        if (!d.Ok) return lead != null ? Look.Off($"{lead} could not be read: {d.Reason}") : Look.Hide;
        if (touchpad && !d.Yes("touchpad.present")) return Look.Hide;
        var v = Value(r, key, touchpad);
        return v.IsNone ? Look.Off(Missing(r, key)) : look?.Invoke(v) ?? Look.Of(v);
    }

    public static Write Set(string key, Func<Val, Val>? to = null, Func<Val, Val>? from = null) => Write.Verb("devinput.set",
        v => new() { ["key"] = key, ["value"] = (to == null ? v : to(v)).Node }, r => from == null ? r.Value("now") : from(r.Value("now")), 6000) with { Reads = ["input"] };
}
