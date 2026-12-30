using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Lifecycle;

/// A window of Mantle's that has the system's border has a whole sheet of system frame under its island, which was all that was
/// left of it, white, for a moment after each close. Read as source (no WinUI in this project): every such window goes through
/// Shell/Windows/WindowFrame.cs, and the windows that close while they are on the screen are hidden before they are taken down.
public class WindowFrameTests
{
    static string AppDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src", "Mantle.App"));
    static string Code(string file) => Regex.Replace(File.ReadAllText(Path.Combine(AppDir(), file)), @"//[^\r\n]*", "");

    /// Opaque, and it plays no motion: nothing of its frame is ever bare.
    const string Opaque = "Surfaces/FirstStart/FirstStartWindow.cs";

    [Fact]
    public void Every_window_with_the_systems_border_takes_its_frame_off_while_it_comes_and_goes()
    {
        var framed = Directory.EnumerateFiles(AppDir(), "*.cs", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(AppDir(), f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("obj/", StringComparison.Ordinal) && !f.StartsWith("bin/", StringComparison.Ordinal))
            .Where(f => Code(f).Contains("SetBorderAndTitleBar(true, false)", StringComparison.Ordinal)).ToList();
        Assert.True(framed.Count >= 7, "only " + framed.Count + " windows with the system's border found (7 expected at least): the pattern no longer matches");
        var bad = framed.SelectMany(f => (f == Opaque ? new[] { "Theme(", "Close(" } : new[] { "Theme(", "Off(", "BackAfter(", "Close(" })
            .Where(c => !Code(f).Contains("WindowFrame." + c, StringComparison.Ordinal)).Select(c => f + " never calls WindowFrame." + c + ")")).ToList();
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    [Theory]
    [InlineData("Surfaces/TaskManagerWindow/TaskMgrSurface.cs")]
    [InlineData("Surfaces/Settings/SettingsSurface.cs")]
    [InlineData("Surfaces/Files/FilesWindow.cs")]
    [InlineData("Surfaces/Wallpapers/WallpapersSurface.cs")]
    [InlineData("Surfaces/Clips/ClipsGallery.cs")]
    [InlineData("Surfaces/Clips/ClipsPanel.cs")]
    [InlineData("Surfaces/Player/PlayerWindow.cs")]
    [InlineData(Opaque)]
    [InlineData("Shell/Popup/PopupWindow.cs")]
    [InlineData("Surfaces/Clipboard/ClipboardSurface.cs")]
    [InlineData("Surfaces/Desktop/DeskMenuWindow.cs")]
    [InlineData("Surfaces/Emoji/EmojiSurface.cs")]
    [InlineData("Surfaces/Project/ProjectSurface.cs")]
    [InlineData("Surfaces/QuickNotes/NotesSurface.cs")]
    [InlineData("Surfaces/Screenshot/ShotOverlayWindow.cs")]
    [InlineData("Surfaces/Welcome/WelcomeSurface.cs")]
    public void A_window_that_closes_while_shown_is_hidden_before_it_is_taken_down(string file)
    {
        string code = Code(file);
        int close = code.IndexOf("WindowFrame.Close(", StringComparison.Ordinal);
        Assert.True(close >= 0, file + " does not close through WindowFrame.Close");
        var own = Regex.Match(code, @"\b(?!App\b)_?\w*[wW]in\??\.Close\(\)");
        Assert.False(own.Success, file + " closes its window itself (" + own.Value + "), which leaves it on the screen while it is taken down");
    }
}
