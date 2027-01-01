using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mantle.Core.Features.Settings.Kit;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

using Look = Mantle.Core.Features.Settings.Kit.Look;   // Mantle.Core.Look is a namespace

/// <summary>The examples of docs/lanes/settings-kit.md, compiled and run. The doc copies them from here, and
/// <see cref="Every_example_in_the_doc_is_one_that_compiles"/> keeps the two the same.</summary>
public class KitExamplesTests
{
    // not marked [PageOf] here: the app would draw it
    // [PageOf("devices")]                                  // the section's id; found when the app is built
    public static class MousePage
    {
        public static PageDef Page => new("mouse", "Mouse")
        {
            Order = 30, Icon = "mouse", Help = "Buttons, wheel", Replaces = ["mouse"], Uris = ["ms-settings:mousetouchpad"],
            Reads = [Read.Verb("mouse", "mouse.get") with { Every = TimeSpan.FromSeconds(10) }],
            Groups = [new("Buttons", Swap)],
        };
        static readonly ToggleRow Swap = new("devices.mouse.swap", "Swap the buttons")
        {
            From = "mouse", Show = r => Look.Of(r["mouse"].Value("swap")), Keywords = "left right handed",
            Write = Write.Verb("mouse.set", v => new() { ["swap"] = v.Node }, answer => answer.Value("swap")),
        };
    }

    static Write Set(string key) => Write.Verb("x.set", v => new() { [key] = v.Node });

