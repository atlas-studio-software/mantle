using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Sections;
using Mantle.Core.Features.Usage;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>What a tab of the Power use view has to show: numbers, nothing recorded yet, the feature off, or a failed read.</summary>
public enum PowerUseKind { Ok, Empty, Off, Error }

/// <summary>One line of the list. Share is 0..1, null when it could not be measured (Why says so then). Path is for the
/// icon alone: it is never shown, logged or put in a name.</summary>
public sealed record PowerUseRow(string Key, string Kind, string Name, string? Path, double? Share, string Pct, string Amount, string Why)
{
    public bool IsApp => Kind == "app";
    /// The line as one sentence for UI Automation: "An app, 34 %, ~2.6 W".
    public string Said => string.Join(", ", new[] { Name, Pct, Amount, Why }.Where(s => s.Length > 0));
}

/// <summary>The Now tab. Title and Why are the words of a state that is not Ok.</summary>
public sealed record PowerNowTab(PowerUseKind Kind, string Title, string Why, string Big, string Line, string Sub, string Chip, bool ChipIsWhy,
    string ShareOf, IReadOnlyList<PowerUseRow> Rows, string Caption, IReadOnlyList<string> Notes);

/// <summary>One hour. The heights are 0..1 of the tallest; TotalWh is null where Windows did not report the whole PC.
/// Tick: the hour is named under the chart when there is room (NamesShown); Sixth: it is one of the every-sixth hours, which go first.</summary>
public sealed record PowerUseBar(string Label, double ChipWh, double? TotalWh, double ChipHigh, double TotalHigh, bool Part, bool None, string Tip, bool Tick, bool Sixth);

/// <summary>The Today and Last 24 h tabs. Busiest is the chart's name, ChartMore what else it shows.</summary>
public sealed record PowerHistoryTab(PowerUseKind Kind, string Title, string Why, IReadOnlyList<PowerUseBar> Bars, bool AnyTotal, bool AnyPart, string Busiest, string ChartMore,
    string Totals, string TotalsWhy, string ShareOf, string PerAppWhy, IReadOnlyList<PowerUseRow> Rows, string Caption, IReadOnlyList<string> Notes);

/// <summary>
/// "Power use" in quick settings, the pure half (ui/bar/qs-power.js): the answers of usage.state, usage.power.now,
/// usage.power.history and usage.power.clear as the words and numbers the view draws. Per-app numbers are estimates: they
/// carry a "~", and the caption under every tab says so. Every failure has words; nothing is ever an empty view.
/// </summary>
public static class PowerUseView
{
    /// Now is read again this long after each answer, only while it is on screen.
    public const int PollMs = 2000;
    public const string View = "power", Name = "Power use", RowSub = "What is using power", Reading = "Reading…",
        NoReason = "Mantle gave no reason.", NoHistory = "No history yet: Mantle records every 5 minutes",
        Clear = "Clear power history…", ClearTip = "Deletes every power reading kept on this PC", ClearAsk = "Clear all power history?",
        ClearAskWhy = "Every reading kept on this PC is deleted. This can’t be undone.", ClearKeep = "Keep it", ClearYes = "Clear history", Clearing = "Clearing…",
        KeyChip = "Processor", KeyTotal = "Whole PC (on battery)", KeyPart = "Lighter: partly recorded";

    /// The tabs: the id, the label, and the range usage.power.history is asked for (null: Now).
    public static readonly IReadOnlyList<(string Id, string Label, string? Range)> Tabs = [("now", "Now", null), ("today", "Today", "today"), ("24h", "Last 24 h", "24h")];

    // ------------------------------------------------------------------ numbers

    static string Or(string? s, string otherwise) => string.IsNullOrWhiteSpace(s) ? otherwise : s.Trim();
    static string Str(JsonNode? n) => Or(QsParts.Str(n), "");
    static double? Num(JsonNode? n) => QsParts.Num(n) is { } d && double.IsFinite(d) ? d : null;
    static double Round(double x) => Math.Floor(x + 0.5);
    static string Dec(double v) => Round(v * 10) / 10 >= 10 ? Round(v).ToString("0", CultureInfo.InvariantCulture) : (Round(v * 10) / 10).ToString("0.0", CultureInfo.InvariantCulture);
    static string Amount(double? v, string unit) => v is not { } x ? "" : x <= 0 ? "0 " + unit : x < 0.05 ? "<0.1 " + unit : Dec(x) + " " + unit;
    static string About(string s) => s.Length > 0 ? "~" + s : "";

    /// 7800 mW = "7.8 W", 18000 = "18 W", 40 = "&lt;0.1 W".
    public static string Watts(double? mw) => Amount(mw / 1000, "W");
    public static string Wh(double? wh) => Amount(wh, "Wh");
    /// 0.34 = "34 %", a sliver = "&lt;1 %".
    public static string Pct(double? share) => share is not { } s ? "" : s <= 0 ? "0 %" : s < 0.005 ? "<1 %"
        : Round(Math.Min(1, s) * 100).ToString("0", CultureInfo.InvariantCulture) + " %";

