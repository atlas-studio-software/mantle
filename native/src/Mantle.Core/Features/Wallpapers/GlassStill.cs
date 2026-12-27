using System;

namespace Mantle.Core.Features.Wallpapers;

/// <summary>What the desktop's player answers when the dark glass asks for its picture.</summary>
public enum PlayerStill { Drawn, Same, Loading, Unreadable, None }

/// <summary>Where the glass gets its picture: the one it has, the player's, look sync's shared still, Windows' wallpaper, or nowhere.</summary>
public enum GlassFrom { Kept, Player, Shared, Windows, Nothing }

/// <summary>The picture the glass has: where from, its key, and the wallpaper it was taken of.</summary>
public sealed record GlassHas(GlassFrom From, string Key, string WallpaperId);

/// <summary>The choice. <paramref name="Capture"/>: use a capture of the screen. <paramref name="Again"/>: ask again the next time. <paramref name="Drop"/>: forget the old picture.</summary>
public sealed record GlassChoice(GlassFrom From, string Reason = "", bool Capture = false, bool Again = false, bool Drop = false);

/// <summary>Whole physical pixels.</summary>
public readonly record struct GlassRect(int X, int Y, int W, int H);

/// <summary>A cut of the still: what it covers, the source rectangle in the still's own pixels, and its size. <paramref name="Whole"/>: it is the still itself.</summary>
public sealed record GlassCut(GlassRect Covers, double SrcX, double SrcY, double SrcW, double SrcH, int W, int H, bool Whole);

/// <summary>Which wallpaper picture lies under the dark glass, and which part of it (lib/wall-still.js, the decisions; the pixels are the App's).</summary>
public static class GlassStill
{
    public const string Light = "light: the glass keeps its own face, no wallpaper picture is used";
    /// The player is asked at most this often.
    public static readonly TimeSpan Recheck = TimeSpan.FromSeconds(1);

    /// <summary>What about the wallpaper means "look again": also from loading to playing.</summary>
    public static string Signature(WallpaperState? s) => s == null ? "none" : $"{s.Id}|{(s.Ok ? 1 : 0)}|{s.Reason}";

    /// <summary>Ask the player again? No within a second of the last time, unless the wallpaper changed or the last failure passes by itself.</summary>
    public static bool AskAgain(bool changed, TimeSpan sinceAsked, GlassChoice? last) => changed || sinceAsked >= Recheck || last is null or { Again: true };

    /// <summary>
    /// The choice. <paramref name="shared"/>: the id and key of look sync's still, <paramref name="windows"/>: is there a picture of Windows' wallpaper.
    /// If the shared still will not open, choose again with <paramref name="shared"/> null.
    /// </summary>
    public static GlassChoice Choose(PlayerStill player, string why, GlassHas? has, string? wallpaperId, bool wallpaperOk, (string Id, string Key)? shared, bool windows)
    {
        bool sameOne = has is { From: GlassFrom.Player } && !string.IsNullOrEmpty(wallpaperId) && has.WallpaperId == wallpaperId;
        GlassChoice? Shared() => shared is not var (id, key) || string.IsNullOrEmpty(wallpaperId) || id != wallpaperId ? null : new(has?.Key == key ? GlassFrom.Kept : GlassFrom.Shared);
        switch (player) {
            case PlayerStill.Same when has != null: return new(GlassFrom.Kept);
            case PlayerStill.Drawn: return new(GlassFrom.Player);
            // nothing stale is kept: it would be the previous wallpaper
            case PlayerStill.Unreadable: return new(GlassFrom.Nothing, why, Capture: true, Drop: has != null);
            case PlayerStill.Loading: return sameOne ? new(GlassFrom.Kept) : Shared() ?? new(GlassFrom.Nothing, why, Again: true);
        }
        // None: a game unloaded it, so its last picture is still the truth; otherwise Windows' own wallpaper
        if (sameOne && wallpaperOk) return new(GlassFrom.Kept);
        return Shared() ?? (windows ? new(GlassFrom.Windows)
            : new(GlassFrom.Nothing, $"there is no wallpaper picture: {why}, and no picture of Windows' wallpaper has been taken", Drop: has != null));
    }

    /// <summary>
    /// The part of the still under <paramref name="r"/>, at the still's own pitch or at <paramref name="scale"/> physical pixels to one.
    /// <paramref name="pad"/>: not clipped; the display's edge pixels repeat past it. Null = it is not on the display (<paramref name="reason"/>).
    /// </summary>
    public static GlassCut? Cut(GlassRect r, GlassRect display, int stillW, int stillH, out string reason, double scale = 0, bool pad = false)
    {
        reason = "";
        if (r.W <= 0 || r.H <= 0) { reason = "there is no rectangle to cut the wallpaper to"; return null; }
        if (stillW <= 0 || stillH <= 0) { reason = "there is no wallpaper picture"; return null; }
        if (Clip(r, display) is not GlassRect on) {
            reason = $"the rectangle {r.X},{r.Y} {r.W}x{r.H} is not on the display the wallpaper covers ({display.X},{display.Y} {display.W}x{display.H})";
            return null;
        }
        var got = pad ? r : on;
        double fx = (double)stillW / display.W, fy = (double)stillH / display.H, pitch = scale > 0 ? scale : 1 / fx;
        int w = Out(got.W / pitch), h = Out(got.H / pitch);
        return new(got, (got.X - display.X) * fx, (got.Y - display.Y) * fy, got.W * fx, got.H * fy, w, h, got == display && w == stillW && h == stillH);
    }

    /// <summary>The top <paramref name="dip"/> of the display, full width.</summary>
    public static GlassRect Strip(GlassRect display, double scale, double dip = 28) => display with { H = Out(dip * scale) };

    /// <summary>The rectangle grown by <paramref name="dip"/> on every side, in whole physical pixels.</summary>
    public static GlassRect Grow(GlassRect r, double dip, double scale)
    {
        int g = (int)Math.Round(Math.Max(0, dip) * (scale > 0 ? scale : 1), MidpointRounding.AwayFromZero);
        return new(r.X - g, r.Y - g, r.W + 2 * g, r.H + 2 * g);
    }

    public static GlassRect? Clip(GlassRect r, GlassRect to)
    {
        int x0 = Math.Max(r.X, to.X), y0 = Math.Max(r.Y, to.Y), x1 = Math.Min(r.X + r.W, to.X + to.W), y1 = Math.Min(r.Y + r.H, to.Y + to.H);
        return x1 > x0 && y1 > y0 ? new GlassRect(x0, y0, x1 - x0, y1 - y0) : null;
    }

    /// <summary>Where a cut lies in its window, as fractions of the window: at 125 % a window edge is not a whole number of DIP. Null = the window has no size.</summary>
    public static (double X, double Y, double W, double H)? PlaceAt(GlassRect covers, GlassRect window) => window.W <= 0 || window.H <= 0 ? null
        : ((double)(covers.X - window.X) / window.W, (double)(covers.Y - window.Y) / window.H, (double)covers.W / window.W, (double)covers.H / window.H);

    static int Out(double v) => Math.Max(1, (int)Math.Round(v, MidpointRounding.AwayFromZero));
}
