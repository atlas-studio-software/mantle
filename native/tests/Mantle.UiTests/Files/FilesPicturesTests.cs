using System.Drawing;
using System.Drawing.Imaging;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>What the files hold, shown in the window: thumbnails (FILES-125, -126).</summary>
[TestClass]
public class FilesPicturesTests
{
    /// A synthetic photo: a sky, a sun and a hill, or a clear one with a disc.
    internal static void Photo(string path, int w, int h, Color sky, bool clear = false)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(clear ? Color.Transparent : sky);
            g.FillEllipse(Brushes.Gold, w * .6f, h * .15f, h * .3f, h * .3f);
            if (!clear) g.FillEllipse(Brushes.SeaGreen, -w * .2f, h * .6f, w * 1.1f, h);
        }
        bmp.Save(path, ImageFormat.Png);
    }

    static string Drawn(FilesRun r, string name) { try { return r.Row(name).Properties.ItemStatus.ValueOrDefault ?? ""; } catch (Exception) { return ""; } }

    [TestMethod]
    public void Large_icons_show_the_pictures_themselves()
    {
        using var r = new FilesRun("pictures", make: x =>
        {
            x.Folder("Album");
            Photo(x.In("dawn.png"), 640, 400, Color.SteelBlue); Photo(x.In("dusk.png"), 300, 500, Color.IndianRed); Photo(x.In("sticker.png"), 200, 200, Color.White, clear: true);
            x.File("broken.png", "not a picture"); x.File("words.txt", "words");
        });
        r.Until(() => r.Rows().Count == 6, "the test's folder");
        r.Click("files-view-icons");
        foreach (string n in new[] { "dawn.png", "dusk.png", "sticker.png" }) r.Until(() => Drawn(r, n) == "picture", n + " is not drawn as itself: " + Drawn(r, n), 15000);
        Assert.AreNotEqual("picture", Drawn(r, "broken.png"), "a file that is no picture claims one");
        Assert.AreEqual("", Drawn(r, "Album"));
        r.Shot("dark-pictures");
        r.Click("files-view-details");
        r.Until(() => Drawn(r, "dawn.png") == "", "details still draws the large picture");
    }
}
