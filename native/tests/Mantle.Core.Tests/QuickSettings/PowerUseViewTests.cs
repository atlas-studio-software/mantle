using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Features.Usage;
using Xunit;

namespace Mantle.Core.Tests.QuickSettings;

/// <summary>The words and numbers of "Power use" in quick settings (ui/bar/qs-power.test.js), from the answers' shapes.</summary>
public class PowerUseViewTests
{
    static JsonObject J(string s) => (JsonObject)JsonNode.Parse(s)!;
    static JsonObject With(JsonObject o, string over) { foreach (var (k, v) in J(over)) o[k] = v?.DeepClone(); return o; }

    const string PcRest = """{"key":"pc-rest","kind":"pc-rest","name":"Screen and the rest of the PC","path":null,"share":0.36,"mw":2800,"why":null}""";
    static PowerNowTab Now(string over) => PowerUseView.Now(With(J("""
        {"ok":true,"at":1,"windowMs":2000,"chip":{"pkgMw":4100,"coresMw":3000,"gfxMw":200,"why":null},"caption":"Estimated.","notes":[],
         "rows":[{"key":"a","kind":"app","name":"Example Editor","path":"C:\\a.exe","share":0.34,"mw":2600,"why":null},
                 {"key":"b","kind":"app","name":"Example Player","path":"C:\\b.exe","share":0.12,"mw":null,"why":null},
                 {"key":"windows","kind":"windows","name":"Windows","path":null,"share":0.08,"mw":600,"why":null},
                 {"key":"chip-rest","kind":"chip-rest","name":"Rest of the processor","path":null,"share":0.1,"mw":800,"why":null},
        """ + PcRest + "]}"), over));

    [Theory]
    [InlineData(7800d, "7.8 W")]
    [InlineData(18000d, "18 W")]
    [InlineData(200d, "0.2 W")]
    [InlineData(9960d, "10 W")]
    [InlineData(30d, "<0.1 W")]
    [InlineData(0d, "0 W")]
    [InlineData(null, "")]
    public void Watts_are_short(double? mw, string said) => Assert.Equal(said, PowerUseView.Watts(mw));

    [Theory]
    [InlineData(0.34, "34 %")]
    [InlineData(0.001, "<1 %")]
    [InlineData(1.2, "100 %")]
    [InlineData(0d, "0 %")]
    [InlineData(null, "")]
    public void A_share_is_a_whole_percent(double? share, string said) => Assert.Equal(said, PowerUseView.Pct(share));

    [Theory]
    [InlineData(13200d, "about 3 h 40 min left")]
    [InlineData(7200d, "about 2 h left")]
    [InlineData(1500d, "about 25 min left")]
    [InlineData(0d, "")]
    [InlineData(null, "")]
    public void The_time_left_is_said_or_left_out(double? s, string said) => Assert.Equal(said, PowerUseView.TimeLeft(s));

    [Theory]
    [InlineData(12.34, "12 Wh")]
    [InlineData(9d, "9.0 Wh")]
    [InlineData(0.01, "<0.1 Wh")]
    public void Energy_is_short(double? wh, string said) => Assert.Equal(said, PowerUseView.Wh(wh));

    [Fact]
    public void On_battery_the_whole_draw_leads_and_every_row_has_its_words()
    {
        var v = Now("""{"source":"battery","shareOf":"pc","battery":{"percent":60,"charging":false,"secondsLeft":13200},"total":{"mw":7800,"why":null}}""");
        Assert.Equal((PowerUseKind.Ok, "7.8 W", "On battery · about 3 h 40 min left", ""), (v.Kind, v.Big, v.Line, v.Sub));
        Assert.Equal(("Processor 4.1 W · Graphics 0.2 W", false, "Share of the whole PC’s draw", "Estimated."), (v.Chip, v.ChipIsWhy, v.ShareOf, v.Caption));
        Assert.Equal(("Example Editor", "34 %", "~2.6 W", 0.34), (v.Rows[0].Name, v.Rows[0].Pct, v.Rows[0].Amount, v.Rows[0].Share));
        Assert.Equal(("12 %", ""), (v.Rows[1].Pct, v.Rows[1].Amount));
        Assert.Equal(["app", "app", "windows", "chip-rest", "pc-rest"], v.Rows.Select(r => r.Kind));
        Assert.Equal("Example Editor, 34 %, ~2.6 W", v.Rows[0].Said);
        Assert.DoesNotMatch(new Regex(@"null|NaN|usage\.|mw\b|pkg|\.exe", RegexOptions.IgnoreCase), string.Join(" ", v.Rows.Select(r => r.Said)) + v.Big + v.Line + v.Chip + v.ShareOf);
    }

