// DesktopSurface.Wall.cs - Mantle's own wallpaper under the panes (lane n-wall-player; ui/desktop/desktop.js, the #wall part).
//
// The library (WallpaperHost) says what the desktop should show; WallpaperPlayer draws it as the lowest thing in the layer.
// While it plays the panes lie over the wallpaper itself: their own copy of Windows' still is let go and only the tint stays.
// When nothing plays, or it breaks, the layer is see-through again and the panes go back to the still.
using System;
using Mantle.App.Features.Wallpapers;
using Mantle.App.Shell;
using Mantle.Core.Features.Wallpapers;

namespace Mantle.App.Surfaces.Desktop;

internal sealed partial class DesktopSurface
{
    WallpaperPlayer? _wall;
    (DeskWallpaper Desk, int Pick)? _wallNow;   // the last word from the library, for a layer that is made again
    IDisposable? _wallFollow;
    WallpaperHost? _wallHost;

    /// With the layer's window: the element goes in first, so it is under everything.
    void WallMake()
    {
        WallGone();
        var w = _wall = new WallpaperPlayer(_ctx.Dispatcher, _ctx.Log.Line, (id, state, reason) => _wallHost?.Owner.Played(id, state, reason),
            id => _wallHost?.Owner.FolderOf(id));
        _root!.Children.Insert(0, w.Element);
        w.Changed += () => { if (_wall == w) WallChanged(); };
        if (_wallNow is { } n) w.Apply(n.Desk, n.Pick);
        WallFollow();
    }

    /// The shell makes the library a moment before or after the layer: whichever is last joins them.
    void WallFollow()
    {
        if (_wallFollow == null) WallpaperHost.Made += WallMade;
        if (_destroyed || WallpaperHost.Now is not { } host || host == _wallHost) return;
        _wallFollow?.Dispose();
        if (_wallHost is { } was) was.Owner.Pressed -= WallPressed;
        _wallHost = host;
        host.Owner.Pressed += WallPressed;
        host.Shown = () => _wall?.Shown;
        host.Lost = () => _wall?.Lost();
        _wallFollow = host.Follow(_ctx.Dispatcher, (desk, pick) => { _wallNow = (desk, pick); _wall?.Apply(desk, pick); });
    }
    void WallMade() => _ctx.Dispatcher.PostUi("the wallpaper library", () => { if (!_destroyed) WallFollow(); });
    /// A button of a web wallpaper's own, pressed in the Wallpapers window.
    void WallPressed(string id, string name, System.Text.Json.Nodes.JsonNode? value) => _ctx.Dispatcher.PostUi("a web wallpaper's button", () => _wall?.Press(id, name, value));

    void WallChanged()
    {
        bool on = _wall?.Showing != null;
        _panes?.GlassOver(on);
        Strip(_ctx.State);
        _ctx.Log.Line(on ? $"wallpaper: Mantle's own is on the desktop ({_wall!.Showing!.Id}, {_wall.Showing.Type}); the panes lie over it" : "wallpaper: Windows' own is on the desktop; the panes are back on its still");
    }

    /// The window is gone: its player lets every file and decoder go.
    void WallGone()
    {
        var w = _wall;
        _wall = null;
        w?.Dispose();
    }

    void WallEnd()
    {
        WallpaperHost.Made -= WallMade;
        _wallFollow?.Dispose();
        _wallFollow = null;
        if (_wallHost is { } h) { (h.Shown, h.Lost) = (null, null); h.Owner.Pressed -= WallPressed; }
        _wallHost = null;
        WallGone();
    }
}
