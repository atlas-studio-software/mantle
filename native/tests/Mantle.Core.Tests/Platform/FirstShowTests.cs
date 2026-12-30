using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mantle.Core.Platform;
using Xunit;

namespace Mantle.Core.Tests.Platform;

/// Which windows may come to the front, and when: nothing Mantle shows by itself may, or it throws a full-screen game out.
public class FirstShowTests
{
    [Theory]
    [InlineData(FrontKind.Never)]
    [InlineData(FrontKind.WhenAsked)]
    public void A_window_shown_by_Mantle_is_never_put_in_front_by_a_show(FrontKind kind)
    {
        var w = new FirstShow(kind);
        Assert.Equal(ShowRoad.FirstInactive, w.Show());
        Assert.Equal(ShowRoad.AgainInactive, w.Show());
        Assert.Equal(ShowRoad.AgainInactive, w.Show());
    }

    [Fact]
    public void A_window_a_person_opened_to_type_in_comes_to_the_front_once()
    {
        var w = new FirstShow(FrontKind.AtShow);
        Assert.Equal(ShowRoad.FirstActive, w.Show());
        Assert.False(w.Asked());
        Assert.Equal(ShowRoad.AgainInactive, w.Show());
    }

    [Fact]
    public void Asking_for_the_keys_activates_the_window_exactly_once()
    {
        var w = new FirstShow(FrontKind.WhenAsked);
        Assert.False(w.Asked());   // nothing on the screen to type in yet
        w.Show();
        Assert.True(w.Asked());
        Assert.False(w.Asked());
        Assert.Equal(ShowRoad.AgainInactive, w.Show());
        Assert.False(w.Asked());
    }

    [Fact]
    public void A_window_that_takes_no_keys_is_not_activated_even_when_asked()
    {
        var w = new FirstShow(FrontKind.Never);
        w.Show();
        Assert.False(w.Asked());
    }

    /// The windows that come up by themselves go through the one helper: an Activate() of their own is the fault come back.
    [Theory]
    [InlineData("Surfaces/Osd", "OsdSurface*.cs", "Never")]
    [InlineData("Surfaces/OnTop", "OnTopToastSurface.cs", "Never")]
    [InlineData("Surfaces/Layouts", "LayoutsToastSurface.cs", "Never")]
    [InlineData("Surfaces/Toasts", "ToastsSurface*.cs", "Never")]
    [InlineData("Surfaces/Clips", "ClipsPanel.cs", "Never")]
    [InlineData("Surfaces/ScreenRec", "ScreenRecSurface.cs", "Never")]
    [InlineData("Surfaces/Desktop", "DeskMenuWindow.cs", "Never")]
    [InlineData("", "BarWindow*.cs", "Never")]
    [InlineData("Surfaces/Emoji", "EmojiSurface.cs", "WhenAsked")]
    [InlineData("Surfaces/Screenshot", "ShotCardSurface*.cs", "WhenAsked")]
    [InlineData("Shell/Popup", "PopupWindow.cs", "WhenAsked")]
    public void No_window_that_comes_up_by_itself_activates_itself(string folder, string files, string kind)
    {
        string dir = Path.Combine(AppSource(), folder);
        string all = string.Join("\n", Directory.GetFiles(dir, files).Select(File.ReadAllText));
        Assert.DoesNotMatch(new Regex(@"(?<!Quick)\bActivate\(\)\s*;"), all);
        Assert.Matches(new Regex(@"QuietShow\.Show\([^;]*FrontKind\." + kind), all);
    }

    static string AppSource()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string p = Path.Combine(d.FullName, "src", "Mantle.App");
            if (Directory.Exists(p)) return p;
        }
        throw new DirectoryNotFoundException("no src/Mantle.App above the tests");
    }
}
