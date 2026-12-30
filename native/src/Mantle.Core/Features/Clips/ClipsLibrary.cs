using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Clips;

// lane rec-1221: the gallery's half of Clips: the list, thumbnails, trim, copy, share, delete and undo.
public sealed partial class ClipsEngine
{
    const string NotHere = "that is not a file in the Captures folder", StillRecording = "that clip is still recording";
    const string HelperGone = "Mantle's helper stopped before it finished";
    static readonly Regex Reencodable = new(@"fragmented|cannot be cut losslessly|chunk offsets|sample-to-chunk|too big to cut|single frame is bigger", RegexOptions.CultureInvariant);

    bool _galleryOpen;
    IDisposable? _watch, _debounce;
    int _watchGen;
    string? _watchWhy;

    Dictionary<string, ClipsMeta>? _meta;       // by ThumbKey
    readonly SemaphoreSlim _metaLock = new(1, 1);
    readonly Dictionary<string, (string Key, string Name)> _undo = new(StringComparer.Ordinal);
    int _undoN, _jobN;
    // a test and a live Mantle can share one sidecar's events: the job names must not
    readonly string _run = Guid.NewGuid().ToString("n")[..6];

    Task<IReadOnlyList<ClipsFile>> ListAsync()
    {
        string dir = Folder;
        return Task.Run(() => _w.Files.List(dir));
    }

    /// The clip's full path, or null for anything that is not one plain, listed file name.
    string? Full(string? name) =>
        string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || ClipsCore.KindOf(name) == null
            ? null : Path.Combine(Folder, name);

    // ---- the window ------------------------------------------------------------------------------------------------------------

    public CommandResult OpenGallery(string? name, bool fromPanel)
    {
        if (_w.Surface == null) return CommandResult.Fail("the Clips window is not in this version of Mantle yet");
        if (fromPanel) HidePanel("Open Clips");
        ClipsShown r = _w.Surface.OpenGallery();
        if (!r.Ok) {
            string why = $"the Clips window could not open ({r.Why ?? "its window could not be made"})";
            _w.Log("clips: " + why);
            return Bad(why);
        }
        bool made = !_galleryOpen;
        _galleryOpen = true;
        StartWatch();
        if (!string.IsNullOrEmpty(name)) _w.Push("focus", new JsonObject { ["name"] = name });
        return Good(new JsonObject { ["ok"] = true, ["made"] = made });
    }

    public void GalleryClosed()
    {
        if (!_galleryOpen) return;
        _galleryOpen = false;
        StopWatch();
        _w.Log("clips: the gallery closed (its window and page are gone)");
    }

    public CommandResult Window(string? op)
    {
        if (op is not ("close" or "min" or "max")) return Bad($"unknown window op \"{op}\"");
        if (_w.Surface == null || !_galleryOpen) return Bad("the Clips window is not open");
        if (_w.Test) return Good(new JsonObject { ["ok"] = true, ["dryRun"] = true, ["why"] = $"test mode: would {op} the window" });
        ClipsWindowReply r = _w.Surface.GalleryWindow(op);
        if (!r.Ok) return Bad(r.Why ?? "the window did not take it");
        return Good(new JsonObject { ["ok"] = true, ["maximized"] = r.Maximized });
    }

    public CommandResult OpenFolder()
    {
        string dir = Folder;
        if (_w.Test) {
            _w.Log("clips: would open the Captures folder (test: not opened)");
            return Good(new JsonObject { ["ok"] = true, ["dryRun"] = true, ["why"] = "test mode: would open the Captures folder" });
        }
        if (!Directory.Exists(dir)) return Bad("no Captures folder");
        string? why = _w.Open(dir);
        return why == null ? Good(new JsonObject { ["ok"] = true }) : Bad(why);
    }

    // ---- the folder watch: only while the gallery is open ------------------------------------------------------------------------

