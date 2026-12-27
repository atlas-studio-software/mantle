using System.Linq;
using Mantle.Core.Features.Settings.Kit;
using Xunit;
using static Mantle.Core.Tests.Features.Settings.SettingsMapTests;

namespace Mantle.Core.Tests.Features.Settings;

/// The orderings and the scoring of ui/settings/model.test.js, over the same made-up sections.
public class SettingsSearchTests
{
    static ToggleRow Row(string id, string label, string words, params string[] uris) => new(id, label) { Keywords = words, Uris = uris };
    static readonly SettingsMap Map = new(
    [
        Sec(new SectionDef("home", "Home") { Group = SectionGroup.Home, Order = 0 }, Page("home", "Home")),
        Sec(new SectionDef("display", "Display") { Group = SectionGroup.Windows, Order = 10, Uris = ["ms-settings:display"] }, Page("display", "Display",
            Row("display.brightness", "Brightness", "screen brightness dim bright backlight"),
            Row("display.nightlight", "Night light", "blue light warm evening night mode color temperature", "ms-settings:nightlight"),
            Row("display.monitors", "Displays", "monitor resolution scale scaling refresh rate hz orientation screen size"))),
        Sec(new SectionDef("sound", "Sound") { Group = SectionGroup.Windows, Order = 11, Uris = ["ms-settings:sound"] }, Page("sound", "Sound",
            Row("sound.output", "Output device", "speakers headphones playback default device audio output"),
            Row("sound.volume", "Volume", "sound level loudness mute speaker"),
            Row("sound.input", "Input device", "microphone mic recording input"),
            Row("sound.mixer", "Volume mixer", "app volume per app mixer apps sound"))),
        Sec(new SectionDef("notifications", "Notifications") { Group = SectionGroup.Windows, Order = 12 }, Page("notifications", "Notifications",
            Row("notifications.dnd", "Do not disturb", "dnd focus quiet hours silence notifications"),
            Row("notifications.panels", "Notification and quick settings panels", "win n win a notification center action center quick settings"))),
        Sec(new SectionDef("power", "Power & battery") { Group = SectionGroup.Windows, Order = 13 }, Page("power", "Power & battery",
            Row("power.mode", "Power mode", "performance efficiency balanced power plan"),
            Row("power.saver", "Energy saver", "battery saver low power"),
            Row("power.battery", "Battery", "battery percentage charge charging time left plugged in"),
            Row("power.gamemode", "Game mode", "gaming games performance rest"))),
        Sec(new SectionDef("bluetooth", "Bluetooth & devices") { Group = SectionGroup.Windows, Order = 20 }, Page("bluetooth", "Bluetooth & devices",
            Row("bluetooth.radio", "Bluetooth", "bt radio wireless on off", "ms-settings:bluetooth"),
            Row("bluetooth.devices", "Paired devices", "bt headphones earbuds mouse keyboard controller connect disconnect battery pair"))),
        Sec(new SectionDef("network", "Network & Wi-Fi") { Group = SectionGroup.Windows, Order = 30 }, Page("network", "Network & Wi-Fi",
            Row("network.wifi", "Wi-Fi", "wifi wireless wlan radio on off"),
            Row("network.status", "Connection", "internet network status connected ethernet"),
            Row("network.networks", "Available networks", "wifi networks ssid join connect disconnect scan"))),
        Sec(new SectionDef("apps", "Apps") { Group = SectionGroup.Windows, Order = 50 }, Page("apps", "Apps",
            Row("apps.startup", "Startup apps", "startup autostart launch at login run at startup boot sign in", "ms-settings:startupapps"),
            Row("apps.taskmgr", "Task manager", "task manager processes end task running apps cpu memory"),
            Row("apps.installed", "Installed apps", "uninstall remove programs apps and features"),
            Row("apps.defaults", "Default apps", "default browser file associations open with"))),
        Sec(new SectionDef("mantle", "Mantle") { Group = SectionGroup.Mantle, Order = 1000 }, Page("mantle", "Mantle",
            Row("mantle.switcher", "Window switcher (Alt+Tab)", "alt tab switcher win n win a notification quick settings panels"),
            Row("mantle.keepready", "Keep ready in the background", "keep ready background preload prewarm memory ram instant open fast settings task manager files"),
            Row("mantle.features", "Mantle features", "features tray switches on off"),
            Row("mantle.corners", "Hot corners", "hot corners screen corners mouse corner actions task view show desktop"))),
        Sec(new SectionDef("shortcuts", "Keyboard shortcuts") { Group = SectionGroup.Mantle, Order = 1010 }, Page("shortcuts", "Keyboard shortcuts",
            Row("shortcuts.list", "Keyboard shortcuts", "hotkeys keys chords shortcuts rebinding"))),
        Sec(new SectionDef("about", "About Mantle") { Group = SectionGroup.Mantle, Order = 1020 }, Page("about", "About Mantle",
            Row("about.version", "Mantle version", "about version build commit mantle"),
            Row("about.uptime", "Running since", "uptime started running since restart"),
            Row("about.welcome", "Welcome tour", "welcome tour first run first start onboarding intro getting started show again keys switch back windows taskbar"),
            Row("about.runtime", "Electron, Chromium, Node and Windows", "electron chrome chromium node windows versions"),
            Row("about.logs", "Log folder", "logs log file diagnostics troubleshooting"),
            Row("about.windows", "All Windows settings", "windows settings control panel"))),
    ]);
    static readonly string[][] Windows =
    [
        ["Display", "ms-settings:display", "screen monitor resolution scale scaling brightness orientation refresh rate"],
        ["Sound", "ms-settings:sound", "audio volume speakers headphones microphone mic output input"],
        ["Bluetooth & devices", "ms-settings:bluetooth", "bt pair pairing wireless headphones earbuds controller"],
        ["Background", "ms-settings:personalization-background", "wallpaper desktop background picture slideshow"],
        ["Colors", "ms-settings:colors", "dark mode light mode accent color theme transparency"],
        ["Night light", "ms-settings:nightlight", "blue light warm color evening night mode"],
        ["Startup apps", "ms-settings:startupapps", "startup autostart launch at login run at startup boot"],
        ["Multitasking", "ms-settings:multitasking", "snap windows snap layouts alt tab virtual desktops"],
        ["Focus", "ms-settings:quiethours", "do not disturb dnd focus assist quiet hours"],
        ["Windows Update", "ms-settings:windowsupdate", "updates update check for updates patch upgrade pause updates"],
    ];
    internal static readonly Reading Mantle = FakeRoad.Read("""
        {"ok":true,"features":[
          {"name":"gamemode","label":"Game mode (quick settings)","enabled":true,"ok":true,"chords":[],"options":[{"key":"auto","label":"Turn on by itself when a game starts"}]},
          {"name":"screenshot","label":"Screenshots (Win+Shift+S, PrintScreen)","enabled":true,"ok":true,"chords":["Win+Shift+S","PrintScreen"],"options":[{"key":"folder","label":"Save screenshots to"}]},
          {"name":"clipboard","label":"Clipboard history (Win+V)","enabled":false,"ok":true,"chords":["Win+V"],"options":[]}],
         "shortcuts":[
          {"keys":"Win+V","what":"Clipboard history","ownerLabel":"Clipboard history"},
          {"keys":"Alt+Tab","what":"Window switcher","ownerLabel":"Window switcher"}]}
        """);
    static readonly SettingsSearch It = new(Map, Mantle, Windows);
    static Find Top(string q) => It.For(q).All.First();

