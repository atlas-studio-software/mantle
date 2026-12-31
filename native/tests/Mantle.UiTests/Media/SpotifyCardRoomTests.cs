using System.Globalization;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Media;

/// The room the card has: at every opening the Spotify part lies wholly inside the pop-up's window. It once opened at the
/// height without it, and only the first opening after a start put that right.
public partial class SpotifyCardUiTests
{
    const string TwoApps = "{\"sessions\":[{\"aumid\":\"Spotify.exe\",\"app\":{\"name\":\"Spotify\",\"icon\":null},\"title\":\"Night Drive\",\"artist\":\"The Testers\"," +
        "\"status\":\"playing\",\"playing\":true,\"current\":true,\"can\":{\"play\":true,\"pause\":true,\"toggle\":true,\"next\":true,\"previous\":true}," +
        "\"timeline\":{\"available\":true,\"positionMs\":65000,\"durationMs\":215000}}," +
        "{\"aumid\":\"Chrome\",\"app\":{\"name\":\"Google Chrome\",\"icon\":null},\"title\":\"A lecture\",\"status\":\"paused\",\"playing\":false,\"current\":false," +
        "\"can\":{\"play\":true,\"toggle\":true},\"timeline\":{\"available\":false,\"reason\":\"no position\"}}]}";

    static IntPtr CardWindow(BarApp app) => FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Now playing");

    /// Whole: as tall as it should be and above the window's bottom edge. A part that is cut off is absent, empty, shorter
    /// or below that edge, whichever way UIA tells it.
    static void Inside(BarApp app, string id, int tall, string when)
    {
        string got = "";
        bool ok = Host.Until(() =>
        {
            try
            {
                IntPtr h = CardWindow(app);
                var win = FrameProbe.ShownPart(h);
                var e = Seek(Host.Uia.FromHandle(h), id);
                if (e == null) { got = $"{id} is not there; the window is {win}"; return false; }
                var r = e.BoundingRectangle;
                got = $"{id} is at {r}, the window is {win}, {tall} px were wanted";
                return r.Width > 0 && r.Height >= tall && win.Contains(r) && r.Bottom <= win.Bottom - 4;
            }
            catch (Exception e) when (e is not UnitTestAssertException) { got = e.GetType().Name; return false; }
        }, 3000);
        Console.WriteLine(when + ": " + got);
        if (!ok) Host.Screenshot("spot-room-cut");
        Assert.IsTrue(ok, $"{when}: cut off: {got}");
    }

    static void CloseCard(BarApp app)
    {
        ClickEl(app.Find("bar.media.chip"));
        Assert.IsTrue(Host.Until(() => !FrameProbe.Showing(CardWindow(app)), 4000), "the chip did not close the card");
        Thread.Sleep(400);   // a person's next click is another click
    }