    void StartWatch()
    {
        if (_watch != null || _stopped || !_galleryOpen || _rest != null) return;
        int gen = ++_watchGen;
        try {
            _watch = _w.Files.Watch(Folder, () => _w.Clock.Post(() => { if (gen == _watchGen) FolderChanged(); }), why => _w.Clock.Post(() => WatchLost(gen, why)));
            _watchWhy = _watch == null ? "there is no Captures folder yet" : null;
        } catch (Exception e) when (IsFile(e) || e is ArgumentException) {
            _watch = null;
            _watchWhy = ClipsWords.Of(e);
            _w.Log($"clips: the Captures folder is not watched ({_watchWhy}); the list reloads when asked");
        }
    }

    void WatchLost(int gen, string why)
    {
        if (gen != _watchGen) return;
        StopWatch();
        _watchWhy = why;
        _w.Log($"clips: the Captures folder's watch ended ({why})");
        _w.Push("changed", new JsonObject());      // the page lists again, and list starts a new watch
    }

    void StopWatch()
    {
        _watchGen++;
        _watch?.Dispose(); _watch = null;
        _debounce?.Dispose(); _debounce = null;
        _changedAt = null;
    }

    long? _changedAt;      // the first change the page has not heard of

    /// One word to the page once the folder is quiet, and every 3 s while it is not: a recording being written is never quiet, and a
    /// screenshot taken during it would else stay out of the open gallery until the recording ends.
    void FolderChanged()
    {
        _changedAt ??= _w.Clock.NowMs;
        long left = Math.Clamp(_changedAt.Value + FolderLongestMs - _w.Clock.NowMs, 0, FolderDebounceMs);
        _debounce?.Dispose();
        _debounce = _w.Clock.Later(Ms((int)left), () => { _debounce = null; _changedAt = null; if (_galleryOpen) _w.Push("changed", new JsonObject()); });
    }

    // ---- the list ----------------------------------------------------------------------------------------------------------------

    public async Task<CommandResult> ListCommandAsync(string? filter)
    {
        StartWatch();
        IReadOnlyList<ClipsFile> files;
        try { files = await ListAsync().ConfigureAwait(true); }
        catch (Exception e) when (IsFile(e)) { return Bad($"{Unreadable} ({ClipsWords.Of(e)})", new JsonObject { ["folder"] = Folder }); }
        Dictionary<string, ClipsMeta> meta = await MetaAsync(files).ConfigureAwait(true);
        ClipsGallery g = ClipsCore.Gallery(files, meta, Now, filter, _on ? _file : null, Zone);
        var items = new JsonArray();
        foreach (ClipsItem i in g.Items) {
            string path = Path.Combine(Folder, i.Name);
            items.Add((JsonNode)new JsonObject {
                ["name"] = i.Name, ["kind"] = i.Kind, ["title"] = i.Title, ["at"] = i.At, ["size"] = i.Size, ["sizeWords"] = i.SizeWords, ["mtimeMs"] = i.MtimeMs,
                ["durationMs"] = i.DurationMs, ["width"] = i.Width, ["height"] = i.Height, ["growing"] = i.Growing, ["path"] = path, ["url"] = PictureSource.AddressOf(path),
            });
        }
        var groups = new JsonArray();
        foreach (ClipsGroup x in g.Groups) {
            var names = new JsonArray();
            foreach (ClipsItem i in x.Items) names.Add((JsonNode?)i.Name);
            groups.Add((JsonNode)new JsonObject { ["label"] = x.Label, ["names"] = names });
        }
        return Good(new JsonObject {
            ["ok"] = true, ["folder"] = Folder, ["items"] = items, ["groups"] = groups,
            ["counts"] = new JsonObject { ["all"] = g.All, ["video"] = g.Video, ["image"] = g.Image },
            ["recording"] = _on ? _file : null, ["watching"] = _watch != null, ["watchWhy"] = _galleryOpen ? _watchWhy : null,
        });
    }

