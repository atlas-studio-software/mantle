using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>What Electron's accessibility rows promise beside their values: the words under each, what a test run does, and how long a page waits.</summary>
public partial class AccessibilityPagesTests
{
    const string Dry = """{"ok":true,"dryRun":true,"reason":"Test run, nothing changed"}""";
    const string At = "accessibility.";
    static string Said(PageTest t, string id) => t[id].Reason + " " + t[id].Info;
    static RowDef Def(string page, string row) => Pages.Single(p => p.Id == page).Groups.SelectMany(g => g.Rows).Single(r => r.Id == At + page + "." + row);

    // page/row | help | the ms-settings page it stands in for
    const string Words1 = """
        text-size/size|Makes text bigger across Windows and apps; letting go of the slider applies it|easeofaccess-display
        visual-effects/scrollbars|Off: scrollbars shrink out of the way until you point at them|easeofaccess-visualeffects
        visual-effects/transparency|Some windows and surfaces are slightly see-through|
        visual-effects/animations|Windows and apps animate as they open, close and change|
        visual-effects/notify-duration|How long a notification stays on screen|
        mouse-pointer/style|White, black, inverted or a colour of your choice|
        mouse-pointer/color|Used by the custom style|
        mouse-pointer/size|How big the mouse pointer is, from 1 (normal) to 15|easeofaccess-mousepointer
        mouse-pointer/touch-indicator|Show a circle on the screen where you touch it|
        text-cursor/thickness|The width of the blinking text cursor, in pixels|easeofaccess-cursor
        magnifier/start|Zoom in on parts of the screen. Windows logo key + Plus starts it, Windows logo key + Esc closes it|easeofaccess-magnifier
        magnifier/sign-in|Every time you sign in to Windows|
        magnifier/zoom|How far Magnifier zooms in when it starts (100% to 1600%)|
        magnifier/increment|How much each zoom in or out step changes it|
        magnifier/smooth|Softens the jagged edges of zoomed pixels|
        magnifier/invert|Magnifier shows the screen with its colours reversed|
        color-filters/on|Change the colours on the screen to make photos and colours easier to see|easeofaccess-colorfilter
        color-filters/filter|The filter Windows uses when colour filters are on|
        color-filters/shortcut|Windows logo key + Ctrl + C turns them on or off|
        contrast-themes/theme|Colours with more contrast make text and apps easier to see|easeofaccess-highcontrast
        contrast-themes/shortcut|Left Alt + left Shift + Print Screen turns them on or off|
        narrator/start|A screen reader that describes what is on the screen. Windows logo key + Ctrl + Enter starts or stops it|easeofaccess-narrator
        audio/mono|Combine the left and right channels into one|easeofaccess-audio
        audio/flash|For when you cannot hear a notification sound|
        captions/live|Captions for any audio playing on this PC. Windows logo key + Ctrl + L starts it|easeofaccess-closedcaptioning
        speech/voice-access|Control this PC and type with your voice|easeofaccess-speechrecognition
        keyboard/sticky|Press one key at a time for shortcuts like Ctrl + C|easeofaccess-keyboard
        keyboard/sticky-shortcut|Press Shift five times to turn Sticky keys on or off. Off also stops its prompt popping up mid-game|
        keyboard/filter|Ignore brief or repeated keystrokes|
        keyboard/filter-shortcut|Hold the right Shift key for eight seconds to turn Filter keys on or off|
        keyboard/toggle|Play a sound when you press Caps Lock, Num Lock or Scroll Lock|
        keyboard/toggle-shortcut|Hold Num Lock for five seconds to turn Toggle keys on or off|
        keyboard/osk|Type with a mouse, a pen or touch. Windows logo key + Ctrl + O starts it|
        keyboard/access-keys|Underline the letter that picks a menu item or button with Alt, even when Alt is not pressed|
        keyboard/print-screen|Windows' own Snipping overlay|
        mouse/keys|Move the mouse pointer with the number keys|easeofaccess-mouse
        mouse/keys-shortcut|Left Alt + left Shift + Num Lock turns Mouse keys on or off|
        mouse/keys-speed|The top speed of the pointer|
        mouse/keys-acceleration|The time the pointer takes to reach top speed|
        eye-control/state|Use an eye tracker to control the mouse, type and speak|easeofaccess-eyecontrol
        """;

