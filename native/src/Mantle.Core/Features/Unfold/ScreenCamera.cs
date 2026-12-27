using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Unfold;

/// <summary>The pictures of one play, by display; and in words why a display has none.</summary>
public sealed class ScreenShots : IDisposable
{
    public Dictionary<string, ScreenPicture> Of { get; } = new(StringComparer.Ordinal);
    public List<string> Why { get; } = new();
    public long Ms { get; set; }
    public double Megabytes { get; set; }
    public void Dispose() { foreach (var p in Of.Values) p.Dispose(); Of.Clear(); }
}

/// <summary>
/// Pictures of the screen from the sidecar, each display at its own pixels, all at once, within 0.9 s or not at all. A
/// picture too big for one sidecar line (a busy photo) is taken again at once in strips, and that display starts with
/// strips from then on.
/// </summary>
public sealed class ScreenCamera
{
    const double StripChars = 3 * 1024 * 1024;
    const int MaxStrips = 8;
    /// The brightest patch of a picture below this is a black screen: opening black onto black is worse than a fade.
    const int DarkestLuminance = 8;

    static readonly string TooLong = $"the picture of the screen took longer than {UnfoldTimes.CaptureMax} ms";

    readonly IPlatform _platform;
    readonly IPictureReader _reader;
    readonly HostClock _clock;
    readonly Action<string> _log;
    readonly Dictionary<string, int> _strips = new(StringComparer.Ordinal);

    public ScreenCamera(IPlatform platform, IPictureReader reader, HostClock clock, Action<string> log)
    {
        _platform = platform; _reader = reader; _clock = clock; _log = log;
    }

    /// Always in this many strips (tests); 0 = as needed.
    public int Forced { get; set; }

    public async Task<ScreenShots> TakeAsync(IReadOnlyList<UnfoldDisplay> displays)
    {
        var shots = new ScreenShots();
        long t0 = _clock.NowMs;
        await Task.WhenAll(displays.Select(d => OneAsync(d, shots))).ConfigureAwait(true);
        shots.Ms = _clock.NowMs - t0;
        return shots;
    }

    async Task OneAsync(UnfoldDisplay d, ScreenShots shots)
    {
        if (d.Width <= 0 || d.Height <= 0) { shots.Why.Add($"the display's pixels could not be worked out ({d.Width}x{d.Height})"); return; }
        long t0 = _clock.NowMs;
        var got = await GrabAsync(d, Forced > 0 ? Forced : _strips.GetValueOrDefault(d.Key, 1), t0, shots).ConfigureAwait(true);
        if (got.OverCap && !_strips.ContainsKey(d.Key))
        {
            int n = StripsFor(d.Width, d.Height);
            _strips[d.Key] = n;
            _log($"the picture of a {d.Width}x{d.Height} display was too big for one sidecar answer, so it is taken in {n} strips from now on");
            got = await GrabAsync(d, n, t0, shots).ConfigureAwait(true);
        }
        long took = _clock.NowMs - t0;
        string? why = got.Why;
        if (got.Picture == null && took > UnfoldTimes.CaptureMax && why != TooLong) why = $"{TooLong} ({why})";
        else if (got.Picture != null && took > UnfoldTimes.CaptureMax + 100) why = TooLong;
        else if (got.Picture != null && IsBlack(got.Picture)) why = "the picture of the screen came back black";
        if (why != null || got.Picture == null) { got.Picture?.Dispose(); shots.Why.Add(why ?? "no picture of the screen came"); return; }
        shots.Of[d.Id] = got.Picture;
    }

    /// <summary>2 to 8: each strip under the line's limit even for a screen of pure noise.</summary>
    public static int StripsFor(int width, int height) => Math.Clamp((int)Math.Ceiling(width * (double)height * 4 * 4 / 3 / StripChars), 2, MaxStrips);

    readonly record struct Grab(ScreenPicture? Picture, string? Why, bool OverCap = false);

