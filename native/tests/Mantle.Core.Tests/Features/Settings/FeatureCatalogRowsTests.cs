using System;
using System.Linq;
using Mantle.Core.Commands;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Every feature Mantle has, and every option of it, drawn on the Mantle page from the real catalog and changed there.
public class FeatureCatalogRowsTests
{
    [Theory]
    [InlineData("apppower", "App power (CPU, memory and graphics limits)", false, "")]
    [InlineData("autopause", "Spotify auto-pause", true, "")]
    [InlineData("clipboard", "Clipboard history (Win+V)", true, "Win+V")]
    [InlineData("clips", "Clips and Record (Win+G)", false, "Win+G")]
    [InlineData("corners", "Hot corners", true, "")]
    [InlineData("deskmenu", "Desktop right-click menu (Shift+right-click: Windows' own)", true, "")]
    [InlineData("downloads", "Downloads shelf (bar)", true, "")]
    [InlineData("emoji", "Emoji picker (Win+.)", true, "Win+., Win+;")]
    [InlineData("files", "Mantle Files (Win+E)", false, "Win+E")]
    [InlineData("gamemode", "Game mode (quick settings)", false, "")]
    [InlineData("gcal", "Google Calendar in the clock's calendar", true, "")]
    [InlineData("helmbadge", "App counts on the bar (Helm: chats that need you)", false, "")]
    [InlineData("jumplist", "Jump lists (right-click an app on the bar)", false, "")]
    [InlineData("layouts", "Window layouts (Mantle menu > Layouts)", true, "")]
    [InlineData("maxfold", "Unfold when windows maximize", true, "")]
    [InlineData("notes", "Quick notes (Win+Alt+N)", true, "Win+Alt+N")]
    [InlineData("ontop", "Keep a window on top (Win+Ctrl+T)", true, "Win+Ctrl+T")]
    [InlineData("osd", "Volume and brightness pop-up", true, "VolumeUp, VolumeDown, VolumeMute")]
    [InlineData("player", "Mantle Player", false, "")]
    [InlineData("powermode", "Power mode switch (quick settings)", false, "")]
    [InlineData("project", "Project (Win+P)", true, "Win+P")]
    [InlineData("qstiles", "Quick settings tiles (Do not disturb, Airplane mode, Focus)", false, "")]
    [InlineData("quicklinks", "Quick links (Win+X)", true, "Win+X")]
    [InlineData("run", "Run (Win+R)", true, "Win+R")]
    [InlineData("screenrec", "Screen recording (Record in Win+Shift+S)", true, "")]
    [InlineData("screenshot", "Screenshots (Win+Shift+S, PrintScreen)", true, "Win+Shift+S, PrintScreen")]
    [InlineData("search", "Search (Win+S)", true, "Win+S")]
    [InlineData("settings", "Mantle Settings (Win+I)", true, "Win+I")]
    [InlineData("snap", "Window snapping (Win+arrows, Win+Z)", true, "Win+Left, Win+Right, Win+Up, Win+Down, Win+Z")]
    [InlineData("spotify", "Spotify queue (now-playing card)", false, "")]
    [InlineData("taskmgr", "Task manager (free RAM for games)", true, "Ctrl+Shift+Esc")]
    [InlineData("taskview", "Task View (Win+Tab)", true, "Win+Tab")]
    [InlineData("timer", "Timer and stopwatch (top bar)", false, "")]
    [InlineData("toasts", "Show notifications in Mantle's style", true, "")]
    [InlineData("topbar", "Top menu bar", true, "Win+Alt+T")]
    [InlineData("unfold", "Unfold on unlock and wake", true, "")]
    [InlineData("widgethide", "Hide desktop widgets under windows", false, "")]
    public void A_feature_has_its_switch_on_by_default(string name, string label, bool rests, string keys)
    {
        var d = Catalogs.Features.Single(f => f.Name == name);
        Assert.Equal((rests, keys), (d.Rest, string.Join(", ", d.Chords)));
        var pc = new MantleFakes(name);
        using var t = PageTest.Open("mantle", MantlePage.Page, pc.Road);
        var id = "mantle.feature." + name;
        Assert.Equal((label, true, false, Tone.Ok), (t[id].Label, t[id].Value.On, t[id].Disabled, t[id].Tone));
        t.Page.Change(id, false);
        Assert.Equal($$"""settings.enable {"feature":"{{name}}","on":false}""", pc.Road.Last("settings.enable"));
        Assert.Equal((false, "Off", null), (t[id].Value.On, t[id].Info, t[id].Reason));
    }

