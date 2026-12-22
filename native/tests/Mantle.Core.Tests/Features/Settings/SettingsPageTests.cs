using System;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features;
using Mantle.Core.Features.Settings;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

// Round 3a, App half: what the Mantle Settings island draws, from the Product Designer's native spec
// apps-r3/native/SETTINGS.md (proto/designs b1854f3): groups, names, status lines, the switch, find and refusals.
public class SettingsPageTests
{
    /// One features.list record, as FeatureCommands writes it.
    static JsonElement F(string name, string label, bool enabled = true, bool ok = true, string reason = "", bool running = true,
        bool stopped = false, string? resting = null, bool loaded = true, bool keys = true, string keysReason = "", string? broken = null,
        string[]? chords = null) =>
        FeatureCommands.ListJson(new[] { new FeatureInfo(name, label, chords ?? Array.Empty<string>(), Array.Empty<string>(), enabled, ok, reason, running, stopped, resting,
            Array.Empty<string>(), loaded, keys, keysReason, broken, Array.Empty<OptionView>()) })[0];

    static JsonElement List(params JsonElement[] fs) => JsonDocument.Parse("[" + string.Join(",", fs.Select(f => f.GetRawText())) + "]").RootElement.Clone();

    [Fact]
    public void Every_placed_feature_has_one_group_and_anything_else_is_under_Other()
    {
        Assert.Equal(new[] { "Bar", "Windows and keys", "Screenshots and recording", "Pop-ups and desktop", "Games and power" }, SettingsPage.Groups.Select(g => g.Group));
        Assert.Equal(26, SettingsPage.Groups.Sum(g => g.Features.Length));
        Assert.Equal(26, SettingsPage.Groups.SelectMany(g => g.Features).Distinct().Count());
        Assert.Equal("Bar", SettingsPage.GroupOf("topbar"));
        Assert.Equal("Games and power", SettingsPage.GroupOf("autopause"));
        Assert.Equal(new[] { "Windows and keys", "Windows and keys" }, new[] { "run", "search" }.Select(SettingsPage.GroupOf));
        Assert.All(SettingsPage.WithOptions, n => Assert.Equal("Screenshots and recording", SettingsPage.GroupOf(n)));
        Assert.Equal(SettingsPage.Other, SettingsPage.GroupOf("files"));
        // every name the spec places is a real catalog feature (a new feature lands under Other until the spec places it)
        var catalog = Mantle.Core.Commands.Catalogs.Features.Select(d => d.Name).ToHashSet();
        Assert.All(SettingsPage.Groups.SelectMany(g => g.Features), n => Assert.Contains(n, catalog));
        Assert.False(SettingsPage.Listed(SettingsFeature.Name));
    }

    [Fact]
    public void A_rows_name_is_the_label_before_its_brackets_and_on_shows_what_is_inside()
    {
        Assert.Equal("Downloads shelf", SettingsPage.NameOf("Downloads shelf (bar)"));
        Assert.Equal("App counts on the bar", SettingsPage.NameOf("App counts on the bar (Helm: chats that need you)"));
        Assert.Equal("Hot corners", SettingsPage.NameOf("Hot corners"));
        var notes = SettingsPage.RowOf(F("notes", "Quick notes (Win+Alt+N)", chords: new[] { "Win+Alt+N" }));
        Assert.Equal("Quick notes", notes.Label);
        Assert.Equal("Win+Alt+N", notes.Status);
        Assert.Equal(SettingsPage.Tone.Quiet, notes.Tone);
        Assert.True(notes.On);
        Assert.False(notes.Locked);
        Assert.Equal("Quick settings", SettingsPage.RowOf(F("gamemode", "Game mode (quick settings)")).Status);   // the spec's capital
        Assert.Equal("Top bar", SettingsPage.RowOf(F("timer", "Timer and stopwatch (top bar)")).Status);
        Assert.Equal(SettingsPage.OnWords, SettingsPage.RowOf(F("corners", "Hot corners")).Status);
    }

