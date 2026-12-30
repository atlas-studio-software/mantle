using System.Drawing;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Mantle.UiTests.Files;
using Mantle.UiTests.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Player;

/// <summary>What was looked at by hand in Mantle Player's window (docs/parity/apps.md, PLAY-018 and PLAY-112): files dragged in from another program, and the window's own frame.</summary>
[TestClass]
public class PlayerHandTests
{
    const string A = "Zephyr one", B = "Zephyr three", C = "Zephyr two";
    static string Song(PlayerRun r, string n) => Path.Combine(r.Music, n + ".m4a");

    [TestMethod]
    public void Songs_dragged_over_the_window_say_what_letting_go_does_and_do_it()
    {
        using var r = new PlayerRun("hand-drop", x => { foreach (var n in new[] { A, B, C }) x.Song(n + ".m4a"); }, plain: true);   // as a person runs it: an elevated window is given no drops
        r.Open(Song(r, A)); r.Plays(A);
        r.Click("player.nav.playlists");
        r.Until(() => r.On("player.nav.playlists"), "the playlists did not open");
        int queue = Queue(r);
        var box = r.Box();
        var mid = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);

        using (var d = FilesDragSource.Words())
        {
            d.CarryTo(mid);
            r.Until(() => Drags(r).Length == 1, "words dragged over the window: " + string.Join(" / ", Drags(r)));
            StringAssert.Contains(Drags(r)[0], "(no files; ");
            Assert.IsFalse(Drags(r)[0].Contains("Zephyr"), "the log says what is carried: " + Drags(r)[0]);
            Assert.IsNull(r.Try("player.drop"), "a drag without files is offered a drop");
            d.Drop();
            Assert.AreEqual(0u, d.Effect, "a drag without files was taken");
        }
        Assert.IsNull(r.Try("player.toast"), "something was said about a drag that is not the player's");

        using (var d = FilesDragSource.From(r.Dir, Song(r, B), Song(r, C)))
        {
            d.CarryTo(mid);
            r.Until(() => r.Text("player.drop") == "Drop to play", "files over the window: it says \"" + r.Text("player.drop") + "\"");
            var over = r.El("player.drop").BoundingRectangle;
            Assert.IsTrue(over.Width > box.Width * 0.9 && over.Height > box.Height * 0.85, $"the drop zone {over} is not the whole window {box}");
            r.Shot("hand-drop-play");
            Keyboard.Press(VirtualKeyShort.SHIFT);
            try
            {
                d.Over(new Point(mid.X + 30, mid.Y + 10));
                r.Until(() => r.Text("player.drop") == "Drop to add to the play queue", "with Shift it says \"" + r.Text("player.drop") + "\"");
                r.Shot("hand-drop-add");
                d.Drop();
            }
            finally { Keyboard.Release(VirtualKeyShort.SHIFT); }
            Assert.AreEqual(1u, d.Effect, "a drop here copies nothing away and moves nothing");
            Assert.AreEqual(2, Drags(r).Length, "one line for each drag: " + string.Join(" / ", Drags(r)));
            StringAssert.EndsWith(Drags(r)[1], "a drag came in (files)");
        }
        r.Until(() => r.Try("player.toast") != null && r.Text("player.toast") == "Added 2 to the play queue", "the words after it: \"" + r.Text("player.toast") + "\"");
        r.Shot("hand-drop-added");
        Assert.IsNull(r.Try("player.drop"), "the drop zone stayed");
        r.Until(() => Queue(r) == queue + 2, $"the queue has {Queue(r)}, not {queue + 2}");
        r.Click("player.nav.now");
        Assert.AreEqual(A, r.Text("player.now.title"), "what plays was changed by adding");