    /// Length and picture size from each new clip's own index, kept in meta.json; keys no clip has any more are dropped.
    async Task<Dictionary<string, ClipsMeta>> MetaAsync(IReadOnlyList<ClipsFile> files)
    {
        await _metaLock.WaitAsync().ConfigureAwait(true);
        try {
            string file = Path.Combine(_w.ThumbDir, "meta.json"), dir = Folder;
            string? growing = _on ? _file : null;
            Dictionary<string, ClipsMeta>? had = _meta;
            var (byName, all, why) = await Task.Run(() => {
                Dictionary<string, ClipsMeta> old = had ?? ClipsMetaFile.Read(file);
                var next = new Dictionary<string, ClipsMeta>(StringComparer.Ordinal);
                var names = new Dictionary<string, ClipsMeta>(StringComparer.Ordinal);
                bool added = false;
                foreach (ClipsFile f in files) {
                    if (ClipsCore.ExtOf(f.Name) is not (".mp4" or ".mov") || ClipsCore.Same(f.Name, growing)) continue;   // a growing file has no index yet
                    string key = ClipsCore.ThumbKey(f.Name, f.Size, f.MtimeMs);
                    if (!old.TryGetValue(key, out ClipsMeta? m)) {
                        ClipsMp4Info i;
                        try { i = _w.Files.Info(Path.Combine(dir, f.Name)); }
                        catch (Exception e) when (IsFile(e) || e is ClipsMp4Exception) { continue; }        // tried again at the next list
                        m = new ClipsMeta(i.DurationMs, i.Width, i.Height);
                        added = true;
                    }
                    next[key] = m;
                    names[f.Name] = m;
                }
                string? failed = null;
                if (added || next.Count != old.Count)
                    try { ClipsMetaFile.Write(file, next); } catch (Exception e) when (IsFile(e)) { failed = ClipsWords.Of(e); }
                return (names, next, failed);
            }).ConfigureAwait(true);
            _meta = all;
            if (why != null) _w.Log($"clips: the clips' lengths could not be kept ({why}); they are read again next time");
            return byName;
        } finally { _metaLock.Release(); }
    }

    // ---- thumbnails ----------------------------------------------------------------------------------------------------------------

    public async Task<CommandResult> ThumbsAsync(IReadOnlyList<string> names)
    {
        var thumbs = new JsonObject();
        var whys = new JsonObject();
        foreach (string n in names.Distinct(StringComparer.Ordinal).Take(60)) {
            if (_stopped) break;
            var (path, why) = await ThumbAsync(n).ConfigureAwait(true);
            thumbs[n] = path;
            if (path == null) whys[n] = why;
        }
        return Good(new JsonObject { ["ok"] = true, ["thumbs"] = thumbs, ["whys"] = whys });
    }

    /// The clip's picture as a PNG file in the cache, made by the sidecar the first time.
    async Task<(string? Path, string? Why)> ThumbAsync(string name)
    {
        if (Full(name) is not { } src) return (null, NotHere);
        if (_on && ClipsCore.Same(name, _file)) return (null, "it is still recording");
        try {
            ClipsFile? st = await Task.Run(() => _w.Files.Stat(src)).ConfigureAwait(true);
            if (st == null) return (null, "the file is no longer there");
            string png = Path.Combine(_w.ThumbDir, ClipsCore.ThumbKey(st.Name, st.Size, st.MtimeMs));
            if (await Task.Run(() => File.Exists(png)).ConfigureAwait(true)) return (png, null);
            PlatformReply r = await _w.Platform.CallAsync("files.thumbs", new JsonObject { ["items"] = new JsonArray((JsonNode?)src), ["px"] = 320, ["mode"] = "thumb" }, Ms(12_000), _w.Stopping).ConfigureAwait(true);
            if (!r.Ok) return (null, r.Error ?? "Windows made no picture");
            if (Prop(r.Result, "results") is not { ValueKind: JsonValueKind.Array } a || a.GetArrayLength() == 0) return (null, "Windows made no picture");
            string? data = Str(a[0], "png");
            if (string.IsNullOrEmpty(data)) return (null, Str(a[0], "why") ?? "Windows has no picture for it");
            int comma = data.StartsWith("data:", StringComparison.Ordinal) ? data.IndexOf(',') + 1 : 0;
            byte[] bytes = Convert.FromBase64String(data[comma..]);
            await Task.Run(() => {
                Directory.CreateDirectory(_w.ThumbDir);
                string tmp = $"{png}.{Guid.NewGuid():n}.tmp";
                try { File.WriteAllBytes(tmp, bytes); File.Move(tmp, png, overwrite: true); }
                catch { try { File.Delete(tmp); } catch (Exception e) when (IsFile(e)) { } throw; }
            }).ConfigureAwait(true);
            return (png, null);
        } catch (FormatException) { return (null, "Windows' picture could not be read"); }
        catch (Exception e) when (IsFile(e)) { return (null, ClipsWords.Of(e)); }
    }

