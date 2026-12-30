// FilesFeature.Thumbs.cs - thumbnails and big icons: asked of the Windows helper in batches, newest first, and kept as PNG
// files under the data folder. Port of files.js thumbs, pumpThumbs and pruneThumbs (:1010-1128).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;
using static Mantle.Core.Features.Files.FilesArgs;

namespace Mantle.Core.Features.Files;

public sealed partial class FilesFeature
{
    public const string ThumbsFolder = "files-thumbs", ScrolledAway = "skipped: scrolled away";
    internal const int ThumbBatch = 24, ThumbQueueMax = 12, ThumbCalls = 2, ThumbAsk = 240, ThumbMissMax = 5000, ThumbPruneAt = 6000, ThumbKeep = 4000, ThumbPruneEvery = 500;

    sealed class ThumbItem
    {
        public required string Path, Key;
        public required JsonNode? Asked;                           // the path as the window wrote it: how it finds its row again
        public JsonObject? Row;
    }
    sealed class ThumbJob
    {
        public required List<ThumbItem> Items;
        public required int Px;
        public required string Mode;
        public readonly TaskCompletionSource Done = new();
    }
    readonly List<ThumbJob> _thumbQ = new();                       // oldest first
    readonly Dictionary<string, string> _thumbMiss = new(StringComparer.Ordinal);
    int _thumbRunning, _thumbWrites;
    bool _pruning, _thumbDiskSaid;
    string? ThumbDir => _h.DataRoot == null ? null : Path.Combine(_h.DataRoot, ThumbsFolder);