    static readonly PageDef EveryKind = new("kinds", "Every kind")
    {
        Reads =
        [
            Read.Verb("x", "x.get"),
            Read.Verb("scan", "x.scan") with { Every = TimeSpan.FromSeconds(5), On = ["bt.changed"] },             // every 5 s, and on a push
            Read.Verb("look", "x.look") with { Pace = r => TimeSpan.FromSeconds(r["look"].Yes("busy") ? 2 : 60) },   // a pace that follows the answer
            Read.Push("step", "bt.pair.step"),                                                                       // only what pushes say
            Read.Command("mantle", "settings.mantle") with { On = ["settings.changed"] },                            // a Mantle command: every feature and option
            Read.Prefs("saved"),                                                                                     // this section's own choices
        ],
        Groups =
        [
            new("Kinds",
                new ToggleRow("ex.toggle", "Hide the pointer while typing") { From = "x", Show = r => Look.Of(r["x"].Value("hide")), Write = Set("hide") },
                new ChoiceRow("ex.choice", "Primary button")
                { From = "x", Options = [new("left", "Left"), new("right", "Right")],          // or Look.Options; up to 4 short ones: side by side
                  Show = r => Look.Of(r["x"].Value("button")), Write = Set("button") },
                new SliderRow("ex.slider", "Volume") { From = "x", Max = 100, Unit = "%", Live = true, Show = r => Look.Of(r["x"].Value("volume")), Write = Set("volume") },
                new NumberRow("ex.number", "Lines to scroll") { From = "x", Min = 1, Max = 100, Show = r => Look.Of(r["x"].Value("lines")), Write = Set("lines") },
                new TextRow("ex.text", "Name") { From = "x", Placeholder = "This PC", Show = r => Look.Of(r["x"].Value("name")), Write = Set("name") },
                new StatusRow("ex.status", "Pen") { From = "x", Show = r => r["x"].Yes("pen") ? new Look { Value = "Connected", Tone = Tone.Ok } : Look.Off("No pen on this PC") },
                new ButtonRow("ex.button", "Forget everything") { Text = "Reset", Tone = Tone.Bad, Confirm = new("Yes, reset", "It cannot be undone. Press again to confirm."), Write = Write.Verb("x.reset", _ => []) },
                new ButtonRow("ex.go", "Game mode options") { Go = new("mantle", null, "mantle.feature.gamemode") },     // or Windows = "ms-settings:..."
                new FolderRow("ex.folder", "Save to") { From = "x", Show = r => Look.Of(r["x"].Value("folder")), Write = Set("folder") },
                new NoteRow("ex.note", "Changes count from the next sign-in"),
                new ColumnsRow("ex.columns", "Example week")              // value = the picked column's key; without a Write they are only shown
                { From = "x", Show = _ => new Look { Value = "tue", Data = new ColumnsData([new("mon", "Mon", "Monday, 2 h", 1, "2 h"), new("tue", "Tue", "Tuesday, 1 h", 0.5, "1 h")]) }, Write = Write.Keep() },
                new ListRow("ex.list", "Known devices")
                { From = "x", Empty = "No devices yet",
                  Show = r => new Look { Items = r["x"].List("devices").Select(d => new ListItem(d.Text("id")!, d.Text("name")!) { Actions = [new("remove", "Remove")] }).ToArray() },
                  Act = (item, action) => Write.Verb("x.remove", _ => new() { ["id"] = item.Key }) },
                new KeepRow("ex.keep", "Keep these display settings?")      // the sidecar holds the timer that takes it back, never the page
                { From = "x", Show = r => new Look { Data = r["x"].Text("token") is { } t ? new PendingData(t, r["x"].Num("leftMs") ?? 0) : null },
                  Keep = t => Write.Verb("x.keep", _ => new() { ["token"] = t }), Back = t => Write.Verb("x.back", _ => new() { ["token"] = t }) },
                new DisplayMapRow("ex.map", "Arrange your displays")       // value = the chosen screen's key
                { From = "x", Show = r => new Look { Value = "a", Data = new DisplayMapData([new("a", "1", 0, 0, 1920, 1080, true)]) }, Write = Write.Keep(),
                  Arrange = (key, x, y) => Write.Verb("x.place", _ => new() { ["key"] = key, ["x"] = x, ["y"] = y }) },
                new TextPreviewRow("ex.preview", "Preview") { Sample = "Sample text", Follows = "ex.slider" },
                new PictureRow("ex.picture", "Your picture") { From = "x", Show = r => new Look { Value = "Set", Data = new PictureData(r["x"].Text("picture")) } },
                new WallpaperGridRow("ex.walls", "Wallpapers")            // ThemeCardsRow is the same without chips, Shuffle and Credit
                { From = "x", Show = r => new Look { Value = "w1", Data = new TilesData([new("w1", "Dunes") { Category = "Nature", Credit = "A. Person" }]) },
                  Write = Set("wallpaper"), Shuffle = Write.Command("x.shuffle", _ => []) },
                new FontListRow("ex.fonts", "Fonts") { From = "x", Show = r => new Look { Data = new FontListData([new("Example Sans", 4)]) } },
                new ToggleRow("ex.pref", "Show hidden ones") { From = "saved", Show = r => Look.Of(r["saved"].Value("hidden")), Write = Write.Pref("hidden") },
                new ToggleRow("ex.feature", "Auto-pause")                                     // Write.FeatureOption(feature, key) for one of its options
                { From = "mantle", Show = r => Look.Of(r["mantle"].List("features").First(f => f.Text("name") == "autopause").Value("enabled")), Write = Write.Feature("autopause") },
                new ToggleRow("ex.admin", "Hibernation")
                { From = "x", Show = r => Look.Of(r["x"].Value("hibernation")), Write = Write.Elevated("system.hibernate", "turn hibernation on or off", v => new() { ["on"] = v.On }) }),
        ],
    };

    static readonly PageDef Mixer = new("mixer", "Volume mixer")
    {
        Reads = [Read.Verb("mix", "mix.get") with { Every = TimeSpan.FromSeconds(2) }],
        Groups = [GroupDef.Live("sound.mixer", "mix", r => r["mix"].List("apps").Select(app =>
        {
            string id = app.Text("id")!, row = "sound.mixer." + GroupDef.Key(id);        // the id names the app, never its place in the list
            return new GroupDef(app.Text("name"),
                new SliderRow(row, "Volume") { Live = true, Show = _ => Look.Of(app.Value("volume")), Write = Write.Verb("mix.set", v => new() { ["id"] = id, ["volume"] = v.Node }) },
                new ToggleRow(row + ".mute", "Mute") { Show = _ => Look.Of(app.Value("muted")), Write = Write.Verb("mix.set", v => new() { ["id"] = id, ["muted"] = v.Node }) });
        }), "The apps that play sound")],
    };

