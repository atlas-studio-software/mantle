// WallpaperPlayer.Web.cs - a web page as one of the player's wallpapers (lane n-wall-web). The page itself is WebWall.
using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Web;

namespace Mantle.App.Features.Wallpapers;

internal sealed partial class WallpaperPlayer
{
    Task LoadWeb(Slot s)
    {
        // the library's own word for the wallpaper's folder; its page may lie deeper
        if (_folderOf(s.Item.Id) is not { } folder) { Broke(s, "the wallpaper library is not there, so its page could not be found"); return Task.CompletedTask; }
        var w = s.Web = new WebWall(_ui, s.Box, s.Item, folder, s.Held, After,
            () => Back(s, "is drawn", () => _player.Drawn(s.N)), reason => Broke(s, reason),
            text => Back(s, "says something", () => Note(s, text)), _log);
        return w.Open(s.Item.SysInfo);
    }

    /// Its page complained. The words are the page's, so they go to its card only.
    void Note(Slot s, string text)
    {
        _log($"wallpaper {s.Item.Id}: a note for its card, {text.Length} characters");
        _said(s.Item.Id, "note", text);
    }

    public void Page(int n, DeskItem item)
    {
        if (Live(n) is not { Web: { } w } s) return;
        s.Item = item;
        w.Item(item);
    }

    /// He pressed a button of the page's in the Wallpapers window.
    public void Press(string id, string name, JsonNode? value)
    {
        foreach (var s in _slots.Values) if (!s.Gone && s.Item.Id == id) s.Web?.Press(id, name, value);
    }
}
