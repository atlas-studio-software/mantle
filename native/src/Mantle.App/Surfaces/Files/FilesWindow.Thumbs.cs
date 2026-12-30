using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Files.Model;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Mantle.App.Surfaces.Files;

/// The pictures of the files themselves, in large icons: only what is on screen is asked for, 60 ms after the scrolling
/// settles, in batches of 24 (Electron's thumbOf/pumpThumbs). Core keeps them on disk; here the decoded ones are held to
/// a fixed amount of memory, whatever their size.
internal sealed partial class FilesWindow
{
    const int ThumbMs = 60, ThumbBatch = 24;
    const double ThumbBytes = 64 * 1024 * 1024;
    /// Img null: this file has none, its kind's icon stays.
    sealed record Thumb(ImageSource? Img, double W, double H, bool Icon);
    readonly Dictionary<string, Thumb> _thumbs = new(StringComparer.Ordinal);
    readonly Queue<string> _thumbOrder = new();
    readonly HashSet<string> _thumbPend = new(StringComparer.Ordinal);
    readonly Dictionary<string, (string Path, long M, long S, int Px)> _thumbWant = new(StringComparer.Ordinal);
    DispatcherQueueTimer? _thumbT, _thumbAgainT;
    /// Asked for without an answer: left alone until the next round.
    readonly HashSet<string> _thumbLater = new(StringComparer.Ordinal);
    readonly FilesTries _thumbTries = new();
    bool _thumbWhySaid, _thumbHold, _thumbSoon;
    double _thumbWait;                                                      // ms before asking again after no answer: 5 s, then twice as long, 60 s at most

    int ThumbPx(double icon) => (int)Math.Clamp(Math.Round(icon * _scale), 16, 512);

