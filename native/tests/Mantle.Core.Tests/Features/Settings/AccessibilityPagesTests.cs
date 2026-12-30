using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// <summary>Accessibility's fourteen pages on a made-up PC (Electron: ui/settings/sections/accessibility.test.js).</summary>
public partial class AccessibilityPagesTests
{
    static JsonNode J(string s) => JsonNode.Parse(s)!;
    const string Only = "Windows applies this inside its own Settings only";
    static JsonNode Values() => J("""
        {"ok":true,"values":{"textSize":{"value":100},"scrollbars":{"value":false},"transparency":{"value":true},"animations":{"value":true},"notifyDuration":{"value":5},
         "pointerStyle":{"value":0,"readOnly":"~"},"pointerColor":{"value":65471,"readOnly":"~"},"pointerSize":{"value":1},"touchIndicator":{"value":1},"cursorIndicator":{"value":0,"readOnly":"~"},"caretWidth":{"value":1},
         "magSignIn":{"value":false},"magZoom":{"value":200},"magIncrement":{"value":100},"magSmooth":{"value":true},"magInvert":{"value":false},
         "colorFilters":{"value":false,"readOnly":"~"},"colorFilter":{"value":0},"colorFilterShortcut":{"value":false},
         "contrastTheme":{"value":"none","themes":[{"value":"none","label":"None","present":true},{"value":"aquatic","label":"Aquatic","present":true},{"value":"desert","label":"Desert","present":false}]},"contrastShortcut":{"value":true},
         "narratorShortcut":{"value":true},"narratorSignIn":{"value":false},"monoAudio":{"value":1,"readOnly":"~"},"flashScreen":{"value":"off"},"captionStyle":{"value":0,"readOnly":"~"},"voiceTyping":{"value":0,"readOnly":"~"},
         "stickyOn":{"value":false},"stickyShortcut":{"value":true},"stickyIndicator":{"value":true},"stickyLock":{"value":true},"stickyTwoKeysOff":{"value":true},"stickySound":{"value":true},
         "filterOn":{"value":false},"filterShortcut":{"value":true},"filterIndicator":{"value":true},"filterBeep":{"value":true},"toggleOn":{"value":false},"toggleShortcut":{"value":true},
         "oskSignIn":{"value":false},"accessKeys":{"value":false},"printScreen":{"value":true},"shortcutWarning":{"value":true},"shortcutSound":{"value":true},
         "mouseKeysOn":{"value":false},"mouseKeysShortcut":{"value":true},"mouseKeysIndicator":{"value":true},"mouseKeysNumLock":{"value":true},"mouseKeysModifiers":{"value":true},"mouseKeysSpeed":{"value":80},"mouseKeysAccel":{"value":3000},
         "eyeControl":{"value":0,"readOnly":"~"}},
         "tools":{"magnifier":{"present":true,"running":false},"narrator":{"present":true,"running":false},"liveCaptions":{"present":true,"running":false},"voiceAccess":{"present":true,"running":false},"osk":{"present":true,"running":false}}}
        """.Replace("\"~\"", "\"" + Only + "\""));

    static readonly PageDef[] Pages =
    [
        AccessTextSizePage.Page, AccessVisualEffectsPage.Page, AccessMousePointerPage.Page, AccessTextCursorPage.Page, AccessMagnifierPage.Page, AccessColorFiltersPage.Page, AccessContrastPage.Page, AccessNarratorPage.Page,
        AccessAudioPage.Page, AccessCaptionsPage.Page, AccessSpeechPage.Page, AccessKeyboardPage.Page, AccessMousePage.Page, AccessEyeControlPage.Page,
    ];

    static (PageTest T, FakeRoad Road) Open(string page, Action<JsonNode>? edit = null)
    {
        var pc = Values(); edit?.Invoke(pc);
        var road = new FakeRoad().Answer("access.settings", _ => pc.DeepClone())
            .Answer("access.set", a => { pc["values"]![a["key"]!.GetValue<string>()]!["value"] = a["value"]!.DeepClone(); return new JsonObject { ["ok"] = true, ["now"] = a["value"]!.DeepClone() }; })
            .Answer("access.start", a => { pc["tools"]![a["tool"]!.GetValue<string>()]!["running"] = true; return J("""{"ok":true}"""); });
        return (PageTest.Open("accessibility", Pages.Single(p => p.Id == page), road), road);
    }