    /// Opens the card again; its opening line tells the height it was shown at and the one it has with everything in it.
    static AutomationElement Again(BarApp app, string dir, string when, string part, bool still)
    {
        int before = FrameProbe.Log(dir).Length;
        ClickEl(app.Find("bar.media.chip"));
        Assert.IsTrue(Host.Until(() => FrameProbe.Showing(CardWindow(app)), 4000), when + ": the card did not open. Log:\n" + Tail(dir));
        if (still)
        {
            Match m = Match.Empty;
            bool said = Host.Until(() => (m = Regex.Match(FrameProbe.Log(dir)[before..], @"media: the card opened \(\d+x(\d+) DIP, (\w+) the Spotify part; measured (\d+) before")).Success, 4000);
            Console.WriteLine($"{when}: {m.Value}");
            Assert.IsTrue(said, when + ": no opening line. Log:\n" + Tail(dir));
            Assert.AreEqual(part, m.Groups[2].Value, when);
            Assert.AreEqual(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), when + ": the card changed its height after it was shown");
        }
        return Host.Uia.FromHandle(CardWindow(app));
    }

    [TestMethod]
    public void The_Spotify_part_is_whole_at_every_opening_of_the_card()
    {
        var (app, dir) = Launch("spot-room", Lists);
        using var _ = app;
        var w = Card(app, dir);
        Is(w, "media.spot.head", "shut");
        int tall = El(w, "media.spot.head").BoundingRectangle.Height;
        Assert.IsTrue(tall >= 20, $"the Spotify row is only {tall} px tall at the first opening");
        Inside(app, "media.spot.head", tall, "the first opening");
        for (int i = 2; i <= 3; i++)
        {
            CloseCard(app);
            w = Again(app, dir, "opening " + i, "with", still: false);
            Inside(app, "media.spot.head", tall, "opening " + i);
        }
        Host.Screenshot("spot-room-again");

        // folded out and in again, then the next opening
        ClickEl(El(w, "media.spot.head"));
        Is(w, "media.spot.head", "open");
        SongsAre(w, "One,Two,Three", "the queue");
        Inside(app, "media.spot.search", 20, "folded out");
        ClickEl(El(w, "media.spot.head"));
        Is(w, "media.spot.head", "shut");
        Inside(app, "media.spot.head", tall, "folded in");
        CloseCard(app);
        w = Again(app, dir, "after folding", "with", still: true);
        Inside(app, "media.spot.head", tall, "after folding");

        // closed while folded out: it opens folded out, and whole
        ClickEl(El(w, "media.spot.head"));
        SongsAre(w, "One,Two,Three", "the queue");
        CloseCard(app);
        w = Again(app, dir, "opened folded out", "with", still: false);
        SongsAre(w, "One,Two,Three", "the queue, opened folded out");
        Inside(app, "media.spot.head", tall, "opened folded out");
        Inside(app, "media.spot.search", 20, "opened folded out");
    }

    [TestMethod]
    public void The_Spotify_part_is_whole_after_another_apps_session_was_shown()
    {
        var (app, dir) = Launch("spot-room-two", Lists, TwoApps);
        using var _ = app;
        var w = Card(app, dir);
        int tall = El(w, "media.spot.head").BoundingRectangle.Height;
        Assert.IsTrue(tall >= 20, $"the Spotify row is only {tall} px tall at the first opening");
        int row = El(w, "media.card.src.auto").BoundingRectangle.Height;
        Inside(app, "media.card.src.auto", row, "the first opening");

        PickSource(w, dir, "media.card.src.chrome", "Google Chrome");
        Assert.IsTrue(Host.Until(() => Seek(w, "media.spot.head") == null, 4000), "another app's session shows a Spotify part");
        CloseCard(app);
        w = Again(app, dir, "another app", "without", still: true);
        Inside(app, "media.card.src.auto", row, "another app");

        PickSource(w, dir, "media.card.src.auto", "Automatic");
        Inside(app, "media.spot.head", tall, "Spotify picked");
        Inside(app, "media.card.src.auto", row, "Spotify picked");
        for (int i = 1; i <= 2; i++)
        {
            CloseCard(app);
            w = Again(app, dir, "Spotify again, opening " + i, "with", still: true);
            Inside(app, "media.spot.head", tall, "Spotify again, opening " + i);
            Inside(app, "media.card.src.auto", row, "Spotify again, opening " + i);
        }
    }

    /// The card refuses a click right after its list moved, and says "Click again if you meant it".
    static void PickSource(AutomationElement w, string dir, string id, string label)
    {
        Thread.Sleep(600);
        int before = FrameProbe.Log(dir).Length;
        for (int i = 0; i < 3; i++)
        {
            ClickEl(El(w, id));
            if (Host.Until(() => FrameProbe.Log(dir)[before..].Contains("media: the card picked ", StringComparison.Ordinal), 1500)) return;
        }
        Assert.Fail($"the card never picked {label}. Log:\n" + Tail(dir));
    }
}
