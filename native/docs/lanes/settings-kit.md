# Lane settings-kit: how a Settings page is written
A page is plain data in `Mantle.Core/Features/Settings/Sections/<Section>/<Name>Page.cs`. One renderer in the App draws
every page. A page lane never touches App code, and no two page lanes edit the same file: there is no list to add to, the
generator finds `[Section]` and `[PageOf]`. Every example is compiled in `KitExamplesTests.cs`; change both together. The full worked page is `Sections/System/PowerPage.cs` with `PowerPageTests.cs`.

## Add a page
```csharp
[PageOf("devices")]                                  // the section's id; found when the app is built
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
```
- Put `using Look = Mantle.Core.Features.Settings.Kit.Look;` AFTER the namespace line (`Mantle.Core.Look` is a namespace).
- Row ids are links: keep Electron's (`power.mode`, `system.power.sleep.ac`). `Replaces` names the old section ids the page takes over.
- `Keywords` set = search lists the row. `Uris` = the `ms-settings:` pages it stands for. A foot link needs no row: the map makes it.
- New section: `Sections/System/SystemSection.cs` is all of it. Orders: system 10, devices 20, network 30, personalization 40, apps 50,
  accounts 60, time 70, gaming 80, accessibility 90, privacy 100, update 110; Mantle 1000, App power 1005, Windows pieces 1006,
  Keyboard shortcuts 1010, About Mantle 1020. Who comes first makes the section file; the other lanes only add pages.
- `SettingsMapTests.Every_real_section_and_page_loads` fails with the reason for a double id, a wrong link and the like.

## Read
`From` names the read a row lives on: until it answers the row waits, and if it fails the row is grey with "<ReadLead> could not
be read: why". `r["mouse"]` is an answer: `Yes/No/Num/Text/Value/List/At/Has("path.to.it")`. Nothing is read while the page is hidden.
```csharp
Read.Verb("scan", "x.scan") with { Every = TimeSpan.FromSeconds(5), On = ["bt.changed"] },             // every 5 s, and on a push
Read.Verb("look", "x.look") with { Pace = r => TimeSpan.FromSeconds(r["look"].Yes("busy") ? 2 : 60) },   // a pace that follows the answer
Read.Push("step", "bt.pair.step"),                                                                       // only what pushes say
Read.Command("mantle", "settings.mantle") with { On = ["settings.changed"] },                            // a Mantle command: every feature and option
Read.Prefs("saved"),                                                                                     // this section's own choices
```
`Left` on the page runs once when it is left: another page, a hidden or closed window, or a game. Use it to stop what only makes sense while
someone looks (the microphone test, the Bluetooth search), and send nothing when nothing runs.
`When` = only while needed. `QsWatch` holds Quick settings' watch for its pushes.
`Show` returns a `Look`: `Look.Of(value)`, `Look.Off("why")`, `Look.Hide`, or `new Look { Value, Tone, Disabled, Reason, Info, Options, ... }`. A throw greys that one row.

## Write
The kit shows the change at once, waits, then reads the row's `From` again. "No", a throw or a test run springs back with the reason. A page
never handles any of that. `Write.Verb(verb, v => args, answer => the value now)` is a sidecar change, `Write.Command` a Mantle one.
```csharp
new ToggleRow("ex.pref", "Show hidden ones") { From = "saved", Show = r => Look.Of(r["saved"].Value("hidden")), Write = Write.Pref("hidden") },
new ToggleRow("ex.feature", "Auto-pause")                                     // Write.FeatureOption(feature, key) for one of its options
{ From = "mantle", Show = r => Look.Of(r["mantle"].List("features").First(f => f.Text("name") == "autopause").Value("enabled")), Write = Write.Feature("autopause") },
new ToggleRow("ex.admin", "Hibernation")
{ From = "x", Show = r => Look.Of(r["x"].Value("hibernation")), Write = Write.Elevated("system.hibernate", "turn hibernation on or off", v => new() { ["on"] = v.On }) }
```
- `Elevated` = ONE prompt for one named action (sidecar/ELEVATE.md). The shield, the waiting line and "You said no" are the kit's.
- Confirm (a second press) is `Confirm` on a button or a list action, only for what cannot be taken back. `with { Reads = ["other"], AgainMs = [1500], Clears = ["kept.row"] }`: read these too, read again later, empty these after it took.

## Every kind of row (`Set("key")` = `Write.Verb("x.set", v => new() { ["key"] = v.Node })`)
```csharp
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
```
- Shuffle's write is given the pressed chip (`v.Text`, null = All). The chosen tile's `Credit` is a link when the row has a `Credit` write.
- A greyed list refuses its item buttons too. A button whose write changes what ANOTHER row shows needs `From`, or nothing is read again.

A tile with a `Reason` cannot be picked. `HomeTilesRow` is Home's. `ColumnsRow` is a small row of columns (hours, days), each 0..1 of the tallest: with `Write.Keep()` one is picked (value = its key), without a write they are only shown. If none of these fits, ask the kit lane: never draw in a page.

## 1. Rows made from an answer
```csharp
Reads = [Read.Verb("mix", "mix.get") with { Every = TimeSpan.FromSeconds(2) }],
Groups = [GroupDef.Live("sound.mixer", "mix", r => r["mix"].List("apps").Select(app =>
{
    string id = app.Text("id")!, row = "sound.mixer." + GroupDef.Key(id);        // the id names the app, never its place in the list
    return new GroupDef(app.Text("name"),
        new SliderRow(row, "Volume") { Live = true, Show = _ => Look.Of(app.Value("volume")), Write = Write.Verb("mix.set", v => new() { ["id"] = id, ["volume"] = v.Node }) },
        new ToggleRow(row + ".mute", "Mute") { Show = _ => Look.Of(app.Value("muted")), Write = Write.Verb("mix.set", v => new() { ["id"] = id, ["muted"] = v.Node }) });
}), "The apps that play sound")],
```