    [Theory]
    [InlineData("""{"source":"battery","battery":{},"total":{"mw":null,"why":"not yet"}}""", "On battery", "Total draw not available: not yet")]
    [InlineData("""{"source":"ac","battery":{"charging":true,"chargeMw":18000},"total":{"mw":null}}""", "Charging at 18 W", UsageWords.OnMains)]
    [InlineData("""{"source":"ac","battery":{"charging":true,"chargeMw":null},"total":{}}""", "Plugged in, charging", UsageWords.OnMains)]
    [InlineData("""{"source":"ac","battery":{"charging":false},"total":{}}""", "Plugged in, not charging", UsageWords.OnMains)]
    [InlineData("""{"source":"nobattery","battery":{},"total":{"mw":null,"why":"This PC has no battery"}}""", UsageWords.NoBattery, "")]
    [InlineData("""{"source":"unknown","battery":{"why":"access denied"},"total":{}}""", "Power source not known", "access denied")]
    [InlineData("""{}""", "Power source not known", "")]
    public void Without_the_whole_draw_the_reason_stands_there(string over, string line, string sub)
    {
        var v = Now(over);
        Assert.Equal((PowerUseKind.Ok, "", line, sub), (v.Kind, v.Big, v.Line, v.Sub));
    }

    [Fact]
    public void A_row_that_was_not_measured_says_why_instead_of_a_share()
    {
        var v = Now("""{"rows":[{"key":"pc-rest","kind":"pc-rest","name":"Screen","share":null,"mw":5,"why":"Not while plugged in"},{"key":"x","kind":"app","share":null}]}""");
        Assert.Equal((null, "", "", "Not while plugged in"), (v.Rows[0].Share, v.Rows[0].Pct, v.Rows[0].Amount, v.Rows[0].Why));
        Assert.Equal(("An app", "Not measured"), (v.Rows[1].Name, v.Rows[1].Why));
    }

    [Theory]
    [InlineData("""{"chip":{"pkgMw":null,"why":"No counters here"},"shareOf":"cpu"}""", "No counters here", "Share of processor time (power not measurable here)")]
    [InlineData("""{"chip":{"pkgMw":null,"gfxMw":null,"why":null},"shareOf":"chip"}""", "The processor’s power was not measured this time", "Share of the processor’s power")]
    [InlineData("""{"chip":null}""", "The processor’s power was not measured this time", "")]
    public void Without_power_counters_the_reason_takes_the_processors_line(string over, string chip, string of)
    {
        var v = Now(over);
        Assert.Equal((chip, true, of), (v.Chip, v.ChipIsWhy, v.ShareOf));
    }

    [Fact]
    public void The_estimate_is_named_even_without_a_caption_and_blank_notes_are_dropped()
    {
        var v = Now("""{"caption":"","notes":["A note","",null]}""");
        Assert.Equal(UsageWords.Caption, v.Caption);
        Assert.Equal(["A note"], v.Notes);
        Assert.Equal(UsageWords.Caption, PowerUseView.Now(null).Caption);
        Assert.Equal(UsageWords.Caption, PowerUseView.History(null).Caption);
    }

    [Theory]
    [InlineData("""{"ok":false,"off":true,"reason":"It is off"}""", PowerUseKind.Off, "It is off")]
    [InlineData("""{"ok":false,"off":true}""", PowerUseKind.Off, UsageFeature.Off)]
    [InlineData("""{"ok":false,"reason":"the helper is away"}""", PowerUseKind.Error, "the helper is away")]
    [InlineData("""{"ok":false}""", PowerUseKind.Error, PowerUseView.NoReason)]
    [InlineData("null", PowerUseKind.Error, PowerUseView.NoReason)]
    public void A_failed_read_is_worded(string reply, PowerUseKind kind, string why)
    {
        var r = JsonNode.Parse(reply) as JsonObject;
        var (n, h) = (PowerUseView.Now(r), PowerUseView.History(r));
        Assert.Equal((kind, why, kind, why), (n.Kind, n.Why, h.Kind, h.Why));
        string off = "Power use is switched off";
        Assert.Equal(kind == PowerUseKind.Off ? (off, off) : ("Could not read power use", "Could not read power history"), (n.Title, h.Title));
    }

    // ------------------------------------------------------------------ history

