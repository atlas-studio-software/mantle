using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Look;

/// <summary>
/// The older Mantle.App surfaces take the R3 windows' theme rule (ThemeInPlaceTests; Shell/Levitate/OwnedInk.cs), pinned
/// on the source: the volume pop-up, the banners, the desktop menu, the Downloads shelf and the bar's islands draw with
/// brushes they OWN, write a button's Resources keys only when the button is made, and on a theme change repaint those
/// brushes IN PLACE (OwnedInk.Theme): their theme pass writes no Resources key (the r3-all task manager's COMException
/// 0x800F0902 came from that). And an open Downloads shelf (and any open bar pop-up) takes a bar theme change at once,
/// not on its next open or 30 s tick. The live behaviour is UiTests' OlderSurfacesThemeFlipTests (dark -> light -> dark,
/// each surface open: alive, its ink on screen, its live brushes).
/// </summary>
public class OlderSurfacesInkTests
{
    static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
    static string AppDir => Path.GetFullPath(Path.Combine(Here(), "..", "..", "..", "src", "Mantle.App"));
    static string Src(string rel) => File.ReadAllText(Path.Combine(new[] { AppDir }.Concat(rel.Split('/')).ToArray()));

    /// A resource key WRITTEN (an assignment, not a read or a TryGetValue).
    static readonly Regex ResourceWrite = new(@"Resources\[[^\]]*\]\s*=(?!=)");

    /// The body of the method <paramref name="name"/> (its first declaration with a block body), braces balanced.
    static string Body(string code, string name)
    {
        var m = Regex.Match(code, @"\bvoid\s+" + Regex.Escape(name) + @"\s*\([^)]*\)\s*\{");
        Assert.True(m.Success, "no method " + name);
        int depth = 1, i = m.Index + m.Length;
        for (; i < code.Length && depth > 0; i++) { if (code[i] == '{') depth++; else if (code[i] == '}') depth--; }
        return code.Substring(m.Index, i - m.Index);
    }

    [Theory]
    [InlineData("Surfaces/Osd/OsdSurface.cs", "SetTheme", "_ink.Theme(dark)", "Paint")]
    [InlineData("Surfaces/Toasts/ToastsSurface.cs", "SetTheme", "_ink.Theme(dark)", "Paint,PaintTree")]
    [InlineData("Surfaces/Desktop/DeskMenuWindow.cs", "Paint", "_ink.Theme(dark)", "")]
    [InlineData("Surfaces/Bar/Downloads/DownloadsShelf.cs", "Paint", "_ink.Theme(dark)", "")]
    [InlineData("Surfaces/Bar/Frame/BarWindow.Islands.cs", "PaintIslandInks", "_ink.Theme(_dark)", "")]
    public void A_theme_pass_repaints_the_surface_s_own_brushes_in_place_and_writes_no_resource_key(string file, string theme, string repaint, string alsoCalled)
    {
        string code = Src(file);
        Assert.Contains("new OwnedInk(", code);
        string body = Body(code, theme);
        Assert.Contains(repaint, body);
        foreach (var m in new[] { theme }.Concat(alsoCalled.Split(',', StringSplitOptions.RemoveEmptyEntries)))
        {
            var writes = ResourceWrite.Matches(Body(code, m)).Select(x => x.Value).ToArray();
            Assert.True(writes.Length == 0, $"{file} {m} (run on every theme change) writes Resources keys: {string.Join(", ", writes)}");
        }
    }

    [Fact]
    public void An_open_downloads_shelf_and_an_open_bar_pop_up_take_a_bar_theme_change_at_once()
    {
        string setTheme = Body(Src("BarWindow.xaml.cs"), "SetTheme");
        Assert.Contains("Popups?.Retheme(dark);", setTheme);
        Assert.Contains("DlTheme();", setTheme);
        Assert.Contains("CalTheme();", setTheme);
        string cal = Body(Src("Surfaces/Bar/Calendar/BarWindow.Calendar.cs"), "CalTheme");
        Assert.Contains("Popups?.OpenKey == \"cal\") _cal.Theme(Dark);", cal);
        string calTheme = Body(Src("Surfaces/Bar/Calendar/CalPanel.cs"), "Theme");
        Assert.Contains("Root.RequestedTheme = dark", calTheme);
        Assert.DoesNotMatch(ResourceWrite, calTheme);
        string dl = Body(Src("Surfaces/Bar/Downloads/BarWindow.Downloads.cs"), "DlTheme");
        Assert.Contains("Popups?.OpenKey == DlKey) PaintDl();", dl);
        string retheme = Body(Src("Shell/Popup/PopupHost.cs"), "Retheme");
        Assert.Contains("_win.Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;", retheme);
        Assert.Contains("_win.Lift(", retheme);
    }