    [Fact]
    public void Each_state_has_its_status_line_ink_and_switch_first_match_wins()
    {
        var off = SettingsPage.RowOf(F("corners", "Hot corners", enabled: false));
        Assert.Equal((SettingsPage.OffWords, SettingsPage.Tone.Quiet, false, false), (off.Status, off.Tone, off.On, off.Locked));

        var rest = SettingsPage.RowOf(F("autopause", "Spotify auto-pause", resting: "VALORANT runs"));
        Assert.Equal((SettingsPage.RestingWords, SettingsPage.Tone.Quiet, true), (rest.Status, rest.Tone, rest.On));

        var keys = SettingsPage.RowOf(F("clipboard", "Clipboard history (Win+V)", keys: false, keysReason: "the hook is not running", chords: new[] { "Win+V" }));
        Assert.Equal("On, but its keys aren't working: the hook is not running", keys.Status);
        Assert.Equal(SettingsPage.Tone.Warn, keys.Tone);

        var bad = SettingsPage.RowOf(F("snap", "Window snapping", loaded: false, reason: "it threw at load"));
        Assert.Equal("Didn't load: it threw at load", bad.Status);
        Assert.Equal((SettingsPage.Tone.Warn, false, true), (bad.Tone, bad.On, bad.Locked));

        var stopped = SettingsPage.RowOf(F("osd", "Volume and brightness pop-up", stopped: true));
        Assert.Equal((SettingsPage.StoppedWords, SettingsPage.Tone.Warn, false, true), (stopped.Status, stopped.Tone, stopped.On, stopped.Locked));

        var broken = SettingsPage.RowOf(F("toasts", "Show notifications in Mantle's style", broken: "it crashed 3 times"));
        Assert.Equal("Stopped after an error: it crashed 3 times", broken.Status);
        Assert.Equal(SettingsPage.Tone.Down, broken.Tone);

        var sick = SettingsPage.RowOf(F("taskview", "Task View (Win+Tab)", ok: false, reason: "the view is not drawn yet", chords: new[] { "Win+Tab" }));
        Assert.Equal("On, but it isn't working: the view is not drawn yet", sick.Status);   // keys fine, health not: a decision in code
        Assert.Equal(SettingsPage.Tone.Warn, sick.Tone);

        // first match wins: a feature that did not load is that, even if it is also off
        Assert.StartsWith("Didn't load", SettingsPage.RowOf(F("x", "X", enabled: false, loaded: false)).Status);
    }

    [Fact]
    public void An_empty_reason_ends_the_line_at_the_phrase_with_no_colon_and_a_reason_follows_one()
    {
        // empty: the phrase alone, no colon, no "no reason was given" tail (the Product Designer's design check of c701fe35)
        var sick = SettingsPage.RowOf(F("taskview", "Task View (Win+Tab)", ok: false));
        Assert.Equal(("On, but it isn't working", SettingsPage.Tone.Warn), (sick.Status, sick.Tone));
        var bad = SettingsPage.RowOf(F("snap", "Window snapping", loaded: false, reason: "  "));
        Assert.Equal(("Didn't load", SettingsPage.Tone.Warn, true), (bad.Status, bad.Tone, bad.Locked));
        var keys = SettingsPage.RowOf(F("clipboard", "Clipboard history (Win+V)", keys: false, chords: new[] { "Win+V" }));
        Assert.Equal(("On, but its keys aren't working", SettingsPage.Tone.Warn), (keys.Status, keys.Tone));
        Assert.DoesNotContain(new[] { sick.Status, bad.Status, keys.Status }, t => t.Contains(':') || t.Contains("no reason"));

        // non-empty: the phrase, a colon and the reason; the warn ink stays
        var sick2 = SettingsPage.RowOf(F("taskview", "Task View (Win+Tab)", ok: false, reason: "the view is not drawn yet"));
        Assert.Equal(("On, but it isn't working: the view is not drawn yet", SettingsPage.Tone.Warn), (sick2.Status, sick2.Tone));
        Assert.Equal("Didn't load: it threw at load", SettingsPage.RowOf(F("snap", "Window snapping", loaded: false, reason: "it threw at load")).Status);
        // the keys line takes keysReason, else the feature's reason
        Assert.Equal("On, but its keys aren't working: the hook is not running",
            SettingsPage.RowOf(F("clipboard", "Clipboard history (Win+V)", keys: false, reason: "the hook is not running", chords: new[] { "Win+V" })).Status);
        Assert.Equal("Didn't load", SettingsPage.Why("Didn't load", ""));
        Assert.Equal("Didn't load: x", SettingsPage.Why("Didn't load", "x"));
    }