    [Fact]
    public void Every_row_has_electrons_words_under_it_and_answers_for_its_windows_page()
    {
        var pages = Pages.ToDictionary(p => p.Id, p => Open(p.Id).T);
        foreach (var line in Words1.Split('\n'))
        {
            var part = line.Trim().Split('|'); var at = part[0].Split('/');
            var row = pages[at[0]][At + at[0] + "." + at[1]];
            Assert.Equal((part[0], part[1]), (part[0], row.Help));
            string[] uris = part[2].Length > 0 ? ["ms-settings:" + part[2]] : [];
            Assert.Equal((part[0], string.Join(",", uris)), (part[0], string.Join(",", Def(at[0], at[1]).Uris)));
        }
        foreach (var t in pages.Values) t.Dispose();
        Assert.Equal(["ms-settings:easeofaccess"], Def("text-size", "preview").Uris);
    }

    [Fact]
    public void Until_windows_answers_every_row_is_loading_and_no_tool_can_be_started()
    {
        foreach (var page in Pages)
        {
            var road = new FakeRoad().Answer("access.start", """{"ok":true}"""); var late = road.Hold("access.settings");
            using var t = PageTest.Open("accessibility", page, road);
            var rows = page.Groups.SelectMany(g => g.Rows).Where(r => r.From != null).Select(r => r.Id).ToArray();
            foreach (var id in rows) Assert.Equal((id, true, true, (string?)null), (id, t[id].Waiting, t[id].Disabled, t[id].Reason));
            foreach (var id in rows.Where(i => t[i].Def is ButtonRow)) t.Page.Press(id);
            Assert.Equal(0, road.Count("access.start"));
            late.Reply(Values().ToJsonString());
            foreach (var id in rows) Assert.Equal((id, false), (id, t[id].Waiting));
        }
    }

    [Theory]
    [InlineData("visual-effects", "transparency", false)]
    [InlineData("visual-effects", "notify-duration", 60)]
    [InlineData("mouse-pointer", "size", 9)]
    [InlineData("magnifier", "zoom", 300)]
    [InlineData("contrast-themes", "theme", "aquatic")]
    [InlineData("keyboard", "sticky-shortcut", false)]
    [InlineData("mouse", "keys-acceleration", 2000)]
    public void A_test_run_of_any_control_springs_back_says_so_and_reads_nothing_again(string page, string row, object to)
    {
        string id = At + page + "." + row;
        var (t, road) = Open(page); using var _ = t;
        road.Answer("access.set", Dry);
        var was = t[id].Value; int reads = road.Count("access.settings");
        t.Page.Change(id, to switch { bool b => b, int n => n, _ => (Val)(string)to }); t.AdvanceMs(2000);
        Assert.Equal((was, 1, reads), (t[id].Value, road.Count("access.set"), road.Count("access.settings")));
        Assert.Contains("Test run, nothing changed", Said(t, id));
        Assert.Null(t[id].Reason);
    }

    [Fact]
    public void A_test_run_of_a_tool_does_not_say_it_is_starting()
    {
        var (t, road) = Open("magnifier"); using var _ = t;
        road.Answer("access.start", Dry);
        int reads = road.Count("access.settings");
        t.Page.Press(At + "magnifier.start"); t.AdvanceMs(3000);
        Assert.Contains("Test run, nothing changed", Said(t, At + "magnifier.start"));
        Assert.DoesNotContain("starting", Said(t, At + "magnifier.start"));
        Assert.Equal(("Start", false, reads), (t[At + "magnifier.start"].Text, t[At + "magnifier.start"].Disabled, road.Count("access.settings")));
    }

    [Fact]
    public void A_tool_windows_would_not_start_says_why_and_can_be_tried_again()
    {
        var (t, road) = Open("captions"); using var _ = t;
        road.Answer("access.start", """{"ok":false,"reason":"Windows could not start it"}""");
        t.Page.Press(At + "captions.live"); t.AdvanceMs(1500);
        Assert.Equal(("Windows could not start it", "Start", false), (t[At + "captions.live"].Reason, t[At + "captions.live"].Text, t[At + "captions.live"].Disabled));
    }