    /// 13200 = "about 3 h 40 min left"; "" when Windows does not know.
    public static string TimeLeft(double? seconds)
    {
        if (seconds is not { } s || s <= 0) return "";
        long m = (long)Math.Max(1, Round(s / 60));
        return m < 60 ? $"about {m} min left" : $"about {m / 60} h{(m % 60 > 0 ? $" {m % 60} min" : "")} left";
    }

    static string ShareWords(JsonNode? of) => Str(of) switch {
        "pc" => "Share of the whole PC’s draw",
        "chip" => "Share of the processor’s power",
        "cpu" => "Share of processor time (power not measurable here)",
        _ => "",
    };

    // ------------------------------------------------------------------ the parts both kinds of tab share

    static (PowerUseKind Kind, string Title, string Why) Failed(JsonObject? r, string what) => QsParts.IsTrue(r?["off"])
        ? (PowerUseKind.Off, "Power use is switched off", Or(QsParts.Str(r?["reason"]), UsageFeature.Off))
        : (PowerUseKind.Error, "Could not read " + what, Or(QsParts.Str(r?["reason"]), NoReason));

    static IReadOnlyList<string> Notes(JsonObject r) => (r["notes"] as JsonArray ?? []).Select(Str).Where(s => s.Length > 0).ToArray();
    static string Caption(JsonObject? r) => Or(QsParts.Str(r?["caption"]), UsageWords.Caption);

    static IReadOnlyList<PowerUseRow> Rows(JsonObject r, Func<JsonObject, string> amount) => (r["rows"] as JsonArray ?? []).OfType<JsonObject>().Select(x => {
        string kind = Or(QsParts.Str(x["kind"]), "app"), name = Or(QsParts.Str(x["name"]), kind == "app" ? "An app" : "Other");
        double? share = Num(x["share"]) is { } s ? Math.Clamp(s, 0, 1) : null;
        return new PowerUseRow(Or(QsParts.Str(x["key"]), name), kind, name, Str(x["path"]) is { Length: > 0 } p ? p : null, share,
            Pct(share), share == null ? "" : amount(x), share == null ? Or(QsParts.Str(x["why"]), "Not measured") : "");
    }).DistinctBy(x => x.Key).ToArray();

    /// <summary>The row in the panel, from usage.state: there while the feature and its power half are on. A state that could
    /// not be read shows the row with the reason; switched off is the user's choice, so no row.</summary>
    public static (bool Show, bool Bad, string Sub) Row(JsonObject? state) => state == null || !QsParts.IsOk(state) && !QsParts.IsTrue(state["off"])
        ? (true, true, "Could not check if it is on: " + Or(QsParts.Str(state?["reason"]), "Mantle gave no reason"))
        : (QsParts.IsTrue(state["on"]) && QsParts.IsTrue(state["power"]), false, RowSub);

    // ------------------------------------------------------------------ Now

    static (string Text, bool Why) ChipLine(JsonObject? chip)
    {
        if (Str(chip?["why"]) is { Length: > 0 } why) return (why, true);
        string[] parts = [.. new[] { ("Processor ", Watts(Num(chip?["pkgMw"]))), ("Graphics ", Watts(Num(chip?["gfxMw"]))) }.Where(p => p.Item2.Length > 0).Select(p => p.Item1 + p.Item2)];
        return parts.Length > 0 ? (string.Join(" · ", parts), false) : ("The processor’s power was not measured this time", true);
    }

    /// <summary>usage.power.now's answer (null: none came) as the Now tab.</summary>
    public static PowerNowTab Now(JsonObject? r)
    {
        if (r == null || !QsParts.IsOk(r)) {
            var (kind, title, why) = Failed(r, "power use");
            return new(kind, title, why, "", "", "", "", false, "", [], Caption(null), []);
        }
        JsonObject? bat = r["battery"] as JsonObject, total = r["total"] as JsonObject;
        string big = Watts(Num(total?["mw"])), totalWhy = Str(total?["why"]), line, sub = "";
        switch (Str(r["source"])) {
            case "battery":
                string left = TimeLeft(Num(bat?["secondsLeft"]));
                line = "On battery" + (left.Length > 0 ? " · " + left : "");
                if (big.Length == 0) sub = "Total draw not available" + (totalWhy.Length > 0 ? ": " + totalWhy : "");
                break;
            case "ac":
                line = !QsParts.IsTrue(bat?["charging"]) ? "Plugged in, not charging" : Num(bat?["chargeMw"]) is > 0 and var mw ? "Charging at " + Watts(mw) : "Plugged in, charging";
                if (big.Length == 0) sub = UsageWords.OnMains;
                break;
            case "nobattery":
                line = UsageWords.NoBattery;
                if (big.Length == 0 && totalWhy != line) sub = totalWhy;
                break;
            default:
                line = "Power source not known";
                sub = Or(QsParts.Str(bat?["why"]), totalWhy);
                break;
        }
        var (chip, isWhy) = ChipLine(r["chip"] as JsonObject);
        return new(PowerUseKind.Ok, "", "", big, line, sub, chip, isWhy, ShareWords(r["shareOf"]), Rows(r, x => About(Watts(Num(x["mw"])))), Caption(r), Notes(r));
    }

