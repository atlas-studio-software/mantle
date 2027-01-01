using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Settings;

using Mantle.Core.Features.Settings.Kit;   // here, not above: Look and Mantle are namespaces further out

/// <summary>
/// A section with every kind of row, for the window's own tests: the App adds it only in a <c>--test</c> run with
/// <c>MANTLE_SETTINGS_TEST_PAGES=1</c>, so no person ever sees it. Its made-up things (<c>x.*</c>) live in memory
/// (<see cref="Road"/>); its Mantle switches and options are the real commands on the test profile.
/// </summary>
public static class SettingsTestPages
{
    public const string Section = "kinds";
    /// The refusal the test looks for in the row.
    public const string Refusal = "the made-up device said no";

    static Write Set(string key) => Write.Verb("x.set", v => new() { [key] = v.Node });
    static Look? Of(Readings r, string key) => Look.Of(r["x"].Value(key));
    static Reading Option(Readings r, string feature, string key) =>
        r["mantle"].List("features").FirstOrDefault(f => f.Text("name") == feature)?.List("options").FirstOrDefault(o => o.Text("key") == key) ?? Reading.Waiting;
    static bool Enabled(Readings r, string feature) => r["mantle"].List("features").FirstOrDefault(f => f.Text("name") == feature)?.Yes("enabled") == true;

    static readonly Read X = Read.Verb("x", "x.get");
    static readonly Read OfMantle = Read.Command("mantle", "settings.mantle") with { On = ["settings.changed"] };

    static PageDef Rows() => new("rows", "Every kind of row")
    {
        Order = 10, Icon = "settings", Help = "Switches, choices, sliders, words", Reads = [X, OfMantle, Read.Prefs("saved")],
        Groups =
        [
            new("Switches",
                new ToggleRow("ex.toggle", "Hide the pointer while typing") { From = "x", Help = "It comes back when the mouse moves", Keywords = "cursor", Show = r => Of(r, "hide"), Write = Set("hide") },
                new ToggleRow("ex.refuse", "A switch that is refused") { From = "x", Show = r => Of(r, "refuse"), Write = Set("refuse") },
                new ToggleRow("ex.pref", "Show hidden ones") { From = "saved", Show = r => Look.Of(r["saved"].Value("hidden")), Write = Write.Pref("hidden") },
                new ToggleRow("ex.off", "A switch this PC cannot use") { From = "x", Show = _ => Look.Off("No pen on this PC") },
                new ToggleRow("ex.admin", "Hibernation")
                { From = "x", Show = r => Of(r, "hibernation"), Write = Write.Elevated("system.hibernate", "turn hibernation on or off", v => new() { ["on"] = v.On }) }),
            new("Values",
                new ChoiceRow("ex.choice", "Primary button") { From = "x", Options = [new("left", "Left"), new("right", "Right")], Show = r => Of(r, "button"), Write = Set("button") },
                new ChoiceRow("ex.many", "Pointer scheme")
                { From = "x", Options = [new("a", "Plain"), new("b", "Plain, large"), new("c", "Plain, extra large"), new("d", "Inverted"), new("e", "Inverted, large")], Show = r => Of(r, "scheme"), Write = Set("scheme") },
                new SliderRow("ex.slider", "Volume") { From = "x", Keywords = "loudness", Max = 100, Unit = "%", Live = true, Show = r => Of(r, "volume"), Write = Set("volume") },
                new NumberRow("ex.number", "Lines to scroll") { From = "x", Min = 1, Max = 100, Show = r => Of(r, "lines"), Write = Set("lines") },
                new TextRow("ex.text", "Name") { From = "x", Placeholder = "This PC", Show = r => Of(r, "name"), Write = Set("name") },
                new FolderRow("ex.folder", "Save to") { From = "x", Show = r => Of(r, "folder"), Write = Set("folder") }),
            new("Words and buttons",
                new StatusRow("ex.status", "Pen") { From = "x", Show = _ => new Look { Value = "Connected", Tone = Tone.Ok } },
                new StatusRow("ex.used", "Example drive") { From = "x", Show = _ => new Look { Value = "58 GB free of 100 GB", Data = new UsedBar(0.42) } },
                new NoteRow("ex.note", "Changes count from the next sign-in"),
                new ButtonRow("ex.button", "Forget everything")
                { Text = "Reset", Tone = Tone.Bad, Confirm = new("Yes, reset", "It cannot be undone. Press again to confirm."), From = "x", Show = r => new Look { Info = r["x"].Num("resets") is > 0 and { } n ? $"Reset {n}" : null }, Write = Write.Verb("x.reset", _ => []) },
                new ButtonRow("ex.go", "Pictures and lists") { Text = "Open", Go = new(Section, "pictures", "ex.fonts") },
                new ButtonRow("ex.windows", "Windows' own page") { Text = "Open", Windows = "ms-settings:about" },
                new ButtonRow("ex.start", "Try other display settings") { From = "x", Text = "Try", Write = Write.Verb("x.start", _ => []) },
                new KeepRow("ex.keep", "Keep these display settings?")
                { From = "x", Show = r => new Look { Data = r["x"].Text("token") is { } t ? new PendingData(t, r["x"].Num("leftMs") ?? 0) : null },
                  Keep = t => Write.Verb("x.keep", _ => new() { ["token"] = t }), Back = t => Write.Verb("x.back", _ => new() { ["token"] = t }) }),
            new("Mantle",
                new ToggleRow("ex.feature", "Run") { From = "mantle", Show = r => Look.Of(Enabled(r, "run")), Write = Write.Feature("run") },
                new ChoiceRow("ex.shotmode", "Screenshots start in")
                { From = "mantle", Options = [new("rect", "Rectangle"), new("window", "Window"), new("full", "Full screen")], Show = r => Look.Of(Option(r, "screenshot", "mode").Value("value")), Write = Write.FeatureOption("screenshot", "mode") },
                new ToggleRow("ex.shotsave", "Also save every screenshot") { From = "mantle", Show = r => Look.Of(Option(r, "screenshot", "autoSave").Value("value")), Write = Write.FeatureOption("screenshot", "autoSave") },
                new ChoiceRow("ex.fps", "Frame rate")
                { From = "mantle", Options = [new(30, "30"), new(60, "60")], Show = r => Look.Of(Option(r, "screenrec", "fps").Value("value")), Write = Write.FeatureOption("screenrec", "fps") }),
        ],
    };