        using (var d = FilesDragSource.From(r.Dir, Song(r, C), Song(r, B)))
        {
            d.CarryTo(mid);
            r.Until(() => r.Text("player.drop") == "Drop to play", "the second drag");
            d.Over(new Point(box.X - 60 > 60 ? box.X - 60 : 30, Math.Max(20, box.Y - 30)));
            r.Until(() => r.Try("player.drop") == null, "the drop zone stays after the files have left the window");
            d.Over(mid);
            r.Until(() => r.Text("player.drop") == "Drop to play", "back over the window");
            d.Drop();
        }
        r.Until(() => r.Text("player.now.title") is C or B, "a drop did not play the files");
        r.Plays(r.Text("player.now.title"));
        r.Until(() => Queue(r) == 2, $"the dropped files are the whole queue: {Queue(r)}");
        foreach (var n in new[] { A, B, C }) Assert.IsTrue(File.Exists(Song(r, n)), n + " is gone from its folder");
    }

    /// The number beside "Play queue" in the rail; it has none while the queue is empty.
    static string[] Drags(PlayerRun r) => r.Log().Split('\n').Where(l => l.Contains("a drag came in (")).Select(l => l.Trim()).ToArray();
    static int Queue(PlayerRun r) => r.Words("player.nav.queue").Select(w => int.TryParse(w, out int n) ? n : 0).DefaultIfEmpty(0).Max();

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void The_window_has_its_own_frame_name_and_picture_and_its_buttons_work(string theme)
    {
        using var r = new PlayerRun("hand-frame-" + theme, x => x.Song(A + ".m4a"), theme, hover: true);
        r.Open(Song(r, A)); r.Plays(A);
        Assert.AreEqual("Mantle Player", r.Win.Properties.Name.Value, "the window's title");
        Assert.AreEqual("Mantle Player", Win32.Title(r.Hwnd), "what Alt+Tab and the taskbar call it while a song plays");
        Assert.AreEqual(A, r.Text("player.title"), "the strip at the window's top says what plays, as Electron's did");
        Assert.AreEqual("Test copy", r.Text("player.test"));
        Assert.AreEqual("Mantle.Player", SettingsMantleRowsTests.AppId(r.Hwnd), "what the taskbar groups it by");
        Assert.AreNotEqual(IntPtr.Zero, SettingsMantleRowsTests.Icon(r.Hwnd), "the window has no icon");

        var ids = new[] { "player.mini", "player.minimize", "player.maximize", "player.close" };
        CollectionAssert.AreEqual(new[] { "Mini player", "Minimize", "Maximize", "Close" }.Select(w => w.Split(' ')[0]).ToArray(), ids.Select(i => r.Text(i).Split(' ')[0]).ToArray(), "the four buttons");
        var at = ids.Select(i => r.El(i).BoundingRectangle).ToArray();
        for (int i = 1; i < at.Length; i++) Assert.IsTrue(at[i].X >= at[i - 1].Right - 1 && Math.Abs(at[i].Y - at[0].Y) <= 1, $"{ids[i]} is not right of {ids[i - 1]}");
        var box = r.Box();
        Assert.IsTrue(Math.Abs(at[3].Right - box.Right) <= 12 * r.Scale && at[3].Y - box.Y <= 12 * r.Scale, $"Close {at[3]} is not in the corner of {box}: something stands over Mantle's own title bar");

        var title = r.El("player.title").BoundingRectangle;
        PlayerRun.Drag(new Point(title.Right + (int)(40 * r.Scale), title.Y + title.Height / 2), 60, 40);
        r.Until(() => r.Box().X > box.X + 30 && r.Box().Y > box.Y + 20 && r.Box().Size == box.Size, $"the window did not follow its title bar: {box} to {r.Box()}");
        r.Click("player.maximize"); r.Until(() => r.Text("player.maximize") == "Restore" && r.Box().Width > box.Width, "Maximize");
        r.Shot("hand-max-" + theme);
        r.Click("player.maximize"); r.Until(() => r.Text("player.maximize") == "Maximize" && r.Box().Size == box.Size, "Restore");
        r.Click("player.minimize"); r.Until(() => IsIconic(r.Hwnd), "Minimize");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
}