    [Theory]
    [InlineData("night", "display.nightlight")]
    [InlineData("startup", "apps.startup")]
    [InlineData("alt tab", "mantle.switcher")]
    [InlineData("alt+tab", "mantle.switcher")]
    [InlineData("save screenshots", "mantle.option.screenshot.folder")]
    [InlineData("brightness", "display.brightness")]
    [InlineData("sound", "section.sound")]
    [InlineData("nghtlt", "display.nightlight")]
    [InlineData("pairing", "bluetooth.radio")]                    // a word of the Windows page that the row took in
    [InlineData("dark mode", "windows.ms-settings:colors")]
    [InlineData("update", "windows.ms-settings:windowsupdate")]
    public void Finds_first(string q, string id) => Assert.Equal(id, Top(q).Id);

    [Fact]
    public void Finds_first_one_of()
    {
        Assert.Contains("bluetooth", Top("bt").Id);
        Assert.Matches(@"clipboard|shortcuts\.Win\+V", Top("win+v").Id);
        Assert.Null(Top("update").To);
        Assert.Equal("ms-settings:windowsupdate", Top("update").Uri);
        Assert.Equal(new Place("mantle", null, "mantle.option.screenshot.folder"), Top("save screenshots").To);
    }

    static int Score(string label, string? keys, string q) => SettingsSearch.Score(SettingsSearch.Norm(label), SettingsSearch.Norm(keys), q);

