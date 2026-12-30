using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Settings.Kit;
using Mantle.Core.Features.Settings.Sections;
using Xunit;

namespace Mantle.Core.Tests.Features.Settings;

/// Personalization: every read of it, every change, and what it says when Windows refuses. Made-up answers only.
public class PersonalizationPagesTests
{
    const string Bg = "personalization.background.", Co = "personalization.colors.", Lk = "personalization.lock.", Fo = "personalization.fonts.";
    static PageTest Open(PageDef page, FakeRoad road) => PageTest.Open("personalization", page, road);
    const string Three = "\"presets\":{\"ok\":true,\"reason\":\"\",\"note\":\"\",\"items\":["
        + "{\"id\":\"builtin:dunes\",\"title\":\"Dunes\",\"category\":\"Desert\",\"credit\":\"A. Person\",\"creditUrl\":\"https://unsplash.com/photos/x\",\"thumb\":\"X:\\\\made-up\\\\dunes.jpg\",\"health\":{\"ok\":true}},"
        + "{\"id\":\"builtin:bay\",\"title\":\"Bay\",\"category\":\"Water\",\"credit\":\"\",\"health\":{\"ok\":true}},"
        + "{\"id\":\"builtin:reef\",\"title\":\"Reef\",\"category\":\"Water\",\"credit\":\"B. Person\",\"health\":{\"ok\":false,\"reason\":\"the file is gone\"}}]}";

    [Fact]
    public void Open_Wallpapers_opens_the_window_and_a_refusal_is_said()
    {
        var road = new Windows().Road().Answer("wallpaper.open", """{"ok":true}""");
        using (var t = Open(BackgroundPage.Page, road)) { t.Page.Press(Bg + "wallpapers"); Assert.Contains("wallpaper.open {}", road.Calls); Assert.Null(t[Bg + "wallpapers"].Reason); }
        road.Answer("wallpaper.open", """{"ok":false,"reason":"a game is running"}""");
        using (var t = Open(BackgroundPage.Page, road)) { t.Page.Press(Bg + "wallpapers"); Assert.Contains("a game is running", t[Bg + "wallpapers"].Reason); }
    }

    [Fact]
    public void The_gallery_shows_the_librarys_photos_and_every_press_goes_to_the_library()
    {
        string at = "builtin:dunes";
        var road = new Windows().Road();
        road.Answer("wallpaper.list", _ => "{\"ok\":true,\"items\":[],\"current\":{\"id\":\"" + at + "\",\"title\":\"T\",\"preset\":true,\"health\":{\"ok\":true}}," + Three + "}");
        road.Answer("wallpaper.set", a => { at = (string)a!["id"]!; return "{\"ok\":true,\"id\":\"" + at + "\"}"; });
        road.Answer("wallpaper.shuffle", _ => { at = "builtin:dunes"; return "{\"ok\":true,\"id\":\"" + at + "\"}"; });
        road.Answer("wallpaper.creditOpen", """{"ok":false,"reason":"Windows did not open the browser"}""");
        using var t = Open(BackgroundPage.Page, road);
        var data = Assert.IsType<TilesData>(t[Bg + "builtin"].Data);
        Assert.Equal(["All", "Desert", "Water"], data.Categories);
        Assert.Equal(["Dunes", "Bay", "Reef"], data.Tiles.Select(x => x.Label));
        Assert.Equal(("A. Person on Unsplash", @"X:\made-up\dunes.jpg", null), (data.Tiles[0].Credit, data.Tiles[0].Picture, data.Tiles[0].Reason));
        Assert.Null(data.Tiles[1].Credit);
        Assert.Equal("it cannot be used: the file is gone", data.Tiles[2].Reason);
        Assert.Equal("builtin:dunes", t[Bg + "builtin"].Value.Text);

        t.Page.Change(Bg + "builtin", "builtin:bay");
        Assert.Contains("wallpaper.set {\"id\":\"builtin:bay\"}", road.Calls);
        Assert.Equal("builtin:bay", t[Bg + "builtin"].Value.Text);
        t.Page.Press(Bg + "builtin", "shuffle", "Desert");
        Assert.Contains("wallpaper.shuffle {\"category\":\"Desert\"}", road.Calls);
        Assert.Equal("builtin:dunes", t[Bg + "builtin"].Value.Text);
        t.Page.Press(Bg + "builtin", "credit");
        Assert.Contains("wallpaper.creditOpen {\"id\":\"builtin:dunes\"}", road.Calls);
        Assert.Contains("Windows did not open the browser", t[Bg + "builtin"].Reason);
        Assert.Equal("builtin:dunes", t[Bg + "builtin"].Value.Text);
    }

    [Fact]
    public void A_gallery_that_cannot_be_shown_says_why()
    {
        string Said(string presets)
        {
            var road = new Windows().Road().Answer("wallpaper.list", "{\"ok\":true,\"items\":[]" + presets + "}");
            using var t = Open(BackgroundPage.Page, road);
            return t[Bg + "builtin"].Reason ?? "";
        }
        Assert.Contains("sends no list", Said(""));
        Assert.Contains("the list is not readable", Said(""","presets":{"ok":false,"reason":"the list is not readable","items":[]}"""));
        Assert.Contains("came back empty", Said(""","presets":{"ok":true,"items":[]}"""));
        Assert.Contains("No built-in photo can be used", Said(""","presets":{"ok":true,"items":[{"id":"builtin:a","title":"A","health":{"ok":false,"reason":"gone"}}]}"""));
        Assert.Equal("", Said("," + Three));
        var off = new Windows().Road().Answer("wallpaper.list", """{"ok":false,"reason":"the wallpaper library is not here"}""");
        using var u = Open(BackgroundPage.Page, off);
        Assert.StartsWith("The built-in wallpapers could not be read", u[Bg + "builtin"].Reason);
    }