    [Theory]
    [InlineData("clips", "winG", "Win+G opens Mantle's Record panel (Windows' Game Bar otherwise)", true)]
    [InlineData("emoji", "closeAfterInsert", "Close after picking", false)]
    [InlineData("files", "showHidden", "Show hidden files and folders", false)]
    [InlineData("files", "showExtensions", "Show file name extensions", true)]
    [InlineData("gamemode", "auto", "Turn on by itself for games", true)]
    [InlineData("gamemode", "liftSaver", "Lift Energy saver while gaming on battery", false)]
    [InlineData("gamemode", "boost", "Boost: free memory and power for the game", true)]
    [InlineData("player", "folderQueue", "Opening one file queues the rest of its folder", true)]
    [InlineData("player", "resume", "Resume videos where you left off", true)]
    [InlineData("screenrec", "audio", "Record the sound playing on this PC", true)]
    [InlineData("screenrec", "mic", "Record the microphone too", false)]
    [InlineData("screenshot", "autoSave", "Also save every screenshot automatically", false)]
    [InlineData("spotify", "closeForGames", "Close Spotify while I game", true)]
    [InlineData("player", "folderQueue", "Opening one file queues the rest of its folder", true)]
    [InlineData("player", "resume", "Resume videos where you left off", true)]
    [InlineData("spotify", "reviveAfterGames", "Restart Spotify after games", true)]
    [InlineData("topbar", "hidden", "Hide the top bar", false)]
    [InlineData("topbar", "overGames", "Keep the top bar over full-screen games", false)]
    public void A_switch_option_shows_its_default_and_turns(string feature, string key, string label, bool def)
    {
        var pc = new MantleFakes(feature);
        using var t = PageTest.Open("mantle", MantlePage.Page, pc.Road);
        var id = $"mantle.option.{feature}.{key}";
        Assert.IsType<ToggleRow>(t[id].Def);
        Assert.Equal((label, def), (t[id].Label, t[id].Value.On));
        t.Page.Change(id, !def);
        Assert.Equal($$"""settings.option {"feature":"{{feature}}","key":"{{key}}","value":{{(def ? "false" : "true")}}}""", pc.Road.Last("settings.option"));
        Assert.Equal((!def, null), (t[id].Value.On, t[id].Reason));
        Assert.False(t.Has(id + ".reset"));   // a switch is its own way back
    }

    [Theory]
    [InlineData("autopause", "apps", "Pause Spotify while", "media=Another app plays video or sound|any=Any other app makes a sound", "any", "\"any\"", false)]
    [InlineData("files", "defaultView", "View for folders you have not set", "details=Details|list=List|grid=Grid", "grid", "\"grid\"", true)]
    [InlineData("files", "startIn", "Win+E opens", "last=The last folder|home=Home", "home", "\"home\"", true)]
    [InlineData("screenrec", "fps", "Frame rate", "30=30 frames a second|60=60 frames a second", "60", "60", false)]
    [InlineData("screenshot", "mode", "Start in", "rect=Rectangle|window=Window|full=Full screen", "full", "\"full\"", true)]
    [InlineData("unfold", "when", "Play it", "unlock=Every unlock and wake|wake=Only when I open the lid or wake it", "wake", "\"wake\"", false)]
    public void A_choice_option_starts_at_its_first_and_can_be_reset(string feature, string key, string label, string options, string pick, string sent, bool segmented)
    {
        var pc = new MantleFakes(feature);
        using var t = PageTest.Open("mantle", MantlePage.Page, pc.Road);
        var id = $"mantle.option.{feature}.{key}";
        var first = options.Split('|')[0].Split('=');
        Assert.Equal((label, first[0], segmented), (t[id].Label, t[id].Value.ToString(), t[id].Segmented));
        Assert.Equal(options, string.Join("|", t[id].Options.Select(o => o.Value + "=" + o.Label)));
        Assert.False(t.Has(id + ".reset"));

        t.Page.Change(id, t[id].Options.Single(o => o.Value.ToString() == pick).Value);
        Assert.Equal($$"""settings.option {"feature":"{{feature}}","key":"{{key}}","value":{{sent}}}""", pc.Road.Last("settings.option"));   // 60 is a number, not "60"
        Assert.Equal((pick, "Back to " + first[1]), (t[id].Value.ToString(), t[id + ".reset"].Label));

        t.Page.Press(id + ".reset");
        Assert.Equal($$"""settings.option {"feature":"{{feature}}","key":"{{key}}","value":null}""", pc.Road.Last("settings.option"));
        Assert.Equal((first[0], false), (t[id].Value.ToString(), t.Has(id + ".reset")));
    }

