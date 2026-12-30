using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Files;

/// <summary>What a preview shows and plays, what a drag leaves behind, and the Recycle Bin's own page: rows of
/// parity/files-taskmgr.md that only a hand on the mouse had checked.</summary>
public partial class FilesHandTests
{
    /// Two pages, each with one large filled box of its own colour.
    static byte[] Pdf()
    {
        var at = new List<int>(); var s = new StringBuilder("%PDF-1.4\n");
        void Obj(string body) { at.Add(s.Length); s.Append(at.Count).Append(" 0 obj\n").Append(body).Append("\nendobj\n"); }
        string Draw(string ink) { string c = ink + " rg 40 40 220 320 re f"; return $"<< /Length {c.Length} >>\nstream\n{c}\nendstream"; }
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj("<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>");
        Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << >> /Contents 5 0 R >>");
        Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << >> /Contents 6 0 R >>");
        Obj(Draw("1 0 0")); Obj(Draw("0 0 1"));
        int x = s.Length;
        s.Append("xref\n0 7\n0000000000 65535 f \n");
        foreach (int o in at) s.Append(o.ToString("0000000000")).Append(" 00000 n \n");
        s.Append("trailer\n<< /Size 7 /Root 1 0 R >>\nstartxref\n").Append(x).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(s.ToString());
    }

    static (int R, int G, int B) Pixel(Point p) { var b = Win32.Grab(p.X, p.Y, 1, 1); return (b[2], b[1], b[0]); }

    static bool Near((int R, int G, int B) p, Color c) => Math.Abs(p.R - c.R) + Math.Abs(p.G - c.G) + Math.Abs(p.B - c.B) < 60;

    [TestMethod]
    public void The_preview_plays_a_film_and_a_song_and_shows_the_pages_of_a_PDF()
    {
        using var r = new FilesRun("hand-media", make: x =>
        {
            Directory.CreateDirectory(x.Dir);
            var film = Wallpapers.Walls.Movie(20500);
            File.WriteAllBytes(x.In("film.mp4"), film);
            File.WriteAllBytes(x.In("song.m4a"), film);
            File.WriteAllBytes(x.In("pages.pdf"), Pdf());
        });
        r.Sees("film.mp4,pages.pdf,song.m4a", "the test's folder");
        r.ClickRow("pages.pdf");
        r.Click("files-preview");
        var one = r.El("files-pane-page-1", 10000);
        r.Until(() => Pixel(r.Mid(r.El("files-pane-page-1"))) is { R: > 200, G: < 60, B: < 60 }, "the first page is not drawn");
        r.El("files-pane-page-2");
        r.Shot2("dark-preview-pdf");

        foreach (string name in new[] { "film.mp4", "song.m4a" })
        {
            r.ClickRow(name);
            r.Until(() => r.Text("files-pane-name") == name && r.Try("files-pane-play") is { IsEnabled: true }, "no player for " + name + ": " + r.Text("files-pane-note"), 10000);
            Assert.AreEqual(name == "film.mp4", r.Try("files-pane-player") != null, name + ": the picture of a film, none for a song");
            double Far() => r.El("files-pane-seek").Patterns.RangeValue.Pattern.Value.Value;
            r.Note = () => $"the button: {r.Text("files-pane-play")}, the time: {r.Text("files-pane-time")}";
            Assert.AreEqual("Play", r.Text("files-pane-play"), name + " before it is played");
            double first = Far();   // a film that is only loaded may stand a frame past 0: what counts is that it stands still
            Thread.Sleep(1200);
            double then = Far();
            Assert.IsTrue(first == then && then < .1, $"{name} plays before anybody asked: at {first}, 1.2 s later at {then}");
            r.Click("files-pane-play");
            r.Until(() => r.Text("files-pane-play") == "Pause", name + ": the button did not turn into Pause");
            r.Until(() => Far() > 1, name + " does not get any further", 10000);
            r.Shot2("dark-preview-" + (name[0] == 'f' ? "film" : "song"));
            if (name == "film.mp4") Assert.IsTrue(Near(Pixel(r.Mid(r.El("files-pane-player"))), Wallpapers.Walls.MovieA), "the film's own picture is not drawn");
            // a click on the line goes there: the film's second half has the other colour
            var line = r.El("files-pane-seek").BoundingRectangle;
            Mouse.Click(new Point(line.X + line.Width * 3 / 4, line.Y + line.Height / 2));
            r.Until(() => Far() is > 14 and < 19, name + ": a click on the line does not go there");
            if (name == "film.mp4") r.Until(() => Near(Pixel(r.Mid(r.El("files-pane-player"))), Wallpapers.Walls.MovieB), "the picture did not follow the line");
            r.Click("files-pane-play");
            r.Until(() => r.Text("files-pane-play") == "Play", name + ": the button did not turn back into Play");
            Thread.Sleep(400);
            double held = Far();
            Thread.Sleep(1200);
            Assert.AreEqual(held, Far(), .01, name + " goes on after Pause");
        }
        Assert.AreEqual("", r.Text("files-pane-note"), "the pane has something to say about a song that plays");
    }

