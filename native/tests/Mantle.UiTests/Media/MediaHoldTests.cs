using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Media;

/// A new song and play/pause must not hold the bar's one UI thread: with a cover of the size a player really gives (640x640,
/// about 100 KB), and with every change told three times, as Windows does.
public partial class SpotifyCardUiTests
{
    static readonly Color[] Covers = { Color.FromArgb(200, 40, 40), Color.FromArgb(40, 170, 60), Color.FromArgb(50, 70, 210), Color.FromArgb(210, 170, 30) };

    /// A made-up cover: one colour with a fine grain, so it is as big as a real one.
    static string Cover(Color c, int seed)
    {
        const int n = 640;
        using var bmp = new Bitmap(n, n, PixelFormat.Format24bppRgb);
        var d = bmp.LockBits(new Rectangle(0, 0, n, n), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        var row = new byte[d.Stride];
        var rnd = new Random(seed);
        for (int y = 0; y < n; y++)
        {
            for (int x = 0; x < n; x++)
            {
                int g = rnd.Next(-22, 23);
                row[x * 3] = (byte)Math.Clamp(c.B + g, 0, 255); row[x * 3 + 1] = (byte)Math.Clamp(c.G + g, 0, 255); row[x * 3 + 2] = (byte)Math.Clamp(c.R + g, 0, 255);
            }
            System.Runtime.InteropServices.Marshal.Copy(row, 0, d.Scan0 + y * d.Stride, n * 3);
        }
        bmp.UnlockBits(d);
        using var ms = new MemoryStream();
        using var q = new EncoderParameters(1);
        q.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
        bmp.Save(ms, ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid), q);
        return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
    }

    static string SongsFile(string dir, bool pictures)
    {
        JsonObject Song(int i) => new()
        {
            ["title"] = "Song " + i, ["artist"] = "Artist " + i, ["playing"] = i % 2 == 0, ["status"] = i % 2 == 0 ? "playing" : "paused",
            ["artwork"] = pictures ? Cover(Covers[i % Covers.Length], i) : null,
        };
        var fx = JsonNode.Parse(Playing)!.AsObject();
        foreach (var kv in Song(0)) fx["sessions"]![0]![kv.Key] = kv.Value?.DeepClone();
        fx["again"] = 2;
        fx["songs"] = new JsonArray(Song(1), Song(2), Song(3), Song(0));
        string text = fx.ToJsonString();
        Console.WriteLine($"the made-up songs are {text.Length / 1024} KB");
        string file = Path.Combine(dir, "songs.json");
        File.WriteAllText(file, text);
        return file;
    }

    static double Middle(List<double> v) { v.Sort(); return v.Count == 0 ? 0 : v[v.Count / 2]; }

    [TestMethod]
    [DataRow(true, DisplayName = "with a cover")]
    [DataRow(false, DisplayName = "without one")]
    public void A_new_song_is_drawn_once_and_never_holds_the_bar(bool pictures)
    {
        string songs = SongsFile(FrameProbe.NewDir("spot-hold-songs"), pictures);
        var (app, dir) = Launch("spot-hold", Lists, media: "@" + songs);
        using var _ = app;
        Logged(dir, "media: the chip shows Spotify (playing)", "the chip did not paint", 15000);
        Thread.Sleep(3000);   // the bar's start is not what is measured
        int song = 0;
        var held = new List<double>(); var same = new List<double>(); var late = new List<double>();
        var wrong = new List<string>();

        void Presses(string when, string button, int times)
        {
            held.Clear(); same.Clear(); late.Clear();
            for (int i = 0; i < times; i++)
            {
                song++;
                var chip = app.Find("bar.media.chip").BoundingRectangle;
                var b = (button.StartsWith("bar.", StringComparison.Ordinal) ? app.Find(button) : El(Host.Uia.FromHandle(CardWindow(app)), button)).BoundingRectangle;
                int before = FrameProbe.Log(dir).Length;
                var t = Stopwatch.StartNew();
                ZOrder.Click(b.Left + b.Width / 2, b.Top + b.Height / 2);
                var want = Covers[song % Covers.Length];
                var got = Color.Empty;
                if (pictures)
                {
                    bool came = Host.Until(() => { var p = Win32.Grab(chip.Left + chip.Width / 2, chip.Top + chip.Height / 2, 1, 1); got = Color.FromArgb(p[2], p[1], p[0]); return FilmStrip.Off(got, want) <= 40; }, 3000);
                    if (came) late.Add(t.Elapsed.TotalMilliseconds); else wrong.Add($"{when} {i + 1}: the chip's picture is {got}, not {want}");
                }
                Thread.Sleep(1500);
                string log = FrameProbe.Log(dir)[before..];
                var parts = log.Split('\n').Where(l => l.Contains("media parts", StringComparison.Ordinal)).ToList();
                foreach (string l in parts)
                {
                    Console.WriteLine($"{when} {i + 1}: {l.Trim()[l.Trim().IndexOf("media parts", StringComparison.Ordinal)..]}");
                    (l.Contains("(nothing new)", StringComparison.Ordinal) ? same : held).Add(double.Parse(Regex.Match(l, @"= ([\d.]+) ms").Groups[1].Value, CultureInfo.InvariantCulture));
                }
                int drawn = Regex.Matches(log, "media: the chip shows").Count;
                if (drawn != 1) wrong.Add($"{when} {i + 1}: one change was drawn {drawn} times");
                string name = app.Find("bar.media.chip").Name, status = Status(app.Find("bar.media.toggle"));
                if (name != $"Song {song % 4} · Artist {song % 4}" || status != (song % 2 == 0 ? "pause" : "play")) wrong.Add($"{when} {i + 1}: the chip says {name}, its button {status}");
            }
            double worst = held.Count == 0 ? 0 : held.Max();
            Console.WriteLine(FormattableString.Invariant($"HELD {(pictures ? "with" : "without")} a cover, {when}: middle {Middle(held):0.0} ms, longest {worst:0.0} ms of {held.Count}; the picture came after {Middle(late):0} ms (middle); {same.Count} payloads with nothing new: middle {Middle(same):0.0} ms, longest {(same.Count == 0 ? 0 : same.Max()):0.0} ms"));
            if (same.Count == 0) wrong.Add($"{when}: no change was told twice, so nothing was proven about it");
            if (Middle(held) > 12) wrong.Add($"{when}: a payload holds the UI thread for {Middle(held):0.0} ms (middle)");
        }

        Presses("card shut", "bar.media.toggle", 6);
        var w = Card(app, dir, "playing");
        Is(w, "media.spot.head", "shut");
        Presses("card open", "media.card.next", 6);
        ClickEl(El(Host.Uia.FromHandle(CardWindow(app)), "media.spot.head"));
        Is(Host.Uia.FromHandle(CardWindow(app)), "media.spot.head", "open");
        Thread.Sleep(2500);
        Presses("lists open", "media.card.next", 4);
        Assert.AreEqual($"Song {song % 4}", El(Host.Uia.FromHandle(CardWindow(app)), "media.card.title").Name);
        Host.Screenshot("spot-hold-" + (pictures ? "cover" : "plain"));
        foreach (Match m in Regex.Matches(FrameProbe.Log(dir), @"its ""media"" handler held the UI thread \d+ ms")) Console.WriteLine(m.Value);
        Assert.AreEqual(0, wrong.Count, string.Join(Environment.NewLine, wrong));
    }
}
