using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Mantle.Core.Features.LookAway;
using Xunit;
using Xunit.Abstractions;

namespace Mantle.Core.Tests.Features.LookAway;

/// <summary>The face finder on real pictures (Fixtures/LookAway, licences beside them), changed in memory only.</summary>
public class FaceFinderTests(ITestOutputHelper say)
{
    private static readonly FaceFinder Finder = FaceFinder.Load();
    private static readonly object Gate = new();

    private static (int W, int H, byte[] Rgb) Raw(string name) => LookStill.Rgb(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LookAway", name + ".png")));

    private Sight See(string what, (int W, int H, byte[] Rgb) p, bool grey = false)
    {
        var still = new LookStill(p.W, p.H, p.Rgb);
        lock (Gate)
        {
            Sight s = Finder.Look(grey ? still.Grey : still.Frame);
            say.WriteLine($"{what}: face {s.Face}, score {s.Score}, yaw {s.Yaw}, pitch {s.Pitch}, size {s.Size}");
            foreach (FaceBox b in Finder.Found)
            {
                float eyes = b.Px[1] - b.Px[0], right = Math.Abs(b.Px[2] - b.Px[4]), left = Math.Abs(b.Px[5] - b.Px[2]);
                say.WriteLine($"{what}: nose part {(b.Px[2] - (b.Px[0] + b.Px[1]) / 2) / eyes:0.000}, ears part {(left - right) / (left + right):0.000}");
            }
            return s;
        }
    }

    private static (int, int, byte[]) Mirror((int W, int H, byte[] Rgb) p)
    {
        var o = new byte[p.Rgb.Length];
        for (int y = 0; y < p.H; y++)
            for (int x = 0; x < p.W; x++) Array.Copy(p.Rgb, (y * p.W + x) * 3, o, (y * p.W + p.W - 1 - x) * 3, 3);
        return (p.W, p.H, o);
    }

    private static (int, int, byte[]) Light((int W, int H, byte[] Rgb) p, double by) => (p.W, p.H, p.Rgb.Select(b => (byte)Math.Min(255, b * by)).ToArray());

    /// <summary>The picture scaled and laid on another at a place.</summary>
    private static (int W, int H, byte[] Rgb) Lay((int W, int H, byte[] Rgb) on, (int W, int H, byte[] Rgb) p, double scale, int left, int top)
    {
        var o = (byte[])on.Rgb.Clone();
        int w = (int)(p.W * scale), h = (int)(p.H * scale), n = Math.Max(1, (int)Math.Ceiling(1 / scale));
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0;
                    for (int a = 0; a < n * n; a++) sum += p.Rgb[(Math.Min(p.H - 1, (int)((y + (a / n + 0.5) / n) / scale)) * p.W + Math.Min(p.W - 1, (int)((x + (a % n + 0.5) / n) / scale))) * 3 + c];
                    o[((top + y) * on.W + left + x) * 3 + c] = (byte)(sum / (n * n));
                }
        return (on.W, on.H, o);
    }

    [Fact]
    public void A_face_to_the_camera_is_found_and_points_ahead()
    {
        Sight s = See("frontal", Raw("frontal"));
        Assert.True(s.Face);
        Assert.InRange(s.Score, 0.75, 1);
        Assert.InRange(s.Yaw!.Value, -10, 10);
        Assert.InRange(s.Size, 0.2, 0.9);
    }

    [Fact]
    public void A_turned_head_is_a_face_that_points_aside()
    {
        Sight ahead = See("frontal", Raw("frontal")), s = See("turned", Raw("turned"));
        Assert.True(s.Face);
        Assert.True(Math.Abs(s.Yaw!.Value - ahead.Yaw!.Value) >= 10);
    }

    [Fact]
    public void A_full_profile_is_no_face_or_far_aside()
    {
        Sight s = See("profile", Raw("profile"));
        Assert.True(!s.Face || Math.Abs(s.Yaw!.Value) > 45);
    }