    [Theory]
    [InlineData("screenrec", "Save recordings to", "Videos\\Captures")]
    [InlineData("screenshot", "Save screenshots to", "Windows' Screenshots folder")]
    public void A_folder_option_names_where_things_go_until_one_is_picked(string feature, string label, string usual)
    {
        var pc = new MantleFakes(feature);
        using var t = PageTest.Open("mantle", MantlePage.Page, pc.Road);
        var row = t[$"mantle.option.{feature}.saveDir"];
        Assert.Equal((label, true, usual), (row.Label, row.Value.IsNone, ((FolderRow)row.Def).Empty));

        var picked = pc[feature].Options.Single(o => o.Key == "saveDir") with { Value = System.Text.Json.JsonSerializer.SerializeToElement("D:\\Media"), IsDefault = false };
        pc[feature] = pc[feature] with { Options = pc[feature].Options.Select(o => o.Key == "saveDir" ? picked : o).ToArray() };
        pc.Road.Push("settings.changed"); t.AdvanceMs(1000);
        Assert.Equal(("D:\\Media", "Back to " + usual), (t[$"mantle.option.{feature}.saveDir"].Value.ToString(), t[$"mantle.option.{feature}.saveDir.reset"].Label));
        // the row keeps what it was made with, so its words for "nothing picked" are never the folder that was picked
        Assert.Equal(usual, ((FolderRow)t[$"mantle.option.{feature}.saveDir"].Def).Empty);
        t.Page.Press($"mantle.option.{feature}.saveDir.reset");
        Assert.Equal((true, usual), (t[$"mantle.option.{feature}.saveDir"].Value.IsNone, ((FolderRow)t[$"mantle.option.{feature}.saveDir"].Def).Empty));
    }

    [Fact]
    public void Spotifys_trim_size_is_a_number_with_its_limits_and_unit()
    {
        var pc = new MantleFakes("spotify");
        using var t = PageTest.Open("mantle", MantlePage.Page, pc.Road);
        const string id = "mantle.option.spotify.trimAboveMB";
        var def = (NumberRow)t[id].Def;
        Assert.Equal(("Trim the hidden Spotify above", 50, 4000, 50, "MB"), (t[id].Label, def.Min, def.Max, def.Step, def.Unit));
        var usual = Mantle.Core.Features.Spotify.SpotifyTrim.AboveMb;
        Assert.Equal(usual, t[id].Value.Number);
        t.Page.Change(id, 1200);
        Assert.Equal("""settings.option {"feature":"spotify","key":"trimAboveMB","value":1200}""", pc.Road.Last("settings.option"));
        Assert.Equal((1200, $"Back to {usual} MB"), (t[id].Value.Number, t[id + ".reset"].Label));
    }

    [Fact]
    public void Nothing_in_the_catalog_is_missing_from_the_page()
    {
        var pc = new MantleFakes(Catalogs.Features.Select(MantleFakes.Info));
        using var t = PageTest.Open("mantle", MantlePage.Page, pc.Road);
        foreach (var f in Catalogs.Features)
        {
            Assert.True(t.Has("mantle.feature." + f.Name), f.Name);
            foreach (var o in f.Options) Assert.True(t.Has($"mantle.option.{f.Name}.{o.Key}"), $"{f.Name}.{o.Key}");
        }
        Assert.DoesNotContain(t.Page.View.Rows, r => r.Reason?.StartsWith("This page cannot edit", StringComparison.Ordinal) == true);
    }
}
