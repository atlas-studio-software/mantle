using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;

namespace Mantle.App.Surfaces.Bar.Media;

/// <summary>
/// The now-playing pictures and glyphs (bar.js MEDIA_SVG, paintArt): artwork and app icons arrive as data URLs from the
/// sidecar; a broken one falls back to the note glyph, as an &lt;img&gt;'s onerror does. UI thread only.
/// </summary>
internal static class MediaPics
{
    /// bar.js MEDIA_SVG bodies (16x16 view box), filled with the button's ink.
    public static readonly Dictionary<string, string> Svg = new(StringComparer.Ordinal) {
        ["play"] = "M5 3.2v9.6a.6.6 0 0 0 .92.5l7.3-4.8a.6.6 0 0 0 0-1l-7.3-4.8A.6.6 0 0 0 5 3.2z",
        ["pause"] = "M4.7 3h1.4a.7.7 0 0 1 .7.7v8.6a.7.7 0 0 1-.7.7H4.7a.7.7 0 0 1-.7-.7V3.7a.7.7 0 0 1 .7-.7zM9.9 3h1.4a.7.7 0 0 1 .7.7v8.6a.7.7 0 0 1-.7.7H9.9a.7.7 0 0 1-.7-.7V3.7a.7.7 0 0 1 .7-.7z",
        ["next"] = "M3 3.6v8.8a.55.55 0 0 0 .85.46L10 8.46a.55.55 0 0 0 0-.92L3.85 3.14A.55.55 0 0 0 3 3.6zM11.8 3h.6a.6.6 0 0 1 .6.6v8.8a.6.6 0 0 1-.6.6h-.6a.6.6 0 0 1-.6-.6V3.6a.6.6 0 0 1 .6-.6z",
        ["previous"] = "M13 3.6v8.8a.55.55 0 0 1-.85.46L6 8.46a.55.55 0 0 1 0-.92l6.15-4.4A.55.55 0 0 1 13 3.6zM3.6 3h.6a.6.6 0 0 1 .6.6v8.8a.6.6 0 0 1-.6.6h-.6a.6.6 0 0 1-.6-.6V3.6a.6.6 0 0 1 .6-.6z",
    };

    /// ui/bar/spotify.js SVG: line glyphs (16x16, 1.3 round strokes), some with a filled part.
    static readonly Dictionary<string, (string Stroke, string Fill)> Lines = new(StringComparer.Ordinal) {
        ["queue"] = ("M2.5 4h8M2.5 8h8M2.5 12h5", "M11.5 10.2v3.6l3-1.8z"),
        ["down"] = ("M4.5 6.5L8 10l3.5-3.5", ""),
        ["up"] = ("M4.5 9.5L8 6l3.5 3.5", ""),
        ["x"] = ("M4.5 4.5l7 7M11.5 4.5l-7 7", ""),
        ["search"] = ("M2.8 7a4.2 4.2 0 1 0 8.4 0a4.2 4.2 0 1 0-8.4 0zM10.2 10.2L13.5 13.5", ""),
        ["shuffle"] = ("M2 4.5h2.6c1.4 0 2.2.7 3 2l1 1.6c.8 1.3 1.6 2 3 2H14M2 11.5h2.6c1.4 0 2.2-.7 3-2M9.4 6.3c.8-1.2 1.6-1.8 2.9-1.8H14M12.4 2.8L14.2 4.5 12.4 6.2M12.4 9.8L14.2 11.5 12.4 13.2", ""),
        ["repeat"] = ("M3 7.5V6.5A2 2 0 0 1 5 4.5h8M13 8.5v1a2 2 0 0 1-2 2H3M11.3 2.8L13 4.5 11.3 6.2M4.7 9.8L3 11.5 4.7 13.2", ""),
        ["heart"] = (Heart, ""),
        ["hearted"] = ("", Heart),
        ["plus"] = ("M8 3.5v9M3.5 8h9", ""),
        ["check"] = ("M3.5 8.4l2.9 2.9 6.1-6.6", ""),
        ["warn"] = ("M8 2.6l5.9 10.4H2.1zM8 6.6v3", "M7.2 11.3a.8.8 0 1 0 1.6 0a.8.8 0 1 0-1.6 0z"),
        ["off"] = ("M2.6 8a5.4 5.4 0 1 0 10.8 0a5.4 5.4 0 1 0-10.8 0zM4.2 11.8l7.6-7.6", ""),
    };
    const string Heart = "M8 13.2S2.5 9.9 2.5 6.1A2.9 2.9 0 0 1 8 4.8a2.9 2.9 0 0 1 5.5 1.3c0 3.8-5.5 7.1-5.5 7.1z";

