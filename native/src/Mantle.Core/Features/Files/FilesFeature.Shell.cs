// FilesFeature.Shell.cs - search, ZIP files, previews, other apps (open with, terminal), the path on the clipboard,
// checksums and what a drag carries. Port of files.js :880-1010, :1130-1270 and :1457-1480. Everything that reads the
// disk here runs off the host thread and comes back to it through the clock.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Files.Menu;
using Mantle.Core.Features.Player;
using Mantle.Core.Features.Tray;
using Mantle.Core.Features.WindowList;
using static Mantle.Core.Features.Files.FilesArgs;

namespace Mantle.Core.Features.Files;

public sealed partial class FilesFeature
{
    public const string NoPlayer = "this version of Mantle has no player yet; pick another app";
    const string PlayerHandler = "mantle:player";
    static bool Plays(string p) => PlayerFeature.Current is { Ready: true } && PlayerFormats.KindOf(p) is PlayerFormats.Video or PlayerFormats.Audio;

    FilesMenuHelper? _menus;
    FilesMenuHelper Menus() => _menus ??= new FilesMenuHelper(_clock, _h.Menus ?? ((_, _) => throw new InvalidOperationException("no helper")),
        _h.Admin ?? (() => Environment.IsPrivilegedProcess), _ctx.Log);

