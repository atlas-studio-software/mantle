using System;

namespace Mantle.Core.Features.Player;

/// <summary>A rectangle in screen units (DIPs or pixels: the caller picks one and sticks to it).</summary>
public readonly record struct PlayerRect(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;
}

/// <summary>Where the player's window goes and how big it is (player.js, sizes and bounds).</summary>
public static class PlayerWindowRules
{
    public const double Width = 980, Height = 640, MinWidth = 420, MinHeight = 300;
    public const double MiniVideoWidth = 400, MiniVideoHeight = 260, MiniAudioWidth = 380, MiniAudioHeight = 112, MiniMargin = 16;
    /// <summary>Under this the rail closes to its icons.</summary>
    public const double RailCollapses = 760;
    /// <summary>The last place is saved this long after the last move.</summary>
    public static readonly TimeSpan SaveAfter = TimeSpan.FromMilliseconds(700);

    /// <summary>The first place, or the saved one when enough of it is still on a display.</summary>
    public static PlayerRect Place(PlayerRect? saved, PlayerRect work)
    {
        if (saved is { } s && s.W >= MinWidth && s.H >= MinHeight && Overlap(s, work) >= 0.25 * s.W * s.H && s.Y >= work.Y - 8)
            return s with { W = Math.Min(s.W, work.W), H = Math.Min(s.H, work.H) };
        double w = Math.Min(Width, work.W), h = Math.Min(Height, work.H);
        return new(Math.Round(work.X + (work.W - w) / 2), Math.Round(work.Y + (work.H - h) / 2), w, h);
    }
    static double Overlap(PlayerRect a, PlayerRect b) =>
        Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X)) * Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y));

    /// <summary>The mini player: bottom right of the display the window is on.</summary>
    public static PlayerRect Mini(bool video, PlayerRect work)
    {
        double w = video ? MiniVideoWidth : MiniAudioWidth, h = video ? MiniVideoHeight : MiniAudioHeight;
        return new(work.Right - w - MiniMargin, work.Bottom - h - MiniMargin, w, h);
    }
}