    // ---- trim ------------------------------------------------------------------------------------------------------------------------

    bool _trimming;

    public async Task<CommandResult> TrimAsync(string? name, double? start, double? end)
    {
        if (Full(name) is not { } src || ClipsCore.KindOf(name) != "video") return Bad(NotHere);
        if (_on && ClipsCore.Same(name, _file)) return Bad(StillRecording);
        if (start is not { } a || end is not { } b || !(a >= 0) || !(b > a) || b > int.MaxValue) return Bad("the part asked for is empty; nothing was changed");
        if (_trimming) return Bad("another trim is still running; nothing was changed");
        _trimming = true;
        try { return await TrimCoreAsync(name!, src, (long)Math.Round(a), (long)Math.Round(b)).ConfigureAwait(true); }
        finally { _trimming = false; }
    }

    async Task<CommandResult> TrimCoreAsync(string name, string src, long a, long b)
    {
        string dir = Folder, dst;
        long t0 = _w.Clock.NowMs, now = Now;
        try { dst = await Task.Run(() => ClipsCore.TrimName(name, a, b, n => _w.Files.Stat(Path.Combine(dir, n)) != null, now)).ConfigureAwait(true); }
        catch (Exception e) when (IsFile(e)) { return Bad($"{ClipsWords.Of(e)}; nothing was changed"); }
        string to = Path.Combine(dir, dst), refused;
        bool layout = false;
        try {
            ClipsMp4Cut c = await Task.Run(() => _w.Files.Cut(src, to, a, b, _w.Stopping)).ConfigureAwait(true);
            _w.Log($"clips: trimmed a copy without re-encoding ({ClipsCore.Clock(c.EndMs - c.StartMs)}, {ClipsCore.SizeWords(c.Bytes)}, {c.Ms} ms)");
            return Good(new JsonObject { ["ok"] = true, ["name"] = dst, ["lossless"] = true, ["startMs"] = c.StartMs, ["endMs"] = c.EndMs, ["ms"] = _w.Clock.NowMs - t0 });
        } catch (OperationCanceledException) { return Bad("Mantle Clips stopped; nothing was changed"); }
        catch (ClipsMp4Exception e) { refused = e.Message; layout = Reencodable.IsMatch(refused); }
        catch (Exception e) when (IsFile(e)) { refused = ClipsWords.Of(e); }
        if (!layout || ClipsCore.ExtOf(name) != ".mp4") return Bad($"{refused}; nothing was changed");

        // the file's layout cannot be cut as it is: Windows' own encoder writes the part anew
        _w.Log("clips: this clip cannot be cut as it is, so Windows re-encodes the part");
        string job = $"clips-enc-{_run}-{++_jobN}";
        _w.Push("encoding", new JsonObject { ["name"] = name, ["pct"] = 0 });
        Outcome o = await RunJobAsync("clips.reencode", new JsonObject { ["src"] = src, ["dst"] = to, ["startMs"] = a, ["endMs"] = b, ["job"] = job }, 8000, "clips.encoded", job,
            EncodeWaitMs, "the encoder said nothing for 30 min", ("clips.encoding", e => _w.Push("encoding", new JsonObject { ["name"] = name, ["pct"] = Num(e, "pct") ?? 0 }))).ConfigureAwait(true);
        string? why = o.Why ?? (Flag(o.Body, "ok") == true ? null : Str(o.Body, "why") ?? "the encoder gave no reason");
        if (why != null) {
            _w.Log($"clips: the re-encode failed ({why})");
            return Bad($"{refused}, and Windows could not re-encode it either ({why}); nothing was changed");
        }
        return Good(new JsonObject { ["ok"] = true, ["name"] = dst, ["lossless"] = false, ["reencoded"] = true, ["startMs"] = a, ["endMs"] = b, ["ms"] = _w.Clock.NowMs - t0, ["why"] = refused });
    }