    async Task<Grab> GrabAsync(UnfoldDisplay d, int n, long t0, ScreenShots shots)
    {
        int rows = (int)Math.Ceiling(d.Height / (double)Math.Max(1, n));
        var parts = new List<(int Y, int H)>();
        for (int y = 0; y < d.Height; y += rows) parts.Add((y, Math.Min(rows, d.Height - y)));
        var left = TimeSpan.FromMilliseconds(Math.Max(50, UnfoldTimes.CaptureMax - (_clock.NowMs - t0)));
        var answers = await Task.WhenAll(parts.Select(p => _platform.CallAsync("backdrop",
            new JsonObject { ["x"] = d.X, ["y"] = d.Y + p.Y, ["w"] = d.Width, ["h"] = p.H, ["scale"] = 1 }, left).AsTask())).ConfigureAwait(true);

        foreach (var a in answers)
            if (!a.Ok)
                return new(null, a.Outcome == PlatformOutcome.TimedOut ? TooLong : $"the picture of the screen failed ({a.Error})",
                    a.Error?.Contains("line cap", StringComparison.OrdinalIgnoreCase) == true);
        var urls = answers.Select(a => Url(a.Result)).ToArray();
        if (urls.Any(u => u == null)) return new(null, "the picture of the screen came back empty");
        shots.Megabytes += urls.Sum(u => (double)u!.Length) / (1024 * 1024);

        var read = new ScreenPicture?[urls.Length];
        try
        {
            read = await Task.WhenAll(urls.Select(u => ReadAsync(u!))).ConfigureAwait(true);
            if (read.Any(p => p == null)) return new(null, "the picture of the screen could not be read");
            if (parts.Count == 1) { var whole = read[0]; read[0] = null; return new(whole, null); }
            for (int i = 0; i < read.Length; i++)
                if (read[i]!.Width != d.Width || read[i]!.Height != parts[i].H)
                    return new(null, $"a strip of the picture came back {read[i]!.Width}x{read[i]!.Height}, not {d.Width}x{parts[i].H}");
            var all = new byte[d.Width * d.Height * 4];
            for (int i = 0; i < read.Length; i++) read[i]!.Bgra.CopyTo(all, parts[i].Y * d.Width * 4);
            return new(new ScreenPicture(d.Width, d.Height, all), null);
        }
        catch (Exception e) when (e is OverflowException or OutOfMemoryException or ArgumentException)
        {
            return new(null, $"the strips of the picture could not be joined ({PlatformWords.Why(e)})");
        }
        finally { foreach (var p in read) p?.Dispose(); }
    }

    async Task<ScreenPicture?> ReadAsync(string url)
    {
        try { return await _reader.ReadAsync(url).ConfigureAwait(true); } catch (Exception) { return null; }
    }

    static string? Url(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("png", out var p) && p.ValueKind == JsonValueKind.String
        && p.GetString() is { } s && s.StartsWith("data:image/", StringComparison.Ordinal) ? s : null;

    /// <summary>The bytes of a <c>data:image/...;base64,...</c> text, or null.</summary>
    public static byte[]? Bytes(string dataUrl)
    {
        int comma = dataUrl.IndexOf(',');
        if (comma < 0 || !dataUrl.AsSpan(0, comma).EndsWith(";base64", StringComparison.Ordinal)) return null;
        try { return Convert.FromBase64String(dataUrl[(comma + 1)..]); } catch (FormatException) { return null; }
    }

    /// <summary>No 16 x 16 patch reaches a luminance of 8: a protected or dark desktop.</summary>
    public static bool IsBlack(ScreenPicture p)
    {
        const int cell = 16, step = 4;
        for (int cy = 0; cy < p.Height; cy += cell)
            for (int cx = 0; cx < p.Width; cx += cell)
            {
                double sum = 0; int n = 0;
                for (int y = cy; y < Math.Min(cy + cell, p.Height); y += step)
                    for (int x = cx; x < Math.Min(cx + cell, p.Width); x += step, n++)
                    {
                        int i = (y * p.Width + x) * 4;
                        sum += .114 * p.Bgra[i] + .587 * p.Bgra[i + 1] + .299 * p.Bgra[i + 2];
                    }
                if (sum / n >= DarkestLuminance) return false;
            }
        return true;
    }
}