    /// SVG path data spelled for the XAML parser: "a.6.6 0 0 1-.7.7" becomes "a .6 .6 0 0 1 -.7 .7" (SVG lets a sign or
    /// a second dot start the next number; the XAML parser is not promised to).
    static string Norm(string d)
    {
        var o = new System.Text.StringBuilder(d.Length + 24);
        bool inNum = false, dot = false;
        foreach (char ch in d) {
            if (char.IsDigit(ch)) { o.Append(ch); inNum = true; continue; }
            if (ch == '.') { if (inNum && dot) { o.Append(' '); dot = false; } o.Append(ch); inNum = true; dot = true; continue; }
            if (ch == '-') { o.Append(' ').Append(ch); inNum = true; dot = false; continue; }
            o.Append(' ').Append(ch).Append(' ');
            inNum = false; dot = false;
        }
        return o.ToString();
    }
    static Path P(string d) => (Path)XamlReader.Load($"<Path xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Data='{Norm(d)}'/>");

    /// A glyph at <paramref name="size"/> DIP in <paramref name="ink"/>.
    public static FrameworkElement Glyph(string key, double size, Brush ink)
    {
        if (key == "note") return Note(size, ink);
        if (Lines.TryGetValue(key, out var l)) {
            var c = new Canvas { Width = 16, Height = 16 };
            if (l.Stroke != "") { var s = P(l.Stroke); s.Stroke = ink; s.StrokeThickness = 1.3; s.StrokeLineJoin = PenLineJoin.Round; s.StrokeStartLineCap = s.StrokeEndLineCap = PenLineCap.Round; c.Children.Add(s); }
            if (l.Fill != "") { var f = P(l.Fill); f.Fill = ink; c.Children.Add(f); }
            return new Viewbox { Width = size, Height = size, Child = c };
        }
        var p = P(Svg[key]); p.Fill = ink;
        return new Viewbox { Width = size, Height = size, Child = new Canvas { Width = 16, Height = 16, Children = { p } } };
    }

    /// The note glyph (a stroked stem and two filled heads).
    static FrameworkElement Note(double size, Brush ink)
    {
        var c = new Canvas { Width = 16, Height = 16 };
        var stem = P("M6 11.6V3.9l6.4-1.4v7.3"); stem.Stroke = ink; stem.StrokeThickness = 1.2; stem.StrokeLineJoin = PenLineJoin.Round; c.Children.Add(stem);
        var a = new Ellipse { Width = 3.2, Height = 3.2, Fill = ink }; Canvas.SetLeft(a, 3); Canvas.SetTop(a, 10.2); c.Children.Add(a);
        var b = new Ellipse { Width = 3.2, Height = 3.2, Fill = ink }; Canvas.SetLeft(b, 9.4); Canvas.SetTop(b, 8.6); c.Children.Add(b);
        return new Viewbox { Width = size, Height = size, Child = c };
    }

    /// A data: URL (or a file path / http URL) as an image source; null when it cannot be read.
    public static async Task<ImageSource?> Load(string? src)
    {
        try { return await Read(src); }
        catch (Exception) { return null; }   // the caller draws the note glyph or the app's letter, as an <img> onerror does
    }

    /// The same, for a caller that says what went wrong; null only when there is no source.
    public static async Task<ImageSource?> Read(string? src)
    {
        if (string.IsNullOrEmpty(src)) return null;
        if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) {
            int comma = src.IndexOf(',');
            if (comma < 0 || !src[..comma].Contains(";base64", StringComparison.OrdinalIgnoreCase)) throw new FormatException();
            using var ms = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
            // a cover is about 100 KB of text: turned back into a picture file off the UI thread
            await Task.Run(async () => {
                using var w = new global::Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0));
                w.WriteBytes(Convert.FromBase64String(src[(comma + 1)..]));
                await w.StoreAsync();
                await w.FlushAsync();
                w.DetachStream();
            });
            ms.Seek(0);
            var bmp = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("media", new BitmapImage());
            await bmp.SetSourceAsync(ms);
            return bmp;
        }
        if (Mantle.Core.Platform.PictureSource.FileOf(src) is not { } file) return PictureFile.Open(src);
        var pic = new BitmapImage();
        await PictureFile.Read(pic, file);
        return pic;
    }
}