    [Fact]
    public void A_head_bent_down_is_no_face_or_tilted()
    {
        Sight ahead = See("frontal", Raw("frontal")), s = See("down", Raw("down"));
        Assert.True(!s.Face || Math.Abs(s.Pitch!.Value - ahead.Pitch!.Value) > 15 || Math.Abs(s.Yaw!.Value - ahead.Yaw!.Value) > 18);
    }

    [Fact]
    public void An_empty_room_is_never_a_face()
    {
        (int W, int H, byte[] Rgb) e = Raw("empty");
        Assert.False(See("empty", e).Face);
        Assert.False(See("empty mirrored", Mirror(e)).Face);
        Assert.False(See("empty dark", Light(e, 0.3)).Face);
        Assert.False(See("empty grey", e, grey: true).Face);
        Assert.False(See("black", (320, 240, new byte[320 * 240 * 3])).Face);
        Assert.False(See("white", (320, 240, Enumerable.Repeat((byte)255, 320 * 240 * 3).ToArray())).Face);
    }

    [Fact]
    public void A_mirrored_face_points_the_other_way()
    {
        foreach (string n in (string[])["frontal", "turned"])
        {
            Sight a = See(n, Raw(n)), b = See(n + " mirrored", Mirror(Raw(n)));
            Assert.True(b.Face);
            Assert.InRange(b.Yaw!.Value + a.Yaw!.Value, -8, 8);
            Assert.InRange(b.Size - a.Size, -0.05, 0.05);
        }
    }

    [Fact]
    public void A_darker_a_brighter_and_a_grey_picture_say_the_same()
    {
        Sight a = See("frontal", Raw("frontal"));
        foreach (Sight b in (Sight[])[See("dark 0.5", Light(Raw("frontal"), 0.5)), See("dark 0.3", Light(Raw("frontal"), 0.3)), See("bright 1.3", Light(Raw("frontal"), 1.3)), See("grey", Raw("frontal"), grey: true)])
        {
            Assert.True(b.Face);
            Assert.InRange(b.Yaw!.Value - a.Yaw!.Value, -8, 8);
            Assert.InRange(b.Pitch!.Value - a.Pitch!.Value, -10, 10);
        }
    }

    [Fact]
    public void A_smaller_face_is_found_and_measured_smaller()
    {
        (int W, int H, byte[] Rgb) f = Raw("frontal"), e = Raw("empty");
        Sight whole = See("frontal", f);
        foreach (double k in (double[])[0.7, 0.5])
        {
            Sight s = See("frontal at " + k, Lay(e, f, k, 60, 40));
            Assert.True(s.Face);
            Assert.InRange(s.Size / (whole.Size * k), 0.85, 1.15);
        }
    }

    [Fact]
    public void Of_two_faces_the_larger_one_counts()
    {
        (int W, int H, byte[] Rgb) f = Raw("frontal"), e = Raw("empty");
        Sight big = See("big alone", Lay(e, f, 0.6, 0, 96));
        Sight both = See("big and small", Lay(Lay(e, f, 0.6, 0, 96), f, 0.35, 208, 156));
        Assert.True(both.Face);
        Assert.InRange(both.Size / big.Size, 0.9, 1.1);
        lock (Gate)
        {
            (int w, int h, byte[] rgb) = Lay(Lay(e, f, 0.6, 0, 96), f, 0.35, 208, 156);
            Finder.Look(new LookStill(w, h, rgb).Frame);
            Assert.Equal(2, Finder.Found.Length);   // the small one was seen too, and passed over
        }
    }