    [Theory]
    [InlineData("visual-effects", "scrollbars", "scrollbars", "Always show scrollbars")]
    [InlineData("visual-effects", "transparency", "transparency", "Transparency effects")]
    [InlineData("visual-effects", "animations", "animations", "Animation effects")]
    [InlineData("magnifier", "sign-in", "magSignIn", "Start Magnifier after sign-in")]
    [InlineData("magnifier", "smooth", "magSmooth", "Smooth edges of images and text")]
    [InlineData("magnifier", "invert", "magInvert", "Invert colours")]
    [InlineData("color-filters", "shortcut", "colorFilterShortcut", "Keyboard shortcut for colour filters")]
    [InlineData("contrast-themes", "shortcut", "contrastShortcut", "Keyboard shortcut for contrast themes")]
    [InlineData("narrator", "shortcut", "narratorShortcut", "Keyboard shortcut for Narrator")]
    [InlineData("narrator", "sign-in", "narratorSignIn", "Start Narrator after sign-in")]
    [InlineData("keyboard", "sticky", "stickyOn", "Sticky keys")]
    [InlineData("keyboard", "sticky-shortcut", "stickyShortcut", "Keyboard shortcut for Sticky keys")]
    [InlineData("keyboard", "sticky-indicator", "stickyIndicator", "Show the Sticky keys icon on the taskbar")]
    [InlineData("keyboard", "sticky-lock", "stickyLock", "Lock shortcut keys when pressed twice in a row")]
    [InlineData("keyboard", "sticky-two-keys", "stickyTwoKeysOff", "Turn off Sticky keys when two keys are pressed at the same time")]
    [InlineData("keyboard", "sticky-sound", "stickySound", "Play a sound when shortcut keys are pressed and released")]
    [InlineData("keyboard", "filter", "filterOn", "Filter keys")]
    [InlineData("keyboard", "filter-shortcut", "filterShortcut", "Keyboard shortcut for Filter keys")]
    [InlineData("keyboard", "filter-indicator", "filterIndicator", "Show the Filter keys icon on the taskbar")]
    [InlineData("keyboard", "filter-beep", "filterBeep", "Beep when keys are pressed or accepted")]
    [InlineData("keyboard", "toggle", "toggleOn", "Toggle keys")]
    [InlineData("keyboard", "toggle-shortcut", "toggleShortcut", "Keyboard shortcut for Toggle keys")]
    [InlineData("keyboard", "osk-sign-in", "oskSignIn", "Start the on-screen keyboard after sign-in")]
    [InlineData("keyboard", "access-keys", "accessKeys", "Underline access keys")]
    [InlineData("keyboard", "print-screen", "printScreen", "Use the Print screen key to open Windows' screen capture")]
    [InlineData("keyboard", "shortcut-warning", "shortcutWarning", "Show a warning message when turning on Sticky, Filter or Toggle keys from the keyboard")]
    [InlineData("keyboard", "shortcut-sound", "shortcutSound", "Make a sound when turning Sticky, Filter or Toggle keys on or off from the keyboard")]
    [InlineData("mouse", "keys", "mouseKeysOn", "Mouse keys")]
    [InlineData("mouse", "keys-shortcut", "mouseKeysShortcut", "Keyboard shortcut for Mouse keys")]
    [InlineData("mouse", "keys-indicator", "mouseKeysIndicator", "Show the Mouse keys icon on the taskbar")]
    [InlineData("mouse", "keys-num-lock", "mouseKeysNumLock", "Only use Mouse keys when Num Lock is on")]
    [InlineData("mouse", "keys-modifiers", "mouseKeysModifiers", "Hold Ctrl to speed up and Shift to slow down")]
    public void A_switch_shows_what_windows_has_and_writes_its_key(string page, string row, string key, string label)
    {
        string id = "accessibility." + page + "." + row;
        var (t, road) = Open(page); using var _ = t;
        bool was = Values()["values"]![key]!["value"]!.GetValue<bool>();
        Assert.Equal((label, was, false), (t[id].Label, t[id].Value.On, t[id].Disabled));
        t.Page.Change(id, !was);
        Assert.Equal("access.set " + new JsonObject { ["key"] = key, ["value"] = !was }.ToJsonString(), road.Last("access.set"));
        t.AdvanceMs(300);
        Assert.Equal(!was, t[id].Value.On);
        Assert.True(road.Count("access.settings") > 1);
    }

