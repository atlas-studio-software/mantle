using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Mantle.Core.Features.TopBar;
using Xunit;

namespace Mantle.Core.Tests.Features.TopBar;

/// <summary>
/// The top bar's left side keeps its buttons (the CEO t_20b024 via the EM t_c5c050), as the right side does
/// (TopBarRightTests): each title is made once per title key and "»" once (KeptPool), and the panel changes only through
/// TopBarLeft.Steps, which never takes out a title that stays and moves only "»". A press finds its title's index from
/// the key when it fires (TopBarLeft.Pick) and is dropped when the title's label changed since it was drawn. Plus
/// source pins on the App's Render, Fit and the title buttons.
/// </summary>
public class TopBarLeftTests
{
    static TopBarTitle T(string key, string label) => new(key, label);

    /// The titles of an app: the glyph, the app's name, then its menus m0.. (TopBarModel.Titles' keys).
    static List<TopBarTitle> App(string name, params string[] menus)
    {
        var o = new List<TopBarTitle> { new("mantle", "Mantle", Glyph: true), new("app", name, Bold: true) };
        for (int i = 0; i < menus.Length; i++) o.Add(T("m" + i, menus[i]));
        return o;
    }

    static List<string> Keys(IEnumerable<TopBarTitle> t) => t.Select(x => x.Key).ToList();

    [Fact]
    public void The_order_is_every_title_with_more_at_its_place_clamped()
    {
        var keys = new[] { "mantle", "app", "m0", "m1" };
        Assert.Equal(new[] { "topbar.title.mantle", "topbar.title.app", "topbar.title.m0", "topbar.title.m1" }, TopBarLeft.Order(keys, null));
        Assert.Equal(new[] { "topbar.title.mantle", "topbar.title.app", "topbar.more", "topbar.title.m0", "topbar.title.m1" }, TopBarLeft.Order(keys, 2));
        Assert.Equal(TopBarLeft.More, TopBarLeft.Order(keys, 99).Last());     // past the end: last
        Assert.Equal(TopBarLeft.More, TopBarLeft.Order(keys, -3).First());    // before the start: first
        Assert.Equal(2, TopBarLeft.MoreAt(TopBarLeft.Order(keys, 2)));
        Assert.Null(TopBarLeft.MoreAt(TopBarLeft.Order(keys, null)));
        Assert.Equal(keys, TopBarLeft.TitleKeys(TopBarLeft.Order(keys, 1)));
        Assert.Equal("topbar.more", TopBarLeft.More);
        Assert.Equal("topbar.title.m2", TopBarLeft.Title("m2"));
        Assert.True(TopBarLeft.IsTitle("topbar.title.m2"));
        Assert.False(TopBarLeft.IsTitle(TopBarLeft.More));
        Assert.Equal("m2", TopBarLeft.KeyOf("topbar.title.m2"));
    }

    /// Render then Fit, as the App runs them: Render keeps "»" where it is (Fit places it right after), Fit moves it.
    static List<string> RenderFit(List<string> now, IReadOnlyList<TopBarTitle> titles, int? shown, List<(string Why, List<RightStep> Steps)> log, string why)
    {
        var want = TopBarLeft.Order(Keys(titles), TopBarLeft.MoreAt(now));
        var s1 = TopBarLeft.Steps(now, want, out int m1);
        Assert.Equal(0, m1);
        now = TopBarRight.Apply(now, s1);
        Assert.Equal(want, now);
        var fit = TopBarLeft.Order(TopBarLeft.TitleKeys(now), shown);
        var s2 = TopBarLeft.Steps(now, fit, out int m2);
        Assert.Equal(0, m2);
        now = TopBarRight.Apply(now, s2);
        Assert.Equal(fit, now);
        log.Add((why + " (Render)", s1)); log.Add((why + " (Fit)", s2));
        return now;
    }

