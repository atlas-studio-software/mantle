using System;
using System.IO;
using System.Linq;
using Mantle.Core.Features;
using Mantle.Core.Features.Ocr;
using Mantle.Core.Features.Screenshot;
using Xunit;

namespace Mantle.Core.Tests.Features.Screenshot;

/// <summary>The screenshot tool's decisions without a feature round them: words, replies, cards.</summary>
public class ShotPureTests
{
    [Theory]
    [InlineData(@"C:\Windows\SystemApps\ScreenClippingHost.exe", null, "Windows' own Snipping overlay", true)]
    [InlineData("StartMenuExperienceHost.exe", null, "Start", false)]
    [InlineData("SearchHost.exe", null, "Windows Search", false)]
    [InlineData("ShellExperienceHost.exe", null, "the notification centre", false)]
    [InlineData("ShellHost.exe", null, "Quick settings", false)]
    [InlineData("TextInputHost.exe", null, "the touch keyboard / emoji panel", false)]
    [InlineData("LockApp.exe", null, "the lock screen", false)]
    [InlineData("explorer.exe", "XamlExplorerHostIslandWindow", "Task view / Alt+Tab", false)]
    public void Windows_own_shell_windows_are_known_by_process(string exe, string? cls, string what, bool snip)
    {
        var h = ShotWords.ShellHost(exe, cls);
        Assert.Equal((what, snip), (h!.What, h.Snip));
    }

    [Theory]
    [InlineData("explorer.exe", "CabinetWClass")]
    [InlineData("notepad.exe", "Windows.UI.Core.CoreWindow")]
    [InlineData(null, "Notepad")]
    [InlineData(null, null)]
    public void An_ordinary_window_is_not_shell_UI(string? exe, string? cls) => Assert.Null(ShotWords.ShellHost(exe, cls));

    [Fact]
    public void A_CoreWindow_whose_process_is_unknown_is_shell_UI_but_never_the_snip() =>
        Assert.Equal((null, false), (ShotWords.ShellHost(null, "Windows.UI.Core.CoreWindow")!.Exe, ShotWords.ShellHost("", "Windows.UI.Core.CoreWindow")!.Snip));

    [Fact]
    public void Why_the_snip_is_there_a_late_key_then_Mantles_own_then_a_leak()
    {
        Assert.Contains("(late words)", ShotWords.Snip((3, 100), ("late words", 5000)));
        Assert.Contains("the one Mantle opened 1.5 s earlier, when capture #3's", ShotWords.Snip((3, 1500), ("late words", 5001)));
        Assert.Contains("a key leaked", ShotWords.Snip((3, 20_001), null));
    }

    [Fact]
    public void The_keys_come_back_after_30_s_2_min_then_every_10_min() =>
        Assert.Equal(new[] { 30_000, 120_000, 600_000, 600_000 }, new[] { 0, 1, 2, 9 }.Select(ShotWords.RetakeDelay));

    [Fact]
    public void The_keyboard_lost_under_1500_ms_is_a_failed_open() =>
        Assert.Equal((true, false), (ShotWords.BlurIsFallback(1499), ShotWords.BlurIsFallback(1500)));