    [Theory]
    [InlineData("text-size", "size", "textSize", 100, 150, 100, 225)]
    [InlineData("mouse-pointer", "size", "pointerSize", 1, 4, 1, 15)]
    [InlineData("text-cursor", "thickness", "caretWidth", 1, 3, 1, 20)]
    [InlineData("magnifier", "zoom", "magZoom", 200, 300, 100, 1600)]
    [InlineData("mouse", "keys-speed", "mouseKeysSpeed", 80, 120, 10, 360)]
    [InlineData("mouse", "keys-acceleration", "mouseKeysAccel", 3000, 2000, 1000, 5000)]
    public void A_number_shows_what_windows_has_and_writes_its_key(string page, string row, string key, double was, double to, double min, double max)
    {
        string id = "accessibility." + page + "." + row;
        var (t, road) = Open(page); using var _ = t;
        Assert.Equal(was, t[id].Value.Number);
        var def = Pages.Single(p => p.Id == page).Groups.SelectMany(g => g.Rows).Single(r => r.Id == id);
        Assert.Equal((min, max), def switch { SliderRow s => (s.Min, s.Max), NumberRow n => (n.Min, n.Max), _ => (0, 0) });
        t.Page.Change(id, to); t.AdvanceMs(300);
        Assert.Equal("access.set {\"key\":\"" + key + "\",\"value\":" + to + "}", road.Last("access.set"));
        Assert.Equal(to, t[id].Value.Number);
    }

    [Theory]
    [InlineData("visual-effects", "notify-duration", "notifyDuration", 60, "5 seconds|7 seconds|15 seconds|30 seconds|1 minute|5 minutes")]
    [InlineData("mouse-pointer", "touch-indicator", "touchIndicator", 2, "Off|On|On, darker and larger")]
    [InlineData("magnifier", "increment", "magIncrement", 400, "25%|50%|100%|150%|200%|400%")]
    [InlineData("color-filters", "filter", "colorFilter", 5, "Greyscale|Inverted|Greyscale inverted|Red-green (green weak, deuteranopia)|Red-green (red weak, protanopia)|Blue-yellow (tritanopia)")]
    [InlineData("audio", "flash", "flashScreen", "display", "No flash|Flash the title bar of the active window|Flash the active window|Flash the entire screen")]
    [InlineData("contrast-themes", "theme", "contrastTheme", "aquatic", "None|Aquatic|Desert (not on this PC)")]
    public void A_choice_offers_windows_own_and_writes_its_key(string page, string row, string key, object to, string options)
    {
        string id = "accessibility." + page + "." + row;
        var (t, road) = Open(page); using var _ = t;
        Assert.Equal(options, string.Join("|", t[id].Options.Select(o => o.Label)));
        JsonNode sent = to is int n ? JsonValue.Create(n) : JsonValue.Create((string)to);
        t.Page.Change(id, to is int m ? (Val)m : (Val)(string)to); t.AdvanceMs(300);
        Assert.Equal("access.set " + new JsonObject { ["key"] = key, ["value"] = sent.DeepClone() }.ToJsonString(), road.Last("access.set"));
        Assert.Equal(sent.ToString(), t[id].Value.Node!.ToString());
    }

