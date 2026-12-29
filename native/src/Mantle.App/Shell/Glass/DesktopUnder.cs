// DesktopUnder.cs - which picture lies under the glass, for DesktopGlass (sharp) and LevitateStill (frosted) alike.
//
// Light: look.json's still, as ever; nothing is asked. Dark: Core's GlassKeeper chooses. It is look.json's still while that is of the
// wallpaper the library plays (or while none is picked), else the library's own still, held in memory only while something dark is up.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Mantle.App.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Look;
using Microsoft.UI.Dispatching;
using Mantle.Core.Platform;

namespace Mantle.App.Shell.Glass;

/// A picture to paint: a file, or a JPEG in memory; or neither and <paramref name="Why"/>. <paramref name="Key"/> names it in the caches.
internal sealed record UnderGlass(string Key, string? Path, byte[]? Jpeg, string? Why)
{
    public string Name => Jpeg != null ? "the wallpaper's still" : "the desktop still";
    /// Stands for the file in the log and in a reason: its path has the user's name in it.
    public const string Place = "<path>";
    /// What the log adds about the file; a picture of the library has none to say.
    public string At => Path != null ? ": " + Place : "";

    /// Pool thread.
    public Windows.Storage.Streams.IRandomAccessStream Open() => Jpeg != null
        ? new MemoryStream(Jpeg, writable: false).AsRandomAccessStream()
        : Windows.Storage.StorageFile.GetFileFromPathAsync(Path!).AsTask().GetAwaiter().GetResult().OpenReadAsync().AsTask().GetAwaiter().GetResult();
}

/// UI thread only, but for <see cref="Start"/>.
internal static class DesktopUnder
{
    static GlassKeeper? _keeper;
    static WallpaperSource? _library;
    static GlassWall? _wall;
    static bool _telling;
    static readonly HashSet<object> _light = [];
    static readonly object _reading = new();

    /// The picture under the DARK glass is another one: dark layers take it again.
    public static event Action<string>? Changed;
    /// Nothing dark is up any more: what was made of its pictures can go. True: nothing light is up either.
    public static event Action<bool>? Dropped;

    /// The dark glass shows another picture than the light one does, so a change of theme changes the picture.
    public static bool Own => _keeper?.Own == true;
    /// Why there is no picture under the dark glass, or null.
    public static string? Why => _keeper?.Why;
    /// The library's still that is held, or null.
    public static string? Held => _keeper?.Key;
    /// Where the dark glass gets its picture and how often that was asked, for whoever reports it.
    public static GlassReport? Report => _keeper?.Report;

    public static void Start(DispatcherQueue ui)
    {
        void Ui(Action a) => ui.PostUi("the picture under the glass", () => a());
        var k = new GlassKeeper(new GlassKeeperOptions {
            Still = pick => _library?.Still(pick) ?? DesktopShot.Fail("the wallpaper library is off"),
            Pool = a => _ = Task.Run(a), Post = Ui,
            Later = (after, a) => _ = Task.Delay(after).ContinueWith(_ => Ui(a), TaskScheduler.Default),
            Clock = () => Environment.TickCount64, Log = l => Host.Log.Line("glass: " + l),
        });
        k.Changed += why => { if (!_telling) Changed?.Invoke(why); };
        k.Dropped += () => {
            var r = k.Report;
            Host.Log.Line($"glass: nothing dark is open: the picture is let go ({r.Asks} asked, {r.Changes} changes so far)");
            Dropped?.Invoke(_light.Count == 0);
        };
        _keeper = k;
        int joined = 0;
        void Join() { if (WallpaperHost.Now is { } h && h.Owner.Walls is { } w && System.Threading.Interlocked.Exchange(ref joined, 1) == 0) Library(h, w, Ui); }
        WallpaperHost.Made += Join;
        Join();
    }