    // ---- copy, share, delete, undo ------------------------------------------------------------------------------------------------------

    public async Task<CommandResult> CopyAsync(string? name)
    {
        if (Full(name) is not { } p) return Bad(NotHere);
        PlatformReply r = await _w.Platform.CallAsync("files.clip.set", new JsonObject { ["paths"] = new JsonArray((JsonNode?)p), ["op"] = "copy" }, Ms(4000), _w.Stopping).ConfigureAwait(true);
        return r.Ok ? Good(new JsonObject { ["ok"] = true }) : Bad(r.Error ?? "Windows did not take the file");
    }

    public async Task<CommandResult> ShareAsync(string? name)
    {
        if (Full(name) is not { } p) return Bad(NotHere);
        (int x, int y) = _w.Surface?.GalleryCentre() ?? (400, 300);
        PlatformReply r = await _w.Platform.CallAsync("clips.share", new JsonObject { ["path"] = p, ["x"] = x, ["y"] = y }, Ms(10_000), _w.Stopping).ConfigureAwait(true);
        return r.Ok ? Good(new JsonObject { ["ok"] = true }) : Bad(r.Error ?? "Windows gave no reason");
    }

    public async Task<CommandResult> DeleteAsync(string? name)
    {
        if (Full(name) is not { } p) return Bad(NotHere);
        if (_on && ClipsCore.Same(name, _file)) return Bad(StillRecording);
        if (_w.TestBin is { } bin) return await TestMoveAsync(p, Path.Combine(bin, name!), () => {
            string t = $"u{++_undoN}";
            _undo[t] = (Path.Combine(bin, name!), name!);
            return new JsonObject { ["ok"] = true, ["undo"] = t };
        }).ConfigureAwait(true);
        string job = $"clips-{_run}-{++_jobN}";
        Outcome o = await RunJobAsync("files.op", new JsonObject { ["op"] = "recycle", ["items"] = new JsonArray((JsonNode?)p), ["job"] = job, ["conflict"] = "ask" }, 8000,
            "files.opdone", job, OpDoneMs, "Windows did not say whether it went to the Recycle Bin").ConfigureAwait(true);
        if (JobWhy(o) is { } why) return Bad(why);
        string? key = Str(First(o.Body), "key");
        string? token = null;
        if (!string.IsNullOrEmpty(key)) {
            token = $"u{++_undoN}";
            _undo[token] = (key, name!);
            if (_undo.Count > 20) _undo.Remove(_undo.Keys.OrderBy(k => int.Parse(k[1..], System.Globalization.CultureInfo.InvariantCulture)).First());
        }
        return Good(new JsonObject { ["ok"] = true, ["undo"] = token });
    }

    /// A test Mantle's stand-in for the Recycle Bin: a move between two test folders. It never replaces a file.
    static async Task<CommandResult> TestMoveAsync(string from, string to, Func<JsonObject> done)
    {
        try {
            await Task.Run(() => { Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Move(from, to); }).ConfigureAwait(true);
            return Good(done());
        } catch (Exception e) when (IsFile(e)) { return Bad(ClipsWords.Of(e)); }
    }