    [Fact]
    public void Somebodys_own_contrast_theme_is_named()
    {
        const string C = "accessibility.contrast-themes.theme";
        var (t, _) = Open("contrast-themes", p => { p["values"]!["contrastTheme"]!["value"] = "custom"; p["values"]!["contrastTheme"]!["scheme"] = "Made-up Dusk"; }); using var _ = t;
        Assert.Equal(("custom", "Custom (Made-up Dusk)"), (t[C].Value.Text, t[C].Options[^1].Label));
        var (u, _) = Open("contrast-themes", p => p["values"]!["contrastTheme"]!["value"] = "custom"); using var _2 = u;
        Assert.Equal("Custom (another theme)", u[C].Options[^1].Label);
    }

    [Theory]
    [InlineData("mouse-pointer", "style", "White")]
    [InlineData("mouse-pointer", "color", "Not in use (White style)")]
    [InlineData("text-cursor", "indicator", "Off")]
    [InlineData("color-filters", "on", "Off")]
    [InlineData("audio", "mono", "On")]
    [InlineData("captions", "style", "Kept by Windows")]
    [InlineData("speech", "voice-typing", "Windows logo key + H")]
    [InlineData("eye-control", "state", "Needs an eye tracker")]
    public void What_only_windows_changes_is_shown_with_why(string page, string row, string says)
    {
        string id = "accessibility." + page + "." + row;
        var (t, road) = Open(page); using var _ = t;
        Assert.Equal((says, "Read only here: " + Only, (string?)null), (t[id].Value.Text, t[id].Info, t[id].Reason));
        Assert.Equal(0, road.Count("access.set"));
    }

    [Theory]
    [InlineData(6, 65471, "Custom", "#BFFF00")]
    [InlineData(1, 0, "Black", "Not in use (Black style)")]
    [InlineData(2, 0, "Inverted", "Not in use (Inverted style)")]
    [InlineData(4, 0, "Style 4", "Not in use (another style style)")]
    public void The_pointers_colour_is_said_when_its_style_uses_it(int style, int colour, string says, string colourSays)
    {
        var (t, _) = Open("mouse-pointer", p => { p["values"]!["pointerStyle"]!["value"] = style; p["values"]!["pointerColor"]!["value"] = colour; }); using var _ = t;
        Assert.Equal((says, colourSays), (t["accessibility.mouse-pointer.style"].Value.Text, t["accessibility.mouse-pointer.color"].Value.Text));
    }

    [Theory]
    [InlineData("magnifier", "start", "magnifier", "Magnifier", "Magnifier is running: Windows logo key + Esc closes it")]
    [InlineData("narrator", "start", "narrator", "Narrator", "Narrator is running: Windows logo key + Ctrl + Enter stops it")]
    [InlineData("captions", "live", "liveCaptions", "Live captions", "Live captions are running")]
    [InlineData("speech", "voice-access", "voiceAccess", "Voice access", "Voice access is running")]
    [InlineData("keyboard", "osk", "osk", "On-screen keyboard", "The on-screen keyboard is open")]
    public void A_tool_is_started_once_and_then_says_it_runs(string page, string row, string tool, string label, string running)
    {
        string id = "accessibility." + page + "." + row;
        var (t, road) = Open(page); using var _ = t;
        Assert.Equal((label, "Start", false), (t[id].Label, t[id].Text, t[id].Disabled));
        t.Page.Press(id);
        Assert.Equal("access.start {\"tool\":\"" + tool + "\"}", road.Last("access.start"));
        Assert.StartsWith(label + " is starting", t[id].Info);
        t.AdvanceMs(1500);
        Assert.Equal(("Running", true), (t[id].Text, t[id].Disabled));
        var (r, _) = Open(page, p => p["tools"]![tool]!["running"] = true); using var _2 = r;
        Assert.Equal(("Running", true, running), (r[id].Text, r[id].Disabled, r[id].Info));
        var (g, _) = Open(page, p => p["tools"]![tool] = J("""{"present":false,"running":false,"why":"it is not on this PC"}""")); using var _3 = g;
        Assert.Equal((true, "it is not on this PC"), (g[id].Disabled, g[id].Reason));
        var (n, _) = Open(page, p => p["tools"]!.AsObject().Remove(tool)); using var _4 = n;
        Assert.Equal((true, "Windows did not report this tool"), (n[id].Disabled, n[id].Reason));
    }