    /// Every way off a film that is still playing. A fault here ends the whole app a moment later, so each step looks for that.
    [TestMethod]
    public void Going_from_a_playing_film_to_another_file_keeps_Mantle_running()
    {
        string film = "uitest-" + Guid.NewGuid().ToString("N")[..8] + ".mp4";          // the one that goes to the Recycle Bin
        using var r = new FilesRun("hand-media-switch", make: x =>
        {
            Directory.CreateDirectory(x.Dir);
            var movie = Wallpapers.Walls.Movie(20500);
            File.WriteAllBytes(x.In(film), movie);
            File.WriteAllBytes(x.In("another.mp4"), movie);
            File.WriteAllBytes(x.In("song.m4a"), movie);
            File.WriteAllBytes(x.In("pages.pdf"), Pdf());
        });
        r.Sees("another.mp4,pages.pdf,song.m4a," + film, "the test's folder");
        string step = "";
        r.Note = () => $"[{step}; the app {(r.App.Proc.HasExited ? "is gone" : "runs")}; the pane: {r.Text("files-pane-name")}, {r.Text("files-pane-play")}, {r.Text("files-pane-note")}]";
        void Alive()
        {
            Assert.IsFalse(r.App.Proc.HasExited, step + ": the app is gone");
            Assert.IsFalse(r.AppLog().Contains("UNHANDLED"), step + ": the app logged an unhandled error");
        }
        void Plays(string name)
        {
            r.Until(() => r.Text("files-pane-name") == name && r.Try("files-pane-play") is { IsEnabled: true }, "no player for " + name, 10000);
            r.Click("files-pane-play");
            r.Until(() => r.Text("files-pane-play") == "Pause", name + " does not play");
        }
        void Play(string name) { r.ClickRow(name); Plays(name); }

        r.ClickRow("pages.pdf");
        r.Click("files-preview");
        r.El("files-pane-page-1", 10000);
        for (int i = 1; i <= 4; i++)
        {
            step = $"round {i}, the film"; Play(film);
            step = $"round {i}, from the film to the song"; Play("song.m4a"); Alive();
            step = $"round {i}, from the song to the film"; Play(film); Alive();
            step = $"round {i}, from the film to the PDF"; r.ClickRow("pages.pdf");
            r.Until(() => r.Text("files-pane-name") == "pages.pdf" && r.Try("files-pane-page-2") != null, "the pages are not shown", 10000);
            Assert.IsNull(r.Try("files-pane-play"), step + ": the film's row is still there");
            Alive();
        }

        step = "the pane closed on a playing film"; Play(film);
        r.Click("files-preview");
        r.Until(() => r.Try("files-pane-play") == null, "the pane did not close");
        Thread.Sleep(1000);
        Alive();
        step = "the pane opened again"; r.Click("files-preview"); Plays(film);

        step = "the playing film deleted"; r.Click("files-delete");
        r.Until(() => !File.Exists(r.In(film)), "the playing film was not deleted", 10000);
        r.Sees("another.mp4,pages.pdf,song.m4a", "after Delete");
        r.Until(() => r.Text("files-pane-name") != film, "the pane still shows the deleted film");
        Thread.Sleep(1000);
        Alive();
        step = "the deleted film brought back"; r.Click("files-undo");   // out of the Recycle Bin again: it is as it was
        r.Until(() => File.Exists(r.In(film)), "Undo did not bring the film back", 10000);
        r.Sees("another.mp4,pages.pdf,song.m4a," + film, "after Undo");

        step = "the window closed on a playing film"; Play("another.mp4");
        r.Click("files-close");
        Assert.IsTrue(Host.Until(() => r.Windows().Count == 0, 5000), "the Files window did not close");
        Thread.Sleep(2500);
        Alive();
    }

    [TestMethod]
    [DataRow("dark")]
    [DataRow("light")]
    public void A_see_through_picture_has_no_box_behind_it(string theme)
    {
        using var r = new FilesRun("hand-alpha-" + theme, theme, x => { Directory.CreateDirectory(x.Dir); FilesPicturesTests.Photo(x.In("clear.png"), 400, 400, Color.Red, clear: true); x.File("words.txt"); });
        r.Sees("clear.png,words.txt", "the test's folder");
        r.Click("files-view-icons");
        r.Until(() => (r.Row("clear.png").Properties.ItemStatus.ValueOrDefault ?? "").Length > 0, "no picture was drawn", 10000);
        PointAt(r.Mid(r.El("files-status")));
        Thread.Sleep(900);
        r.Shot2(theme + "-see-through");
        // the picture's own see-through part looks like the page beside the tile; the gold disc is there
        var b = r.Row("clear.png").BoundingRectangle;
        var px = Win32.Grab(b.X, b.Y, b.Width, b.Height);
        int gold = 0, box = 0;
        var (pr, pg, pb) = Pixel(new Point(b.X + 3, b.Y + b.Height / 2));
        for (int y = b.Height / 10; y < b.Height / 2; y++)
        {
            for (int x = b.Width / 4; x < b.Width * 3 / 4; x++)
            {
                int i = 4 * (y * b.Width + x);
                if (px[i + 2] > 200 && px[i + 1] is > 150 and < 240 && px[i] < 90) gold++;
                else if (Math.Abs(px[i + 2] - pr) + Math.Abs(px[i + 1] - pg) + Math.Abs(px[i] - pb) < 45) box++;
            }
        }
        int all = (b.Height / 2 - b.Height / 10) * (b.Width * 3 / 4 - b.Width / 4);
        Assert.IsTrue(gold > all / 40, $"the picture itself is not drawn: {gold} of {all}");
        Assert.IsTrue(gold + box > all * 7 / 10, $"something is drawn behind the picture: only {box} of {all} look like the page");
    }