    internal static string ThumbKey(string path, double m, double s, int px, string mode) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
        FormattableString.Invariant($"{path.ToLowerInvariant()}|{m}|{s}|{px}|{mode}")))).ToLowerInvariant();

    static JsonObject ThumbRow(ThumbItem x, string? url, string? kind, string? why) => new() { ["path"] = x.Asked?.DeepClone(), ["url"] = url, ["kind"] = kind, ["why"] = why };
    /// None this time, for a reason that says nothing about the file: the window asks again.
    static JsonObject ThumbAgain(ThumbItem x, string why) { var o = ThumbRow(x, null, null, why); o["again"] = true; return o; }

    void ThumbCommands()
    {
        Cmd("thumbs", async (a, _) =>
        {
            int px = Num(a, "px") is { } n && n != 0 ? (int)Math.Clamp(n, 16, 512) : 96;
            string mode = Str(a, "mode") == "icon" ? "icon" : "thumb";
            var all = new List<ThumbItem>();
            if (Get(a, "items", out var v) && v.ValueKind == JsonValueKind.Array)
                foreach (var it in v.EnumerateArray().Take(ThumbAsk))
                {
                    string? p = FilesPaths.Real(Str(it, "path"));
                    var x = new ThumbItem { Path = p ?? "", Key = p == null ? "" : ThumbKey(p, Num(it, "m") ?? 0, Num(it, "s") ?? 0, px, mode), Asked = Node(it, "path") };
                    if (p == null) x.Row = ThumbRow(x, null, null, "not a file");
                    else if (_thumbMiss.TryGetValue(x.Key, out string? why)) x.Row = ThumbRow(x, null, null, why);
                    all.Add(x);
                }
            var need = all.Where(x => x.Row == null).ToList();
            if (ThumbDir is { } dir && need.Count > 0)
            {
                await Task.Run(() =>
                {
                    foreach (var x in need)
                        foreach (string k in new[] { "t", "i" })
                            if (File.Exists(Path.Combine(dir, $"{x.Key}.{k}.png"))) { x.Row = ThumbRow(x, Url(dir, x.Key, k), k == "t" ? "thumb" : "icon", null); break; }
                }).ConfigureAwait(true);
                need = need.Where(x => x.Row == null).ToList();
            }
            if (_stopped) return No(StoppedWords);
            var jobs = need.Chunk(ThumbBatch).Select(c => new ThumbJob { Items = c.ToList(), Px = px, Mode = mode }).ToArray();
            _thumbQ.AddRange(jobs);
            while (_thumbQ.Count > ThumbQueueMax)
            {
                var old = _thumbQ[0];
                _thumbQ.RemoveAt(0);
                foreach (var x in old.Items) { x.Row = ThumbRow(x, null, null, ScrolledAway); x.Row["skipped"] = true; }
                old.Done.TrySetResult();
            }
            PumpThumbs();
            await Task.WhenAll(jobs.Select(j => j.Done.Task)).ConfigureAwait(true);
            var rows = new JsonArray();
            foreach (var x in all) rows.Add((JsonNode?)x.Row);
            return Yes(new JsonObject { ["results"] = rows });
        });
        if (ThumbDir != null) _clock.Later(TimeSpan.FromSeconds(60), () => { if (!_stopped) _ = PruneThumbsAsync(); });
    }
    static string Url(string dir, string key, string k) => PictureSource.AddressOf(Path.Combine(dir, $"{key}.{k}.png"));

    /// Nothing waits for an answer that will not come: what was still queued ends with the reason.
    void StopThumbs()
    {
        foreach (var j in _thumbQ)
        {
            foreach (var x in j.Items) x.Row = ThumbRow(x, null, null, StoppedWords);
            j.Done.TrySetResult();
        }
        _thumbQ.Clear();
    }

    void PumpThumbs()
    {
        while (_thumbRunning < ThumbCalls && _thumbQ.Count > 0 && !_stopped)
        {
            var j = _thumbQ[^1];                                   // newest first: what is on screen now
            _thumbQ.RemoveAt(_thumbQ.Count - 1);
            _thumbRunning++;
            _ = RunThumbsAsync(j);
        }
    }

    async Task RunThumbsAsync(ThumbJob j)
    {
        try
        {
            var items = new JsonArray();
            foreach (var x in j.Items) items.Add((JsonNode?)new JsonObject { ["path"] = x.Path });
            var r = await Send("files.thumbs", new JsonObject { ["items"] = items, ["px"] = j.Px, ["mode"] = j.Mode }, 20000).ConfigureAwait(true);
            var got = r.Ok ? Rows(r.Result, "results").ToArray() : Array.Empty<JsonElement>();
            string? dir = ThumbDir;
            var made = await Task.Run(() => j.Items.Select((x, i) => i < got.Length && Str(got[i], "png") is { Length: > 0 } b64 ? SavePng(dir, x.Key, Str(got[i], "kind") == "icon" ? "i" : "t", b64) : default).ToArray()).ConfigureAwait(true);
            for (int i = 0; i < j.Items.Count; i++)
            {
                var x = j.Items[i];
                if (!r.Ok) { x.Row = ThumbAgain(x, r.Error ?? "the thumbnail request failed"); continue; }
                if (i >= got.Length) { x.Row = ThumbAgain(x, "no answer for it"); continue; }
                if (made[i].Url is { } url)
                {
                    x.Row = ThumbRow(x, url, Str(got[i], "kind") ?? "thumb", null);
                    x.Row["w"] = Node(got[i], "w"); x.Row["h"] = Node(got[i], "h");
                    if (made[i].Why is { } bad) { if (!_thumbDiskSaid) { _thumbDiskSaid = true; _ctx.Log($"thumbnail cache: could not be written ({bad}); thumbnails are made again each time"); } }
                    else if (dir != null) _thumbWrites++;
                    continue;
                }
                string why = Str(got[i], "why") ?? "no thumbnail";
                if (Passing(why)) { x.Row = ThumbAgain(x, why); continue; }
                x.Row = ThumbRow(x, null, null, why);
                if (_thumbMiss.Count >= ThumbMissMax) _thumbMiss.Clear();
                _thumbMiss[x.Key] = why;
            }
            if (_thumbWrites >= ThumbPruneEvery) { _thumbWrites = 0; _ = PruneThumbsAsync(); }
        }
        catch (Exception e)
        {
            _ctx.Log($"thumbnails: failed ({e.GetType().Name} 0x{e.HResult:x8})");
            foreach (var x in j.Items) x.Row ??= ThumbAgain(x, "the thumbnail request failed");
        }
        finally
        {
            _thumbRunning--;
            j.Done.TrySetResult();
            PumpThumbs();
        }
    }
    /// Reasons that can be different the next time: asked again, not remembered.
    static bool Passing(string why) => why == "cancelled" || why.StartsWith("over the ", StringComparison.Ordinal) || why.StartsWith("the thumbnail provider did not answer", StringComparison.Ordinal);

    /// The PNG as a file beside the settings; when that cannot be written, as a data URL and why.
    static (string? Url, string? Why) SavePng(string? dir, string key, string k, string b64)
    {
        byte[] png;
        try { png = Convert.FromBase64String(b64); } catch (FormatException) { return default; }
        string data = "data:image/png;base64," + b64;
        if (dir == null) return (data, null);
        string to = Path.Combine(dir, $"{key}.{k}.png"), tmp = $"{to}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(tmp, png);
            File.Move(tmp, to, overwrite: true);
            return (Url(dir, key, k), null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return (data, FilesWords.Of(e));
        }
    }

    internal async Task PruneThumbsAsync(int at = ThumbPruneAt, int keep = ThumbKeep)
    {
        if (ThumbDir is not { } dir || _pruning) return;
        _pruning = true;
        try
        {
            var (gone, kept) = await Task.Run(() =>
            {
                var d = new DirectoryInfo(dir);
                if (!d.Exists) return (-1, 0);
                var files = d.GetFiles("*.png");                   // only what this feature writes there
                if (files.Length < at) return (-1, 0);
                int n = 0;
                foreach (var f in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep))
                    try { f.Delete(); n++; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return (n, files.Length - n);
            }).ConfigureAwait(true);
            if (gone >= 0) _ctx.Log($"thumbnail cache: {gone} old thumbnails removed, {kept} kept");
        }
        catch (Exception e) { _ctx.Log($"thumbnail cache prune failed ({e.GetType().Name})"); }
        finally { _pruning = false; }
    }
}