    static string? Shown(RowView r) => r.Options.FirstOrDefault(o => o.Value.ToString() == r.Value.ToString())?.Label;

    // ---- a made-up Windows that remembers what perso.set changed ----

    sealed class Windows
    {
        public readonly JsonObject Background = JsonNode.Parse("""
            {"ok":true,"kind":"picture","picture":"C:\\Pics\\lake.jpg","pictureExists":true,"fit":"fit","color":"#112233","livelyRunning":false,
             "recent":[{"path":"C:\\Pics\\lake.jpg","exists":true},{"path":"C:\\Pics\\gone.jpg","exists":false},{"path":"C:\\Pics\\hill.jpg","exists":true}],
             "slideshow":{"folder":"C:\\Pics\\Album","intervalMs":600000,"shuffle":false}}
            """)!.AsObject();
        public readonly JsonObject Colors = JsonNode.Parse("""
            {"ok":true,"accent":"#0078D4","swatches":["#0078D4","#E74856"],
             "values":{"systemLight":{"on":false},"appsLight":{"on":true},"transparency":{"on":true},"autoAccent":{"on":false},"accentOnStart":{"on":false},"accentOnTitleBars":{"on":false}}}
            """)!.AsObject();
        public string? Refuse;
        public FakeRoad Road()
        {
            var road = new FakeRoad();
            road.Answer("wallpaper.list", """{"ok":true,"items":[]}""");
            road.Answer("theme.get", """{"ok":true,"mode":"dark","theme":"dark"}""").Answer("look.get", Shared());
            road.Answer("perso.background", _ => Background.ToJsonString()).Answer("perso.colors", _ => Colors.ToJsonString());
            road.Answer("perso.set", a =>
            {
                string key = (string)a!["key"]!; var v = a["value"]!.DeepClone();
                if (key == Refuse) return """{"ok":false,"reason":"it is locked"}""";
                if (Colors["values"]![key] is JsonObject o) o["on"] = v.DeepClone();
                else if (key == "accent") Colors["accent"] = v.DeepClone();
                else if (key is "picture" or "solid" or "slideshow") { Background["kind"] = key; if (key == "picture") { Background["picture"] = v.DeepClone(); Background["pictureExists"] = true; } if (key == "solid") Background["color"] = v.DeepClone(); if (key == "slideshow") Background["slideshow"]!["folder"] = v.DeepClone(); }
                else if (key == "interval") Background["slideshow"]!["intervalMs"] = v.DeepClone();
                else if (key == "shuffle") Background["slideshow"]!["shuffle"] = v.DeepClone();
                else Background[key] = v.DeepClone();
                return new JsonObject { ["ok"] = true, ["now"] = v }.ToJsonString();
            });
            return road;
        }
    }
    static string Set(string key, string json) => "perso.set {\"key\":\"" + key + "\",\"value\":" + json + "}";

    static string Shared(System.Action<JsonNode>? edit = null)
    {
        var v = JsonNode.Parse("""
            {"ok":true,"theme":"dark","glassLook":"dark","sync":{"on":true,"state":"ok","text":"In sync"},"glass":{"dim":0.2,"dimAuto":true},"accent":{"hue":null},
             "guard":{"ok":true,"text":"Top band dimmed 20%","alpha":0.2,"light":{"ok":true,"alpha":0.4}},
             "desktop":{"ok":true,"text":"Shared from Mantle"},"windows":{"ok":true,"text":"Windows shows it too"},"lock":{"ok":true}}
            """)!;
        edit?.Invoke(v);
        return v.ToJsonString();
    }

    // ---- Background ----

    [Fact]
    public void Background_says_which_Mantle_wallpaper_plays_and_why_one_cannot()
    {
        var road = new Windows().Road();
        using (var t = Open(BackgroundPage.Page, road))
        {
            Assert.Equal(("None chosen", Tone.Warn), (t[Bg + "mantle"].Value.Text, t[Bg + "mantle"].Tone));
            Assert.Equal("Not running", t[Bg + "lively"].Value.Text);
        }
        road.Answer("wallpaper.list", """{"ok":true,"playback":{"paused":true,"reason":"on battery"},"items":[{"title":"Rain","typeLabel":"Video","selected":true,"health":{"ok":true}},{"title":"Sun"}]}""");
        using (var t = Open(BackgroundPage.Page, road))
        {
            Assert.Equal("Rain (Video)", t[Bg + "mantle"].Value.Text);
            Assert.Equal(("Mantle plays it above Windows' background; 2 in its library", "Paused now: on battery"), (t[Bg + "mantle"].Help, t[Bg + "mantle"].Info));
        }
        road.Answer("wallpaper.list", """{"ok":true,"current":{"title":"Dunes","preset":true,"credit":"A. Person","health":{"ok":false,"reason":"the file is gone"}},"items":[{"title":"Sun"}]}""");
        using (var t = Open(BackgroundPage.Page, road))
        {
            Assert.Equal(("Dunes (Built-in photo)", "It cannot show: the file is gone"), (t[Bg + "mantle"].Value.Text, t[Bg + "mantle"].Reason));
            Assert.Equal("Photo by A. Person on Unsplash; 1 in its library", t[Bg + "mantle"].Help);
        }
        road.Answer("wallpaper.list", """{"ok":false,"reason":"the wallpaper library is not here"}""");
        using (var t = Open(BackgroundPage.Page, road)) Assert.StartsWith("Mantle's wallpaper could not be read", t[Bg + "mantle"].Reason);
    }

