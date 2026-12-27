using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Mantle.Core.Features.Switcher;

namespace Mantle.Core.Features.TaskView;

/// <summary>One window of this desktop, as <c>taskview.list</c> gave it.</summary>
public sealed record TaskViewWindow(string Hwnd, string Title, bool Minimized, bool Hung, string? Desktop);

/// <summary>A window on another desktop: only its title and where it is (its picture is never asked for).</summary>
public sealed record TaskViewOther(string Hwnd, string Title, string? Desktop);

/// <summary>One virtual desktop. <c>Named</c>: the user gave it its name.</summary>
public sealed record TaskViewDesk(string Id, string Name, bool Named);

/// <summary>The desktops as Windows gave them: <c>Ok</c> readable, <c>CanWrite</c> changeable, each with its reason when not.</summary>
public sealed record TaskViewDesks(bool Ok, string? Reason, bool CanWrite, string? WriteReason, string? Current,
    IReadOnlyList<TaskViewDesk> List, string? WindowsReason = null);

/// <summary>
/// The answer of the sidecar's <c>taskview.list</c>, read once (lib/features/taskview.js payloadOf). Never throws: a
/// part that is missing or of the wrong kind reads as absent. <c>Monitor</c> is the display Task View belongs on, in
/// physical pixels. PURE.
/// </summary>
public sealed record TaskViewList(IReadOnlyList<TaskViewWindow> Windows, TaskViewDesks? Desktops,
    IReadOnlyList<TaskViewOther> Others, PhysRect? Monitor)
{
    /// <summary>What is drawn when the list could not be read: no windows, and the reason in both places it is missing.</summary>
    public static TaskViewList Failed(string why) => new(Array.Empty<TaskViewWindow>(),
        new TaskViewDesks(false, why, false, why, null, Array.Empty<TaskViewDesk>()), Array.Empty<TaskViewOther>(), null);

    public static TaskViewList Parse(JsonElement r)
    {
        var windows = Items(r, "list").Where(e => Id(e, "hwnd") is not null)
            .Select(e => new TaskViewWindow(Id(e, "hwnd")!, Text(e, "title") ?? "", True(e, "minimized"), True(e, "hung"), Text(e, "desktop"))).ToArray();
        var others = Items(r, "others").Where(e => Id(e, "hwnd") is not null)
            .Select(e => new TaskViewOther(Id(e, "hwnd")!, Text(e, "title") ?? "", Text(e, "desktop"))).ToArray();
        TaskViewDesks? desks = null;
        if (Prop(r, "desktops") is { ValueKind: JsonValueKind.Object } d)
        {
            var list = Items(d, "list").Where(e => Id(e, "id") is not null)
                .Select((e, i) => new TaskViewDesk(Id(e, "id")!, Text(e, "name") is { Length: > 0 } n ? n : $"Desktop {i + 1}", True(e, "named"))).ToArray();
            desks = new TaskViewDesks(True(d, "ok"), Text(d, "reason"), True(d, "canWrite"), Text(d, "writeReason"), Text(d, "current"), list, Text(d, "windowsReason"));
        }
        return new TaskViewList(windows, desks, others, Mon(r));
    }

    /// <summary>
    /// What a person can see of it (listKey()), to tell whether a fresh list differs from the last one that was drawn.
    /// Each text goes in with its length, so no title can read as the join of two others.
    /// </summary>
    public string Key()
    {
        var b = new StringBuilder();
        void T(string? s) { if (s is null) b.Append("-;"); else b.Append(s.Length).Append(':').Append(s).Append(';'); }
        void F(bool v) => b.Append(v ? '1' : '0');
        foreach (var w in Windows) { T(w.Hwnd); T(w.Title); F(w.Minimized); F(w.Hung); T(w.Desktop); }
        b.Append('|');
        if (Desktops is { } d)
        {
            F(d.Ok); F(d.CanWrite); T(d.Reason); T(d.WriteReason); T(d.Current); T(d.WindowsReason);
            foreach (var k in d.List) { T(k.Id); T(k.Name); F(k.Named); }
        }
        b.Append('|');
        foreach (var o in Others) { T(o.Hwnd); T(o.Title); T(o.Desktop); }
        return b.ToString();
    }

    static JsonElement? Prop(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) ? v : null;
    static IEnumerable<JsonElement> Items(JsonElement e, string k) => Prop(e, k) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : Enumerable.Empty<JsonElement>();
    static string? Text(JsonElement e, string k) => Prop(e, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    static string? Id(JsonElement e, string k) => Prop(e, k) is { } v ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null : null;
    static bool True(JsonElement e, string k) => Prop(e, k) is { ValueKind: JsonValueKind.True };

    static PhysRect? Mon(JsonElement r)
    {
        var v = Items(r, "mon").Select(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out int n) ? (int?)n : null).ToArray();
        return v.Length == 4 && v.All(x => x is not null) && v[2] > v[0] && v[3] > v[1]
            ? new PhysRect(v[0]!.Value, v[1]!.Value, v[2]!.Value - v[0]!.Value, v[3]!.Value - v[1]!.Value) : null;
    }
}

/// <summary>What the surface is told (<c>taskview.update</c>): a new list for this session. <c>Moved</c>: re-place the window by its Monitor first.</summary>
public sealed record TaskViewUpdate(long Seq, TaskViewList List);

/// <summary>What the surface is told (<c>taskview.notice</c>): words for the screen. <c>Info</c>: nothing failed, so no "Could not do that."</summary>
public sealed record TaskViewNotice(long Seq, string Text, bool Info = false);