    [Fact]
    public void A_large_picture_with_wide_rows_reads_the_same()
    {
        (int W, int H, byte[] Rgb) f = Raw("frontal");
        var big = new byte[f.Rgb.Length * 4];
        for (int y = 0; y < f.H * 2; y++)
            for (int x = 0; x < f.W * 2; x++) Array.Copy(f.Rgb, (y / 2 * f.W + x / 2) * 3, big, (y * f.W * 2 + x) * 3, 3);
        Sight a = See("frontal", f), b = See("frontal at 640 x 480", (f.W * 2, f.H * 2, big));
        Assert.InRange(b.Yaw!.Value - a.Yaw!.Value, -3, 3);
        Assert.InRange(b.Size - a.Size, -0.02, 0.02);

        LookFrame g = new LookStill(f.W, f.H, f.Rgb).Grey;
        var wide = new byte[384 * f.H];
        for (int y = 0; y < f.H; y++) g.Luma.Slice(y * f.W, f.W).CopyTo(wide.AsSpan(y * 384));
        lock (Gate) Assert.Equal(Finder.Look(g), Finder.Look(new LookFrame(f.W, f.H, wide, 384)));
    }

    [Fact]
    public void A_picture_shorter_than_it_says_is_refused()
    {
        lock (Gate)
        {
            Assert.Throws<FaceModelException>(() => Finder.Look(new LookFrame(320, 240, new byte[320 * 239], 320)));
            Assert.Throws<FaceModelException>(() => Finder.Look(new LookFrame(320, 240, new byte[320 * 240], 320, new byte[320 * 100], 320)));
            Assert.Throws<FaceModelException>(() => Finder.Look(new LookFrame(0, 0, [], 0)));
        }
    }