    static readonly PageDef Wifi = new("wifi", "Wi-Fi")
    {
        Reads = [Read.Verb("nets", "nets.get") with { Every = TimeSpan.FromSeconds(5) }],
        Groups = [new("Networks", new ListRow("net.list", "Networks")
        { From = "nets",
          Show = r => new Look { Items = r["nets"].List("nets").Select(n => new ListItem(n.Text("id")!, n.Text("name")!) { Actions = [new("open", "Connect") { Opens = true }], Rows = _ => Join(n.Text("id")!) }).ToArray() } })],
    };
    static RowDef[] Join(string id) =>
    [
        new TextRow("net.password", "Password") { Secret = true, Write = Write.Keep() },
        new ButtonRow("net.join", "Connect") { Write = Write.Verb("net.join", (p, _) => new() { ["id"] = id, ["key"] = p.Readings.ValueOf("net.password").Text }) with { Clears = ["net.password"] } },
    ];

    static readonly PageDef Address = new("address", "Address")
    {
        Reads = [Read.Verb("ip", "ip.get") with { Every = TimeSpan.FromSeconds(5) }],
        Groups = [new("Address",
            new TextRow("ip.address", "IP address") { From = "ip", Show = r => Look.Of(r["ip"].Value("address")), Write = Write.Keep() },
            new TextRow("ip.gateway", "Gateway") { From = "ip", Show = r => Look.Of(r["ip"].Value("gateway")), Write = Write.Keep() },
            new ButtonRow("ip.apply", "Use this address")
            { Text = "Apply", From = "ip",
              Write = Write.Verb("ip.set", (p, _) => new() { ["address"] = p.Readings.ValueOf("ip.address").Text, ["gateway"] = p.Readings.ValueOf("ip.gateway").Text }) with { Clears = ["ip.address", "ip.gateway"] } })],
    };

    [Fact]
    public void How_to_test_a_page()
    {
        var road = new FakeRoad().Answer("mouse.get", """{"ok":true,"swap":false}""");
        road.Answer("mouse.set", a => { road.Answer("mouse.get", """{"ok":true,"swap":true}"""); return """{"ok":true,"swap":true}"""; });
        using var t = PageTest.Open("devices", MousePage.Page, road);
        t.Page.Change("devices.mouse.swap", true);
        Assert.Equal("""mouse.set {"swap":true}""", road.Last("mouse.set"));
        Assert.True(t["devices.mouse.swap"].Value.On);
    }