    [Fact]
    public void Whether_Windows_own_picture_follows_is_one_row()
    {
        var road = new Windows().Road();
        (string?, Tone, string?, string?) Row() { using var t = Open(BackgroundPage.Page, road); var l = t[Bg + "follows"]; return (l.Value.Text, l.Tone, l.Help, l.Reason); }
        const string usual = "Mantle sets Windows' own background and the lock screen to the same picture";
        Assert.Equal(("Nothing to match yet", Tone.None, usual, null), Row());
        void Say(string wall, string screen) => road.Answer("wallpaper.list", "{\"ok\":true,\"items\":[],\"windows\":{\"wallpaper\":" + wall + ",\"lock\":" + screen + "}}");
        Say("null", "null");
        Assert.Equal("Nothing to match yet", Row().Item1);
        Say("""{"ok":true,"text":"Windows' wallpaper matches","reason":""}""", """{"ok":true,"text":"The lock screen matches","reason":""}""");
        Assert.Equal(("Yes", Tone.Ok, "Windows' wallpaper matches; The lock screen matches", null), Row());
        Say("""{"ok":true,"text":"Windows' wallpaper matches","reason":""}""", """{"ok":false,"text":"The lock screen was not changed","reason":"Windows said no"}""");
        Assert.Equal(("Not everywhere", Tone.Warn, "Windows' wallpaper matches", "The lock screen was not changed: Windows said no"), Row());
        Say("""{"ok":null,"text":"Test run: Windows' wallpaper is left alone","reason":""}""", "null");
        Assert.Equal(("No", Tone.None, "Test run: Windows' wallpaper is left alone", null), Row());
    }

    [Fact]
    public void Lively_is_named_when_it_runs_and_Open_Wallpapers_asks_for_the_window()
    {
        var w = new Windows(); w.Background["livelyRunning"] = true;
        var road = w.Road().Answer("wallpaper.open", """{"ok":true}""");
        using var t = Open(BackgroundPage.Page, road);
        Assert.Equal(("Running", "Mantle never closes or restarts Lively"), (t[Bg + "lively"].Value.Text, t[Bg + "lively"].Info));
        t.Page.Press(Bg + "wallpapers");
        Assert.Equal(1, road.Count("wallpaper.open"));
    }

    [Fact]
    public void Windows_background_is_shown_and_each_kind_sends_its_own_change()
    {
        var road = new Windows().Road();
        using var t = Open(BackgroundPage.Page, road);
        Assert.Equal(("Picture", "lake.jpg", "Fit", "10 minutes"), (Shown(t[Bg + "kind"]), t[Bg + "picture"].Value.Text, Shown(t[Bg + "fit"]), Shown(t[Bg + "interval"])));
        Assert.True(t.Has(Bg + "preview"));
        Assert.Equal((@"C:\Pics\lake.jpg", true), (((PictureData)t[Bg + "preview"].Data!).Source, ((PictureRow)t[Bg + "preview"].Def).Wide));
        t.Page.Change(Bg + "kind", "solid");
        Assert.Equal(Set("solid", "\"#112233\""), road.Last("perso.set"));
        Assert.False(t.Has(Bg + "preview")); Assert.False(t.Has(Bg + "picture"));
        Assert.Equal("Windows shows this colour now", t[Bg + "color"].Info);
        t.Page.Change(Bg + "kind", "slideshow");
        Assert.Equal(Set("slideshow", "\"C:\\\\Pics\\\\Album\""), road.Last("perso.set"));
        t.Page.Change(Bg + "kind", "picture");
        Assert.Equal(Set("picture", "\"C:\\\\Pics\\\\lake.jpg\""), road.Last("perso.set"));
        Assert.Equal("picture", t[Bg + "kind"].Value.Text);
    }

    [Fact]
    public void A_kind_with_nothing_to_show_says_what_to_pick_first_and_changes_nothing()
    {
        var w = new Windows();
        w.Background["kind"] = "solid"; w.Background["pictureExists"] = false; w.Background["recent"] = new JsonArray(); w.Background["slideshow"]!["folder"] = null;
        var road = w.Road();
        using var t = Open(BackgroundPage.Page, road);
        t.Page.Change(Bg + "kind", "picture");
        Assert.StartsWith("Pick a picture first: use one of your recent pictures or type a path below", t[Bg + "kind"].Reason);
        t.Page.Change(Bg + "kind", "slideshow");
        Assert.StartsWith("Pick a picture album first (below), then the slideshow starts", t[Bg + "kind"].Reason);
        Assert.Equal(("solid", 0), (t[Bg + "kind"].Value.Text, road.Count("perso.set")));
        Assert.Equal("Windows remembers no recent pictures", t[Bg + "recent"].Empty);
    }

