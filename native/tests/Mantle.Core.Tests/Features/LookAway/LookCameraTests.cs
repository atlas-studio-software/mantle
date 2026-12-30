using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Mantle.Core.Features.LookAway;
using Xunit;

namespace Mantle.Core.Tests.Features.LookAway;

/// <summary>The camera's own thread, with made-up cameras: what it says, and that it always lets go.</summary>
public class LookCameraTests
{
    private static string Stills => Path.Combine(AppContext.BaseDirectory, "Fixtures", "LookAway");

    private sealed class Source : ILookSource
    {
        public LookStill Still = LookStill.Read(Path.Combine(Stills, "frontal.png"));
        public readonly ManualResetEventSlim Opening = new(), Go = new(true);
        public Exception? OpenThrows, WaitThrows, DisposeThrows;
        public bool Silent, Odd;
        public int Taken, Disposed;
        public LookVideo Open(int width, int height, int fps) { Opening.Set(); Go.Wait(); return OpenThrows == null ? new(width, height, fps) : throw OpenThrows; }
        public bool Wait(TimeSpan most, WaitHandle wake) => WaitThrows != null && Taken > 2 ? throw WaitThrows : !wake.WaitOne(Silent ? most : TimeSpan.FromMilliseconds(10)) && !Silent;
        public void Take(LookAtPicture? look) { Taken++; look?.Invoke(Odd ? new LookFrame(0, 0, [], 0) : Still.Frame); }
        public void Dispose() { Disposed++; if (DisposeThrows != null) throw DisposeThrows; }
    }

    private sealed class Ear
    {
        private readonly BlockingCollection<LookNews> _all = [];
        public void Hear(LookNews n) => _all.Add(n);
        public LookNews Next(LookSay what)
        {
            while (_all.TryTake(out LookNews n, 20_000)) if (n.What == what) return n;
            throw new Xunit.Sdk.XunitException("it never said " + what);
        }
        public bool More => _all.TryTake(out _, 100);
    }

    private static (LookCamera, Ear) Start(Func<ILookSource> make, int silentMs = 3000)
    {
        var (cam, ear) = (new LookCamera(make, silentMs), new Ear());
        cam.Start(320, 240, 100, ear.Hear);
        return (cam, ear);
    }

