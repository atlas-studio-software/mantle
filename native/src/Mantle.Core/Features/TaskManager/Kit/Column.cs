using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.TaskManager.Kit;

/// The sum at the top of a column: the text, its tooltip, and whether it is high enough to be lit.
public sealed record Total(string? Text, string? Tip = null, bool High = false)
{
    /// Not measured: a dash with the reason, never a nought and never a blank.
    public static Total None(string why) => new("—", why);
}

/// A small picture in a cell (SVG path data on a 16 x 16 grid), with its tooltip.
public sealed record Mark(string Icon, string Tip);

/// <summary>One column. A number column has <see cref="Value"/> and <see cref="Format"/>; a text column has
/// <see cref="Words"/>. Null from either shows a dash, with <see cref="Why"/> as its tooltip.</summary>
public sealed record Column<T>(string Id, string Title) where T : class
{
    /// The width it starts with. For the one <see cref="Flex"/> column: the least it may have.
    public double Width { get; init; } = 90;
    /// The same in a narrow window (under 720 px). 0 = no difference.
    public double Narrow { get; init; }
    /// Takes the room that is left over. One column per table: the name.
    public bool Flex { get; init; }
    public bool Shown { get; init; } = true;
    /// Always there, and the chooser does not list it.
    public bool Fixed { get; init; }
    /// False = shown and hidden by the page itself, never by the chooser.
    public bool Listed { get; init; } = true;
    /// The header's tooltip. Null = the title.
    public string? Tip { get; init; }
    /// The part of the header menu it sits in ("GPU"). Null = the menu itself.
    public string? Menu { get; init; }

    public Func<T, double?>? Value { get; init; }
    public Func<double, string?>? Format { get; init; }
    public Func<T, string?>? Words { get; init; }
    /// What a text column sorts by, when that is not what it says.
    public Func<T, string?>? By { get; init; }
    /// Why there is no value. An empty string leaves the cell blank, with no dash.
    public Func<T, string?>? Why { get; init; }
    /// The cell's tooltip when it has a value.
    public Func<T, string?>? CellTip { get; init; }
    public Func<T, Mark?>? Mark { get; init; }
    /// 0 (cold) to 5. Use <see cref="Fmt.Heat"/>.
    public Func<T, int>? Heat { get; init; }
    public Func<Total?>? Total { get; init; }

    /// Numbers sit on the right and sort biggest first.
    public bool Number => Value is not null;
}

/// <summary>What is drawn at the top of one column.</summary>
public sealed record Head(string Id, string Title, string Tip, double Width, bool Flex, bool Number, int Sorted, Total? Total)
{
    /// <summary>The whole tooltip. A name cut off by its column (<paramref name="cut"/>) stands first when the tooltip does not begin with it.</summary>
    public string TipFor(bool cut)
    {
        string tip = cut && !Tip.StartsWith(Title, StringComparison.Ordinal) ? Tip.Length > 0 ? Title + "\n" + Tip : Title : Tip;
        return Total?.Tip is { } t ? tip + "\n" + t : tip;
    }
}

/// <summary>What the person chose for one table: columns, widths, sort. Saved as <c>tbl.&lt;id&gt;</c>.</summary>
public sealed record TableSave(IReadOnlyList<string>? Shown, IReadOnlyDictionary<string, double> Widths, string? SortBy, int SortDir)
{
    public static TableSave None { get; } = new(null, new Dictionary<string, double>(), null, 0);

    public static TableSave Read(JsonNode? node)
    {
        if (node is not JsonObject o) return None;
        List<string>? shown = null;
        if (o["vis"] is JsonArray vis) shown = vis.Select(Text).OfType<string>().ToList();
        var widths = new Dictionary<string, double>(StringComparer.Ordinal);
        if (o["w"] is JsonObject w)
            foreach (var (id, v) in w)
                if (Number(v) is { } px && px is >= 20 and <= 4000) widths[id] = px;
        var sort = o["sort"] as JsonObject;
        return new TableSave(shown, widths, Text(sort?["by"]), Number(sort?["dir"]) is { } d ? (int)d : 0);
    }

    public JsonObject Write()
    {
        var o = new JsonObject();
        if (Shown is not null) o["vis"] = new JsonArray(Shown.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
        var w = new JsonObject();
        foreach (var (id, px) in Widths) w[id] = px;
        o["w"] = w;
        if (SortBy is not null) o["sort"] = new JsonObject { ["by"] = SortBy, ["dir"] = SortDir };
        return o;
    }

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static double? Number(JsonNode? n) => n is not JsonValue v ? null
        : v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : v.TryGetValue<int>(out var i) ? i : null;
}