    Border MakePic() => new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        CornerRadius = new CornerRadius(4), BorderBrush = B("LvBarHair"), Visibility = Visibility.Collapsed,
    };

    /// Draws the file's own picture when it is here, else asks for it; false leaves the icon.
    bool ShowPic(Row r, FileItem it, FilesTab t, double icon)
    {
        string path = t.PathOf(it);
        if (path.Length == 0 || FilesModel.IsVirtual(path)) return false;
        int px = ThumbPx(icon);
        string key = r.Key = FilesModel.ThumbKey(path, (long)it.M, (long)it.S, px);
        if (!_thumbs.TryGetValue(key, out var got))
        {
            if (!_thumbHold && !_thumbPend.Contains(key) && !_thumbLater.Contains(key))
            {
                _thumbWant[key] = (path, (long)it.M, (long)it.S, px);
                Again(_thumbT ??= Once(ThumbMs, PumpThumbs));
            }
            return false;
        }
        if (got.Img == null) return false;
        double fit = Math.Min(1 / _scale, icon / Math.Max(1, Math.Max(got.W, got.H)));     // a small picture is not blown up
        double w = Math.Max(1, got.W * fit), h = Math.Max(1, got.H * fit);
        var p = r.Pic!;
        p.Width = w; p.Height = h; p.Margin = new Thickness(0, 6 + (icon - h) / 2, 0, 0);
        p.BorderThickness = new Thickness(got.Icon ? 0 : 1);
        p.Background = new ImageBrush { ImageSource = got.Img, Stretch = Stretch.Uniform };
        p.Visibility = Visibility.Visible;
        if (_ctx.Test) AutomationProperties.SetItemStatus(r.Cell, got.Icon ? "icon" : "picture");
        return true;
    }

    void PumpThumbs()
    {
        if (_closing || _tabs.Count == 0 || _lay.Mode != "grid") { _thumbWant.Clear(); return; }
        var see = new HashSet<string>(_live.Values.Where(r => r.Key != null).Select(r => r.Key!), StringComparer.Ordinal);
        var want = _thumbWant.Where(w => see.Contains(w.Key)).ToArray();
        _thumbWant.Clear();
        foreach (var px in want.GroupBy(w => w.Value.Px))
            foreach (var some in px.Chunk(ThumbBatch)) _ = AskThumbs(some.Select(w => w.Key).ToArray(), some.Select(w => w.Value).ToArray(), px.Key);
    }

    /// No answer says nothing about the files themselves: their icons stay for now, and what is on screen is asked for again.
    void ThumbsLater()
    {
        if (_thumbSoon) return;
        _thumbSoon = true;
        _thumbWait = _thumbWait <= 0 ? 5000 : Math.Min(60000, _thumbWait * 2);
        _thumbAgainT ??= Once(_thumbWait, () =>
        {
            _thumbHold = _thumbSoon = false;
            _thumbLater.Clear();
            if (_tabs.Count == 0 || _lay.Mode != "grid") return;
            foreach (var row in _live.Values) if (row.Key != null && !_thumbs.ContainsKey(row.Key)) row.Gen = -1;
            if (!_held) FillRows();
        });
        _thumbAgainT.Interval = TimeSpan.FromMilliseconds(_thumbWait);
        Again(_thumbAgainT);
    }

    async Task AskThumbs(string[] keys, (string Path, long M, long S, int Px)[] files, int px)
    {
        foreach (string k in keys) _thumbPend.Add(k);
        var a = new JsonArray();
        foreach (var f in files) a.Add((JsonNode?)new JsonObject { ["path"] = f.Path, ["m"] = f.M, ["s"] = f.S });
        var r = await Call("thumbs", new JsonObject { ["items"] = a, ["px"] = px, ["mode"] = "thumb" });
        foreach (string k in keys) _thumbPend.Remove(k);
        if (_closing) return;
        if (!r.Ok || !r.Result.TryGetProperty("results", out var got) || got.ValueKind != JsonValueKind.Array)
        {
            if (!_thumbWhySaid) { _thumbWhySaid = true; Log("thumbnails: icons are drawn instead: " + (r.Error ?? "no answer")); }
            _thumbHold = true;
            ThumbsLater();
            return;
        }
        var rows = got.EnumerateArray().ToArray();
        var done = new HashSet<string>(StringComparer.Ordinal);
        bool later = false;
        for (int i = 0; i < keys.Length; i++)
        {
            var row = i < rows.Length ? rows[i] : default;
            if (Flag(row, "skipped")) { done.Add(keys[i]); continue; }       // left the screen while it waited; back on it, it is asked for again
            string? url = Str(row, "url");
            var img = await Decode(url);
            if (_closing) return;
            if (img != null) _thumbTries.Done(keys[i]);
            else if ((!string.IsNullOrEmpty(url) || i >= rows.Length || Flag(row, "again")) && _thumbTries.Again(keys[i])) { _thumbLater.Add(keys[i]); later = true; continue; }
            Keep(keys[i], img == null ? new Thumb(null, 0, 0, true)
                : new Thumb(img, Num(row, "w") is { } w and > 0 ? w : img.PixelWidth, Num(row, "h") is { } h and > 0 ? h : img.PixelHeight, Str(row, "kind") == "icon"));
            if (img != null) done.Add(keys[i]);
        }
        if (later) ThumbsLater(); else if (!_thumbSoon) _thumbWait = 0;
        if (done.Count == 0) return;
        foreach (var row in _live.Values) if (row.Key != null && done.Contains(row.Key)) row.Gen = -1;
        if (!_held) FillRows();

        void Keep(string k, Thumb t)
        {
            if (!_thumbs.ContainsKey(k)) _thumbOrder.Enqueue(k);
            _thumbs[k] = t;
            int most = (int)Math.Max(120, ThumbBytes / (px * (double)px * 4));
            while (_thumbs.Count > most && _thumbOrder.TryDequeue(out string? old)) _thumbs.Remove(old);
        }
    }

    /// A refresh asks again for the pictures that did not come.
    void ThumbsAnew()
    {
        _thumbTries.Clear();
        foreach (string k in _thumbs.Where(x => x.Value.Img == null).Select(x => x.Key).ToArray()) _thumbs.Remove(k);
    }

    /// Core's answer is a file it keeps, or the picture itself when it could not keep one.
    async Task<BitmapImage?> Decode(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        try
        {
            byte[] png = url.StartsWith("data:", StringComparison.Ordinal) ? Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])
                : await Task.Run(() => File.ReadAllBytes(new Uri(url).LocalPath));
            using var ms = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var w = new global::Windows.Storage.Streams.DataWriter(ms.GetOutputStreamAt(0))) { w.WriteBytes(png); await w.StoreAsync(); await w.FlushAsync(); w.DetachStream(); }
            ms.Seek(0);
            var bmp = Mantle.App.Shell.Diagnostics.MemoryMeter.Own("files", new BitmapImage());
            await bmp.SetSourceAsync(ms);
            return bmp;
        }
        catch (Exception e)
        {
            if (!_thumbWhySaid) { _thumbWhySaid = true; Log($"thumbnails: one did not decode ({e.GetType().Name}); its icon is drawn instead"); }
            return null;
        }
    }
}