    static PageDef Pictures() => new("pictures", "Pictures and lists")
    {
        Order = 20, Icon = "image", Help = "Screens, wallpapers, fonts, devices", Reads = [X, Read.Verb("nets", "x.nets")],
        Groups =
        [
            new("Lists",
                new ListRow("ex.list", "Known devices")
                { From = "x", Empty = "No devices yet",
                  Show = r => new Look { Items = r["x"].List("devices").Select(d => new ListItem(d.Text("id")!, d.Text("name")!) { Actions = [new("remove", "Remove") { Confirm = new("Yes, remove", "Press again to remove it") }] }).ToArray() },
                  Act = (item, _) => Write.Verb("x.remove", _ => new() { ["id"] = item.Key }) },
                new ListRow("ex.nets", "Networks")
                { From = "nets", Show = r => new Look { Items = r["nets"].List("nets").Select(n => new ListItem(n.Text("id")!, n.Text("name")!)
                    { Value = n.Text("state"), Actions = [new("open", "Connect") { Opens = true }], Rows = _ => Join(n.Text("id")!) }).ToArray() } }),
            new("Columns",
                new ColumnsRow("ex.columns", "Example week")
                { From = "x", Write = Write.Keep(), Show = _ => new Look { Value = "tue", Data = new ColumnsData(
                  [new("mon", "Mon", "Monday, 2 h", 1, "2 h"), new("tue", "Tue", "Tuesday, 1 h", 0.5, "1 h"), new("wed", "Wed", "Wednesday, 0 min", 0, "0 min")]) } },
                new ColumnsRow("ex.shown", "Example day")
                { From = "x", Help = "Most in the morning", Show = _ => new Look { Data = new ColumnsData([new("0", "12 am", "12 am, 0 min", 0), new("1", "", "1 am, 30 min", 1), new("2", "", "2 am, 3 min", 0.1)]) } }),
            new("Pictures",
                new DisplayMapRow("ex.map", "Arrange your displays")
                { From = "x", Show = r => new Look { Value = "a", Data = new DisplayMapData([new("a", "1", 0, 0, 1920, 1080, true), new("b", "2", r["x"].Num("bx") ?? 1920, r["x"].Num("by") ?? 0, 1920, 1080, false)]) },
                  Write = Write.Keep(), Arrange = (key, x, y) => Write.Verb("x.place", _ => new() { ["key"] = key, ["x"] = x, ["y"] = y }) },
                new WallpaperGridRow("ex.walls", "Wallpapers")
                { From = "x", Shuffle = Write.Verb("x.shuffle", v => new() { ["category"] = v.Node }), Write = Set("wallpaper"),
                  Show = r => new Look { Value = r["x"].Value("wallpaper"), Data = new TilesData(
                  [
                      new("dunes", "Dunes") { Category = "Nature", Credit = "A. Person", Colours = ["#C9A26B", "#7D5A34"] },
                      new("lake", "Lake") { Category = "Nature", Credit = "B. Person", Colours = ["#5C8FB0", "#20455C"] },
                      new("tower", "Tower") { Category = "City", Reason = "This picture is not on this PC", Colours = ["#8A8F98", "#3B4048"] },
                  ]) } },
                new ThemeCardsRow("ex.themes", "Themes")
                { From = "x", Write = Set("theme"), Show = r => new Look { Value = r["x"].Value("theme"), Data = new TilesData(
                  [new("day", "Day") { Colours = ["#F3F3F3", "#2F6FDE", "#1B1B1B"] }, new("night", "Night") { Colours = ["#202020", "#7FB0FF", "#FFFFFF"] }]) } },
                new PictureRow("ex.picture", "Your picture") { From = "x", Show = _ => new Look { Value = "None", Data = new PictureData(null) } },
                new PictureRow("ex.wall", "Your background") { Wide = true, From = "x", Show = _ => new Look { Data = new PictureData(System.IO.Path.Combine(AppContext.BaseDirectory, "icons", "mantle-settings.ico")) } }),
            new("Text",
                new SliderRow("ex.textsize", "Text size") { From = "x", Min = 100, Max = 225, Unit = "%", Show = r => Of(r, "textsize"), Write = Set("textsize") },
                new TextPreviewRow("ex.preview", "Preview") { Sample = "Sample text", Follows = "ex.textsize" },
                new FontListRow("ex.fonts", "Fonts") { From = "x", Show = _ => new Look { Data = new FontListData([new("Segoe UI", 12), new("Consolas", 4), new("Georgia", 4)]) } }),
            GroupDef.Live("ex.mixer", "x", r => r["x"].List("apps").Select(app =>
            {
                string id = app.Text("id")!, row = "ex.mixer." + GroupDef.Key(id);
                return new GroupDef(app.Text("name"), new SliderRow(row, "Volume")
                { Live = true, Unit = "%", Show = _ => Look.Of(app.Value("volume")), Write = Write.Verb("x.mix", v => new() { ["id"] = id, ["volume"] = v.Node }) });
            }), "The apps that play sound"),
        ],
    };