    [Fact]
    public void The_list_leaves_Settings_out_keeps_the_spec_order_and_find_matches_names_keys_and_chords()
    {
        var rows = SettingsPage.Rows(List(
            F("settings", "Mantle Settings (Win+I)", chords: new[] { "Win+I" }),
            F("gcal", "Google Calendar in the clock's calendar"),
            F("topbar", "Top menu bar", chords: new[] { "Win+Alt+T" }),
            F("clipboard", "Clipboard history (Win+V)", chords: new[] { "Win+V" }),
            F("files", "Mantle Files")));
        Assert.DoesNotContain(rows, r => r.Name == "settings");
        var all = SettingsPage.Build(rows, null);
        Assert.Equal(new[] { "Bar", "Windows and keys", SettingsPage.Other }, all.Select(g => g.Name));
        Assert.Equal(new[] { "topbar", "gcal" }, all[0].Rows.Select(r => r.Name));   // the spec's order, not the list's

        Assert.Equal(new[] { "clipboard" }, SettingsPage.Build(rows, "  CLIP ").SelectMany(g => g.Rows).Select(r => r.Name));
        Assert.Equal(new[] { "topbar" }, SettingsPage.Build(rows, "win+alt").SelectMany(g => g.Rows).Select(r => r.Name));   // a chord
        Assert.Equal(new[] { "gcal" }, SettingsPage.Build(rows, "gcal").SelectMany(g => g.Rows).Select(r => r.Name));        // the key
        Assert.Empty(SettingsPage.Build(rows, "zzz"));
        Assert.Equal("No setting matches “zzz”", SettingsPage.NoMatch(" zzz "));
    }

    static JsonElement Opts(string feature, bool enabled, string options) => JsonDocument.Parse(
        $"{{\"name\":\"{feature}\",\"label\":\"X\",\"enabled\":{(enabled ? "true" : "false")},\"ok\":true,\"loaded\":true,\"keys\":true,\"chords\":[],\"options\":[{options}]}}").RootElement;

    const string Fps = "{\"key\":\"fps\",\"label\":\"Frame rate\",\"help\":\"H\",\"type\":\"choice\",\"default\":30,\"value\":60,\"isDefault\":false,\"note\":null,"
        + "\"choices\":[{\"value\":30,\"label\":\"30 frames a second\"},{\"value\":60,\"label\":\"60 frames a second\"}]}";
    static string Dir(string value, bool isDefault, string note = "null") =>
        "{\"key\":\"saveDir\",\"label\":\"Save to\",\"help\":\"H\",\"type\":\"folder\",\"default\":null,\"value\":" + value + ",\"isDefault\":" + (isDefault ? "true" : "false") + ",\"note\":" + note + ",\"defaultLabel\":\"Windows' folder\"}";

