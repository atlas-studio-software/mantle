using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Mantle.Core.Features.LookAway;

/// <summary>
/// The camera of a test run: pictures from a folder, ten a second. The folder's "now.txt" names the picture to show
/// ("frontal", "empty"), or "silent" (no pictures come), "unplugged" (the camera goes away). No real camera is touched.
/// </summary>
public sealed class LookStills(string folder) : ILookSource
{
    /// <summary>Names the folder, for a test run.</summary>
    public const string Variable = "MANTLE_TEST_LOOKAWAY";

    private readonly Dictionary<string, LookStill> _read = new(StringComparer.Ordinal);
    private int _gapMs = 100;
    private string _now = "frontal";   // what the last wait saw: the folder may change before the look

    public LookVideo Open(int width, int height, int fps)
    {
        _gapMs = 1000 / Math.Max(1, fps);
        string now = Now();
        if (now == "none") throw new LookCameraException(LookCameraException.None);
        LookStill first = Still(now is "silent" or "unplugged" ? "frontal" : now);
        return new(first.Width, first.Height, fps);
    }

    public bool Wait(TimeSpan most, WaitHandle wake)
    {
        string now = Now();
        if (now == "unplugged") throw new LookCameraException(LookCameraException.Gone);
        bool silent = (_now = now) == "silent";
        return !wake.WaitOne(silent ? most : TimeSpan.FromMilliseconds(Math.Min(_gapMs, most.TotalMilliseconds))) && !silent;
    }

    public void Take(LookAtPicture? look) => look?.Invoke(Still(_now).Frame);

    public void Dispose() => _read.Clear();

    private string Now()
    {
        try { return File.ReadAllText(Path.Combine(folder, "now.txt")).Trim() is { Length: > 0 } s ? s : "frontal"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return _now; }   // it is being replaced: the next wait sees the new one
    }

    private LookStill Still(string name) => _read.TryGetValue(name, out LookStill? s) ? s : _read[name] = LookStill.Read(Path.Combine(folder, Path.GetFileName(name) + ".png"));
}