    [Fact]
    public void Fit_interval_shuffle_folder_colour_and_path_each_send_their_key()
    {
        var road = new Windows().Road();
        using var t = Open(BackgroundPage.Page, road);
        t.Page.Change(Bg + "fit", "span"); Assert.Equal(Set("fit", "\"span\""), road.Last("perso.set")); Assert.Equal("Span", Shown(t[Bg + "fit"]));
        t.Page.Change(Bg + "interval", 3600000); Assert.Equal(Set("interval", "3600000"), road.Last("perso.set")); Assert.Equal("1 hour", Shown(t[Bg + "interval"]));
        t.Page.Change(Bg + "shuffle", true); Assert.Equal(Set("shuffle", "true"), road.Last("perso.set")); Assert.True(t[Bg + "shuffle"].Value.On);
        t.Page.Change(Bg + "slideshow", @"C:\Pics\New"); Assert.Equal(Set("slideshow", "\"C:\\\\Pics\\\\New\""), road.Last("perso.set"));
        t.Page.Change(Bg + "color", " #aabbcc "); Assert.Equal(Set("solid", "\"#AABBCC\""), road.Last("perso.set"));
        t.Page.Change(Bg + "path", @"C:\Pics\sea.jpg"); Assert.Equal(Set("picture", "\"C:\\\\Pics\\\\sea.jpg\""), road.Last("perso.set"));
        var sent = road.Count("perso.set");
        t.Page.Change(Bg + "path", "  ");
        Assert.Equal(sent, road.Count("perso.set"));
    }