    void ShellCommands()
    {
        ThumbCommands();
        Cmd("search", SearchAsync);
        Cmd("zip", ZipAsync);
        Cmd("unzip", UnzipAsync);
        Cmd("preview", async (a, _) => FilesPaths.Real(Str(a, "path")) is { } p
            ? Yes(await Task.Run(() => FilesPreview.Of(p)).ConfigureAwait(true))
            : Yes(new JsonObject { ["kind"] = "none", ["why"] = FilesPreview.Nothing }));

        Cmd("handlers", async (a, _) =>
        {
            if (FilesPaths.Real(Str(a, "path")) is not { } p) return No("no file given");
            var r = await Send("files.handlers", new JsonObject { ["path"] = p }, 6000).ConfigureAwait(true);
            string? why = r.Ok ? null : $"the apps for it could not be read: {r.Error}";
            var own = Plays(p);
            if (!own && why is not null) return No(why);
            // a video or song lists Mantle Player first while it can open one; Windows' own list follows, or why there is none
            var o = r.Ok && Node(r.Result) is JsonObject read ? read : new JsonObject();
            var apps = new JsonArray();
            if (own) apps.Add((JsonNode?)new JsonObject { ["name"] = PlayerFeature.Label, ["handler"] = PlayerHandler, ["icon"] = StandIns.IconOf(StandIns.Player).Icon });
            foreach (var h in (o["handlers"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (h["handler"]?.ToString() == PlayerHandler) continue;
                var app = (JsonObject)h.DeepClone();
                // the helper gives the picture's bytes alone
                if (app["icon"]?.ToString() is { Length: > 0 } pic && !pic.StartsWith("data:", StringComparison.Ordinal)) app["icon"] = "data:image/png;base64," + pic;
                apps.Add((JsonNode?)app);
            }
            o["handlers"] = apps;
            if (why is not null) o["reason"] = why;
            return Yes(o);
        });
        Cmd("openwith", async (a, w) =>
        {
            if (FilesPaths.Real(Str(a, "path")) is not { } p) return No("no file given");
            if (Str(a, "handler") is not { Length: > 0 and <= 512 } h) return No("pick an app from the list");
            if (h == PlayerHandler)
                return !Plays(p) ? No(NoPlayer) : await PlayerFeature.Current!.OpenAsync([p], "Mantle Files").ConfigureAwait(true) is { Ok: false } no ? No(no.Error ?? NoPlayer) : Yes();
            if (_test) return DryRun("test mode: would open it with that app");
            var r = await Send("files.openwith", new JsonObject { ["path"] = p, ["handler"] = h, ["owner"] = w.Hwnd }, 8000).ConfigureAwait(true);
            return r.Ok ? Yes() : No($"that app did not open it: {r.Error}");
        });
        Cmd("openwithdialog", async (a, w) =>
        {
            if (FilesPaths.Real(Str(a, "path")) is not { } p) return No("no file given");
            if (_test) return DryRun("test mode: would show Windows' Open with dialog");
            var r = await Send("files.openwithdialog", new JsonObject { ["path"] = p, ["owner"] = w.Hwnd }, 8000).ConfigureAwait(true);
            return r.Ok ? Yes() : No($"the Open with dialog did not open: {r.Error}");
        });
        // Other programs' menu commands ("More"): their code runs in a helper process of its own, never in Mantle (Menu/).
        Cmd("verbs", async (a, _) =>
        {
            var (paths, why) = FilesOps.PathList(a, "paths", MaxShellItems);
            if (paths == null) return No(why!);
            var (token, all, no) = await Menus().ListAsync(paths).ConfigureAwait(true);
            return no != null ? No(no) : Yes(new JsonObject { ["token"] = token, ["verbs"] = FilesMenu.Json(all) });
        });
        Cmd("verb", async (a, w) =>
        {
            if (Str(a, "token") is not { Length: > 0 and <= 64 } token || !a.TryGetProperty("cmd", out var n) || n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out int cmd)) return No(FilesMenu.Stale);
            if (_test) { if (!Menus().Has(token, cmd)) return No(FilesMenu.Stale); Menus().Closed(token); return DryRun("test mode: would run that app's command"); }
            _ = long.TryParse(w.Hwnd, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long near);
            return await Menus().RunAsync(token, cmd, near).ConfigureAwait(true) is { } why ? No(why) : Yes();
        });
        Cmd("verbsclosed", (a, _) => { if (Str(a, "token") is { Length: > 0 and <= 64 } token) _menus?.Closed(token); return V(Yes()); });

        Cmd("copypath", async (a, _) =>
        {
            var (paths, why) = FilesOps.PathList(a, "paths");
            if (paths == null) return No(why!);
            string text = string.Join("\r\n", paths.Select(p => $"\"{p}\""));
            var o = new JsonObject { ["text"] = text };
            if (_test) return DryRun("test mode: would copy it to the clipboard", o);
            var copy = _h.CopyText ?? Win32TrayIcon.CopyText;
            string? err = await Task.Run(() => copy(text)).ConfigureAwait(true);
            return err == null ? Yes(o) : No($"the clipboard could not be written ({err})");
        });
        Cmd("drag", async (a, _) =>
        {
            var (paths, why) = FilesOps.PathList(a, "paths", MaxShellItems);
            if (paths == null) return No(why == "nothing selected" ? "nothing to drag" : why!);
            var there = await LookAsync(paths.ToArray()).ConfigureAwait(true);
            if (there == null) return No($"these items could not be checked: {FilesWords.NoAnswer}");
            if (!paths.All(there.ContainsKey)) return No("an item is no longer there; press F5 to refresh");
            var o = new JsonObject { ["count"] = paths.Count, ["paths"] = PathsJson(paths) };
            return _test ? DryRun("test mode: an OS drag would start here", o) : Yes(o);
        });
        Cmd("terminal", TerminalAsync);
        Cmd("hash", HashAsync);
    }

    // ---- search -----------------------------------------------------------------------------------------------------

    /// <summary>By name in the helper; by name and contents here. Both answer with files.found events for the tab.</summary>
    async ValueTask<CommandResult> SearchAsync(JsonElement a, Win w)
    {
        if (FilesPaths.Real(Str(a, "path")) is not { } p) return No("search works inside a real folder");
        string q = (Str(a, "query") ?? "").Trim();
        if (q.Length == 0) return No("type something to search for");
        if (q.Length > QueryMax || q.Any(char.IsControl)) return No("search for something shorter (260 characters at most)");
        var j = AddJob("search", w, TabId(a), p);
        if (!Is(a, "contents"))
        {
            var r = await Send("files.search", new JsonObject { ["path"] = p, ["query"] = q, ["job"] = j.Id, ["max"] = SearchMax }, 6000).ConfigureAwait(true);
            if (r.Ok) return Yes(new JsonObject { ["job"] = j.Id });
            _jobs.Remove(j.Id);
            if (r.Outcome == Mantle.Core.Platform.PlatformOutcome.TimedOut) _ = Send("files.cancel", new JsonObject { ["job"] = j.Id }, 3000);     // it may be running all the same
            return No($"the search did not start: {r.Error}");
        }
        var own = j.Own = new CancellationTokenSource();
        JsonObject Found(JsonArray items, bool done) => new() { ["tab"] = j.Tab?.DeepClone(), ["job"] = j.Id, ["items"] = items, ["done"] = done, ["contents"] = true };
        void Say(Func<JsonObject> make, bool last) => _clock.Post(() =>
        {
            if (_stopped || own.IsCancellationRequested || !_jobs.ContainsKey(j.Id)) { if (last) _jobs.Remove(j.Id); return; }
            if (last) _jobs.Remove(j.Id);
            Push(j.Win, "files.found", make());
        });
        _ = Task.Run(() =>
        {
            long t0 = Environment.TickCount64;
            try
            {
                var s = FilesGrep.Search(p, q, hits =>
                {
                    var rows = new JsonArray();
                    foreach (var h in hits)
                        rows.Add((JsonNode?)new JsonObject
                        {
                            ["n"] = h.Name, ["d"] = h.Dir ? 1 : 0, ["s"] = h.Size, ["m"] = h.Modified, ["c"] = h.Created, ["a"] = h.Dir ? 16 : 32, ["p"] = h.Path,
                            ["hit"] = h.Content ? "content" : "name", ["snip"] = h.Snip,
                        });
                    Say(() => Found(rows, false), false);
                }, own.Token, SearchMax);
                Say(() =>
                {
                    var o = Found(new JsonArray(), true);
                    o["count"] = s.Count; o["ms"] = s.Ms; o["capped"] = s.Capped; o["denied"] = s.Denied; o["skipped"] = s.Skipped; o["read"] = s.Read;
                    _ctx.Log($"search in contents: {s.Count} found, {s.Read} files read in {s.Ms} ms{(s.Capped ? " (capped)" : "")}");
                    return o;
                }, true);
            }
            catch (OperationCanceledException) { _clock.Post(() => _jobs.Remove(j.Id)); }
            catch (Exception e)
            {
                Say(() =>
                {
                    var o = Found(new JsonArray(), true);
                    o["count"] = 0; o["ms"] = Environment.TickCount64 - t0; o["error"] = $"the search stopped: {(e is FilesStopException own ? own.Message : FilesWords.Of(e))}";
                    return o;
                }, true);
            }
        });
        return Yes(new JsonObject { ["job"] = j.Id, ["contents"] = true });
    }

    // ---- ZIP files --------------------------------------------------------------------------------------------------

    /// <summary>A place that is free now, off the host thread: the name given, or it with (2), (3) and so on. The writer never
    /// overwrites either way, so what appears in between makes it fail, not disappear.</summary>
    async Task<(string? Path, string? Why)> FreeAsync(string dir, string name, bool folder)
    {
        var disk = _disk;
        var look = Task.Run(() => FilesZip.Free(name, n => disk.Kind(FilesPaths.Join(dir, n)) != FilesPaths.Kind.Gone, folder));
        await Task.WhenAny(look, Task.Delay(TimeSpan.FromMilliseconds(ThereWaitMs), _clock.Time)).ConfigureAwait(true);
        return look.IsCompletedSuccessfully ? (FilesPaths.Join(dir, look.Result), null) : (null, $"the folder could not be checked: {FilesWords.NoAnswer}");
    }

    async ValueTask<CommandResult> ZipAsync(JsonElement a, Win w)
    {
        var (items, why) = FilesOps.PathList(a, "items");
        if (items == null) return No(why == "nothing selected" ? "nothing selected to compress" : why!);
        string? dest;
        if (Get(a, "dest", out var given) && given.ValueKind != JsonValueKind.Null)
        {
            (dest, why) = FilesOps.OnePath(Str(a, "dest"), "that is not a place a ZIP file can be saved");
            if (dest == null) return No(why!);
            if (FilesPaths.Parent(dest) == null) return No("that is not a place a ZIP file can be saved");
            var there = await LookAsync(new[] { dest }).ConfigureAwait(true);
            if (there == null) return No($"the folder could not be checked: {FilesWords.NoAnswer}");
            if (there.Count > 0) return No("a file with that name is already there");
        }
        else
        {
            string first = items[0];
            if (FilesPaths.Parent(first) is not { } dir) return No("a whole drive cannot be compressed; pick folders in it");
            string name = FilesPaths.Name(first);
            if (items.Count == 1)
            {
                var kind = await LookAsync(new[] { first }).ConfigureAwait(true);
                if (kind == null) return No($"it could not be read: {FilesWords.NoAnswer}");
                if (kind.TryGetValue(first, out var k) && k == FilesPaths.Kind.File && name.LastIndexOf('.') is > 0 and var dot) name = name[..dot];
            }
            (dest, why) = await FreeAsync(dir, (items.Count > 1 ? "Archive" : name) + ".zip", folder: false).ConfigureAwait(true);
            if (dest == null) return No(why!);
        }
        if (Guard(items.Append(dest)) is { } no) return Refused(no);
        return Pack(w, "zip", items[0], dest, (progress, stop) =>
        {
            var z = FilesZip.Zip(items, dest, progress, stop);
            var o = new JsonObject { ["ok"] = true, ["results"] = new JsonArray((JsonNode?)new JsonObject { ["src"] = items[0], ["dst"] = dest, ["ok"] = true }) };
            if (z.Links > 0) o["note"] = $"{z.Links} {(z.Links == 1 ? "link was" : "links were")} left out; a ZIP file holds files and folders, not links";
            return o;
        }, items);
    }

    async ValueTask<CommandResult> UnzipAsync(JsonElement a, Win w)
    {
        var (zip, why) = FilesOps.OnePath(Str(a, "path"), "no zip file given");
        if (zip == null) return No(why!);
        string? dest;
        if (Get(a, "dest", out var given) && given.ValueKind != JsonValueKind.Null)
        {
            (dest, why) = FilesOps.OnePath(Str(a, "dest"), "that is not a folder Mantle Files can extract into");
            if (dest == null) return No(why!);
            var there = await LookAsync(new[] { dest }).ConfigureAwait(true);
            if (there == null) return No($"the folder could not be checked: {FilesWords.NoAnswer}");
            if (there.Count > 0) return No("the destination folder already exists; extract into a new folder");
        }
        else
        {
            if (FilesPaths.Parent(zip) is not { } dir) return No("no zip file given");
            string name = Regex.Replace(FilesPaths.Name(zip), @"\.zip\z", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).TrimEnd('.', ' ');
            (dest, why) = await FreeAsync(dir, name.Length == 0 ? "Extracted" : name, folder: true).ConfigureAwait(true);
            if (dest == null) return No(why!);
        }
        if (Guard(new[] { zip, dest }) is { } no) return Refused(no);
        return Pack(w, "unzip", zip, dest, (progress, stop) =>
        {
            var z = FilesZip.Unzip(zip, dest, progress, stop);
            var rows = new JsonArray((JsonNode?)new JsonObject { ["src"] = zip, ["dst"] = dest, ["ok"] = true });
            foreach (var f in z.Failed) rows.Add((JsonNode?)new JsonObject { ["src"] = zip, ["ok"] = false, ["why"] = $"{f.Name}: {f.Why}" });
            return new JsonObject
            {
                ["ok"] = z.Failed.Count == 0, ["results"] = rows,
                ["reason"] = z.Failed.Count == 0 ? null : $"{z.Failed.Count} of {z.Files + z.Failed.Count} entries could not be extracted",
            };
        }, new[] { zip });
    }

    /// <summary>Runs one ZIP job off the host thread, with the same events as a copy: files.progress about ten times a second,
    /// then files.opdone, whose undo puts what was made in the Recycle Bin.</summary>
    CommandResult Pack(Win w, string op, string src, string dest, Func<Action<FilesZip.Progress>, CancellationToken, JsonObject> work, IReadOnlyList<string> items)
    {
        var j = NewOp(w, op);
        j.Op!.Dirs.Add(FilesPaths.Parent(dest)!);
        var own = j.Own = new CancellationTokenSource();
        long last = 0;
        JsonObject Bad(string reason, string why, bool aborted)
        {
            var rows = new JsonArray();
            foreach (string p in items) rows.Add((JsonNode?)new JsonObject { ["src"] = p, ["ok"] = false, ["why"] = why });
            return new JsonObject { ["ok"] = false, ["aborted"] = aborted, ["reason"] = reason, ["results"] = rows };
        }
        _ = Task.Run(() =>
        {
            JsonObject end;
            try
            {
                end = work(p =>
                {
                    long now = Environment.TickCount64;
                    if (now - last < 100) return;
                    last = now;
                    _clock.Post(() =>
                    {
                        if (!_stopped && _jobs.ContainsKey(j.Id)) Push(j.Win, "files.progress", new JsonObject
                        {
                            ["job"] = j.Id, ["op"] = op, ["done"] = p.Done, ["total"] = p.Total, ["items"] = p.Items, ["itemsTotal"] = p.ItemsTotal, ["item"] = p.Item,
                        });
                    });
                }, own.Token);
            }
            catch (OperationCanceledException) { end = Bad("cancelled", "cancelled", true); }
            catch (Exception e)
            {
                string why = e is FilesStopException said ? said.Message : FilesWords.Of(e);
                end = Bad($"the {FilesOps.Label(op)} did not finish: {why}", why, false);
            }
            _clock.Post(() => { if (!_stopped) OpDone(j, El(end)); });
        });
        return Yes(new JsonObject { ["job"] = j.Id, ["dest"] = dest });
    }

    // ---- terminal and checksum --------------------------------------------------------------------------------------

    /// <summary>The folder is only ever the working directory, never on the command line, so no name in it can become a command.</summary>
    async ValueTask<CommandResult> TerminalAsync(JsonElement a, Win w)
    {
        if (FilesPaths.Real(Str(a, "path")) is not { } p) return No("a terminal opens in a real folder");
        var there = await LookAsync(new[] { p }).ConfigureAwait(true);
        if (there == null) return No($"that folder cannot be opened: {FilesWords.NoAnswer}");
        if (!there.TryGetValue(p, out var k)) return No($"that folder cannot be opened: {FilesWords.Gone}");
        if (k == FilesPaths.Kind.Unreachable) return No($"that folder cannot be opened: {FilesWords.Unreachable}");
        if (k != FilesPaths.Kind.Dir) return No("that is not a folder");
        string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        bool useWt = File.Exists(wt);
        string app = useWt ? "Windows Terminal" : "PowerShell";
        string exe = useWt ? wt : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        string[] args = useWt ? new[] { "-d", "." } : new[] { "-NoExit", "-NoLogo" };
        if (_test) return DryRun($"test mode: would open {app} in this folder", new JsonObject { ["app"] = app });
        var start = _h.StartApp ?? StartIn;
        string? err = await Task.Run(() => start(exe, args, p)).ConfigureAwait(true);
        return err == null ? Yes(new JsonObject { ["app"] = app }) : No($"{app} did not start: {err}");
    }
    static string? StartIn(string exe, IReadOnlyList<string> args, string dir)
    {
        try
        {
            var i = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir };
            foreach (string x in args) i.ArgumentList.Add(x);
            using var _ = Process.Start(i);
            return null;
        }
        catch (Exception e) { return FilesWords.Of(e); }
    }