    [Theory]
    [InlineData(false, false, null, false)]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, null, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, null, false)]
    public void A_second_press_raises_only_a_capture_verified_in_front(bool shown, bool verified, bool? front, bool raise) =>
        Assert.Equal(raise, ShotWords.SecondPress(4, shown, verified, front, null, 12).Raise);

    [Fact]
    public void Saves_go_to_the_setting_then_Windows_folder_and_a_test_only_under_temp()
    {
        var tmp = Path.GetTempPath();
        Assert.Equal((@"D:\s", "the saveDir setting"), Two(ShotWords.SaveDir(false, null, @"D:\s", @"C:\w", true, null, tmp)));
        Assert.Equal((@"C:\w", "Windows' Screenshots folder"), Two(ShotWords.SaveDir(false, null, null, @"C:\w", true, null, tmp)));
        Assert.Equal((@"C:\w", @"Pictures\Screenshots (moved)"), Two(ShotWords.SaveDir(false, null, "", @"C:\w", false, "moved", tmp)));
        Assert.Null(ShotWords.SaveDir(false, null, null, null, false, null, tmp).Dir);
        Assert.Equal(Path.Combine(tmp, "mantle-shot-test-out"), ShotWords.SaveDir(true, null, @"D:\s", @"C:\w", true, null, tmp).Dir);
        Assert.Null(ShotWords.SaveDir(true, @"C:\elsewhere", null, null, false, null, tmp).Dir);
        Assert.Null(ShotWords.SaveDir(true, Path.Combine(tmp, "..", "elsewhere"), null, null, false, null, tmp).Dir);
        static (string?, string) Two(ShotSaveDir d) => (d.Dir, d.Why);
    }

    // ---- replies -----------------------------------------------------------------------------------------------------

    static ShotGrab G(string pixels, string file = "\"a.bmp\"") => ShotReplies.Grab(FeatureOptions.Parse(
        $$$"""{"grab":3,"monitors":[{"index":0,"primary":true,"x":-100,"y":0,"w":100,"h":80,"scale":1.5,"file":{{{file}}},"pixels":{{{pixels}}},"frame":{"x":-100,"y":0,"w":100,"h":80}}],"windows":[{"hwnd":"123","kind":"window","x":1,"y":2,"w":3,"h":4}],"ms":{"blt":1.5,"write":2,"total":4}}"""));

    [Fact]
    public void A_grab_is_read_with_its_picture_offset_and_windows()
    {
        var g = G("""{"offset":66,"format":"rgba","w":100,"h":80}""");
        Assert.Equal((3, 1, 1.5, 4.0), (g.Id, g.Monitors.Count, g.BltMs, g.TotalMs));
        Assert.Equal(("a.bmp", 66, new PxRect(-100, 0, 100, 80), 1.5), (g.Monitors[0].File, g.Monitors[0].Offset, g.Monitors[0].Rect, g.Monitors[0].Scale));
        Assert.Equal((123L, "window"), (g.Windows[0].Hwnd, g.Windows[0].Kind));
    }

    [Theory]
    [InlineData("null", "\"a.bmp\"")]
    [InlineData("""{"offset":66,"format":"bgra","w":100,"h":80}""", "\"a.bmp\"")]
    [InlineData("""{"offset":66,"format":"rgba","w":99,"h":80}""", "\"a.bmp\"")]
    [InlineData("""{"offset":66,"format":"rgba","w":100,"h":80}""", "null")]
    public void A_picture_that_cannot_be_drawn_as_it_is_counts_as_none(string pixels, string file) => Assert.Null(G(pixels, file).Monitors[0].File);

    [Theory]
    [InlineData("""{"format":"rgba","w":100,"h":79,"offset":66}""", "\"a.bmp\"", "the picture is 100 x 79, the screen is 100 x 80")]
    [InlineData("""{"format":"bgra","w":100,"h":80,"offset":66}""", "\"a.bmp\"", "the picture is in a format Mantle cannot show")]
    [InlineData("""{"format":"rgba","w":100,"h":80,"offset":66}""", "\"a.bmp\"", null)]
    [InlineData("null", "null", null)]                                   // Windows gave none: that has its own words
    public void A_picture_that_does_not_fit_says_why(string pixels, string file, string? why) => Assert.Equal(why, G(pixels, file).Monitors[0].Why);

    // ---- cards -------------------------------------------------------------------------------------------------------

    static readonly ShotSaved File1 = new(@"C:\p\Shots\a.png", "a.png", 40, 30, 1024, 1, 2);

    [Fact]
    public void The_cards_words_for_copied_saved_and_failed()
    {
        var f = new ShotCardFacts(1, 40, 30, []);
        var c = ShotCards.Picture(f);
        Assert.Equal(("Screenshot copied", "40 \u00D7 30", true, 7000), (c.Title, c.Status, c.CanSave, c.LifeMs));
        c = ShotCards.Picture(f with { File = File1, JustSaved = true });
        Assert.Equal(("Saved to Shots", "40 \u00D7 30 · also copied", false, 5000, "a.png"), (c.Title, c.Status, c.CanSave, c.LifeMs, c.FileName));
        c = ShotCards.Picture(f with { File = File1, CopyError = "the clipboard broke" });
        Assert.Equal("Screenshot saved", c.Title);
        c = ShotCards.Picture(f with { CopyError = "a broke", SaveError = "b broke" });
        Assert.Equal(("Screenshot not copied", "Not saved: b broke · Not copied: a broke", "Try again"), (c.Title, c.Warn, c.SaveLabel));
        Assert.Equal(90, ShotCards.Picture(f, 90).LifeMs);
    }

    [Fact]
    public void The_text_card_for_text_no_text_and_a_failure()
    {
        var c = ShotCards.Text(2, new OcrCard(true, null, null, "", 2, 11, "2 lines copied", "hello there"));
        Assert.Equal(("text", "2 lines copied", "hello there", "Plain text on the clipboard", (string?)null), (c.Kind, c.Title, c.Preview, c.Status, c.Warn));
        c = ShotCards.Text(2, new OcrCard(false, null, null, "", 0, 0, null, null));
        Assert.Equal((OcrText.NoText, "Nothing was copied: try a larger area", (string?)null), (c.Title, c.Status, c.Warn));
        c = ShotCards.Text(2, new OcrCard(false, "another app was using the clipboard", null, "", 1, 5, null, "hello"));
        Assert.Equal(("Text not copied", (string?)null, "Another app was using the clipboard."), (c.Title, c.Preview, c.Warn));
    }

    [Fact]
    public void A_cut_across_two_screens_is_two_pieces_and_a_screen_without_a_picture_is_left_out()
    {
        ShotGrabMonitor M(int i, int x, string? f) => new(i, new PxRect(x, 0, 100, 100), i == 0, 1, f, 66, new PxRect(x, 0, 100, 100));
        var p = ShotCards.Pieces([M(0, 0, "a"), M(1, 100, "b"), M(2, 200, null)], new PxRect(80, 10, 150, 20));
        Assert.Equal(new[] { new ShotPiece("a", 66, 100, 100, 80, 10, 0, 0, 20, 20), new ShotPiece("b", 66, 100, 100, 0, 10, 20, 0, 100, 20) }, p);
    }

    // ---- the card's words, every way it can go ------------------------------------------------------------------------

    static readonly ShotSaved InShots = new(@"C:\pics\Shots\a.png", "a.png", 40, 30, 10, 1, 2);

    [Fact]
    public void Each_mix_of_copied_and_saved_has_its_own_title_line_and_warning()
    {
        const string refused = "Windows refused the picture (error 5)";
        static (string, string?, string?, string, bool) Words(ShotCard c) => (c.Title, c.Status, c.Warn, c.SaveLabel, c.CanSave);
        var f = new ShotCardFacts(1, 40, 30, []);
        Assert.Equal(("Screenshot copied", "Saved to Shots · 40 × 30", null, "Save", false), Words(ShotCards.Picture(f with { File = InShots })));
        Assert.Equal(("Screenshot saved", "Saved to Shots · 40 × 30", "Not copied: Windows refused the picture", "Save", false), Words(ShotCards.Picture(f with { File = InShots, CopyError = refused })));
        Assert.Equal(("Saved to Shots", "40 × 30", "Not copied: Windows refused the picture", "Save", false), Words(ShotCards.Picture(f with { File = InShots, JustSaved = true, CopyError = refused })));
        Assert.Equal(("Screenshot not copied", "40 × 30", "Not copied: Windows refused the picture", "Save", true), Words(ShotCards.Picture(f with { CopyError = refused })));
        Assert.Equal(("Screenshot copied", "40 × 30", "Not saved: that folder already has 999 screenshots taken in the same second", "Try again", true),
            Words(ShotCards.Picture(f with { SaveError = "shot.save: 999 screenshots with this name already exist in the folder" })));
        Assert.Equal(("Screenshot copied", "Saved to Shots · 40 × 30", "Not opened: no app opens it", "Save", false), Words(ShotCards.Picture(f with { File = InShots, OpenError = "no app opens it" })));
        // a file at the top of a drive has no folder to name
        Assert.Equal("Saved to the folder", ShotCards.Picture(f with { File = InShots with { Path = @"D:\a.png" }, JustSaved = true }).Title);
    }

    [Fact]
    public void A_card_with_a_Save_button_stays_7_s_and_every_other_one_5()
    {
        var f = new ShotCardFacts(1, 40, 30, []);
        Assert.Equal((7000, 7000, 5000, 5000, 5000), (ShotCards.Picture(f).LifeMs, ShotCards.Picture(f with { SaveError = "no answer" }).LifeMs, ShotCards.Picture(f with { File = InShots }).LifeMs,
            ShotCards.Note(1, "Screenshot not taken", "why").LifeMs, ShotCards.Text(1, new OcrCard(true, null, null, "", 1, 5, null, "heron")).LifeMs));
    }
}