    [TestMethod]
    public void A_drag_that_leaves_takes_its_mark_along()
    {
        using var r = new FilesRun("hand-drag", make: x => { Tree(x); x.File("Out/first.txt"); }, plain: true);
        r.Until(() => r.Rows().Count == 6, "the test's folder");
        using var d = new FilesDragSource(r, "Out/first.txt");
        int plain = Host.Luminance(r.Row("Alpha").BoundingRectangle) is var l ? (int)l : 0;
        d.CarryTo(r.On("Alpha"));
        r.Until(() => Math.Abs((int)Host.Luminance(r.Row("Alpha").BoundingRectangle) - plain) >= 2 || r.Try("files-drop-mark") != null, "the folder under the drag is not marked");
        r.Shot2("dark-drag-over-folder");
        var w = Place(r.Hwnd);
        d.Over(new Point(w.X + w.Width / 2, w.Bottom + 12));
        r.Until(() => Math.Abs((int)Host.Luminance(r.Row("Alpha").BoundingRectangle) - plain) < 2 && r.Try("files-drop-mark") == null, "the mark stayed when the drag left the window", 2000);
        d.CarryTo(r.On("Beta"));
        d.Drop();
        r.Until(() => File.Exists(r.In("Beta/first.txt")), "the drop into Beta");
    }

    [TestMethod]
    public void Restore_all_empties_the_bin_page_and_a_message_waits_for_the_pointer()
    {
        string mark = "uitest-" + Guid.NewGuid().ToString("N")[..8];
        using var r = new FilesRun("hand-bin", make: x => { x.File(mark + "-a.txt"); x.File(mark + "-b.txt"); x.File("stays.txt"); });
        r.Until(() => r.Rows().Count == 3, "the test's folder");
        r.Click("files-place-recycle-bin");
        r.Until(() => r.Crumbs().EndsWith("Recycle Bin") && !r.State().StartsWith("Reading"), "the Recycle Bin");
        Thread.Sleep(500);
        bool ours = r.Rows().Count == 0;                                       // a cloud PC's bin is empty until this test fills it
        if (ours)
        {
            Assert.IsTrue(r.State().StartsWith("The Recycle Bin is empty"), "an empty bin says: " + r.State());
            Assert.IsTrue(r.Win.FindAllDescendants().Any(e => FilesRun.NameOf(e).Contains("Deleted files wait here until you empty it.")), "an empty bin does not say what it is for");
            r.Shot2("dark-bin-empty");
        }
        r.Key(VirtualKeyShort.BACK);
        r.Until(() => r.Rows().Count == 3, "back from the bin");
        r.ClickRow(mark + "-a.txt");
        Keyboard.Press(Ctrl); try { r.ClickRow(mark + "-b.txt"); } finally { Keyboard.Release(Ctrl); }
        r.Key(VirtualKeyShort.DELETE);
        r.Until(() => r.Names() == "stays.txt", "Delete");
        r.Until(() => r.Toast().Length > 0, "nothing is said after Delete");

        // a message being read waits; left alone it goes by itself
        FilesRun.MoveTo(r.Mid(r.El("files-toast")));
        Thread.Sleep(12500);
        Assert.IsTrue(r.Toast().Length > 0, "the message went while the pointer was on it");
        FilesRun.MoveTo(r.Mid(r.El("files-status")));
        r.Until(() => r.Toast().Length == 0, "the message never went", 14000);

        r.Click("files-place-recycle-bin");
        r.Until(() => r.Rows().Count >= 2, "the bin does not list what was deleted", 10000);
        if (!ours) Assert.Inconclusive("this PC's Recycle Bin held other files, so Restore all was not pressed");
        r.Shot2("dark-bin-two");
        r.Click("files-restore-all");
        r.Until(() => File.Exists(r.In(mark + "-a.txt")) && File.Exists(r.In(mark + "-b.txt")), "Restore all did not put both back", 15000);
        r.Until(() => r.State().StartsWith("The Recycle Bin is empty"), "the bin's page still lists something: " + r.State(), 10000);
    }
}