    static void Library(WallpaperHost host, Wallpapers walls, Action<Action> ui)
    {
        try {
            var source = _library = new WallpaperSource(walls, host.Stills);
            void Look(string why)
            {
                lock (_reading) {   // two looks never hand over the older answer last
                    GlassWall? wall;
                    try { wall = host.Owner.Walls == null ? null : GlassWall.Of(walls, source); }
                    catch (Exception e) { Host.Log.Line("glass: what the wallpaper library plays could not be read (" + PlatformWords.Kind(e) + ")"); return; }
                    ui(() => { _wall = wall; Tell(why, quiet: false); });
                }
            }
            void Run(Action a) => _ = Task.Run(a);
            var stop = WallpaperShare.Watch(walls, Run, (after, a) => _ = Task.Delay(after).ContinueWith(_ => a(), TaskScheduler.Default), Look);
            host.Owner.Changed += () => {
                if (host.Owner.Walls != null) return;
                stop.Dispose();
                Run(() => Look("the wallpaper library stopped"));
            };
            Run(() => Look("the wallpaper library is there"));
        } catch (Exception e) { Host.Log.Line("glass: the wallpaper library could not be followed (" + PlatformWords.Kind(e) + "): the glass keeps the shared still"); }
    }

    /// <summary>look.json's still moved. The caller tells every layer itself, so <see cref="Changed"/> keeps quiet.</summary>
    public static void RecordMoved(string why) => Tell(why, quiet: true);

    static void Tell(string why, bool quiet)
    {
        _telling = quiet;
        try {
            _keeper?.Moved(_wall, DesktopGlass.Look is { Still: { } s, Id: { } id } g ? new GlassShared(id, s + "|" + g.Rev.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
                DesktopPublish.Shares, why);
        } finally { _telling = false; }
    }

    /// <summary>A layer is up in this theme and wants a still. Again for the same one is nothing.</summary>
    public static void Up(object layer, bool dark)
    {
        if (dark) { _light.Remove(layer); _keeper?.Up(layer); }
        else { _light.Add(layer); _keeper?.Down(layer); }
    }

    public static void Down(object layer) { _light.Remove(layer); _keeper?.Down(layer); }

    /// <summary>look.json's still would not decode: the dark glass goes on without it.</summary>
    public static void RecordFailed()
    {
        // a decode that fails after the exit began comes back here: the layers it would tell are closing
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed) return;
        _keeper?.SharedFailed();
    }

    /// <summary>The picture under the glass now. Known: the task is done already.</summary>
    public static Task<UnderGlass> Get(bool dark)
    {
        if (!dark || _keeper is not { } k) return Task.FromResult(Record());
        var t = k.Want();
        return t.IsCompleted ? Of(k, t.Result) : Wait(k, t);
    }

    static async Task<UnderGlass> Wait(GlassKeeper k, Task<GlassGot> t) => await Of(k, await t);

    static Task<UnderGlass> Of(GlassKeeper k, GlassGot g)
    {
        if (!g.Shared) return Task.FromResult(new UnderGlass(g.Key, null, g.Jpeg, g.Jpeg == null ? g.Why : null));
        var r = Record();
        if (r.Why == null) return Task.FromResult(r);
        k.SharedFailed();   // nothing when no wallpaper is picked: then the record's reason is the answer
        var t = k.Want();
        return !t.IsCompleted ? Wait(k, t) : t.Result.Shared ? Task.FromResult(r) : Of(k, t.Result);
    }

    static UnderGlass None(string why) => new("", null, null, why);

    static UnderGlass Record()
    {
        var g = DesktopGlass.Look;
        if (g?.Still is not { } path) return None(g == null ? "the look has not been read yet" : g.Why ?? "no desktop still");
        try {
            var fi = new FileInfo(path);
            if (!fi.Exists) return None("the desktop still is missing");
            return new(path + "|" + fi.LastWriteTimeUtc.Ticks + ":" + fi.Length, path, null, null);
        } catch (Exception e) { return None("the desktop still could not be read (" + PlatformWords.Why(e) + ")"); }
    }
}
