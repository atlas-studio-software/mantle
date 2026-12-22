using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mantle.App.Shell;
using Mantle.Core.Look;

namespace Mantle.App.Surfaces.Clips;

// Clips on screen (ui/clips/): the record panel Win+G opens (ClipsPanel) and the gallery window (ClipsGallery). Both are made
// the first time they are asked for; until then this holds four event subscriptions and nothing else, and while both are closed
// there is no timer, no player, no picture and no hook. That is why it may stay through a rest (Win+G works in a game).
// Everything goes through the clips.* commands and events (docs/lanes/rec-1221-clips.md); a file name is never logged, because
// it holds the title of the window that was recorded.
[Surface("clips", AtStart = true, KeepOnRest = true)]
internal sealed class ClipsSurface : ISurface
{
    ISurfaceContext _ctx = null!;
    ClipsPanel? _panel;
    ClipsGallery? _gallery;
    IDisposable? _theme, _state, _changed, _focus, _encoding;
    bool _dark;

    public bool Shown => _panel?.Shown == true || _gallery?.Shown == true;

    public void Create(ISurfaceContext ctx)
    {
        _ctx = ctx;
        _panel = new ClipsPanel(ctx);
        _gallery = new ClipsGallery(ctx);
        _theme = ctx.On<ThemePayload>("theme", t => {
            _dark = t.View.Theme == "dark";
            _panel.Theme(_dark); _gallery.Theme(_dark);
        });
        _state = ctx.On<JsonElement>("clips.state", s => _panel.OnState(s));
        _changed = ctx.On<JsonElement>("clips.changed", _ => _gallery.OnChanged());
        _focus = ctx.On<JsonElement>("clips.focus", f => _gallery.OnFocus(ClipsUi.Str(f, "name")));
        _encoding = ctx.On<JsonElement>("clips.encoding", e => _gallery.OnEncoding(ClipsUi.Num(e, "pct", -1)));
        ClipsBridge.It.Up(this);
        ctx.Log.Line("listening; no window until Win+G or the gallery");
    }

    /// From the host's thread: run it on this surface's own. False: Mantle is closing.
    public bool Post(string what, Action<ClipsSurface> work) => _ctx.Dispatcher.PostUi(what, () => work(this));

    public void PanelShow(int h) => _panel?.Open(h);
    public void PanelSize(int h) => _panel?.Size(h);
    public void PanelHide(string why) => _panel?.HideNow(why);
    public void PanelDrop(string why) => _panel?.Drop(why);
    public void GalleryShow() => _gallery?.Open();
    public void GalleryOp(string op, bool max) => _gallery?.Op(op, max);

    /// surface.show clips: the gallery, by the same road as everything else.
    public void Show(string why) => _ = _ctx.CallAsync("clips.open");

    public void Hide(string why)
    {
        if (_panel?.Shown == true) _ = _ctx.CallAsync("clips.close", new JsonObject { ["why"] = why });
        _gallery?.Close(why);
    }

    public void Destroy(string why)
    {
        _theme?.Dispose(); _state?.Dispose(); _changed?.Dispose(); _focus?.Dispose(); _encoding?.Dispose();
        _panel?.Drop(why);
        _gallery?.Drop(why);
        ClipsBridge.It.Down();
        _ctx.Log.Line("destroyed (" + why + ")");
    }
}
