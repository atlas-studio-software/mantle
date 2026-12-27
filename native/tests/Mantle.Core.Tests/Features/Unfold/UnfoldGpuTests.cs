using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Mantle.App.Features.Unfold;
using Mantle.Core.Features.Unfold;
using Xunit;
using Xunit.Abstractions;

namespace Mantle.Core.Tests.Features.Unfold;

/// <summary>
/// What the unfold's shader really draws, off screen and in software: compared with the numbers of <see cref="UnfoldMotion"/>.
/// With MANTLE_UNFOLD_FRAMES set to a folder it also writes the frames of a made-up desktop there; with MANTLE_UNFOLD_BENCH
/// set it times the real graphics card.
/// </summary>
public class UnfoldGpuTests
{
    const int W = 960, H = 128;
    static readonly UnfoldFrame Landed = new(false, 1, 0, 0, 1, 1, 0);
    readonly ITestOutputHelper _out;
    public UnfoldGpuTests(ITestOutputHelper o) => _out = o;

    static byte[] Row(byte[] px, int w, int y) => Enumerable.Range(0, w).Select(x => px[(y * w + x) * 4 + 1]).ToArray();

    [Fact]
    public void It_starts_black_and_opaque_and_a_pixel_nothing_was_done_to_is_the_screens_own()
    {
        using var p = UnfoldFrames.Desktop(W, H);
        UnfoldFrames.Draw(p, 1, true, draw =>
        {
            var black = draw(UnfoldMotion.Opening(0));
            Assert.True(Enumerable.Range(0, W * H).All(i => black[i * 4] == 0 && black[i * 4 + 1] == 0 && black[i * 4 + 2] == 0 && black[i * 4 + 3] == 255));
            Assert.True(draw(Landed).AsSpan().SequenceEqual(p.Bgra), "the landed screen is not the live one");
            Assert.True(draw(UnfoldMotion.Covering(0)).AsSpan().SequenceEqual(p.Bgra), "the cover does not start as the live screen");
            var half = draw(UnfoldMotion.Opening(.3));
            for (int y = 0; y < H; y++) Assert.True(half.AsSpan((y * W + W / 2) * 4, W * 2).SequenceEqual(p.Bgra.AsSpan((y * W + W / 2) * 4, W * 2)), "the right half was touched");
            Assert.All(draw(UnfoldMotion.Opening(1)), b => Assert.Equal(0, b));   // see-through: the live screen
        });
    }

    [Fact]
    public void Light_and_dimming_are_the_ones_in_Core_without_a_band_a_tint_or_a_seam_at_the_hinge()
    {
        using var p = UnfoldFrames.Flat(W, H, 180);
        UnfoldFrames.Draw(p, 1, true, draw =>
        {
            var frames = new[] { .03, .12, .3, .45, .62, .75, .9 }.Select(UnfoldMotion.Opening).Concat(new[] { .3, .7, 1 }.Select(u => UnfoldMotion.Covered(u))).Append(UnfoldMotion.Covered(1, .5));
            foreach (var f in frames)
            {
                var px = draw(f);
                Assert.True(Enumerable.Range(0, W * H).All(i => Math.Abs(px[i * 4] - px[i * 4 + 1]) == 0 && px[i * 4 + 1] == px[i * 4 + 2]), $"a tint in {f}");
                // the grain is less than a step of colour; the mean of a column is the exact value
                double Mean(int x) => Enumerable.Range(0, H).Average(y => (double)px[(y * W + x) * 4 + 1]);
                double last = Mean(0), due = last;
                for (int x = 0; x < W; x++)
                {
                    var (_, dim, lit) = UnfoldMotion.At(f, x + .5, W, 1);
                    double m = Mean(x), want = 180 * (1 - dim) * lit * f.Stage;
                    Assert.True(Math.Abs(m - want) < .8, $"{m} instead of {want} at {x} in {f}");
                    if (x > W / 2 - 40 && x < W / 2 + 40) Assert.True(Math.Abs(m - last) < 1.2 + Math.Abs(want - due), $"a seam at the hinge: {last} to {m} in {f}");
                    last = m; due = want;
                }
            }
        });
    }

