using System;
using Mantle.Core.Features.Clips;

namespace Mantle.App.Surfaces.Clips;

/// <summary>Between the Clips engine and its two windows. The engine lives on the host's thread and must get its answer at once;
/// the windows live on the UI thread. So this keeps what the engine asks for (is there a panel, is the gallery open, where is
/// its middle) under one lock, and hands the work to <see cref="ClipsSurface"/>.</summary>
internal sealed class ClipsBridge : IClipsSurface
{
    /// The one the feature is configured with (App.xaml.cs) and the surface answers for.
    public static readonly ClipsBridge It = new();

    readonly object _lock = new();
    Action<Action>? _toHost;                 // onto the host's thread
    Action? _galleryClosed;
    ClipsSurface? _front;
    bool _panelMade, _galleryOpen, _galleryMax;
    int _panelFails, _galleryFails;
    string _panelWhy = "", _galleryWhy = "";
    (int X, int Y)? _centre;

    const string NoFront = "its windows are not up in this Mantle";

    /// How to get back onto the host's thread (its loop's Post).
    public ClipsBridge On(Action<Action> toHost) { lock (_lock) _toHost = toHost; return this; }

    // ---- the surface's side (UI thread) ---------------------------------------------------------------------------------------

    public void Up(ClipsSurface front) { lock (_lock) _front = front; }

    public void Down()
    {
        bool open;
        lock (_lock) { _front = null; _panelMade = false; open = _galleryOpen; }
        if (open) GalleryGone();
    }

    /// The panel's window was made, or could not be: a second failure in a row is said at the next Win+G, which then opens
    /// Windows' Game Bar instead of nothing.
    public void PanelMade(bool ok, string why = "") { lock (_lock) { _panelMade = ok; _panelFails = ok ? 0 : _panelFails + 1; _panelWhy = why; } }
    public void PanelGone() { lock (_lock) _panelMade = false; }

    public void GalleryAt((int X, int Y) centre, bool max) { lock (_lock) { _galleryFails = 0; _centre = centre; _galleryMax = max; } }
    public void GalleryFailed(string why) { lock (_lock) { _galleryFails++; _galleryWhy = why; } GalleryGone(); }

    /// The gallery's window is gone (closed, or lost): the engine lets go of its folder watch and its lists.
    public void GalleryGone()
    {
        Action? said; Action<Action>? post;
        lock (_lock) {
            if (!_galleryOpen) return;
            _galleryOpen = false; _galleryMax = false; _centre = null;
            said = _galleryClosed; post = _toHost;
        }
        if (said != null) post?.Invoke(said);
    }

    // ---- the engine's side (host thread) --------------------------------------------------------------------------------------

    public void Attach(Action galleryClosed) { lock (_lock) _galleryClosed = galleryClosed; }

    public ClipsShown ShowPanel(int height)
    {
        ClipsSurface? f; bool cold;
        lock (_lock) {
            if (_front == null) return new(false, Why: NoFront);
            if (_panelFails >= 2) { _panelFails = 1; return new(false, Why: _panelWhy); }   // the press after this one tries again
            f = _front; cold = !_panelMade;
        }
        return f.Post("the record panel opens", s => s.PanelShow(height)) ? new(true, cold) : new(false, Why: "Mantle is closing");
    }

    public void ResizePanel(int height) => Front()?.Post("the record panel's size", s => s.PanelSize(height));
    public void HidePanel(string why) => Front()?.Post("the record panel hides", s => s.PanelHide(why));
    public void DropPanel(string why) => Front()?.Post("the record panel is let go", s => s.PanelDrop(why));

    public ClipsShown OpenGallery()
    {
        ClipsSurface? f; bool cold;
        lock (_lock) {
            if (_front == null) return new(false, Why: NoFront);
            if (_galleryFails >= 2) { _galleryFails = 1; return new(false, Why: _galleryWhy); }
            f = _front; cold = !_galleryOpen; _galleryOpen = true;
        }
        if (f.Post("the Clips gallery opens", s => s.GalleryShow())) return new(true, cold);
        lock (_lock) _galleryOpen = false;
        return new(false, Why: "Mantle is closing");
    }

    public ClipsWindowReply GalleryWindow(string op)
    {
        ClipsSurface? f; bool max;
        lock (_lock) {
            if (_front == null) return new(false, Why: NoFront);
            if (!_galleryOpen) return new(false, Why: "the Clips window is not open");
            if (op == "max") _galleryMax = !_galleryMax;
            f = _front; max = _galleryMax;
        }
        return f.Post("the Clips window: " + op, s => s.GalleryOp(op, max)) ? new(true, max) : new(false, Why: "Mantle is closing");
    }

    public (int X, int Y)? GalleryCentre() { lock (_lock) return _galleryOpen ? _centre : null; }

    ClipsSurface? Front() { lock (_lock) return _front; }
}