    [Fact]
    public void Every_kind_of_row_is_drawn_from_what_was_read()
    {
        var road = new FakeRoad().Answer("x.get", """{"ok":true,"hide":true,"hibernation":true,"button":"right","volume":40,"lines":3,"name":"Example","pen":true,"folder":"C:/Example","token":"t1","leftMs":9000,"picture":"C:/Example/me.png","devices":[{"id":"d1","name":"Example mouse"}]}""")
            .Answer("settings.mantle", """{"ok":true,"features":[{"name":"autopause","enabled":true}]}""").Answer("x.scan", """{"ok":true}""").Answer("x.look", """{"ok":true,"busy":true}""");
        using var t = PageTest.Open("ex", EveryKind, road);
        var rows = EveryKind.Groups.SelectMany(g => g.Rows).ToArray();
        Assert.Equal(rows.Select(r => r.Id), t.Page.View.Rows.Select(r => r.Id));
        Assert.All(t.Page.View.Rows, r => Assert.Null(r.Reason));
        Assert.Equal((true, "right", 40d, 3d, "Example", "Connected", "C:/Example"), (t["ex.toggle"].Value.On, t["ex.choice"].Value.Text, t["ex.slider"].Value.Number, t["ex.number"].Value.Number, t["ex.text"].Value.Text, t["ex.status"].Value.Text, t["ex.folder"].Value.Text));
        Assert.True(t["ex.feature"].Value.On && t["ex.admin"].Value.On); Assert.True(t["ex.keep"].KeepOrBack); Assert.True(t["ex.admin"].Shield); Assert.False(t["ex.toggle"].Shield);
        // every kind the kit has is in the examples, but Home's cards (Home only) and theme cards (a wallpaper grid without its chips)
        var kinds = typeof(RowDef).Assembly.GetTypes().Where(k => k.IsSubclassOf(typeof(RowDef)) && k != typeof(HomeTilesRow) && k != typeof(ThemeCardsRow));
        Assert.Empty(kinds.Except(rows.Select(r => r.GetType())).Select(k => k.Name));
        t.AdvanceMs(2000); Assert.Equal(2, road.Count("x.look")); Assert.Equal(1, road.Count("x.scan"));
        t.AdvanceMs(3000); Assert.Equal(2, road.Count("x.scan"));
    }

    [Fact]
    public void Rows_made_from_an_answer()
    {
        var road = new FakeRoad().Answer("mix.get", """{"ok":true,"apps":[{"id":"Player.exe","name":"Player","volume":50,"muted":false}]}""").Answer("mix.set", """{"ok":true}""");
        using var t = PageTest.Open("system", Mixer, road);
        t.Page.Change("sound.mixer.player_exe", 20);
        Assert.Equal("""mix.set {"id":"Player.exe","volume":20}""", road.Last("mix.set"));
    }

    [Fact]
    public void An_item_that_opens_its_own_rows()
    {
        var road = new FakeRoad().Answer("nets.get", """{"ok":true,"nets":[{"id":"n1","name":"Example net"}]}""").Answer("net.join", """{"ok":true}""");
        using var t = PageTest.Open("network", Wifi, road);
        t.Page.Press("net.list", "open", "n1");
        t.Page.Change("net.password", "example-key"); t.AdvanceMs(5000);
        t.Page.Press("net.join");
        Assert.Equal("""net.join {"id":"n1","key":"example-key"}""", road.Last("net.join"));
        Assert.True(string.IsNullOrEmpty(t["net.password"].Value.Text));
    }

    [Fact]
    public void A_form_with_one_apply()
    {
        var road = new FakeRoad().Answer("ip.get", """{"ok":true,"address":"192.0.2.10","gateway":"192.0.2.1"}""").Answer("ip.set", """{"ok":true}""");
        using var t = PageTest.Open("network", Address, road);
        t.Page.Change("ip.address", "192.0.2.20"); t.AdvanceMs(5000);
        Assert.Equal("192.0.2.20", t["ip.address"].Value.Text);
        t.Page.Press("ip.apply");
        Assert.Equal("""ip.set {"address":"192.0.2.20","gateway":"192.0.2.1"}""", road.Last("ip.set"));
    }

    [Fact]
    public void Every_example_in_the_doc_is_one_that_compiles()
    {
        DirectoryInfo? d = new(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "docs", "lanes", "settings-kit.md"))) d = d.Parent;
        Assert.NotNull(d);
        static string Flat(string s) => string.Join('\n', s.Split('\n').Select(l => l.Trim()));
        var here = Flat(File.ReadAllText(Path.Combine(d.FullName, "tests", "Mantle.Core.Tests", "Features", "Settings", "KitExamplesTests.cs"))).Replace("// [PageOf", "[PageOf");
        var examples = Flat(File.ReadAllText(Path.Combine(d.FullName, "docs", "lanes", "settings-kit.md"))).Split("```csharp\n").Skip(1).Select(x => x.Split("\n```")[0]).ToArray();
        Assert.True(examples.Length >= 7);
        Assert.All(examples, e => Assert.Contains(e, here));
    }
}
