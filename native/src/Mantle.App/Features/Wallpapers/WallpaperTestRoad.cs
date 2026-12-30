// WallpaperTestRoad.cs - how a UI test picks, holds and breaks a wallpaper in a running Mantle (lane n-wall-player).
//
// Without the Wallpapers window: these are the calls under it, one at a time. Only a --test run with MANTLE_TEST_WALLS=<folder>
// has this road: a file <name>.cmd that appears there is one command, and the answer is a log line "wallpaper test <name>: ...".
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Look;
using Mantle.Core.Platform;

namespace Mantle.App.Features.Wallpapers;

internal sealed partial class WallpaperTestRoad : IDisposable
{
    readonly WallpaperHost _host;
    readonly Action<string> _log;
    readonly string _dir;
    readonly FileSystemWatcher _watch;

    /// The road, or null: not a test run, or the test did not ask.
    public static WallpaperTestRoad? Open(WallpaperHost host, Action<string> log)
    {
        if (!Host.Args.Test || Host.Env("MANTLE_TEST_WALLS") is not { Length: > 0 } dir || !Directory.Exists(dir)) return null;
        return new(host, log, dir);
    }

    WallpaperTestRoad(WallpaperHost host, Action<string> log, string dir)
    {
        (_host, _log, _dir) = (host, log, dir);
        _watch = new FileSystemWatcher(dir, "*.cmd") { NotifyFilter = NotifyFilters.FileName };
        _watch.Renamed += (_, e) => _ = RunAsync(e.FullPath);   // written under another name first, so it is whole
        _watch.EnableRaisingEvents = true;
        _log("the test road is open");
    }

    /// The test gives the file its last name and can still hold it for a moment, so it is read sharing everything.
    static string Read(string file)
    {
        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    async Task RunAsync(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        try {
            string[] a = Read(file).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            _log($"wallpaper test {name}: {await DoAsync(name, a).ConfigureAwait(false)}");
        } catch (Exception e) { _log($"wallpaper test {name}: NOT ok: {PlatformWords.Kind(e)}"); }
    }

    static string Said(WallpaperAnswer a) => a.Ok ? "ok" : "NOT ok: " + a.Reason;

    async Task<string> DoAsync(string name, string[] a)
    {
        var o = _host.Owner;
        switch (a) {
            case ["set", var id]: return Said(await o.RunAsync(w => w.Set(id)).ConfigureAwait(false));
            case ["pause", var on]: return Said(await o.RunAsync(w => w.SetPaused(on == "on")).ConfigureAwait(false));
            case ["prop", var id, var prop, var value]: return Said(await o.RunAsync(w => w.SetProp(id, prop, JsonNode.Parse(value))).ConfigureAwait(false));
            case ["lost"]: _host.Lost?.Invoke(); return "ok";
            case ["card", var id]:                      // what its card says, in a file: a page's own words are never logged
                var card = await o.RunAsync(w => w.Cards().FirstOrDefault(c => c.Id == id)?.Runtime).ConfigureAwait(false);
                await File.WriteAllLinesAsync(Path.Combine(_dir, name + ".txt"), new[] { card?.State ?? "", card?.Reason ?? "" }.Concat(card?.Notes ?? Array.Empty<string>())).ConfigureAwait(false);
                return "ok";
            case ["flips", var count, var ms, .. var ids] when ids.Length > 0:
                for (int i = 0; i < int.Parse(count, CultureInfo.InvariantCulture); i++) {
                    var got = await o.RunAsync(w => w.Set(ids[i % ids.Length])).ConfigureAwait(false);
                    if (!got.Ok) return $"NOT ok: flip {i}: {got.Reason}";
                    await Task.Delay(int.Parse(ms, CultureInfo.InvariantCulture)).ConfigureAwait(false);
                }
                return $"ok: {count} switches";
            case ["still"]:
                DesktopShot s = await Task.Run(_host.Stills.FromDesktop).ConfigureAwait(false);
                if (!s.Ok || s.Jpeg == null) return "NOT ok: " + s.Reason;
                await File.WriteAllBytesAsync(Path.Combine(_dir, name + ".jpg"), s.Jpeg).ConfigureAwait(false);
                return $"ok: {s.W}x{s.H}";
            default: return "NOT ok: no such command: " + string.Join(' ', a.Take(1));
        }
    }

    public void Dispose() => _watch.Dispose();
}