    [Fact]
    public void The_sample_line_follows_the_text_size_and_goes_back_with_it()
    {
        const string S = At + "text-size.size", P = At + "text-size.preview";
        var (t, road) = Open("text-size"); using var _ = t;
        Assert.Equal((100d, "Drag the slider until this text is easy to read"), (t[P].Value.Number, ((TextPreviewRow)Def("text-size", "preview")).Sample));
        t.Page.Change(S, 150); t.AdvanceMs(300);
        Assert.Equal((150d, 150d), (t[S].Value.Number, t[P].Value.Number));
        road.Answer("access.set", """{"ok":false,"reason":"Windows refused"}""");
        t.Page.Change(S, 200); t.AdvanceMs(300);
        Assert.Equal((150d, 150d, "Windows refused"), (t[S].Value.Number, t[P].Value.Number, t[S].Reason));
    }

    [Theory]
    [InlineData("text-size", "size", 150, "Apps that follow Windows' text size change now; some older desktop apps only after they restart")]
    [InlineData("contrast-themes", "theme", "aquatic", "Windows is switching every window to the contrast theme; it can take a few seconds")]
    public void What_the_helper_adds_about_a_change_is_said_under_the_row(string page, string row, object to, string note)
    {
        string id = At + page + "." + row;
        var (t, road) = Open(page); using var _ = t;
        road.Answer("access.set", new JsonObject { ["ok"] = true, ["now"] = to is int n ? JsonValue.Create(n) : JsonValue.Create((string)to), ["note"] = note }.ToJsonString());
        t.Page.Change(id, to is int m ? (Val)m : (Val)(string)to);
        Assert.Equal((note, (string?)null), (t[id].Info?.Split('\n')[0], t[id].Reason));
    }

    [Fact]
    public void The_pages_wait_for_windows_as_long_as_they_did_before()
    {
        var (t, road) = Open("contrast-themes"); using var _ = t;
        t.Page.Change(At + "contrast-themes.shortcut", false);
        Assert.Equal((10000, 10000), (road.Waits["access.settings"], road.Waits["access.set"]));
        t.Page.Change(At + "contrast-themes.theme", "aquatic");
        Assert.Equal(30000, road.Waits["access.set"]);   // a contrast theme repaints every window first
        var (m, tools) = Open("magnifier"); using var _2 = m;
        m.Page.Press(At + "magnifier.start");
        Assert.Equal(10000, tools.Waits["access.start"]);
    }

    [Fact]
    public void A_shown_only_value_windows_left_out_or_would_not_give_says_so()
    {
        var (t, _) = Open("audio", p => p["values"]!["monoAudio"]!["value"] = null); using var _ = t;
        Assert.Equal("Not reported", t[At + "audio.mono"].Value.Text);
        var (u, _) = Open("audio", p => p["values"]!["monoAudio"] = J("""{"value":null,"why":"access denied"}""")); using var _2 = u;
        Assert.Equal(("—", "Could not be read: access denied"), (u[At + "audio.mono"].Value.Text, u[At + "audio.mono"].Reason));
        var (n, _) = Open("audio", p => p["values"]!.AsObject().Remove("monoAudio")); using var _3 = n;
        Assert.Equal("Windows did not report this setting", n[At + "audio.mono"].Reason);
    }

    [Theory]
    [InlineData("text-size", "size", 1, 150, "150%")]
    [InlineData("text-cursor", "thickness", 1, 5, "5 px")]
    [InlineData("mouse", "keys-speed", 10, 80, "80")]
    [InlineData("mouse", "keys-acceleration", 100, 3000, "3.0 s")]
    public void Each_slider_moves_in_its_own_steps_and_says_its_unit(string page, string row, double step, double at, string says)
    {
        var s = (SliderRow)Def(page, row);
        Assert.Equal((step, says), (s.Step, SettingsLook.Words(s, at)));
    }

    [Fact]
    public void The_zoom_level_is_typed_in_steps_of_25_percent()
    {
        var n = (NumberRow)Def("magnifier", "zoom");
        Assert.Equal((25d, "%"), (n.Step, n.Unit));
    }

    [Fact]
    public void A_page_shown_again_reads_what_windows_has_now()
    {
        string pc = Values().ToJsonString();
        var road = new FakeRoad().Answer("access.settings", _ => pc);
        using var t = PageTest.Open("accessibility", AccessKeyboardPage.Page, road);
        Assert.False(t[At + "keyboard.sticky"].Value.On);
        t.Page.Hide();
        pc = pc.Replace("\"stickyOn\":{\"value\":false}", "\"stickyOn\":{\"value\":true}");
        t.Page.Show();
        Assert.Equal((true, 2), (t[At + "keyboard.sticky"].Value.On, road.Count("access.settings")));
    }
}