    [Theory]
    [InlineData("Night light", null, "night light", 1000)]
    [InlineData("Night light", null, "night", 900)]
    [InlineData("Turn on night light", null, "nig lig", 700)]
    [InlineData("Turn on night light", null, "lig nig", 650)]
    [InlineData("Bluetooth", null, "tooth", 600)]
    [InlineData("Colors", "dark mode", "dark mode", 560)]
    [InlineData("Colors", "dark mode", "dar mod", 500)]
    [InlineData("Night light", null, "zzqxw", 0)]
    [InlineData("Night light", null, "", 0)]
    public void Scores(string label, string? keys, string q, int score) => Assert.Equal(score, Score(label, keys, q));

    [Fact]
    public void A_loose_match_scores_less_than_a_keyword_and_loose_letters_do_not_match()
    {
        Assert.InRange(Score("Night light", null, "nghtlt"), 150, 300);
        Assert.Equal(0, SettingsSearch.Fuzzy("night", SettingsSearch.Norm("Snap right")));
        Assert.Equal(0, SettingsSearch.Fuzzy("night", SettingsSearch.Norm("Volume and brightness pop-up")));
    }

    [Fact]
    public void Nothing_typed_or_nothing_found_is_empty()
    {
        Assert.True(It.For("zzqxw").None);
        Assert.True(It.For("   ").None);
    }

    [Fact]
    public void A_windows_page_that_mantle_has_is_one_result()
        => Assert.Single(It.For("night light").All, f => f.Label == "Night light");

    [Fact]
    public void Two_groups_each_with_its_cap()
    {
        var f = It.For("mode");
        Assert.DoesNotContain(f.Mantle, x => x.InWindows); Assert.All(f.Windows, x => Assert.True(x.InWindows));
        Assert.Equal(f.Mantle.Concat(f.Windows), f.All);
        Assert.Equal(3, It.For("e", 3).Mantle.Count);
    }

    [Fact]
    public void Row_ids_are_the_ones_links_use()
    {
        Assert.Equal("mantle.feature.gamemode", SettingsSearch.FeatureRow("gamemode"));
        Assert.Equal("mantle.option.gamemode.auto", SettingsSearch.OptionRow("gamemode", "auto"));
        Assert.Equal("shortcuts.Win+V", SettingsSearch.ShortcutRow("Win+V"));
    }

    [Fact]
    public void A_page_and_its_row_of_the_same_name_are_one_result_that_ranks_as_the_page()
    {
        var it = new SettingsSearch(new SettingsMap(
        [
            Sec("aa", "Aa", 10, Page("gm", "Game Mode", Row("aa.gm.on", "Game Mode", "perf")) with { Help = "made-up" }, Page("other", "Other")),
            Sec("bb", "Bb", 20, Page("gm2", "Game Mode", Row("bb.gm2.x", "Something else", "")) with { Help = "made-up" }, Page("other2", "Other two")),
        ]), Reading.Waiting, []);
        Assert.Equal(["aa.gm.on", "page.bb.gm2"], it.For("game mode").All.Select(f => f.Id));
        Assert.DoesNotContain(it.Index, f => f.Id == "page.aa.gm");
        Assert.Contains("made-up", it.Index.Single(f => f.Id == "aa.gm.on").Words);
    }

    [Fact]
    public void What_is_down_is_found_and_says_so()
    {
        var it = new SettingsSearch(new SettingsMap([Sec("aa", "Aa Things", 1)]), Reading.Fail("no"), []);
        Assert.StartsWith("Down: ", Assert.Single(it.For("things").Mantle).Sub);
    }
}
