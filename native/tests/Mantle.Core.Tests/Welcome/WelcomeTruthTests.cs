using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mantle.Core.Commands;
using Mantle.Core.Features;
using Mantle.Core.Features.Corners;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.Settings.Sections;
using Mantle.Core.Features.Tray;
using Mantle.Core.Features.Updates;
using Mantle.Core.Features.Welcome;
using Mantle.Core.Keys;
using Mantle.Core.Tests.Features.Updates;
using Xunit;

namespace Mantle.Core.Tests.Welcome;

/// <summary>
/// WEL-051: what the cards say is true of this Mantle. Every key, name and number is read from the code that owns it (the
/// feature catalog, the shortcut list, the corner defaults, the tray menu, the ping list), so changing one there without
/// the card's sentence goes red here.
/// </summary>
public class WelcomeTruthTests
{
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string Repo(string rel) => File.ReadAllText(Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "..", rel)));

    static FeatureDescriptor Feature(string name) => Assert.Single(Catalogs.Features, f => f.Name == name);
    static string KeyFor(string what) => string.Join("+", Assert.Single(WelcomeCards.Keys, k => k.What == what).Keys);

    [Theory]
    [InlineData("Task view", "taskview")]
    [InlineData("Screenshot an area", "screenshot")]
    [InlineData("Mantle Settings", "settings")]
    public void Each_key_on_the_card_is_one_its_feature_answers_from_the_first_start(string what, string feature)
    {
        var f = Feature(feature);
        Assert.Contains(KeyFor(what), f.Chords);
        Assert.True(f.DefaultOn, feature + " is off on a new profile, so its key does nothing yet");
    }

    [Fact]
    public void The_launcher_the_switcher_and_the_kill_switch_have_the_keys_the_cards_name()
    {
        Assert.Equal(ShellShortcuts.Launcher + " works too", Assert.Single(WelcomeCards.Keys, k => k.What == "Open the launcher").Note);
        Assert.Equal(ShellShortcuts.KillSwitch, string.Join("+", Assert.Single(WelcomeCards.Ways, w => w.Name == "Quit").Keys!));
        using var sw = JsonDocument.Parse("{\"ok\":true}");
        var row = Assert.Single(SettingsModel.Shortcuts([], sw.RootElement).OfType<JsonObject>(), r => (string?)r["what"] == "Switch windows");
        Assert.Equal((string?)row["keys"], KeyFor("Switch windows"));
        Assert.True(Feature("switcher").DefaultOn);
    }

    [Fact]
    public void The_corners_are_the_ones_a_new_profile_has()
    {
        foreach (var c in WelcomeCards.CornerOrder)
        {
            Assert.Equal(CornerRules.Defaults.Of(c), WelcomeCards.CornerDefaults[c]);
            Assert.Equal(CornerRules.NameOf(c), WelcomeCards.CornerNames[c], ignoreCase: true);   // the card starts a line with it
        }
        Assert.Equal(CornerRules.ActionNames.OrderBy(a => a.Key, StringComparer.Ordinal), WelcomeCards.CornerLabels.OrderBy(a => a.Key, StringComparer.Ordinal));
        Assert.Equal("Rest the pointer in a corner for a moment.", WelcomeCards.CornersHow);
        Assert.InRange(CornerRules.CornerDwellMs, 150, 600);                               // a rest, and only "a moment" of one
        Assert.True(Feature("corners").DefaultOn);
    }

    [Fact]
    public void The_settings_pages_it_points_to_are_there_under_those_names()
    {
        Assert.Equal("Mantle Settings", SettingsModel.Title);
        Assert.Contains("Hot corners", MantlePage.Page.Groups.Select(g => g.Title));
        Assert.EndsWith("in Mantle Settings, under " + MantlePage.Page.Title + ".", WelcomeCards.CornersOff);
        Assert.EndsWith("in Mantle Settings, under " + ShortcutsPage.Page.Title + ".", WelcomeCards.KeysFoot);
    }

    [Fact]
    public void The_way_back_names_what_the_menus_say()
    {
        string menu = Repo("native/src/Mantle.App/Surfaces/Bar/Chips/BarWindow.More.cs");
        Assert.Contains("MoreItem(\"more.restore\", \"Restore Windows taskbar\"", menu);
        Assert.Contains("MoreItem(\"more.quit\", \"Quit Mantle\"", menu);
        Assert.Contains("\"Click again to quit\"", menu);                                   // "it asks for a second click"
        Assert.Contains("choose Restore Windows taskbar.", WelcomeCards.Ways[0].Text);
        Assert.StartsWith("Quit Mantle is in the same menu (it asks for a second click)", WelcomeCards.Ways[1].Text);

        // after a restore Mantle is paused, and this is the tray's row then
        var paused = TrayModel.Template(new TrayInputs(false, true, [], null, "up", false, true, true, true, [], null));
        string resume = Assert.Single(paused, i => i.Id == "restart").Label;
        Assert.Contains("choose " + resume + " from Mantle’s tray icon", WelcomeCards.Ways[0].Text);
        Assert.Contains("choose " + resume + " from Mantle’s tray icon", WelcomeCards.RestoreDone);
        Assert.Contains("a task named " + Mantle.Core.Boot.LogonTask.Name + " in Task Scheduler", WelcomeCards.Ways[2].Text);
    }

    [Fact]
    public void The_fine_print_says_what_goes_over_the_network_and_how_to_stop_it()
    {
        // who is pinged, and how often
        var set = JsonNode.Parse(Repo("sidecar/ping-targets.json"))!;
        var vias = Regex.Matches(set.ToJsonString(), "\"via\":\"([^\"]+)\"").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(vias);
        Assert.All(vias, v => Assert.True(v.StartsWith("AWS", StringComparison.Ordinal) || v.StartsWith("Akamai/Linode", StringComparison.Ordinal), "the card does not name " + v));
        Assert.Matches(@"\bEveryMs = 2000\b", Repo("sidecar/TopbarPing.cs"));
        Assert.Contains("PING pings AWS and Akamai/Linode servers every 2 seconds while it shows", WelcomeCards.NetworkFoot);

        // the tray's row that stops it
        string label = Feature("topbar").Label;
        var tray = TrayModel.Template(new TrayInputs(false, false, [], null, "up", false, true, true, true, [new TrayItem(TrayItemKind.Checkbox, label)], null));
        Assert.Contains(Assert.Single(tray, i => i.Label == "Features").Submenu!, i => i.Label == label);
        Assert.Contains(label, WelcomeCards.NetworkFoot);
        Assert.Contains("under Features in the tray", WelcomeCards.NetworkFoot);

        // updates: the sentence follows the catalog; the day the feature is in, its name in the tray must be the card's
        var updates = Catalogs.Features.SingleOrDefault(f => f.Name == "updates");
        Assert.Equal(updates != null, WelcomeCards.UpdateChecks);
        Assert.Equal(WelcomeCards.FootFor(updates != null), WelcomeCards.NetworkFoot);
        if (updates != null) Assert.Contains(updates.Label, WelcomeCards.NetworkFoot);
        else Assert.DoesNotContain("GitHub", WelcomeCards.NetworkFoot);

        // an installed copy installs them itself: on until somebody switches it off, and never while the PC is in use
        Assert.Contains("An installed Mantle installs them when nobody uses the PC (Settings: Install updates by itself).", WelcomeCards.FootFor(true));
        Assert.True(UpdatesFeature.AutoDefault);
        var quiet = UpdateMomentTests.Quiet with { IdleSeconds = UpdateMoment.IdleFor };   // nobody at the PC, and nothing going on
        Assert.Null(UpdateMoment.WhyNot(quiet, asked: false));
        Assert.NotNull(UpdateMoment.WhyNot(quiet with { IdleSeconds = 1 }, asked: false));
        Assert.NotNull(UpdateMoment.WhyNot(quiet with { FullScreen = null }, asked: false));   // not known whether something is full screen: not by itself
    }

    [Fact]
    public void A_screenshot_is_only_copied_until_asked_and_the_bars_pins_are_the_taskbars()
    {
        var auto = Assert.Single(Mantle.Core.Features.Screenshot.ScreenshotFeature.Options, o => o.Key == Mantle.Core.Features.Screenshot.Shot.AutoSaveKey);
        Assert.Equal(false, auto.Default);                                                  // "Copied to the clipboard; Save keeps a file"
        Assert.Contains("Save button saves it", auto.Help);
        Assert.Equal("TaskBar", Mantle.Core.Features.Pinned.PinnedReader.PinsSubpath[^1]);  // "the ones pinned to your taskbar"
        Assert.EndsWith("the ones pinned to your taskbar.", WelcomeCards.Items[0].Text);
    }

    [Fact]
    public void The_top_bar_shows_the_three_readings_card_one_names()
    {
        var cells = Mantle.Core.Features.TopBar.TopBarModel.StatCells(null).Select(c => c.Label).ToList();
        foreach (var one in new[] { "CPU", "RAM", "GPU" }) Assert.Contains(one, cells);
        Assert.Contains("CPU, memory and GPU on the right", WelcomeCards.Items[1].Text);
    }
}