    [Fact]
    public void Every_redraw_trigger_keeps_every_title_that_stays_and_moves_only_more()
    {
        var npp = App("Notepad++", "File", "Edit", "Search", "View", "Encoding", "Language");
        var day = new (string Why, IReadOnlyList<TopBarTitle> Titles, int? Shown)[]
        {
            ("the first render", npp, 5),
            ("a theme change", npp, 5),
            ("an ink side change (Ink.cs:115)", npp, 5),
            ("the picture went (Ink.cs:96)", npp, 5),
            ("a narrower bar (SizeChanged -> Fit)", npp, 3),
            ("the bar back at full width", npp, 5),
            ("everything fits", npp, null),
            ("CloseAll over a changed focus (Render)", App("Notepad++", "File", "Edit"), null),
            ("an app with more menus", App("Notepad++", "File", "Edit", "Search", "View", "Encoding", "Language", "Settings"), 4),
            ("a stat or note redraw (Fit only)", App("Notepad++", "File", "Edit", "Search", "View", "Encoding", "Language", "Settings"), 4),
        };
        var pool = new KeptPool<object>(k => new object());
        var seen = new Dictionary<string, object>(StringComparer.Ordinal);
        var now = new List<string>();
        var log = new List<(string Why, List<RightStep> Steps)>();
        foreach (var (why, titles, shown) in day)
        {
            var before = now.ToList();
            now = RenderFit(now, titles, shown, log, why);
            // no title that was laid before and is still wanted was ever taken out
            var stays = before.Where(k => TopBarLeft.IsTitle(k) && now.Contains(k)).ToHashSet(StringComparer.Ordinal);
            var removed = log.TakeLast(2).SelectMany(l => l.Steps).Where(s => !s.Insert).Select(s => s.Key).ToList();
            Assert.False(removed.Any(stays.Contains), $"{why}: a title that stays was taken out: {string.Join(", ", removed.Where(stays.Contains))}");
            foreach (var k in now)
            {
                var b = pool.Get(k);
                if (seen.TryGetValue(k, out var was)) Assert.Same(was, b); else seen[k] = b;
            }
        }
        // one instance per key ever: the glyph, the app, m0..m6 and "»"
        Assert.Equal(seen.Count, pool.Made);
        Assert.Equal(10, pool.Made);
    }

    [Fact]
    public void More_going_in_out_or_moving_takes_no_title_out()
    {
        var keys = new[] { "mantle", "app", "m0", "m1", "m2", "m3" };
        var none = TopBarLeft.Order(keys, null);
        var at5 = TopBarLeft.Order(keys, 5);
        var at3 = TopBarLeft.Order(keys, 3);
        foreach (var (from, to) in new[] { (none, at5), (at5, none), (at5, at3), (at3, at5), (at3, at3) })
        {
            var steps = TopBarLeft.Steps(from, to, out int moved);
            Assert.Equal(0, moved);
            Assert.All(steps, s => Assert.Equal(TopBarLeft.More, s.Key));
            Assert.Equal(to, TopBarRight.Apply(from, steps));
        }
        Assert.Empty(TopBarLeft.Steps(at3, at3, out _));
        // a move right with the generic steps would have taken titles out (why the left side has its own)
        var generic = TopBarRight.Steps(at3, at5, out int gm);
        Assert.True(gm > 0 && generic.Any(s => s.Key != TopBarLeft.More), "TopBarRight.Steps moves titles when » moves right");
    }

    [Fact]
    public void An_app_switch_takes_out_and_puts_in_only_the_titles_that_go_and_come()
    {
        var a = TopBarLeft.Order(new[] { "mantle", "app", "m0", "m1", "m2", "m3", "m4" }, 4);
        var b = TopBarLeft.Order(new[] { "mantle", "app", "m0", "m1" }, null);
        var steps = TopBarLeft.Steps(a, b, out int moved);
        Assert.Equal(0, moved);
        Assert.Equal(b, TopBarRight.Apply(a, steps));
        Assert.Equal(new[] { TopBarLeft.More, "topbar.title.m4", "topbar.title.m3", "topbar.title.m2" }, steps.Where(s => !s.Insert).Select(s => s.Key));
        Assert.DoesNotContain(steps, s => s.Insert);
        var back = TopBarLeft.Steps(b, TopBarLeft.Order(new[] { "mantle", "window" }, null), out moved);
        Assert.Equal(new[] { "topbar.title.m1", "topbar.title.m0", "topbar.title.app" }, back.Where(s => !s.Insert).Select(s => s.Key));
        Assert.Equal(new[] { "topbar.title.window" }, back.Where(s => s.Insert).Select(s => s.Key));
    }

    [Fact]
    public void A_press_finds_its_index_from_the_key_when_it_fires()
    {
        var npp = App("Notepad++", "File", "Edit", "Search");
        Assert.Equal(new TitlePick(0, null), TopBarLeft.Pick(npp, "mantle", "Mantle"));
        Assert.Equal(new TitlePick(1, null), TopBarLeft.Pick(npp, "app", "Notepad++"));
        Assert.Equal(new TitlePick(4, null), TopBarLeft.Pick(npp, "m2", "Search"));
        Assert.True(TopBarLeft.Pick(npp, "m2", "Search").Ok);
        // the window title of a menu-less app
        var plain = new List<TopBarTitle> { new("mantle", "Mantle", Glyph: true), new("app", "Chrome", Bold: true), T("window", "Window") };
        Assert.Equal(2, TopBarLeft.Pick(plain, "window", "Window").Index);
    }