    [Fact]
    public void A_features_settings_are_read_as_switches_choices_and_folders()
    {
        var row = SettingsPage.RowOf(Opts("screenrec", true, Fps + ",{\"key\":\"mic\",\"label\":\"Microphone\",\"help\":\"\",\"type\":\"bool\",\"default\":false,\"value\":true,\"isDefault\":false,\"note\":null},"
            + Dir("\"C:/shots\"", false) + ",{\"key\":\"n\",\"type\":\"number\",\"value\":1}"));
        Assert.Equal(new[] { "screenrec.fps", "screenrec.mic", "screenrec.saveDir" }, row.Options.Select(o => o.Id));   // a number is not drawn here
        var fps = row.Options[0];
        Assert.Equal((SettingsPage.OptKind.Choice, "60", "H", true, true), (fps.Kind, fps.Value, fps.Line, fps.Tall, fps.Enabled));
        Assert.Equal(new[] { ("30", "30 frames a second"), ("60", "60 frames a second") }, fps.Choices);
        Assert.True(row.Options[1].On);
        var dir = row.Options[2];
        Assert.Equal(("C:/shots", true, "Back to Windows' folder"), (dir.Line, dir.CanReset, dir.ResetTip));

        var home = SettingsPage.RowOf(Opts("screenrec", false, Dir("null", true))).Options[0];
        Assert.Equal(("Windows' folder", false, false), (home.Line, home.CanReset, home.Enabled));                      // off: greyed
        var gone = SettingsPage.RowOf(Opts("screenrec", true, Dir("null", true, "\"the saved folder is gone\""))).Options[0];
        Assert.Equal(("The saved folder is gone: Windows' folder", SettingsPage.Tone.Warn), (gone.Line, gone.Tone));
        Assert.Empty(SettingsPage.RowOf(Opts("corners", true, Fps)).Options);                                          // not drawn for the others yet

        var now = SettingsPage.With(row, dir with { Line = "D:/x" });
        Assert.Equal("D:/x", now.Options[2].Line);
        Assert.Same(fps, now.Options[0]);
        Assert.Equal("Couldn't change it: no", SettingsPage.OptionRefusedLine("no"));
    }

    [Fact]
    public void Find_shows_a_feature_by_its_settings_names_and_a_link_can_name_one_setting()
    {
        var rows = SettingsPage.Rows(List(Opts("screenrec", true, Fps), F("corners", "Hot corners")));
        Assert.Equal(new[] { "screenrec" }, SettingsPage.Build(rows, "frame rate").SelectMany(g => g.Rows).Select(r => r.Name));
        Assert.Equal("screenrec.fps", SettingsPage.FeatureOfRow("screenrec.fps", new[] { "screenrec", "screenrec.fps" }));
        Assert.Equal("screenrec", SettingsPage.FeatureOfRow("screenrec.mic", new[] { "screenrec", "screenrec.fps" }));
    }

    [Fact]
    public void A_refusal_is_said_in_words_and_a_link_row_finds_its_feature()
    {
        Assert.Equal("Couldn't switch it: the switch did not move", SettingsPage.RefusedLine("the switch did not move"));
        var yes = JsonDocument.Parse("{\"ok\":true,\"reason\":null}").RootElement;
        var no = JsonDocument.Parse("{\"ok\":false,\"reason\":\"Hot corners was stopped when Mantle put Windows back\"}").RootElement;
        Assert.Equal((true, (string?)null), SettingsPage.EnableAnswer(true, yes, null));
        Assert.Equal((false, "Hot corners was stopped when Mantle put Windows back"), SettingsPage.EnableAnswer(true, no, null));
        Assert.Equal((false, "the host is busy"), SettingsPage.EnableAnswer(false, default, "the host is busy"));
        Assert.Equal((false, "the switch did not move"), SettingsPage.EnableAnswer(true, JsonDocument.Parse("{\"ok\":false}").RootElement, null));

        var names = new[] { "corners", "gcal", "notes" };
        Assert.Equal("corners", SettingsPage.FeatureOfRow("corners", names));
        Assert.Equal("corners", SettingsPage.FeatureOfRow("corners.delay", names));
        Assert.Equal("gcal", SettingsPage.FeatureOfRow("time.datetime.gcal", names));
        Assert.Null(SettingsPage.FeatureOfRow("display.scale", names));
        Assert.Null(SettingsPage.FeatureOfRow(null, names));
    }

    [Fact]
    public void A_refusal_with_no_reason_ends_at_the_phrase_with_no_colon()
    {
        // the no-colon rule for the refusal line too (the Product Designer's check t_420e84)
        Assert.Equal("Couldn't switch it", SettingsPage.RefusedLine(null));
        Assert.Equal("Couldn't switch it", SettingsPage.RefusedLine(""));
        Assert.Equal("Couldn't switch it", SettingsPage.RefusedLine("  "));
        Assert.Equal("Couldn't switch it: the host is busy", SettingsPage.RefusedLine(" the host is busy "));
        Assert.DoesNotContain("no reason was given", SettingsPage.RefusedLine(null));
    }
}