    [Fact]
    public void A_recent_picture_can_be_used_and_a_lost_one_says_so()
    {
        var road = new Windows().Road();
        using var t = Open(BackgroundPage.Page, road);
        Assert.Equal(["lake.jpg", "gone.jpg", "hill.jpg"], t[Bg + "recent"].Items.Select(i => i.Item.Label));
        var gone = t[Bg + "recent"].Items[1].Item;
        Assert.Equal(("This picture file is gone", true, "In use"), (gone.Reason, gone.Actions[0].Disabled, t[Bg + "recent"].Items[0].Item.Value));
        t.Page.Press(Bg + "recent", "use", KeyOf("C:\\Pics\\hill.jpg"));
        Assert.Equal(Set("picture", "\"C:\\\\Pics\\\\hill.jpg\""), road.Last("perso.set"));
        Assert.Equal("In use", t[Bg + "recent"].Items[2].Item.Value);
        Assert.DoesNotContain("hill", t[Bg + "recent"].Items[2].Item.Key);
    }
    static string KeyOf(string s)   // personalization.js keyOf, written out so the page's own is checked against it
    {
        uint x = 5381; foreach (var c in s) x = unchecked(x * 33) ^ c;
        var k = ""; do { k = "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(x % 36)] + k; x /= 36; } while (x > 0);
        return "k" + k;
    }

    [Fact]
    public void A_locked_or_unanswered_background_is_greyed_with_the_reason()
    {
        var w = new Windows(); w.Background["locked"] = "your organisation set it";
        using (var t = Open(BackgroundPage.Page, w.Road()))
            foreach (var id in new[] { "kind", "fit", "path", "color", "slideshow", "interval", "shuffle" })
                Assert.Equal((id, true, "Read only here: your organisation set it"), (id, t[Bg + id].Disabled, t[Bg + id].Reason?.TrimEnd('.')));
        w = new Windows(); w.Background["serviceWhy"] = "it is busy"; w.Background["fit"] = null; w.Background["slideshow"]!["intervalMs"] = 420000;
        using (var t = Open(BackgroundPage.Page, w.Road()))
        {
            Assert.False(t[Bg + "kind"].Disabled);
            Assert.Contains("did not answer (it is busy)", t[Bg + "fit"].Reason);
            Assert.Equal("7 minutes", Shown(t[Bg + "interval"]));
        }
        var road = new Windows().Road().Answer("perso.background", """{"ok":false,"reason":"no answer"}""");
        using (var t = Open(BackgroundPage.Page, road)) Assert.StartsWith("Windows' background could not be read", t[Bg + "kind"].Reason);
    }

    [Fact]
    public void A_picture_Windows_refuses_leaves_the_old_one_and_says_why()
    {
        var w = new Windows { Refuse = "fit" };
        using var t = Open(BackgroundPage.Page, w.Road());
        t.Page.Change(Bg + "fit", "tile");
        Assert.Equal("Fit", Shown(t[Bg + "fit"]));
        Assert.Contains("it is locked", t[Bg + "fit"].Reason);
    }

    // ---- Colors ----

    [Fact]
    public void Mantles_own_mode_says_what_it_follows_and_is_sent_and_followed()
    {
        var road = new Windows().Road().Answer("theme.get", """{"ok":true,"mode":"system","theme":"light","windows":"light"}""");
        road.Answer("theme.set", a => """{"ok":true,"mode":"MODE","value":"MODE"}""".Replace("MODE", (string)a!["mode"]!));
        using var t = Open(ColorsPage.Page, road);
        Assert.Equal(("Match Windows", "Following Windows: light right now"), (Shown(t[Co + "mantle-mode"]), t[Co + "mantle-mode"].Info));
        road.Answer("theme.get", """{"ok":true,"mode":"dark","theme":"dark"}""");
        t.Page.Change(Co + "mantle-mode", "dark");
        Assert.Equal("""theme.set {"mode":"dark"}""", road.Last("theme.set"));
        Assert.Equal("Dark", Shown(t[Co + "mantle-mode"]));
        road.Answer("theme.get", """{"ok":true,"mode":"system","theme":"dark","windowsWhy":"it did not answer."}""");
        road.Push("theme", """{"mode":"system","theme":"dark"}""");
        Assert.Equal("Following Windows, but its mode could not be read (it did not answer), so Mantle shows dark", t[Co + "mantle-mode"].Info);
        road.Answer("theme.set", """{"ok":true}""");
        t.Page.Change(Co + "mantle-mode", "light");
        Assert.Contains("Mantle answered without a mode", t[Co + "mantle-mode"].Reason);
    }

    [Fact]
    public void The_shared_look_shows_its_state_and_each_control_sends_one_change()
    {
        double dim = 0.2; bool auto = true, on = true;
        string View() => Shared(v => { v["glass"]!["dim"] = dim; v["glass"]!["dimAuto"] = auto; v["sync"]!["on"] = on; if (!on) { v["sync"]!["state"] = "off"; v["sync"]!["text"] = "Off"; } });
        var road = new Windows().Road().Answer("look.get", _ => View());
        road.Answer("look.sync", a => { on = (bool)a!["on"]!; return View(); });
        road.Answer("look.glass", a => { if (a!["dim"] is { } d) dim = d.GetValue<double>(); if (a["dimAuto"] is { } x) auto = (bool)x!; return View(); });
        using var t = Open(ColorsPage.Page, road);
        Assert.Equal((true, "In sync", Tone.Ok), (t[Co + "look-sync"].Value.On, t[Co + "look-status"].Value.Text, t[Co + "look-status"].Tone));
        Assert.Equal(("Shared from Mantle", "Windows shows it too"), (t[Co + "look-desktop"].Value.Text, t[Co + "look-desktop"].Help));
        Assert.Equal((20d, true, true), (t[Co + "glass-dim"].Value.Number, t[Co + "glass-check"].Value.On, t[Co + "glass-reset"].Disabled));
        Assert.Equal("The glass is at its defaults (dark look)", t[Co + "glass-reset"].Info);
        t.Page.Change(Co + "glass-dim", 45);
        t.AdvanceMs(2000);
        Assert.Equal("""look.glass {"look":"dark","dim":0.45}""", road.Last("look.glass"));
        t.Page.Change(Co + "glass-check", false);
        Assert.Equal("""look.glass {"look":"dark","dimAuto":false}""", road.Last("look.glass"));
        Assert.False(t[Co + "glass-reset"].Disabled);
        t.Page.Press(Co + "glass-reset");
        Assert.Equal("""look.glass {"look":"dark","dim":0.2,"dimAuto":true}""", road.Last("look.glass"));
        Assert.Equal((20d, true), (t[Co + "glass-dim"].Value.Number, t[Co + "glass-reset"].Disabled));
        t.Page.Change(Co + "look-sync", false);
        Assert.Equal("""look.sync {"on":false}""", road.Last("look.sync"));
        Assert.Equal("Off", t[Co + "look-status"].Value.Text);
    }

    [Fact]
    public void The_shared_look_says_what_was_raised_what_failed_and_when_it_is_read_only()
    {
        var road = new Windows().Road();
        PageTest With(System.Action<JsonNode> edit) { road.Answer("look.get", Shared(edit)); return Open(ColorsPage.Page, road); }
        using (var t = With(v => v["guard"]!["alpha"] = 0.55)) Assert.Contains("Top bar raised to 55% over this wallpaper", t[Co + "glass-dim"].Info);
        using (var t = With(v => { v["glassLook"] = "light"; }))
        {
            Assert.Equal("How white the bar's glass is", t[Co + "glass-dim"].Help);
            Assert.Contains("top strips raised to 40% white", t[Co + "glass-dim"].Info);
        }
        using (var t = With(v => { v["lock"] = JsonNode.Parse("""{"ok":false,"reason":"access was denied."}"""); v["windows"] = JsonNode.Parse("""{"ok":false}"""); }))
        {
            Assert.Contains("Lock screen not changed: access was denied", t[Co + "look-status"].Reason);
            Assert.Contains("Windows' wallpaper: Windows did not say why", t[Co + "look-desktop"].Reason);
        }
        using (var t = With(v => { v["sync"]!["state"] = "newer"; v["sync"]!["reason"] = "a newer Helm wrote it"; }))
            foreach (var id in new[] { "look-sync", "glass-dim", "glass-check", "glass-reset", "accent-mode", "accent-hue" }.Skip(1))
                Assert.True(t[Co + id].Disabled && t[Co + id].Reason!.Contains("a newer Helm wrote it"), id);
        road.Answer("look.get", """{"ok":true}""");
        using (var t = Open(ColorsPage.Page, road)) Assert.Contains("Mantle answered without the shared look", t[Co + "look-sync"].Reason);
    }

    [Fact]
    public void The_accent_hue_is_kept_while_Mantles_own_is_chosen_and_comes_back()
    {
        double? hue = null;
        string View() => Shared(v => v["accent"]!["hue"] = hue);
        var road = new Windows().Road().Answer("look.get", _ => View());
        road.Answer("look.accent", a => { hue = a!["hue"]?.GetValue<int>(); return View(); });
        using var t = Open(ColorsPage.Page, road);
        Assert.Equal(("own", 212d, true), (t[Co + "accent-mode"].Value.Text, t[Co + "accent-hue"].Value.Number, t[Co + "accent-hue"].Disabled));
        Assert.Equal("Pick Custom hue to choose one", t[Co + "accent-hue"].Info);
        Assert.IsType<AccentData>(t[Co + "accent-mode"].Data);   // the spot of the accent now, before the choice
        t.Page.Change(Co + "accent-mode", "custom");
        Assert.Equal(("""look.accent {"hue":212}""", false), (road.Last("look.accent"), t[Co + "accent-hue"].Disabled));
        t.Page.Change(Co + "accent-hue", 40);
        t.AdvanceMs(2000);
        Assert.Equal("""look.accent {"hue":40}""", road.Last("look.accent"));
        t.Page.Change(Co + "accent-mode", "own");
        Assert.Equal("""look.accent {"hue":null}""", road.Last("look.accent"));
        Assert.Equal((40d, true), (t[Co + "accent-hue"].Value.Number, t[Co + "accent-hue"].Disabled));
        var (asked, drawn) = (road.Calls.Count, t.Drawn);
        road.Push("look", View());
        t.AdvanceMs(5000);
        Assert.InRange(road.Calls.Count - asked, 0, 2);   // looked again, and stopped
        Assert.InRange(t.Drawn - drawn, 0, 20);
        t.Page.Change(Co + "accent-mode", "custom");
        Assert.Equal("""look.accent {"hue":40}""", road.Last("look.accent"));
        hue = 300; road.Push("look", View());
        Assert.Equal(300d, t[Co + "accent-hue"].Value.Number);
    }

    [Fact]
    public void Windows_modes_are_shown_together_and_apart_and_set_one_after_the_other()
    {
        var road = new Windows().Road();
        using var t = Open(ColorsPage.Page, road);
        Assert.Equal(("Custom", "Dark", "Light"), (Shown(t[Co + "mode"]), Shown(t[Co + "windows-mode"]), Shown(t[Co + "apps-mode"])));
        t.Page.Change(Co + "mode", "light");
        Assert.Equal([Set("systemLight", "true"), Set("appsLight", "true")], road.Calls.Where(c => c.StartsWith("perso.set")));
        Assert.Equal(("Light", "Light"), (Shown(t[Co + "mode"]), Shown(t[Co + "windows-mode"])));
        t.Page.Change(Co + "apps-mode", "dark");
        Assert.Equal((Set("appsLight", "false"), "Custom"), (road.Last("perso.set"), Shown(t[Co + "mode"])));
        t.Page.Change(Co + "windows-mode", "dark");
        Assert.Equal((Set("systemLight", "false"), "Dark"), (road.Last("perso.set"), Shown(t[Co + "mode"])));
    }

    [Fact]
    public void Both_modes_stop_at_the_first_refusal()
    {
        var w = new Windows { Refuse = "systemLight" };
        var road = w.Road();
        using var t = Open(ColorsPage.Page, road);
        t.Page.Change(Co + "mode", "light");
        Assert.Equal(1, road.Count("perso.set"));
        Assert.Contains("it is locked", t[Co + "mode"].Reason);
        Assert.Equal("Custom", Shown(t[Co + "mode"]));
    }

    [Fact]
    public void Transparency_and_the_accent_rows_send_their_keys()
    {
        var road = new Windows().Road();
        using var t = Open(ColorsPage.Page, road);
        foreach (var (id, key, to) in new[] { ("transparency", "transparency", false), ("auto-accent", "autoAccent", true), ("accent-start", "accentOnStart", true), ("accent-titlebars", "accentOnTitleBars", true) })
        {
            Assert.Equal(!to, t[Co + id].Value.On);
            t.Page.Change(Co + id, to);
            Assert.Equal((Set(key, to ? "true" : "false"), to), (road.Last("perso.set"), t[Co + id].Value.On));
        }
        Assert.StartsWith("Automatic: Windows picked it", t[Co + "accent"].Help);
        t.Page.Change(Co + "swatches", "#E74856");
        Assert.Equal((Set("accent", "\"#E74856\""), "#E74856"), (road.Last("perso.set"), t[Co + "accent"].Value.Text));
        t.Page.Change(Co + "custom", "#abcdef");
        Assert.Equal((Set("accent", "\"#ABCDEF\""), "#ABCDEF"), (road.Last("perso.set"), t[Co + "accent"].Value.Text));
    }

    [Fact]
    public void The_note_about_Windows_own_colours_stands_above_the_Mode_group()
    {
        using var t = Open(ColorsPage.Page, new Windows().Road());
        var cards = t.Page.View.Cards;
        var note = cards.ToList().FindIndex(c => c.Rows.Any(r => r.Id == Co + "note"));
        Assert.Equal((null, "Mode"), (cards[note].Title, cards[note + 1].Title));
    }

    [Fact]
    public void Locked_colours_are_greyed_with_the_reason()
    {
        var w = new Windows(); w.Colors["locked"] = "your organisation set it"; w.Colors["accent"] = null;
        using var t = Open(ColorsPage.Page, w.Road());
        foreach (var id in new[] { "mode", "windows-mode", "apps-mode", "transparency", "auto-accent", "swatches", "custom", "accent-start", "accent-titlebars" })
            Assert.True(t[Co + id].Disabled && t[Co + id].Reason!.StartsWith("Read only here: your organisation set it"), id);
        Assert.Equal("Windows' default", t[Co + "accent"].Value.Text);
    }

    // ---- the pages perso.more and perso.lock feed ----

    const string More = """
        {"ok":true,
         "themes":{"current":"C:\\Themes\\dusk.theme","applyWhy":"Windows gives no way to apply one","list":[{"file":"C:\\Themes\\dusk.theme","name":"Dusk","scope":"user","current":true},{"file":"C:\\Windows\\aero.theme","name":"Windows (light)","scope":"system"}]},
         "lock":{"spotlight":{"on":false,"set":false},"facts":{"on":true},"statusWhy":"Windows keeps it","signin":{"policyOff":false,"why":"Windows keeps it to itself"}},
         "touchKeyboard":{"why":"Windows shares no way to change it","values":{"SelectedThemeName":"Dusk keys","KeyboardSizeSetting":120,"IsKeyBackgroundEnabled":1}},
         "lighting":{"present":true,"why":"it needs a device","values":{"AmbientLightingEnabled":1,"Brightness":60,"UseSystemAccentColor":false}},
         "usageWhy":"Windows keeps it","usage":{"gaming":{"on":true,"set":true},"family":{"on":false,"set":false}}}
        """;

    [Fact]
    public void Themes_are_listed_and_only_shown()
    {
        using var t = Open(ThemesPage.Page, new FakeRoad().Answer("perso.more", More));
        Assert.Equal(("Dusk", @"C:\Themes\dusk.theme"), (t["personalization.themes.current"].Value.Text, t["personalization.themes.current"].Help));
        var l = t["personalization.themes.list"];
        Assert.Equal([("Dusk", "Yours · dusk.theme", "In use"), ("Windows (light)", "Windows · aero.theme", null)], l.Items.Select(i => (i.Item.Label, i.Item.Help, i.Item.Value)));
        Assert.StartsWith("Read only here: Windows gives no way to apply one", l.Info);
        using var none = Open(ThemesPage.Page, new FakeRoad().Answer("perso.more", """{"ok":true,"themes":{"list":[],"why":"no folder"}}"""));
        Assert.Equal(("Not reported", "No theme files were found"), (none["personalization.themes.current"].Value.Text, none["personalization.themes.list"].Empty));
    }

    [Fact]
    public void The_lock_screen_shows_its_picture_and_sends_picture_spotlight_and_facts()
    {
        var more = JsonNode.Parse(More)!;
        var road = new FakeRoad().Answer("perso.more", _ => more.ToJsonString())
            .Answer("perso.lock", """{"ok":true,"picture":"C:\\Pics\\lock.jpg","pictureExists":true,"canSet":true}""").Answer("perso.lockPicture", """{"ok":true}""");
        road.Answer("perso.set", a => { more["lock"]![(string)a!["key"]! == "spotlight" ? "spotlight" : "facts"] = new JsonObject { ["on"] = a["value"]!.DeepClone(), ["set"] = true }; return """{"ok":true}"""; });
        using var t = Open(LockScreenPage.Page, road);
        Assert.Equal("lock.jpg", t[Lk + "picture"].Value.Text);
        Assert.True(t.Has(Lk + "preview"));
        Assert.Equal((@"C:\Pics\lock.jpg", true), (((PictureData)t[Lk + "preview"].Data!).Source, ((PictureRow)t[Lk + "preview"].Def).Wide));
        Assert.Equal((false, "Not set yet: Windows' default applies", true), (t[Lk + "spotlight"].Value.On, t[Lk + "spotlight"].Info, t[Lk + "facts"].Value.On));
        t.Page.Change(Lk + "spotlight", true);
        Assert.Equal((Set("spotlight", "true"), true, null), (road.Last("perso.set"), t[Lk + "spotlight"].Value.On, t[Lk + "spotlight"].Info));
        t.Page.Change(Lk + "facts", false);
        Assert.Equal((Set("lockFacts", "false"), false), (road.Last("perso.set"), t[Lk + "facts"].Value.On));
        t.Page.Change(Lk + "path", @"C:\Pics\new.jpg");
        Assert.Equal("perso.lockPicture {\"path\":\"C:\\\\Pics\\\\new.jpg\"}", road.Last("perso.lockPicture"));
        Assert.Equal(("Windows' choice", "Read only here: Windows keeps it"), (t[Lk + "status"].Value.Text, t[Lk + "status"].Info?.TrimEnd('.')));
        Assert.Equal("Windows' choice", t[Lk + "signin"].Value.Text);
        road.Answer("perso.lock", """{"ok":true,"canSet":false,"pictureWhy":"your organisation set it"}""");
        using var shut = Open(LockScreenPage.Page, road);
        Assert.Equal(("Not reported", true, false), (shut[Lk + "picture"].Value.Text, shut[Lk + "path"].Disabled, shut.Has(Lk + "preview")));
    }

    [Fact]
    public void Text_input_lighting_and_device_usage_show_what_Windows_says()
    {
        var road = new FakeRoad().Answer("perso.more", More);
        using (var t = Open(TextInputPage.Page, road))
            Assert.Equal(("Dusk keys", "120", "On"), (t["personalization.text-input.theme"].Value.Text, t["personalization.text-input.size"].Value.ToString(), t["personalization.text-input.key-background"].Value.Text));
        using (var t = Open(LightingPage.Page, road))
            Assert.Equal(("On", "Not set", "60%", "Off"), (t["personalization.lighting.state"].Value.Text, t["personalization.lighting.apps"].Value.Text, t["personalization.lighting.brightness"].Value.Text, t["personalization.lighting.accent"].Value.Text));
        using (var t = Open(DeviceUsagePage.Page, road))
            Assert.Equal([("Gaming", "On", null), ("Family", "Off", "Not set"), ("Creativity", "Not reported", null)], t["personalization.usage.list"].Items.Take(3).Select(i => (i.Item.Label, i.Item.Value, i.Item.Help)));
        road.Answer("perso.more", """{"ok":true}""");
        using (var t = Open(TextInputPage.Page, road)) Assert.Equal(("Windows' default", "Read only here: no reason came back"), (t["personalization.text-input.theme"].Value.Text, t["personalization.text-input.theme"].Info?.TrimEnd('.')));
        using (var t = Open(LightingPage.Page, road)) Assert.Equal("Never set up", t["personalization.lighting.state"].Value.Text);
    }

    [Fact]
    public void Start_and_Taskbar_list_Mantles_parts_and_lead_to_them()
    {
        var road = new FakeRoad().Answer("settings.open", """{"ok":true}""").Answer("settings.mantle", """
            {"ok":true,"features":[{"name":"search","label":"Search","enabled":true,"running":true,"options":[{},{}]},{"name":"notes","label":"Notes","enabled":true,"running":false,"reason":"it stopped"},{"name":"topbar","label":"Top bar","enabled":false,"options":[]}]}
            """);
        using (var t = Open(StartPage.Page, road))
        {
            Assert.Equal("In use · 2 of 2 on", t["personalization.start.mantle"].Value.Text);
            Assert.Equal([("On", "2 options in Mantle settings", null), ("On, not running", "Switch it in Mantle settings", "it stopped")], t["personalization.start.features"].Items.Select(i => (i.Item.Value, i.Item.Help, i.Item.Reason)));
            t.Page.Press("personalization.start.features", "open", "search");
            Assert.StartsWith("""settings.open {"section":"mantle","row":""", road.Last("settings.open"));
            t.Page.Press("personalization.start.open");
            Assert.Equal("mantle", t.Went.Single().Section);
        }
        using (var t = Open(TaskbarPage.Page, road))
        {
            Assert.Equal(("In use · 0 of 1 on", "Off"), (t["personalization.taskbar.mantle"].Value.Text, t["personalization.taskbar.features"].Items.Single().Item.Value));
            road.Answer("settings.mantle", """{"ok":true,"features":[]}""");
            road.Push("settings.changed");
            Assert.Equal("None of these features is in this Mantle build", t["personalization.taskbar.features"].Empty);
        }
    }

    [Fact]
    public void Fonts_are_counted_searched_installed_and_removed()
    {
        var road = new FakeRoad().Answer("perso.fontInstall", """{"ok":true}""").Answer("perso.fontRemove", """{"ok":true}""").Answer("perso.fonts", """
            {"ok":true,"faces":4,"userFaces":2,"systemWhy":"Windows' own fonts belong to everyone","families":[
              {"name":"Alpha Sans","scope":"system","faces":[{"face":"Alpha Sans","scope":"system"}]},{"name":"Beta Mono","scope":"user","faces":[{"face":"Beta Mono","scope":"user"},{"face":"Beta Mono Bold","scope":"user"}]},
              {"name":"Gamma","scope":"mixed","faces":[{"face":"Gamma","scope":"system"}]}]}
            """);
        using var t = Open(FontsPage.Page, road);
        Assert.Equal(("3 families · 4 faces", "2 installed by you"), (t[Fo + "count"].Value.Text, t[Fo + "count"].Help));
        Assert.Equal(["1 face", "2 faces · yours", "1 face · some yours"], t[Fo + "list"].Items.Select(i => i.Item.Value));
        t.Page.Change(Fo + "sample", "Hello");
        Assert.All(t[Fo + "list"].Items, i => Assert.Equal("Hello", i.Item.Help));
        t.Page.Change(Fo + "filter", "beta");
        Assert.Equal("Beta Mono", Assert.Single(t[Fo + "list"].Items).Item.Label);
        t.Page.Press(Fo + "list", "remove", KeyOf("Beta Mono"));
        Assert.Equal(["""perso.fontRemove {"face":"Beta Mono"}""", """perso.fontRemove {"face":"Beta Mono Bold"}"""], road.Calls.Where(c => c.StartsWith("perso.fontRemove")));
        t.Page.Change(Fo + "filter", "zzz");
        Assert.Equal("No font matches \"zzz\"", t[Fo + "list"].Empty);
        Assert.DoesNotContain("zzz", t[Fo + "list"].Info);
        t.Page.Change(Fo + "install", @"C:\Fonts\new.ttf");
        Assert.Equal("perso.fontInstall {\"path\":\"C:\\\\Fonts\\\\new.ttf\"}", road.Last("perso.fontInstall"));
        road.Answer("perso.fonts", """{"ok":true,"faces":0,"families":[]}""");
        using var none = Open(FontsPage.Page, road);
        Assert.Equal("No fonts were found", none[Fo + "list"].Empty);
    }

    [Fact]
    public void A_font_Windows_will_not_remove_stops_there_and_says_why()
    {
        var road = new FakeRoad().Answer("perso.fontRemove", """{"ok":false,"reason":"an app is using it"}""")
            .Answer("perso.fonts", """{"ok":true,"faces":2,"userFaces":2,"families":[{"name":"Beta","scope":"user","faces":[{"face":"Beta","scope":"user"},{"face":"Beta Bold","scope":"user"}]}]}""");
        using var t = Open(FontsPage.Page, road);
        t.Page.Press(Fo + "list", "remove", KeyOf("Beta"));
        Assert.Equal(1, road.Count("perso.fontRemove"));
        Assert.Contains("an app is using it", t.ItemOf(Fo + "list", KeyOf("Beta")).Reason ?? t[Fo + "list"].Reason);
    }

    [Fact]
    public void A_test_run_says_nothing_was_changed()
    {
        var road = new Windows().Road().Answer("perso.set", """{"ok":true,"dryRun":true}""");
        using var t = Open(ColorsPage.Page, road);
        t.Page.Change(Co + "mode", "light");
        Assert.Equal(1, road.Count("perso.set"));   // the second half is not tried after a dry run
        Assert.Equal("Custom", Shown(t[Co + "mode"]));
    }
}