    [Fact]
    public void A_press_on_a_title_relabelled_since_it_was_drawn_is_dropped()
    {
        // "m2" was drawn as Notepad++'s "Search"; an app switch made m2 another app's "View" before the click fired
        var other = App("Paint", "File", "Home", "View");
        var p = TopBarLeft.Pick(other, "m2", "Search");
        Assert.False(p.Ok);
        Assert.Equal(-1, p.Index);
        Assert.Contains("label changed", p.Dropped);
        // a title that went away, and one never drawn
        var gone = TopBarLeft.Pick(App("Paint", "File"), "m2", "Search");
        Assert.False(gone.Ok);
        Assert.Contains("no longer a title", gone.Dropped);
        Assert.False(TopBarLeft.Pick(other, "m2", null).Ok);
        // the same label at the same key is not a relabel (another app's own "File")
        Assert.True(TopBarLeft.Pick(other, "m0", "File").Ok);
    }

    // ---- the App's Render, Fit and title buttons, read as source (no WinUI in this project)
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string Src(string file) => File.ReadAllText(Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "..", "src", "Mantle.App", "Surfaces", "TopBar", file)));
    static string Body(string code, string head) => Regex.Match(code, Regex.Escape(head) + @".*?\n    \}", RegexOptions.Singleline).Value;

    [Fact]
    public void Render_and_Fit_make_no_title_or_more_and_never_clear_the_left_panel()
    {
        string bar = Regex.Replace(Src("TopBarSurface.cs"), @"//[^\r\n]*", "");
        string render = Body(bar, "void Render()");
        Assert.False(string.IsNullOrEmpty(render), "no Render in TopBarSurface.cs");
        Assert.DoesNotContain("_left.Children.Clear()", render);
        Assert.DoesNotContain("Children.Clear()", render);
        Assert.DoesNotContain("MakeButton(", render);
        Assert.DoesNotContain("Children.Add(", render);
        Assert.DoesNotContain("Click +=", render);
        Assert.Contains("_titlePool.Get(TopBarLeft.Title(t.Key))", render);
        Assert.Contains("Arrange(_left, \"left side\", _leftNow, TopBarLeft.Order(", render);

        string fit = Body(bar, "void Fit(bool force = false)");
        Assert.False(string.IsNullOrEmpty(fit), "no Fit in TopBarSurface.cs");
        Assert.DoesNotContain("MakeButton(", fit);
        Assert.DoesNotContain("Children.Remove", fit);
        Assert.DoesNotContain("Children.Insert(", fit);
        Assert.DoesNotContain("Click +=", fit);
        Assert.Contains("_moreBtn ??= MakeMore()", fit);
        // no room: "»" comes out (as the old Remove before the room check did) and _fitShown is left as it was
        Assert.Contains("if (avail <= 0) { Arrange(_left, \"left side\", _leftNow, TopBarLeft.Order(keys, null), left: true); return; }", fit);
        Assert.Contains("if ((!force && _openKey != null) || _left.Children.Count < 2) return;", fit);   // frozen while a menu is open (TOP-026), but for a redraw

        // Click, drag and slide are wired where a button is made, never where it is restyled; the index is read when it fires
        string make = Body(bar, "Button MakeTitle(string id)");
        Assert.Contains("b.Click += (_, _) => OnTitleKey(key);", make);
        Assert.Contains("ArmDrag(b);", make);
        Assert.Contains("b.PointerEntered += (_, _) => SlideKey(key);", make);
        string more = Body(bar, "Button MakeMore()");
        Assert.Contains("more.Click += (_, _) => OnTitlePress(_fitShown);", more);
        foreach (var style in new[] { "void StyleTitle(Button b, TopBarTitle t)", "void StyleMore(Button more)" })
        {
            string b = Body(bar, style);
            Assert.False(string.IsNullOrEmpty(b), "no " + style);
            Assert.DoesNotContain("Click +=", b);
            Assert.DoesNotContain("PointerEntered +=", b);
            Assert.DoesNotContain("ArmDrag(", b);
            Assert.DoesNotContain("MakeButton(", b);
        }
        Assert.Contains("_titleShown[t.Key] = t.Label;", Body(bar, "void StyleTitle(Button b, TopBarTitle t)"));
        // a relabelled title's press is dropped with one line and opens nothing
        string key = Body(bar, "void OnTitleKey(string key)");
        Assert.Contains("TopBarLeft.Pick(_titles, key,", key);
        Assert.Contains("title press dropped: {key} ({pick.Dropped}); no menu opened", key);
        // the only Clear() left in the strip's redraws is Arrange's logged fallback
        Assert.Single(Regex.Matches(Body(bar, "void Arrange(Panel p, string side, List<string> now, IReadOnlyList<string> want, bool left = false)"), @"Children\.Clear\(\)"));
        Assert.Single(Regex.Matches(bar, @"\.Children\.Clear\(\)"));
    }
}