    static RowDef[] Join(string id) =>
    [
        new TextRow("ex.password", "Password") { Secret = true, Write = Write.Keep() },
        new ButtonRow("ex.join", "Connect") { Text = "Connect", Write = Write.Verb("x.join", (p, _) => new() { ["id"] = id, ["key"] = p.Readings.ValueOf("ex.password").Text }) with { Clears = ["ex.password"] } },
    ];

    /// The first two answers fail, so the row shows its reason and Try again works in the end.
    static PageDef Late() => new("late", "A read that fails first")
    {
        Order = 30, Reads = [Read.Verb("late", "x.late")],
        Groups = [new(null, new StatusRow("ex.late", "Battery") { From = "late", ReadLead = "The battery", Show = r => Look.Of(r["late"].Value("state")) }),
            // a link to a row its page does not have
            new("Links", new ButtonRow("ex.lost", "A row that is gone") { Text = "Open", Go = new(Section, "rows", "ex.nothere") })],
    };

    /// The section as the generator would list it. Its last page throws while it is made: one page down, never the window.
    public static SectionSource Source => new(Section, () => new SectionDef(Section, "Test pages") { Group = SectionGroup.Mantle, Order = 2000, Icon = "settings", Help = "Every kind of row, for tests" },
    [
        new("rows", Rows), new("pictures", Pictures), new("late", Late),
        new("broken", () => throw new SaidException("made to fail")),
    ]);

