using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Mantle.Core.Features.Settings.Kit;

/// <summary>What the Settings window works out before it draws, without a window: icon names to glyphs, the words a screen
/// reader hears, how many tiles fit, and the display map's geometry. The window (Mantle.App/Surfaces/Settings) only draws it.</summary>
public static class SettingsLook
{
    /// Segoe Fluent Icons by the names pages use (ui/settings/icons.js).
    static readonly Dictionary<string, string> Glyphs = new(StringComparer.Ordinal)
    {
        ["home"] = "\uE80F", ["system"] = "\uE770", ["display"] = "\uE7F4", ["sound"] = "\uE767", ["mic"] = "\uE720", ["mute"] = "\uE74F",
        ["notifications"] = "\uEA8F", ["focus"] = "\uE708", ["moon"] = "\uE708", ["power"] = "\uE7E8", ["battery"] = "\uE83F", ["storage"] = "\uEDA2",
        ["network"] = "\uE701", ["wifi"] = "\uE701", ["ethernet"] = "\uE839", ["vpn"] = "\uE705", ["bluetooth"] = "\uE702", ["devices"] = "\uE772",
        ["mouse"] = "\uE962", ["keyboard"] = "\uE765", ["printer"] = "\uE749", ["usb"] = "\uE88E", ["camera"] = "\uE722",
        ["personalization"] = "\uE771", ["wallpaper"] = "\uE91B", ["theme"] = "\uE790", ["font"] = "\uE8D2", ["brightness"] = "\uE706",
        ["apps"] = "\uE71D", ["startup"] = "\uE7B5", ["accounts"] = "\uE77B", ["person"] = "\uE77B", ["time"] = "\uE775", ["language"] = "\uF2B7",
        ["game"] = "\uE7FC", ["accessibility"] = "\uE776", ["privacy"] = "\uEA18", ["shield"] = "\uEA18", ["lock"] = "\uE72E", ["location"] = "\uE707",
        ["update"] = "\uE895", ["refresh"] = "\uE72C", ["about"] = "\uE946", ["info"] = "\uE946", ["warn"] = "\uE7BA", ["mantle"] = "\uF158",
        ["shortcuts"] = "\uE765", ["features"] = "\uE71D", ["bar"] = "\uE90E", ["launcher"] = "\uE721", ["search"] = "\uE721", ["folder"] = "\uE8B7",
        ["windows"] = "\uF0E2", ["link"] = "\uE8A7", ["clipboard"] = "\uE8C8", ["settings"] = "\uE713",
        ["gear"] = "\uE713", ["multitasking"] = "\uE7C4", ["hotspot"] = "\uE704", ["airplane"] = "\uE709", ["proxy"] = "\uE968",
        ["dialup"] = "\uE83C", ["advanced"] = "\uE9E9", ["palette"] = "\uE790", ["brush"] = "\uE771", ["light"] = "\uE793", ["usage"] = "\uEB05",
        ["start"] = "\uF0E2", ["picture"] = "\uE91B", ["image"] = "\uE91B", ["text"] = "\uE8E9", ["sparkle"] = "\uF4A5", ["pointer"] = "\uE8B0",
        ["caret"] = "\uE8AC", ["magnifier"] = "\uE71E", ["filter"] = "\uE71C", ["contrast"] = "\uE7A1", ["narrator"] = "\uED4D",
        ["captions"] = "\uE7F0", ["eye"] = "\uE890", ["microphone"] = "\uE720", ["key"] = "\uE8D7", ["family"] = "\uEBDA", ["people"] = "\uE716",
        ["work"] = "\uE821", ["cloud"] = "\uE753", ["mail"] = "\uE715", ["check"] = "\uE73E", ["puzzle"] = "\uEA86", ["globe"] = "\uE774",
        ["video"] = "\uE714", ["rocket"] = "\uE7B5", ["pad"] = "\uE7FC", ["rec"] = "\uE7C8", ["clock"] = "\uE823", ["code"] = "\uE943",
        ["flask"] = "\uF196",
    };

    /// The glyph for an icon name; a name this table does not know is the plain settings gear, null or "" is none.
    public static string? Glyph(string? name) => string.IsNullOrEmpty(name) ? null : Glyphs.GetValueOrDefault(name, Glyphs["settings"]);
    public static bool Knows(string name) => Glyphs.ContainsKey(name);

    /// A slider's value as words: its own format, else the number with its unit.
    public static string Words(SliderRow s, double v) => s.Format?.Invoke(v) ?? new Val(Math.Round(v, 3)).ToString() + s.Unit;