    [Fact]
    public void A_setting_that_is_missing_unread_or_locked_is_greyed_with_why()
    {
        const string S = "accessibility.visual-effects.";
        var (t, road) = Open("visual-effects", p =>
        {
            var v = p["values"]!;
            v.AsObject().Remove("scrollbars"); v["transparency"] = J("""{"value":null,"why":"access denied"}"""); v["animations"]!["readOnly"] = "a policy on this PC sets it";
        }); using var _ = t;
        Assert.Equal((true, "Windows did not report this setting"), (t[S + "scrollbars"].Disabled, t[S + "scrollbars"].Reason));
        Assert.Equal((true, "Could not be read: access denied"), (t[S + "transparency"].Disabled, t[S + "transparency"].Reason));
        Assert.Equal((true, true, "Read only here: a policy on this PC sets it"), (t[S + "animations"].Value.On, t[S + "animations"].Disabled, t[S + "animations"].Reason));
        Assert.False(t[S + "notify-duration"].Disabled);
        road.Answer("access.set", """{"ok":false,"reason":"Windows refused"}""");
        t.Page.Change(S + "notify-duration", 7);
        Assert.Equal((5d, "Windows refused"), (t[S + "notify-duration"].Value.Number, t[S + "notify-duration"].Reason));
    }

    [Fact]
    public void Every_row_of_an_unread_page_says_why()
    {
        foreach (var page in Pages)
        {
            using var t = PageTest.Open("accessibility", page, new FakeRoad().Answer("access.settings", """{"ok":false,"reason":"the made-up store is locked"}"""));
            foreach (var row in page.Groups.SelectMany(g => g.Rows).Where(r => r.From != null))
                Assert.Equal((row.Id, "These settings could not be read: the made-up store is locked"), (row.Id, t[row.Id].Reason));
        }
    }

    [Fact]
    public void The_pages_carry_their_own_words()
    {
        var (t, _) = Open("text-size"); using var _ = t;
        var preview = Assert.IsType<TextPreviewRow>(AccessTextSizePage.Page.Groups[0].Rows[0]);
        Assert.Equal(("Drag the slider until this text is easy to read", "accessibility.text-size.size"), (preview.Sample, preview.Follows));
        var (k, _) = Open("keyboard"); using var _2 = k;
        Assert.StartsWith("Mantle's own screenshot overlay answers Print Screen while its Screenshots feature is on", k["accessibility.keyboard.print-screen"].Info);
        Assert.Equal(["Sticky keys", "Filter keys", "Toggle keys", "On-screen keyboard, access keys, and Print screen", "Notification preferences"], AccessKeyboardPage.Page.Groups.Select(g => g.Title));
        var accel = Assert.IsType<SliderRow>(AccessMousePage.Page.Groups[0].Rows[^1]);
        Assert.Equal("3.0 s", accel.Format!(3000));
        Assert.Contains(AccessMagnifierPage.Page.Groups[^1].Rows, r => r.Label == "Magnifier reads its settings when it starts; while it is running, its own toolbar changes them.");
    }

    [Fact]
    public void The_section_has_its_14_pages_in_order()
    {
        Assert.Equal(["Text size", "Visual effects", "Mouse pointer and touch", "Text cursor", "Magnifier", "Color filters", "Contrast themes", "Narrator", "Audio", "Captions", "Speech", "Keyboard", "Mouse", "Eye control"],
            Pages.OrderBy(p => p.Order).Select(p => p.Title));
        Assert.Equal(("accessibility", "Accessibility", 90), (AccessibilitySection.Section.Id, AccessibilitySection.Section.Title, AccessibilitySection.Section.Order));
    }
}