    /// <summary>The made-up things: every <c>x.*</c> verb is answered here, everything else goes on to <paramref name="road"/>.
    /// Host thread only.</summary>
    public sealed class Road(ISettingsRoad road, Func<long> nowMs) : ISettingsRoad
    {
        /// A made-up PC under the real pages, when a test named one.
        readonly ISettingsRoad _road = SettingsTestMachine.Over(road);
        readonly JsonObject _x = new()
        {
            ["hide"] = false, ["refuse"] = false, ["hibernation"] = true, ["button"] = "left", ["scheme"] = "a", ["volume"] = 40, ["lines"] = 3, ["name"] = "Example",
            ["folder"] = "C:/Example", ["resets"] = 0, ["wallpaper"] = "dunes", ["theme"] = "day", ["textsize"] = 100, ["bx"] = 1920, ["by"] = 0,
            ["devices"] = new JsonArray(new JsonObject { ["id"] = "d1", ["name"] = "Example mouse" }, new JsonObject { ["id"] = "d2", ["name"] = "Example headset" }),
            ["apps"] = new JsonArray(new JsonObject { ["id"] = "Player.exe", ["name"] = "Player", ["volume"] = 50 }),
        };
        long? _keepBy;
        int _late;
        string _joined = "";

        public bool Test => _road.Test;
        public Task<Reading> VerbAsync(string verb, JsonObject? args, int timeoutMs) => Mine(verb) ? Task.FromResult(Answer(verb, args ?? new())) : _road.VerbAsync(verb, args, timeoutMs);
        public Task<Reading> ChangeAsync(string verb, JsonObject args, int timeoutMs) => Mine(verb) ? Task.FromResult(Answer(verb, args)) : _road.ChangeAsync(verb, args, timeoutMs);
        public Task<Reading> CommandAsync(string command, JsonObject? args) => _road.CommandAsync(command, args);
        public Task<Reading> ElevateAsync(string action, JsonObject args, string section) => _road.ElevateAsync(action, args, section);
        public Reading Prefs(string section) => _road.Prefs(section);
        public Task<Answer> SetPrefAsync(string section, string key, Val value) => _road.SetPrefAsync(section, key, value);
        public IDisposable On(string ev, Action<Reading> push) => _road.On(ev, push);
        public IDisposable HoldQs() => _road.HoldQs();

        static bool Mine(string verb) => verb.StartsWith("x.", StringComparison.Ordinal);
        static Reading Done(JsonObject body) { body["ok"] = true; using var d = JsonDocument.Parse(body.ToJsonString()); return Reading.Of(d.RootElement); }
        static string Text(JsonObject a, string key) => a[key]?.GetValue<string>() ?? "";

        Reading Answer(string verb, JsonObject a)
        {
            switch (verb)
            {
                case "x.get":
                    var now = (JsonObject)_x.DeepClone();
                    if (_keepBy is { } by && by > nowMs()) { now["token"] = "t1"; now["leftMs"] = by - nowMs(); }
                    return Done(now);
                case "x.set":
                    if (a.ContainsKey("refuse")) return Reading.Fail(Refusal);
                    foreach (var (k, v) in a) _x[k] = v?.DeepClone();
                    break;
                case "x.reset": _x["resets"] = _x["resets"]!.GetValue<int>() + 1; break;
                case "x.start": _keepBy = nowMs() + 20_000; break;
                case "x.keep" or "x.back": _keepBy = null; break;
                case "x.place": _x["bx"] = a["x"]?.DeepClone(); _x["by"] = a["y"]?.DeepClone(); break;
                case "x.shuffle": _x["wallpaper"] = _x["wallpaper"]!.GetValue<string>() == "lake" ? "dunes" : "lake"; break;
                case "x.remove": if (_x["devices"]!.AsArray().FirstOrDefault(d => (string?)d!["id"] == Text(a, "id")) is { } gone) _x["devices"]!.AsArray().Remove(gone); break;
                case "x.mix": _x["apps"]![0]!["volume"] = a["volume"]?.DeepClone(); break;
                case "x.nets":
                    return Done(new() { ["nets"] = new JsonArray(new[] { ("n1", "Example net"), ("n2", "Example guest") }
                        .Select(n => (JsonNode?)new JsonObject { ["id"] = n.Item1, ["name"] = n.Item2, ["state"] = _joined == n.Item1 ? "Connected" : "Secured" }).ToArray()) });
                case "x.join":
                    if (Text(a, "key") != "example-key") return Reading.Fail("the password is wrong");
                    _joined = Text(a, "id");
                    break;
                case "x.late": return ++_late <= 2 ? Reading.Fail("the made-up battery is asleep") : Done(new() { ["state"] = "Awake" });
                default: return Reading.Fail("the test pages have no answer for " + verb);
            }
            return Done(new());
        }
    }
}