    // ------------------------------------------------------------------ Today and Last 24 h

    static string Hours(int n) => n == 1 ? "1 hour" : n + " hours";

    /// <summary>usage.power.history's answer (null: none came) as the Today or Last 24 h tab.</summary>
    public static PowerHistoryTab History(JsonObject? r, TimeZoneInfo? zone = null)
    {
        PowerHistoryTab Bare(PowerUseKind kind, string title, string why, IReadOnlyList<string> notes) =>
            new(kind, title, why, [], false, false, "", "", "", "", "", "", [], Caption(r), notes);
        if (r == null || !QsParts.IsOk(r)) { var (kind, title, why) = Failed(r, "power history"); return Bare(kind, title, why, []); }
        var hours = (r["hours"] as JsonArray ?? []).OfType<JsonObject>().Where(h => Num(h["t"]) is not null).ToArray();
        if (QsParts.IsTrue(r["empty"]) || hours.Length == 0) return Bare(PowerUseKind.Empty, "No power history", Or(QsParts.Str(r["emptyWhy"]), NoHistory), Notes(r));

        var read = hours.Select(h => (At: TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds((long)Num(h["t"])!.Value), zone ?? TimeZoneInfo.Local),
            Chip: Math.Max(0, Num(h["chipWh"]) ?? 0), Total: Str(h["power"]) != "ac" && Num(h["totalWh"]) is { } w ? Math.Max(0, w) : (double?)null,
            Covered: Math.Clamp(Num(h["covered"]) ?? 0, 0, 1))).ToArray();
        double max = read.Max(h => Math.Max(h.Chip, h.Total ?? 0));
        double High(double wh) => max > 0 ? wh / max : 0;
        static string At(DateTimeOffset t) => ScreenTimeWords.Hour(t.Hour);
        var bars = read.Select((h, i) => new PowerUseBar(At(h.At), h.Chip, h.Total, High(h.Chip), High(h.Total ?? 0), h.Covered < 1, h.Covered <= 0,
            $"{At(h.At)}: processor {Wh(h.Chip)}{(h.Total is { } t ? ", whole PC " + Wh(t) : "")}{(h.Covered <= 0 ? " (not recorded)" : h.Covered < 1 ? " (partly recorded)" : "")}",
            i == 0 || i == read.Length - 1 || h.At.Hour % 6 == 0, h.At.Hour % 6 == 0)).ToArray();

        int onBattery = read.Count(h => h.Total != null), part = read.Count(h => h.Covered < 1);
        var top = read.MaxBy(h => h.Chip);
        string more = "Processor power by hour, " + bars[0].Label + " to " + bars[^1].Label + "."
            + (onBattery > 0 ? $" The whole PC’s draw is shown for {Hours(onBattery)} on battery." : "") + (part > 0 ? $" {Hours(part)} {(part == 1 ? "was" : "were")} only partly recorded." : "");
        var totals = r["totals"] as JsonObject;
        double? whole = Num(totals?["totalWh"]);
        return new(PowerUseKind.Ok, "", "", bars, onBattery > 0, part > 0,
            top.Chip > 0 ? $"Most between {At(top.At)} and {ScreenTimeWords.Hour((top.At.Hour + 1) % 24)}, {Wh(top.Chip)}" : "The processor used almost nothing", more,
            "Processor " + Or(Wh(Num(totals?["chipWh"])), "not measured") + (whole != null ? " · Whole PC " + Wh(whole) : ""),
            whole != null ? "" : Or(QsParts.Str(totals?["totalWhy"]), UsageWords.OnMains),
            ShareWords(r["shareOf"]), Str(r["perAppWhy"]), Rows(r, x => About(Wh(Num(x["wh"])))), Caption(r), Notes(r));
    }

    /// <summary>The least room between two hour names under the chart, in px.</summary>
    public const double NameGap = 6;

    /// <summary>Which hour names stand under the chart, so that no two touch: the every-sixth hours first, then the others from the left where there is room.</summary>
    public static IReadOnlyList<bool> NamesShown(IReadOnlyList<(double Left, double Width, bool Sixth)> names)
    {
        var shown = new bool[names.Count];
        foreach (int i in Enumerable.Range(0, names.Count).OrderByDescending(i => names[i].Sixth))
            shown[i] = !names.Where((n, j) => shown[j] && n.Left < names[i].Left + names[i].Width + NameGap && names[i].Left < n.Left + n.Width + NameGap).Any();
        return shown;
    }

    /// <summary>usage.power.clear's answer in words.</summary>
    public static (bool Ok, string Said) Cleared(JsonObject? r) => r == null || !QsParts.IsTrue(r["ok"])
        ? (false, "Nothing was cleared: " + Or(QsParts.Str(r?["reason"]), "no answer came back"))
        : (true, Num(r["cleared"]) switch {
            null => "Power history cleared",
            <= 0 => "There was no power history to clear",
            1 => "Power history cleared: 1 reading",
            { } n => $"Power history cleared: {n.ToString("0", CultureInfo.InvariantCulture)} readings",
        });
}