    [Theory]
    [InlineData(480, 1.0)]    // the hinge
    [InlineData(200, 1.0)]
    [InlineData(200, 1.5)]
    public void The_cover_is_out_of_focus_by_the_blur_the_design_names(int at, double scale)
    {
        using var p = UnfoldFrames.Edge(W, H, at);
        UnfoldFrames.Draw(p, scale, true, draw => Assert.InRange(Sigma(Row(draw(UnfoldMotion.Covered(1)), W, 60), 255 * (1 - UnfoldTokens.DarkBlur)), 30 * scale * .85, 30 * scale * 1.15));
    }

    [Fact]
    public void The_leafs_blur_grows_from_nothing_at_the_hinge()
    {
        double last = 0;
        foreach (int from in new[] { 2, 40, 120, 240, 400 })
        {
            using var p = UnfoldFrames.Edge(W, H, W / 2 - from);
            var soft = new UnfoldFrame(false, 1, 1, 0, 1, 1, 0);
            double want = UnfoldMotion.At(soft, W / 2 - from, W, 1).Blur, got = 0;
            UnfoldFrames.Draw(p, 1, true, draw => got = Sigma(Row(draw(soft), W, 60), 255));
            Assert.InRange(got, want * .75 - .6, want * 1.25 + .6);
            Assert.True(got >= last);
            last = got;
        }
        Assert.True(last > 15);
    }

    [Fact]
    public void The_picture_stays_where_it_is_while_the_leaf_swings()
    {
        const int at = W / 2 - 60;
        using var p = UnfoldFrames.Edge(W, H, at);
        UnfoldFrames.Draw(p, 1, true, draw =>
        {
            foreach (double strength in new[] { 0.0, 1 })
                foreach (double open in new[] { .4, .55, .7, .85, 1 })
                {
                    double x = Cross(Row(draw(new UnfoldFrame(false, open, strength, 0, 1, 1, 0)), W, 60), 127);
                    Assert.True(Math.Abs(x - (at - .5)) < 1 + 2 * strength, $"the edge at {at} is drawn at {x:0.0} with the leaf {open} open and its blur {strength}");
                }
        });
    }

    /// The blur of an edge, from how fast it rises where it is half way.
    static double Sigma(byte[] row, double top)
    {
        double q = Cross(row, top * .75) - Cross(row, top * .25);
        return q / 1.349;   // the quartiles of a Gaussian
    }
    static double Cross(byte[] row, double v)
    {
        for (int x = 1; x < row.Length; x++) if (row[x - 1] < v && row[x] >= v) return x - 1 + (v - row[x - 1]) / (row[x] - row[x - 1]);
        return double.NaN;
    }

    [Fact]
    public void A_big_picture_in_software_is_drawn_at_half_the_size()
    {
        using var p = UnfoldFrames.Flat(2560, 1440, 90);
        using var gpu = new UnfoldGpu(software: true, offscreen: true);
        gpu.Prepare(p, 1.5);
        gpu.Draw(Landed);
        var px = gpu.Pixels();
        Assert.Equal(1280 * 720 * 4, px.Length);
        Assert.Equal(90, px[1280 * 360 * 4 + 1]);
    }

    [Fact]
    public void The_app_cannot_read_a_frame_of_the_real_screen_back()
    {
        using var gpu = new UnfoldGpu(software: true, offscreen: false);
        Assert.Throws<InvalidOperationException>(gpu.Pixels);
    }

    /* ---- one frame after the other ---- */