    /// The More list (built in BarWindow.More.cs, no panel class) repaints its open elements in place on a flip: SetTheme
    /// calls MoreTheme, which acts only on the open list, sets its root theme and writes no Resources key.
    [Fact]
    public void An_open_more_list_repaints_in_place_on_a_bar_theme_flip()
    {
        Assert.Contains("MoreTheme();", Body(Src("BarWindow.xaml.cs"), "SetTheme"));
        string more = Body(Src("Surfaces/Bar/Chips/BarWindow.More.cs"), "MoreTheme");
        Assert.Contains("Popups?.OpenKey != \"more\") return;", more);
        Assert.Contains("_more.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;", more);
        Assert.DoesNotMatch(ResourceWrite, more);
        Assert.DoesNotContain("BuildMore(", more);   // the same elements, never a rebuild
    }

    /// The Now playing CHIP on the bar takes a theme flip at once, not at the next track update: MediaTheme (called from
    /// BarWindow.SetTheme) repaints it when a session is shown (its tile, its play/pause glyph and, with the picture key
    /// reset first, its note glyph), and PaintMediaChip writes no Resources key on the live window.
    [Fact]
    public void The_media_chip_repaints_on_a_bar_theme_flip()
    {
        Assert.Contains("MediaTheme();", Body(Src("BarWindow.xaml.cs"), "SetTheme"));
        string media = Src("Surfaces/Bar/Media/BarWindow.Media.cs");
        string hook = Body(media, "MediaTheme");
        int reset = hook.IndexOf("_martSrc = \"\\u0001\";", StringComparison.Ordinal);
        int paint = hook.IndexOf("PaintMediaChip();", StringComparison.Ordinal);
        Assert.True(reset >= 0 && paint > reset, "MediaTheme does not repaint the chip (with its picture key reset first): " + hook);
        Assert.Contains("MediaView.Shown(_mediaP) != null", hook);   // nothing shown: no repaint, no "chip is hidden" line per flip
        Assert.Empty(ResourceWrite.Matches(Body(media, "PaintMediaChip")));
    }

    /// A bar panel that pins its own root theme (so the pop-up host's re-theme misses it) repaints in place when it is the
    /// open one: BarWindow.SetTheme calls its hook, the hook asks only the open panel, and the panel's Theme (and the
    /// painter it runs) writes no Resources key on the live window.
    [Theory]
    [InlineData("MediaTheme", "Surfaces/Bar/Media/BarWindow.Media.cs", "Popups?.OpenKey == \"media\") _mcard.Theme(Dark)",
        "Surfaces/Bar/Media/MediaCard.cs", "Paint(_p, _s, _readAt, dark)", "Paint")]
    [InlineData("NotifTheme", "Surfaces/Bar/Notifications/BarWindow.Notifications.cs", "Popups?.OpenKey == \"notifs\") _notifs.Theme(Dark);",
        "Surfaces/Bar/Notifications/NotifPanel.cs", "Root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;", "Paint")]
    [InlineData("QsTheme", "Surfaces/Bar/QuickSettings/BarWindow.QuickSettings.cs", "if (_qs != null && Popups?.OpenKey == \"qs\") _qs.Theme(Dark);",
        "Surfaces/Bar/QuickSettings/QsPanel.cs", "ThemeView();", "Paint")]
    public void An_open_bar_panel_that_pins_its_theme_repaints_in_place_on_a_bar_theme_flip(string hook, string hookFile, string hookMust,
        string panelFile, string themeMust, string painter)
    {
        Assert.Contains(hook + "();", Body(Src("BarWindow.xaml.cs"), "SetTheme"));
        Assert.Contains(hookMust, Body(Src(hookFile), hook));
        string panel = Src(panelFile);
        string theme = Body(panel, "Theme");
        Assert.Contains(themeMust, theme);
        foreach (var m in new[] { "Theme", painter })
        {
            var writes = ResourceWrite.Matches(Body(panel, m)).Select(x => x.Value).ToArray();
            Assert.True(writes.Length == 0, $"{panelFile} {m} (run on a theme flip) writes Resources keys: {string.Join(", ", writes)}");
        }
    }
}