    /// <summary>The picture turned round its middle, edges drawn out.</summary>
    private static LookStill Tilted(double degrees)
    {
        (int w, int h, byte[] rgb) = LookStill.Rgb(File.ReadAllBytes(Path.Combine(Stills, "frontal.png")));
        var o = new byte[rgb.Length];
        (double sin, double cos) = Math.SinCos(degrees * Math.PI / 180);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double dx = x - w / 2.0, dy = y - h / 2.0;
                int fx = Math.Clamp((int)(w / 2.0 + cos * dx + sin * dy), 0, w - 1), fy = Math.Clamp((int)(h / 2.0 - sin * dx + cos * dy), 0, h - 1);
                Array.Copy(rgb, (fy * w + fx) * 3, o, (y * w + x) * 3, 3);
            }
        return new LookStill(w, h, o);
    }

    [Fact]
    public void A_face_that_does_not_sit_like_one_is_nobody_and_is_counted_LKA_024()
    {
        // The model still finds a head that lies half on its side; Mantle does not take it for somebody at the screen.
        LookStill? lying = null;
        FaceFinder finder = FaceFinder.Load();
        for (int turn = 40; turn <= 75 && lying == null; turn += 5)
        {
            LookStill p = Tilted(turn);
            finder.Look(p.Frame);
            if (finder.Found.Length != 1) continue;
            FaceBox b = finder.Found[0];
            double lean = Math.Abs(Math.Atan2((b.Py[1] - b.Py[0]) * p.Height, (b.Px[1] - b.Px[0]) * p.Width) * 180 / Math.PI);
            if (lean is > 38 and < 142) lying = p;
        }
        Assert.NotNull(lying);

        var s = new Source { Still = lying };
        var (cam, ear) = Start(() => s);
        for (int i = 0; i < 3; i++) Assert.False(ear.Next(LookSay.Seen).Sight.Face);
        cam.Stop();
        ear.Next(LookSay.Stopped);
        Assert.InRange(cam.Stats.Looked, 3, cam.Stats.Frames);
        Assert.Equal(cam.Stats.Looked, cam.Stats.Rejected);   // one in every look

        (cam, ear) = Start(() => new Source());
        ear.Next(LookSay.Seen);
        cam.Stop();
        ear.Next(LookSay.Stopped);
        Assert.Equal(0, cam.Stats.Rejected);                  // a face to the camera is none of them
    }

    [Fact]
    public void It_opens_looks_says_and_lets_go()
    {
        var s = new Source();
        var (cam, ear) = Start(() => s);
        Assert.Equal(new LookVideo(320, 240, 10), ear.Next(LookSay.Watching).Video);
        Assert.True(ear.Next(LookSay.Seen).Sight.Face);
        cam.Rate(0);
        cam.Stop();
        Assert.True(ear.Next(LookSay.Stopped).Released);
        Assert.False(ear.More);
        Assert.Equal(1, s.Disposed);
        Assert.True(cam.Stats is { Looked: > 0, MeanMs: > 0 });
    }

    [Fact]
    public void The_mean_and_the_95_percent_time_are_of_the_newest_200_looks_LKA_024()
    {
        var t = new LookTimes();
        Assert.Equal((null, null), t.Read());
        t.Add(4);
        Assert.Equal((4.0, 4.0), t.Read());
        for (int i = 0; i < 500; i++) t.Add(900);   // old ones, all pushed out below
        for (int i = 200; i >= 1; i--) t.Add(i);
        Assert.Equal((100.5, 191.0), t.Read());
    }

    [Fact]
    public void Stopped_while_it_opens_it_never_looks()
    {
        var s = new Source(); s.Go.Reset();
        var (cam, ear) = Start(() => s);
        s.Opening.Wait();
        cam.Stop();
        s.Go.Set();
        Assert.True(ear.Next(LookSay.Stopped).Released);
        Assert.Equal((0, 1), (s.Taken, s.Disposed));
    }

    public static IEnumerable<object?[]> Broken() =>
    [
        [new Source { OpenThrows = new LookCameraException(LookCameraException.Refused) }, LookCameraException.Refused, null],
        [new Source { OpenThrows = new InvalidOperationException("odd") }, "the camera failed", "InvalidOperationException 0x80131509"],
        [new Source { WaitThrows = new LookCameraException(LookCameraException.Gone) }, LookCameraException.Gone, null],
        [new Source { WaitThrows = new InvalidOperationException("odd") }, "the camera stream broke", "InvalidOperationException 0x80131509"],
        [new Source { Odd = true }, "the face model failed on a frame: the camera sent a picture of a size that cannot be read", null],   // our own words stay
        [new Source { Silent = true }, LookCameraException.NoVideo, null],
    ];

    [Theory]
    [MemberData(nameof(Broken), DisableDiscoveryEnumeration = true)]
    public void Whatever_goes_wrong_is_a_reason_and_it_lets_go(object source, string words, string? forTheLog)
    {
        var s = (Source)source;
        var (_, ear) = Start(() => s, 300);
        LookNews said = ear.Next(LookSay.Failed);
        Assert.Equal((words, forTheLog), (said.Reason, said.Detail));   // never the error's own text
        Assert.True(ear.Next(LookSay.Stopped).Released);
        Assert.Equal(1, s.Disposed);
    }

    [Fact]
    public void Pictures_that_stop_coming_and_a_camera_that_will_not_go_are_said()
    {
        var s = new Source { DisposeThrows = new IOException() };
        var (_, ear) = Start(() => s, 300);
        ear.Next(LookSay.Seen);
        s.Silent = true;
        Assert.Equal(LookCameraException.Silent, ear.Next(LookSay.Failed).Reason);
        Assert.False(ear.Next(LookSay.Stopped).Released);
    }

    [Theory]
    [InlineData(4, 10)]
    [InlineData(2, 10)]
    [InlineData(5, 30)]
    [InlineData(3, 15)]
    [InlineData(10, 10)]
    public void It_looks_so_many_times_a_second_whatever_the_camera_does(int hz, int fps)
    {
        var pace = new LookPace();
        int looked = 0;
        for (int i = 0; i < fps * 20; i++) if (pace.Due(i * 1000.0 / fps + i % 3 * 4, hz)) looked++;
        Assert.InRange(looked / 20.0, hz - 0.25, hz + 0.25);
    }

    [Fact]
    public void After_a_stall_there_is_no_burst()
    {
        var pace = new LookPace();
        for (int i = 0; i < 20; i++) pace.Due(i * 100, 2);
        int n = 0;
        for (int i = 0; i < 10; i++) if (pace.Due(9000 + i * 100, 2)) n++;
        Assert.InRange(n, 2, 3);
    }

    [Fact]
    public void The_test_camera_shows_the_still_its_folder_names()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mantle-look-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (string f in new[] { "frontal.png", "empty.png" }) File.Copy(Path.Combine(Stills, f), Path.Combine(dir, f));
            var (cam, ear) = Start(() => new LookStills(dir), 600);
            Assert.True(ear.Next(LookSay.Seen).Sight.Face);
            Say("empty");
            var since = System.Diagnostics.Stopwatch.StartNew();   // not so many looks: they pile up while this thread is put aside
            while (ear.Next(LookSay.Seen).Sight.Face) Assert.True(since.Elapsed < TimeSpan.FromSeconds(20), "it still shows the first still");
            Say("unplugged");
            Assert.Equal(LookCameraException.Gone, ear.Next(LookSay.Failed).Reason);
            Say("none");
            (_, ear) = Start(() => new LookStills(dir));
            Assert.Equal(LookCameraException.None, ear.Next(LookSay.Failed).Reason);
            ear.Next(LookSay.Stopped);
            cam.Stop();
        }
        finally { Directory.Delete(dir, true); }

        // Windows refuses the swap while the camera's thread is just reading the file: it is asked again
        void Say(string now)
        {
            string p = Path.Combine(dir, "next.txt");
            File.WriteAllText(p, now);
            for (var since = System.Diagnostics.Stopwatch.StartNew(); ; Thread.Sleep(5))
                try { File.Move(p, Path.Combine(dir, "now.txt"), true); return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && since.Elapsed < TimeSpan.FromSeconds(20)) { }
        }
    }

    [Fact]
    public void The_cheapest_format_that_will_do_is_taken()
    {
        LookFormat[] f = [new(1280, 720, 30, "NV12"), new(320, 240, 30, "MJPG"), new(320, 240, 30, "YUY2"), new(320, 240, 15, "YUY2"), new(160, 120, 10, "YUY2"), new(320, 240, 5, "YUY2")];
        Assert.Equal(3, LookFormats.Best(f, 320, 240, 10));
        Assert.Equal(0, LookFormats.Best(f, 640, 480, 10));
        Assert.Equal(0, LookFormats.Best([f[4]], 320, 240, 10));
        Assert.Equal(-1, LookFormats.Best([], 320, 240, 10));
        Assert.Equal(-1, LookFormats.Best([new(0, 0, 0, "")], 320, 240, 10));
    }

    [Theory]
    [InlineData(0x80070005, false, LookCameraException.Refused)]
    [InlineData(0x80070005, true, LookCameraException.Refused)]
    [InlineData(0xC00DABE0, false, LookCameraException.None)]
    [InlineData(0xC00D3EA2, false, LookCameraException.Gone)]
    [InlineData(0xC00D3704, false, LookCameraException.Busy)]
    [InlineData(0x80004005, true, LookCameraException.Gone)]
    public void Windows_errors_are_said_in_words(uint code, bool open, string words) => Assert.Equal(words, LookFormats.Words(unchecked((int)code), open));

    [Fact]
    public void Use_by_other_apps_is_a_count_and_our_own_is_told_apart()
    {
        const string own = @"C:\Apps\Mantle\Mantle.exe";
        CameraUse.Entry[] e =
        [
            new(@"C:#Apps#mantle#Mantle.exe", false, 5, 0), new("Some.App_1", true, 5, 0), new("Old.App_1", true, 5, 9),
            new("C:#Other.exe", false, 5, 0), new("Never.App_1", true, 0, 0),
        ];
        Assert.Equal(new CameraUse(2, true), CameraUse.Count(e, own));
        Assert.Equal(new CameraUse(0, false), CameraUse.Count(e.Skip(2).Take(1), own));
        Assert.Equal(new CameraUse(3, false), CameraUse.Count(e, null));
    }
}