    /// Every frame of a 60 Hz display, as the eye gets it: over the live screen, in blocks of 12 x 12 pixels.
    [Fact(Timeout = 120_000)]
    public async System.Threading.Tasks.Task No_frame_jumps_or_flickers_against_its_neighbours()
    {
        await System.Threading.Tasks.Task.Yield();
        const int w = 960, h = 540, Block = 12;
        using var p = UnfoldFrames.Desktop(w, h);
        double[] Seen(byte[] px)
        {
            var sum = new double[w / Block * (h / Block)];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    sum[y / Block * (w / Block) + x / Block] += px[i + 1] + p.Bgra[i + 1] * (255 - px[i + 3]) / 255.0;
                }
            for (int i = 0; i < sum.Length; i++) sum[i] /= Block * Block;
            return sum;
        }
        UnfoldFrames.Draw(p, 1, true, draw =>
        {
            foreach (var (name, ms, at) in new (string, int, Func<double, UnfoldFrame>)[]
            {
                ("opening", UnfoldTokens.FullMs, UnfoldMotion.Opening), ("cover", UnfoldTokens.FoldMs, t => UnfoldMotion.Covering(t)),
                ("way back", UnfoldTokens.RevealMs, t => UnfoldMotion.Revealing(UnfoldMotion.Covering(1), t)),
            })
            {
                int n = (int)Math.Ceiling(ms * 60 / 1000.0);
                const int Fine = 4;
                var all = Enumerable.Range(0, n * Fine + 1).Select(i => Seen(draw(at((double)i / (n * Fine))))).ToArray();
                var seen = all.Where((_, i) => i % Fine == 0).ToArray();
                var step = seen.Zip(seen.Skip(1), (a, b) => a.Zip(b, (u, v) => Math.Abs(v - u)).Average()).ToArray();
                _out.WriteLine($"unfold: {name}: {string.Join(' ', step.Select(d => d.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))}");
                // a jump is one step far bigger than the ones around it. The opening's first frames are its short fade out of the
                // black (Appear), made to start fast: there each step is only smaller than the one before
                int fade = name == "opening" ? (int)Math.Ceiling(UnfoldMotion.Appear * n) : 0;
                for (int i = 0; i < n; i++)
                {
                    if (i < fade) { Assert.True(step[i] < (i == 0 ? 30 : step[i - 1]), $"the {name}'s fade out of the black at frame {i}: {step[i]:0.00}"); continue; }
                    double near = Math.Max(i > 0 ? step[i - 1] : 0, i < n - 1 ? step[i + 1] : 0);
                    Assert.True(step[i] <= 1.8 * near + .5, $"the {name} jumps at frame {i}: {step[i]:0.00} next to {near:0.00}");
                }
                // A flicker is a place that goes up, down and up again (or the other way round) from one frame to the next. Looked at
                // four times as closely as the display does: light that a growing blur brings to a place and takes away again is a
                // smooth hill there, a real flicker is as big as ever.
                for (int i = 3; i < all.Length; i++)
                    for (int k = 0; k < all[i].Length; k++)
                    {
                        double a = all[i - 2][k] - all[i - 3][k], b = all[i - 1][k] - all[i - 2][k], c = all[i][k] - all[i - 1][k];
                        Assert.False(a * b < 0 && b * c < 0 && Math.Min(Math.Abs(a), Math.Min(Math.Abs(b), Math.Abs(c))) > .75, $"the {name} flickers at frame {i / (double)Fine}, block {k}: {a:0.0} {b:0.0} {c:0.0}");
                    }
            }
        });
    }

    [Fact]
    public void From_the_release_on_it_is_the_live_screen_so_the_hand_over_cannot_be_seen()
    {
        using var p = UnfoldFrames.Desktop(W, 540);
        UnfoldFrames.Draw(p, 1, true, draw =>
        {
            foreach (double t in new[] { UnfoldMotion.ReleaseEnd, .95, .97, .99, 1 })
            {
                var seen = UnfoldFrames.OverLive(draw(UnfoldMotion.Opening(t)), p);
                int off = 0;
                for (int i = 0; i < seen.Length; i++) off = Math.Max(off, Math.Abs(seen[i] - p.Bgra[i]));
                Assert.True(off <= 1, $"{off} steps of colour off the live screen at {t}");   // 1: see-through is mixed in whole steps
            }
        });
    }

    /* ---- on request ---- */

    [Fact]
    public void Frames()
    {
        if (Environment.GetEnvironmentVariable("MANTLE_UNFOLD_FRAMES") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        using var p = UnfoldFrames.Desktop(1920, 1080);
        var watch = Stopwatch.StartNew();
        UnfoldFrames.Draw(p, 1, true, draw =>
        {
            void Save(string name, UnfoldFrame f) => UnfoldFrames.SavePng(Path.Combine(dir, name + ".png"), UnfoldFrames.OverLive(draw(f), p), p.Width, p.Height);
            foreach (int t in new[] { 0, 6, 20, 40, 62, 75, 86, 95, 100 }) Save($"open-{t:000}", UnfoldMotion.Opening(t / 100.0));
            foreach (int t in new[] { 50, 100 }) Save($"cover-{t:000}", UnfoldMotion.Covering(t / 100.0));
            Save("back-050", UnfoldMotion.Revealing(UnfoldMotion.Covering(1), .5));
        });
        _out.WriteLine($"unfold: frames in {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Bench()
    {
        if (Environment.GetEnvironmentVariable("MANTLE_UNFOLD_BENCH") is not { Length: > 0 }) return;
        var watch = Stopwatch.StartNew();
        double Lap() { double ms = watch.Elapsed.TotalMilliseconds; watch.Restart(); return ms; }
        string? why = UnfoldGpu.WarmUp();
        _out.WriteLine($"unfold: warm-up {Lap():0} ms, {why ?? "fine"}");
        using var self = Process.GetCurrentProcess();
        long Private() { GC.Collect(); GC.WaitForPendingFinalizers(); self.Refresh(); return self.PrivateMemorySize64 >> 20; }
        foreach (bool software in new[] { false, true })
            foreach (var (w, h) in new[] { (1920, 1080), (3840, 2160) })
            {
                using var p = UnfoldFrames.Desktop(w, h);
                for (int run = 0; run < 2; run++)
                {
                    long before = Private();
                    watch.Restart();
                    double made, ready, peak;
                    string per;
                    using (var gpu = new UnfoldGpu(software, offscreen: true))
                    {
                        made = Lap();
                        gpu.Prepare(p, 1.5); gpu.Draw(UnfoldMotion.Opening(0)); gpu.Finish();
                        ready = Lap();
                        double Per(Func<double, UnfoldFrame> f)
                        {
                            int n = software ? 20 : 60;
                            watch.Restart();
                            double worst = 0;
                            for (int i = 0; i < n; i++) { gpu.Draw(f((i + .5) / n)); gpu.Finish(); worst = Math.Max(worst, Lap()); }
                            return worst;
                        }
                        double Mean(Func<double, UnfoldFrame> f)
                        {
                            int n = software ? 20 : 60;
                            watch.Restart();
                            for (int i = 0; i < n; i++) { gpu.Draw(f((i + .5) / n)); gpu.Finish(); }
                            return Lap() / n;
                        }
                        per = $"open {Mean(UnfoldMotion.Opening):0.00} (worst {Per(UnfoldMotion.Opening):0.0}), cover {Mean(t => UnfoldMotion.Covering(t)):0.00} (worst {Per(t => UnfoldMotion.Covering(t)):0.0}) ms a frame";
                        self.Refresh(); peak = self.PrivateMemorySize64 >> 20;
                    }
                    _out.WriteLine($"unfold: {(software ? "software" : "card")} {w}x{h}: device {made:0} ms, picture and first frame {ready:0} ms, {per}, private {before} MB, {peak} while it plays, {Private()} after");
                }
            }
    }
    /// Private memory after each of a dozen plays: it has to level off. MANTLE_UNFOLD_MEMORY=1.
    [Fact]
    public void Memory()
    {
        if (Environment.GetEnvironmentVariable("MANTLE_UNFOLD_MEMORY") is not { Length: > 0 }) return;
        using var self = Process.GetCurrentProcess();
        long Private() { self.Refresh(); return self.PrivateMemorySize64 >> 20; }
        UnfoldGpu.WarmUp();
        foreach (bool software in new[] { false, true })
            foreach (var (w, h) in new[] { (1920, 1080), (3840, 2160) })
            {
                using var p = UnfoldFrames.Desktop(w, h);
                void Play(ScreenPicture of, bool offscreen)
                {
                    using var gpu = new UnfoldGpu(software, offscreen);
                    gpu.Prepare(of, 1.5);
                    for (int i = 0; i < (offscreen ? 12 : 2); i++) gpu.Draw(UnfoldMotion.Opening(i / 11.0));   // two: no window takes them
                    gpu.Finish();
                }
                // the picture of the drawing's own; then a new one for each play, as the app has it, left to the runtime and collected
                foreach (var (name, fresh, collect, offscreen) in new[] { ("a new picture", true, false, true), ("a new picture, collected", true, true, true), ("a new picture, for a window, collected", true, true, false) })
                {
                    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                    long before = Private();
                    var after = new long[12];
                    for (int i = 0; i < after.Length; i++)
                    {
                        if (fresh) { using var mine = new ScreenPicture(w, h, (byte[])p.Bgra.Clone()); Play(mine, offscreen); }
                        else Play(p, offscreen);
                        if (collect) GC.Collect(2, GCCollectionMode.Forced, blocking: false);
                        System.Threading.Thread.Sleep(250);   // the driver gives memory back on a thread of its own
                        after[i] = Private();
                    }
                    System.Threading.Thread.Sleep(3000);
                    _out.WriteLine($"unfold: {(software ? "software" : "card")} {w}x{h}, {name}: {before} MB, then {string.Join(' ', after)}, 3 s later {Private()}, of it the runtime's {GC.GetGCMemoryInfo().TotalCommittedBytes >> 20}");
                    if (collect) Assert.True(after[8..].Average() - after[4..8].Average() < 12, $"memory grows with every play: {string.Join(' ', after)}");
                }
            }
    }

    /// What one frame by the processor really costs. MANTLE_UNFOLD_BENCH=1.
    [Fact]
    public void Software_cost()
    {
        if (Environment.GetEnvironmentVariable("MANTLE_UNFOLD_BENCH") is not { Length: > 0 }) return;
        using var self = Process.GetCurrentProcess();
        foreach (var (w, h) in new[] { (960, 540), (1920, 1080), (3840, 2160) })
        {
            using var p = UnfoldFrames.Desktop(w, h);
            using var gpu = new UnfoldGpu(software: true, offscreen: true);
            gpu.Prepare(p, 1.5); gpu.Draw(Landed); gpu.Finish();
            foreach (bool each in new[] { true, false })
            {
                self.Refresh(); var cpu = self.TotalProcessorTime;
                var watch = Stopwatch.StartNew();
                double handed = 0;
                if (each) _out.WriteLine($"unfold: software {w}x{h}, tried while it gets ready: {gpu.CostMs:0.00} ms");
                for (int i = 0; i < 20; i++) { double was = watch.Elapsed.TotalMilliseconds; gpu.Draw(UnfoldMotion.Opening((i + .5) / 20)); handed += watch.Elapsed.TotalMilliseconds - was; if (each) gpu.Finish(); }
                gpu.Finish();
                double ms = watch.Elapsed.TotalMilliseconds; self.Refresh();
                _out.WriteLine($"unfold: software {w}x{h}, {(each ? "each frame waited for" : "one wait at the end")}: {ms / 20:0.00} ms a frame, {handed / 20:0.00} of it to hand over, processor time {(self.TotalProcessorTime - cpu).TotalMilliseconds / 20:0.0} ms a frame");
            }
        }
    }
}