    public const string NoUndo = "there is nothing to undo";

    public async Task<CommandResult> UndoAsync(string? token)
    {
        if (token == null || !_undo.Remove(token, out var was)) return Bad(NoUndo);
        if (_w.TestBin != null) {
            CommandResult back = await TestMoveAsync(was.Key, Path.Combine(Folder, was.Name), () => new JsonObject { ["ok"] = true, ["name"] = was.Name }).ConfigureAwait(true);
            if (!back.Ok && !_stopped) _undo[token] = was;
            return back;
        }
        string job = $"clips-undo-{_run}-{++_jobN}";
        Outcome o = await RunJobAsync("files.recycle.restore", new JsonObject { ["keys"] = new JsonArray((JsonNode?)was.Key), ["job"] = job }, 8000,
            "files.opdone", job, OpDoneMs, "Windows did not say whether it came back").ConfigureAwait(true);
        if (JobWhy(o) is { } why) {
            if (!_stopped) _undo[token] = was;          // it is still in the bin: Undo may be tried again
            return Bad(why);
        }
        return Good(new JsonObject { ["ok"] = true, ["name"] = was.Name });
    }

    static JsonElement First(JsonElement body) =>
        Prop(body, "results") is { ValueKind: JsonValueKind.Array } a && a.GetArrayLength() > 0 ? a[0] : default;

    /// Null = Windows says the one item went through.
    static string? JobWhy(Outcome o)
    {
        if (o.Why != null) return o.Why;
        JsonElement one = First(o.Body);
        if (one.ValueKind == JsonValueKind.Object && Flag(one, "ok") != false && Flag(o.Body, "aborted") != true) return null;
        string? why = Str(one, "why");
        if (string.IsNullOrEmpty(why)) why = Str(o.Body, "reason");
        return string.IsNullOrEmpty(why) ? "Windows gave no reason" : why;
    }

    /// A finished job: its event, or why there is none.
    readonly record struct Outcome(JsonElement Body, string? Why);

    /// <summary>Starts a job in the sidecar and waits for the event that ends it. It always ends: by the event, by the time
    /// limit, when the sidecar goes, or when Clips stops.</summary>
    async Task<Outcome> RunJobAsync(string verb, JsonObject args, int callMs, string ev, string job, int limitMs, string silent, (string Ev, Action<JsonElement> On)? progress = null)
    {
        var done = new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        IDisposable? limit = null;
        void Arm()
        {
            limit?.Dispose();
            limit = done.Task.IsCompleted ? null : _w.Clock.Later(Ms(limitMs), () => done.TrySetResult(new Outcome(default, silent)));
        }
        // subscribed before the call: a quick job can end before its reply is read
        using IDisposable a = _w.Platform.On(ev, e => { if (Str(e.Body, "job") == job) done.TrySetResult(new Outcome(e.Body.Clone(), null)); });
        using IDisposable? b = progress is { } p ? _w.Platform.On(p.Ev, e => {
            if (done.Task.IsCompleted || Str(e.Body, "job") != job) return;
            Arm();                                                      // still talking
            p.On(e.Body);
        }) : null;
        using IDisposable c = _w.Platform.OnStatus(s => { if (s.State == PlatformState.Down) done.TrySetResult(new Outcome(default, HelperGone)); });
        using CancellationTokenRegistration d = _w.Stopping.Register(() => done.TrySetResult(new Outcome(default, "Mantle Clips stopped")));
        try {
            PlatformReply r = await _w.Platform.CallAsync(verb, args, Ms(callMs), _w.Stopping).ConfigureAwait(true);
            if (!r.Ok) return new Outcome(default, r.Error ?? "Windows gave no reason");
            Arm();
            return await done.Task.ConfigureAwait(true);
        } finally { limit?.Dispose(); }
    }
}