    static readonly long T0 = new DateTimeOffset(2026, 11, 18, 9, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
    static string H(int i, string rest) => $"{{\"t\":{T0 + i * 3600_000L},{rest}}}";
    static JsonObject Hist() => J($$"""
        {"ok":true,"range":"today","shareOf":"chip","empty":false,"emptyWhy":null,"caption":"Estimated.","notes":[],
         "hours":[{{H(0, "\"chipWh\":4.2,\"totalWh\":null,\"power\":\"ac\",\"covered\":1")}},{{H(1, "\"chipWh\":2.0,\"totalWh\":6.5,\"power\":\"battery\",\"covered\":1")}},
                  {{H(2, "\"chipWh\":1.0,\"totalWh\":2.5,\"power\":\"mixed\",\"covered\":0.5")}},{{H(3, "\"chipWh\":0,\"totalWh\":9,\"power\":\"ac\",\"covered\":0")}}],
         "rows":[{"key":"a","kind":"app","name":"Example","path":"C:\\a.exe","share":0.3,"wh":0.8},{"key":"windows","kind":"windows","name":"Windows","path":null,"share":0.1,"wh":null}],
         "totals":{"chipWh":7.2,"totalWh":null,"totalWhy":"Only on battery"} }
        """);
    static PowerHistoryTab History(string over = "{}") => PowerUseView.History(With(Hist(), over), TimeZoneInfo.Utc);

    [Fact]
    public void The_hours_are_columns_to_the_tallest()
    {
        var v = History();
        Assert.Equal((PowerUseKind.Ok, 4, true, true), (v.Kind, v.Bars.Count, v.AnyTotal, v.AnyPart));
        Assert.Equal(1, v.Bars[1].TotalHigh, 9);
        Assert.Equal(4.2 / 6.5, v.Bars[0].ChipHigh, 9);
        Assert.Equal([null, 6.5, 2.5, null], v.Bars.Select(b => b.TotalWh));            // on mains a total is not believed
        Assert.Equal([(false, false), (false, false), (true, false), (true, true)], v.Bars.Select(b => (b.Part, b.None)));
        Assert.Equal(["9 am", "10 am", "11 am", "12 pm"], v.Bars.Select(b => b.Label));
        Assert.Equal([true, false, false, true], v.Bars.Select(b => b.Tick));             // the first, the last and every sixth
        Assert.Equal([false, false, false, true], v.Bars.Select(b => b.Sixth));
        Assert.Equal(["9 am: processor 4.2 Wh", "10 am: processor 2.0 Wh, whole PC 6.5 Wh", "11 am: processor 1.0 Wh, whole PC 2.5 Wh (partly recorded)", "12 pm: processor 0 Wh (not recorded)"],
            v.Bars.Select(b => b.Tip));
    }

    [Fact]
    public void A_few_hours_without_a_sixth_one_still_name_the_first_and_the_last()
    {
        string Hour(int i) => H(i, "\"chipWh\":1,\"power\":\"ac\",\"covered\":1");
        Assert.Equal([true, false, true], History("{\"hours\":[" + Hour(-1) + "," + Hour(0) + "," + Hour(1) + "]}").Bars.Select(b => b.Tick));   // 8, 9, 10
        Assert.Equal([true], History("{\"hours\":[" + Hour(0) + "]}").Bars.Select(b => b.Tick));
    }

    [Fact]
    public void Hour_names_never_touch_and_the_sixth_ones_go_first()
    {
        static IReadOnlyList<bool> Shown(params (double Left, double Width, bool Sixth)[] names) => PowerUseView.NamesShown(names);
        Assert.Equal([false, true, true], Shown((0, 20, false), (25, 20, true), (100, 20, false)));   // 5 px from a sixth one
        Assert.Equal([true, true, true], Shown((0, 20, false), (26, 20, true), (100, 20, false)));    // 6 px is enough
        Assert.Equal([true, true, false], Shown((0, 20, false), (60, 20, true), (85, 20, false)));    // the last one gives way too
        Assert.Equal([true, false], Shown((0, 20, false), (22, 20, false)));                          // two bars close together: the first
        Assert.Equal([false, true, true], Shown((0, 20, false), (10, 20, true), (36, 20, false)));    // a hidden first one is in nobody's way
        Assert.Equal([true], Shown((0, 20, false)));
        Assert.Empty(Shown());
    }

    [Fact]
    public void The_chart_is_said_in_words()
    {
        var v = History();
        Assert.Equal("Most between 9 am and 10 am, 4.2 Wh", v.Busiest);
        Assert.Equal("Processor power by hour, 9 am to 12 pm. The whole PC’s draw is shown for 2 hours on battery. 2 hours were only partly recorded.", v.ChartMore);
        var still = History("{\"hours\":[" + H(14, "\"chipWh\":0,\"power\":\"ac\",\"covered\":1") + "]}");
        Assert.Equal(("The processor used almost nothing", 0d), (still.Busiest, still.Bars[0].ChipHigh));
        Assert.Equal("Most between 11 pm and 12 am, 2.0 Wh", History("{\"hours\":[" + H(14, "\"chipWh\":2,\"power\":\"ac\",\"covered\":1") + "]}").Busiest);
    }

    [Fact]
    public void The_totals_and_the_rows_have_their_words()
    {
        var v = History();
        Assert.Equal(("Processor 7.2 Wh", "Only on battery", "Share of the processor’s power", ""), (v.Totals, v.TotalsWhy, v.ShareOf, v.PerAppWhy));
        Assert.Equal(("30 %", "~0.8 Wh", "10 %", ""), (v.Rows[0].Pct, v.Rows[0].Amount, v.Rows[1].Pct, v.Rows[1].Amount));
        v = History("""{"totals":{"chipWh":7.2,"totalWh":9}}""");
        Assert.Equal(("Processor 7.2 Wh · Whole PC 9.0 Wh", ""), (v.Totals, v.TotalsWhy));
        Assert.Equal(("Processor not measured", UsageWords.OnMains), (History("""{"totals":null}""").Totals, History("""{"totals":null}""").TotalsWhy));
    }

    [Fact]
    public void Without_screen_time_the_apps_are_one_row_and_the_reason_is_there()
    {
        var v = History("""{"perAppWhy":"Only while Screen time is on","rows":[{"key":"apps","kind":"apps","name":"Apps and Windows","share":0.6,"wh":1.2}]}""");
        Assert.Equal("Only while Screen time is on", v.PerAppWhy);
        Assert.Equal(("apps", "Apps and Windows", "~1.2 Wh"), (v.Rows.Single().Kind, v.Rows.Single().Name, v.Rows.Single().Amount));
    }

    [Theory]
    [InlineData("""{"ok":true,"hours":[],"empty":true,"emptyWhy":"Power use is off"}""", "Power use is off")]
    [InlineData("""{"ok":true,"hours":[],"empty":true}""", PowerUseView.NoHistory)]
    [InlineData("""{"ok":true}""", PowerUseView.NoHistory)]
    public void Nothing_recorded_says_so(string reply, string why)
    {
        var v = PowerUseView.History(J(reply));
        Assert.Equal((PowerUseKind.Empty, "No power history", why), (v.Kind, v.Title, v.Why));
    }

    [Theory]
    [InlineData("""{"ok":true,"cleared":12}""", true, "Power history cleared: 12 readings")]
    [InlineData("""{"ok":true,"cleared":1}""", true, "Power history cleared: 1 reading")]
    [InlineData("""{"ok":true,"cleared":0}""", true, "There was no power history to clear")]
    [InlineData("""{"ok":true}""", true, "Power history cleared")]
    [InlineData("""{"ok":false,"reason":"a file is in use"}""", false, "Nothing was cleared: a file is in use")]
    [InlineData("null", false, "Nothing was cleared: no answer came back")]
    public void Clearing_says_what_went(string reply, bool ok, string said) => Assert.Equal((ok, said), PowerUseView.Cleared(JsonNode.Parse(reply) as JsonObject));

    [Theory]
    [InlineData("""{"ok":true,"on":true,"power":true}""", true, false, PowerUseView.RowSub)]
    [InlineData("""{"ok":true,"on":true,"power":false}""", false, false, PowerUseView.RowSub)]
    [InlineData("""{"ok":true,"on":false,"power":true,"off":true}""", false, false, PowerUseView.RowSub)]
    [InlineData("""{"ok":false,"off":true,"reason":"off"}""", false, false, PowerUseView.RowSub)]
    [InlineData("""{"ok":false,"reason":"Mantle is closing"}""", true, true, "Could not check if it is on: Mantle is closing")]
    [InlineData("null", true, true, "Could not check if it is on: Mantle gave no reason")]
    public void The_row_is_there_while_it_is_on(string state, bool show, bool bad, string sub) => Assert.Equal((show, bad, sub), PowerUseView.Row(JsonNode.Parse(state) as JsonObject));
}