## 2. A list item that opens its own rows
```csharp
Reads = [Read.Verb("nets", "nets.get") with { Every = TimeSpan.FromSeconds(5) }],
Groups = [new("Networks", new ListRow("net.list", "Networks")
{ From = "nets",
  Show = r => new Look { Items = r["nets"].List("nets").Select(n => new ListItem(n.Text("id")!, n.Text("name")!) { Actions = [new("open", "Connect") { Opens = true }], Rows = _ => Join(n.Text("id")!) }).ToArray() } })],
```
```csharp
static RowDef[] Join(string id) =>
[
    new TextRow("net.password", "Password") { Secret = true, Write = Write.Keep() },
    new ButtonRow("net.join", "Connect") { Write = Write.Verb("net.join", (p, _) => new() { ["id"] = id, ["key"] = p.Readings.ValueOf("net.password").Text }) with { Clears = ["net.password"] } },
];
```
One item is open at a time; `r.OpenIn("net.list")` says which (for a read with `When`). What was typed never moves to another item.

## 3. A form with one Apply
```csharp
Reads = [Read.Verb("ip", "ip.get") with { Every = TimeSpan.FromSeconds(5) }],
Groups = [new("Address",
    new TextRow("ip.address", "IP address") { From = "ip", Show = r => Look.Of(r["ip"].Value("address")), Write = Write.Keep() },
    new TextRow("ip.gateway", "Gateway") { From = "ip", Show = r => Look.Of(r["ip"].Value("gateway")), Write = Write.Keep() },
    new ButtonRow("ip.apply", "Use this address")
    { Text = "Apply", From = "ip",
      Write = Write.Verb("ip.set", (p, _) => new() { ["address"] = p.Readings.ValueOf("ip.address").Text, ["gateway"] = p.Readings.ValueOf("ip.gateway").Text }) with { Clears = ["ip.address", "ip.gateway"] } })],
```
A kept value wins over later answers until its Apply took (`Clears`), the page closes, or the option is gone. A refusal leaves it to be
corrected, a secret too; a secret is emptied once it was used. `Write.Keep("read")` also asks again what depends on the pick.

## Test
```csharp
var road = new FakeRoad().Answer("mouse.get", """{"ok":true,"swap":false}""");
road.Answer("mouse.set", a => { road.Answer("mouse.get", """{"ok":true,"swap":true}"""); return """{"ok":true,"swap":true}"""; });
using var t = PageTest.Open("devices", MousePage.Page, road);
t.Page.Change("devices.mouse.swap", true);
Assert.Equal("""mouse.set {"swap":true}""", road.Last("mouse.set"));
Assert.True(t["devices.mouse.swap"].Value.On);
```
The fake must remember, as above: the kit reads again after a change, and that answer stays. `road.Hold(name).Reply(json)` answers late,
`road.Push(event, json)` pushes, `t.AdvanceMs(10_000)` moves the clock. Synthetic names only, never a real verb.
`PageTest.Open(..., show: false)` leaves the page hidden; `through:` puts another road in front of the fake (the test pages' own).

To see a row kind drawn: `Features/Settings/SettingsTestPages.cs` holds one of each, with made-up answers. They are in the sidebar as
"Test pages" only with `--test` and `MANTLE_SETTINGS_TEST_PAGES=1`; `Mantle.UiTests/Settings/SettingsRowsTests.cs` presses them.

## For the window lane
- `PageSession` (Show, Hide, Change, Press, Hold, Arrange) gives a `PageView` of cards and `RowView`s; an unchanged row is the same object.
  `SettingsNav` is where the window is, `SettingsMap` the sidebar, crumb, dots and foot links, `SettingsSearch` the results.
- "This section is down, so nothing of it is drawn" + why. Dot: "<label> could not be loaded: <why>". Row not there after 25 x 100 ms:
  "That setting is not on this page right now: Mantle did not report it".
- "Results for <q>"; groups "In Mantle Settings", "Windows Settings"; "Nothing in Mantle Settings matches <q>." + "Search Windows Settings".
- "Windows Settings pages are not searched: <why>"; "Mantle's features and shortcuts are not searched: <why>". Foot: "Related settings", "More in Windows Settings".

## The window (`Mantle.App/Surfaces/Settings/`)
- `SettingsWindowModel` is the whole window as data: place, sidebar, crumb, page, search, marks, the said line. The surface draws its
  view and calls it back. Closed it holds no read, push or timer; the last eight pages keep what they knew, never what was typed.
- `SettingsLook` holds the drawing rules that need no window: icons, a slider's words, what a screen reader hears, tiles per row, the map.
- `PageSession` also has `Retry()` (reads what failed once more; `PageView.Failed`, `Retrying`) and `Forget()` (drops what was typed).
- `SettingsSurface.cs` is the window and the theme, `.Frame` sidebar, header and search, `.Parts` shared controls, `.Rows`, `.Lists` and
  `.Pictures` one drawer per row kind. A new row kind = a def in `Rows.cs`, a drawer there, one row on the test pages.
- A theme change repaints brushes in place: take colours from `B(key)` and dress buttons with `Dress`, never write a resource key later.