    /// The lines of a reason or a quiet note (more than one is split by a line break).
    public static IReadOnlyList<string> Lines(string? s) => string.IsNullOrEmpty(s) ? Array.Empty<string>() : s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// What a screen reader hears as a row's status: the problem, the quiet line, and that it is still working or loading.
    public static string Status(RowView r)
    {
        var parts = Lines(r.Reason).Concat(Lines(r.Info));
        if (r.Waiting) parts = parts.Prepend("Loading");
        else if (r.Busy) parts = parts.Prepend("Working");
        return string.Join(" ", parts.SkipLast(1).Select(Ended).Concat(parts.TakeLast(1)));
    }

    /// A sentence that has ended keeps its own ending; any other gets a full stop, so the next one is heard as a new one.
    static string Ended(string s) => ".!?…:;,".Contains(s[^1]) ? s : s + ".";

    /// What a screen reader calls a control: its words, and that Windows asks for an administrator when it does (the shield's words).
    public static string Called(string words, bool shield) => shield ? words + ", asks for administrator permission" : words;

    /// What a used-space bar says to a screen reader.
    public static string Used(UsedBar u) => $"{Math.Round(Math.Clamp(u.Share, 0, 1) * 100):0}% used";

    /// The label of a chosen option, or the value itself when nothing it lists fits (Windows may report one of its own).
    public static string Chosen(RowView r) => r.Options.FirstOrDefault(o => o.Value == r.Value)?.Label ?? r.Value.ToString();

    /// How many columns of at least <paramref name="min"/> fit, and how wide each then is.
    public static (int Columns, double Width) Columns(double room, double min, double gap)
    {
        int n = Math.Max(1, (int)Math.Floor((room + gap) / (min + gap)));
        return (n, Math.Max(1, Math.Floor((room - gap * (n - 1)) / n)));
    }

    /// "#rrggbb" as numbers, or null.
    public static (byte R, byte G, byte B)? Rgb(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)
            ? ((byte)(v >> 16), (byte)(v >> 8), (byte)v) : null;

    // ---- the display map ----

    /// Where the desktop's own coordinates go in a box: x = (X - Left) * Scale + AtX.
    public readonly record struct MapFit(double Scale, double Left, double Top, double AtX, double AtY)
    {
        public (double X, double Y) To(double x, double y) => ((x - Left) * Scale + AtX, (y - Top) * Scale + AtY);
        public (double X, double Y) From(double x, double y) => ((x - AtX) / Scale + Left, (y - AtY) / Scale + Top);
    }

    /// Every screen inside the box, centred, never drawn larger than a tenth of its real size.
    public static MapFit Fit(IReadOnlyList<MapScreen> screens, double w, double h, double pad)
    {
        if (screens.Count == 0) return new(1, 0, 0, 0, 0);
        double l = screens.Min(s => s.X), t = screens.Min(s => s.Y), r = screens.Max(s => s.X + s.Width), b = screens.Max(s => s.Y + s.Height);
        double k = Math.Min(.1, Math.Min((w - 2 * pad) / Math.Max(1, r - l), (h - 2 * pad) / Math.Max(1, b - t)));
        k = Math.Max(k, .0001);
        return new(k, l, t, (w - (r - l) * k) / 2, (h - (b - t) * k) / 2);
    }

    /// <summary>Where a dragged screen lands: against the nearest edge of another one, sharing at least a corner's worth of
    /// side with it and never over it (Windows allows no gap and no overlap). A close match of the edges lines them up.
    /// One screen alone stays where it is.</summary>
    public static (double X, double Y) Snap(IReadOnlyList<MapScreen> screens, string key, double x, double y)
    {
        var me = screens.FirstOrDefault(s => s.Key == key);
        if (me == null) return (x, y);
        var others = screens.Where(s => s.Key != key).ToList();
        if (others.Count == 0) return (me.X, me.Y);
        (double X, double Y) best = (me.X, me.Y);
        double far = double.MaxValue;
        foreach (var o in others)
        {
            double share = Math.Min(100, Math.Min(Math.Min(me.Width, me.Height), Math.Min(o.Width, o.Height)));
            double yIn = Near(Math.Clamp(y, o.Y - me.Height + share, o.Y + o.Height - share), o.Y, o.Y + o.Height - me.Height, share);
            double xIn = Near(Math.Clamp(x, o.X - me.Width + share, o.X + o.Width - share), o.X, o.X + o.Width - me.Width, share);
            foreach (var (cx, cy) in new[] { (o.X + o.Width, yIn), (o.X - me.Width, yIn), (xIn, o.Y + o.Height), (xIn, o.Y - me.Height) })
            {
                if (others.Any(q => cx < q.X + q.Width && q.X < cx + me.Width && cy < q.Y + q.Height && q.Y < cy + me.Height)) continue;
                double d = (cx - x) * (cx - x) + (cy - y) * (cy - y);
                if (d < far) { far = d; best = (cx, cy); }
            }
        }
        return best;
    }

    static double Near(double v, double a, double b, double within) =>
        Math.Abs(v - a) <= within && Math.Abs(v - a) <= Math.Abs(v - b) ? a : Math.Abs(v - b) <= within ? b : v;
}