    [Fact]
    public void Looking_allocates_nothing_and_is_quick()
    {
        var still = LookStill.Read(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LookAway", "frontal.png"));
        FaceFinder own = FaceFinder.Load();
        var ms = new double[40];
        long made = 0;
        for (int round = 0; round < 3; round++)   // the first round also loads code, once
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < ms.Length; i++)
            {
                long t = Stopwatch.GetTimestamp();
                own.Look(still.Frame);
                ms[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            }
            made = GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Array.Sort(ms);
        say.WriteLine($"per picture: best {ms[0]:0.0} ms, middle {ms[20]:0.0} ms, slowest {ms[^1]:0.0} ms; vectors of {System.Numerics.Vector<float>.Count}; working memory {own.WorkingBytes / 1024} KB");
        Assert.Equal(0, made);
        Assert.True(ms[0] < 40, $"best {ms[0]} ms");   // the best run: a busy PC slows the others
    }

    [Fact]
    public void Forgetting_leaves_no_picture_behind()
    {
        var still = LookStill.Read(Path.Combine(AppContext.BaseDirectory, "Fixtures", "LookAway", "frontal.png"));
        FaceFinder own = FaceFinder.Load();
        Sight first = own.Look(still.Frame);
        own.Forget();
        Assert.True(own.Found.IsEmpty);
        Assert.Equal(first, own.Look(still.Frame));
    }

    [Fact]
    public void A_changed_or_cut_model_file_is_refused()
    {
        using Stream s = typeof(FaceFinder).Assembly.GetManifestResourceStream(FaceFinder.ModelName)!;
        var good = new byte[s.Length];
        s.ReadExactly(good);
        var bad = (byte[])good.Clone();
        bad[100_000] ^= 1;
        Assert.Contains("damaged", Assert.Throws<FaceModelException>(() => FaceFinder.From(bad)).Message);
        Assert.Contains("damaged", Assert.Throws<FaceModelException>(() => FaceFinder.From(good[..^10])).Message);
        // and the reader itself never runs off the end of a file
        foreach (int cut in (int[])[0, 7, 8, 500, 5_000, 200_000]) Assert.Throws<FaceModelException>(() => new FaceNet(good.AsMemory(0, cut)));
    }

    /* ---- the two rules on made-up points, in shares of a 100 x 100 picture ---- */

    private static FaceBox Points(params float[] xy)
    {
        var b = new FaceBox { X = 0.2f, Y = 0.2f, W = 0.5f, H = 0.5f, Score = 0.9f };
        for (int i = 0; i < 6; i++) (b.Px[i], b.Py[i]) = (xy[i * 2], xy[i * 2 + 1]);
        return b;
    }

    [Theory]
    [InlineData(true, 0.35f, 0.4f, 0.55f, 0.4f, 0.45f, 0.52f, 0.45f, 0.63f)]    // a face
    [InlineData(false, 0.43f, 0.4f, 0.47f, 0.4f, 0.45f, 0.52f, 0.45f, 0.63f)]   // eyes on top of each other
    [InlineData(false, 0.35f, 0.3f, 0.5f, 0.5f, 0.45f, 0.52f, 0.45f, 0.63f)]    // eyes on a slope
    [InlineData(false, 0.35f, 0.4f, 0.55f, 0.4f, 0.45f, 0.45f, 0.45f, 0.63f)]   // nose at the eyes
    [InlineData(false, 0.35f, 0.4f, 0.55f, 0.4f, 0.45f, 0.67f, 0.45f, 0.7f)]    // nose at the chin
    [InlineData(false, 0.35f, 0.4f, 0.55f, 0.4f, 0.45f, 0.52f, 0.45f, 0.53f)]   // mouth at the nose
    [InlineData(false, 0.35f, 0.4f, 0.55f, 0.4f, 0.45f, 0.52f, 0.45f, 0.8f)]    // mouth below the box
    public void Only_points_that_sit_like_a_face_count(bool face, float rx, float ry, float lx, float ly, float nx, float ny, float mx, float my) =>
        Assert.Equal(face, FaceFinder.SitsLikeAFace(Points(rx, ry, lx, ly, nx, ny, mx, my, 0.3f, 0.45f, 0.6f, 0.45f), 100, 100));

    /// <summary>A made-up head turned by so many degrees, seen from the front: ears at the sides, eyes and nose before them.</summary>
    private static FaceBox Head(double turn)
    {
        double a = turn * Math.PI / 180;
        float X(double side, double ahead) => (float)(0.45 + 0.15 * (side * Math.Cos(a) - ahead * Math.Sin(a)));
        return Points(X(-0.42, 0.85), 0.4f, X(0.42, 0.85), 0.4f, X(0, 1.25), 0.52f, X(0, 0.9), 0.62f, X(-1, 0), 0.45f, X(1, 0), 0.45f);
    }

    [Fact]
    public void The_pose_follows_the_head()
    {
        (double yaw, double pitch) = FaceFinder.Pose(Points(0.35f, 0.4f, 0.55f, 0.4f, 0.45f, 0.521f, 0.45f, 0.62f, 0.3f, 0.45f, 0.6f, 0.45f))!.Value;
        Assert.InRange(yaw, -0.1, 0.1);
        Assert.InRange(pitch, -0.1, 0.1);
        double before = 0;
        for (int turn = 5; turn <= 35; turn += 5   /* further round, the nose part and the ears part work against each other, as in Electron */)
        {
            double to = FaceFinder.Pose(Head(turn))!.Value.Yaw;
            Assert.True(to > before, $"{turn} degrees reads {to}, after {before}");
            Assert.Equal(-to, FaceFinder.Pose(Head(-turn))!.Value.Yaw, 3);
            before = to;
        }
        Assert.InRange(before, 15, 60);
        double Pitch(float nose) => FaceFinder.Pose(Points(0.35f, 0.4f, 0.55f, 0.4f, 0.45f, nose, 0.45f, 0.62f, 0.3f, 0.45f, 0.6f, 0.45f))!.Value.Pitch;
        Assert.True(Pitch(0.56f) > Pitch(0.52f) && Pitch(0.48f) < Pitch(0.52f));
        Assert.Null(FaceFinder.Pose(Points(0.45f, 0.4f, 0.45f, 0.4f, 0.45f, 0.52f, 0.45f, 0.62f, 0.3f, 0.45f, 0.6f, 0.45f)));
        Assert.Equal(0, FaceFinder.Pose(Points(0.35f, 0.4f, 0.55f, 0.4f, 0.45f, 0.52f, 0.45f, 0.4f, 0.3f, 0.45f, 0.6f, 0.45f))!.Value.Pitch);
    }
}