    /// <summary>One checksum at a time for a window: a new ask, or closing the window, stops the one that runs.</summary>
    async ValueTask<CommandResult> HashAsync(JsonElement a, Win w)
    {
        string? algo = !Get(a, "algo", out var v) || v.ValueKind == JsonValueKind.Null ? "sha256" : Str(a, "algo")?.ToLowerInvariant();
        HashAlgorithmName? name = algo switch { "sha256" => HashAlgorithmName.SHA256, "sha1" => HashAlgorithmName.SHA1, "sha512" => HashAlgorithmName.SHA512, "md5" => HashAlgorithmName.MD5, _ => null };
        if (name is not { } alg) return No("the checksum must be SHA-256, SHA-1, SHA-512 or MD5");
        if (FilesPaths.Real(Str(a, "path")) is not { } p) return No("no file given");
        foreach (var old in _jobs.Values.Where(x => x.Kind == "hash" && x.Win == w.Key).ToArray()) { _jobs.Remove(old.Id); old.Own!.Cancel(); }
        var j = AddJob("hash", w, null, p);
        var stop = (j.Own = new CancellationTokenSource()).Token;
        var r = await Task.Run(() =>
        {
            long t0 = Environment.TickCount64, bytes = 0;
            try { if ((File.GetAttributes(p) & FileAttributes.Directory) != 0) return No("a folder has no checksum: pick a file"); }
            catch (Exception e) { return No($"the file cannot be read: {FilesWords.Of(e)}"); }
            try
            {
                using var h = IncrementalHash.CreateHash(alg);
                using var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
                byte[] b = new byte[1 << 20];
                for (int n; (n = f.Read(b)) > 0;)
                {
                    if (stop.IsCancellationRequested) break;
                    h.AppendData(b, 0, n);
                    bytes += n;
                }
                if (stop.IsCancellationRequested) return No("the checksum was stopped", new JsonObject { ["cancelled"] = true });
                return Yes(new JsonObject { ["algo"] = algo, ["hex"] = Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant(), ["bytes"] = bytes, ["ms"] = Environment.TickCount64 - t0 });
            }
            catch (Exception e) { return No($"the file could not be read: {FilesWords.Of(e)}"); }
        }).ConfigureAwait(true);
        _jobs.Remove(j.Id);
        return r;
    }
}
