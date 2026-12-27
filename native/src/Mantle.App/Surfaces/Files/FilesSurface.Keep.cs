using System;

namespace Mantle.App.Surfaces.Files;

// "Keep Files ready" (keep-ready.json, off unless the user turns it on; Core's KeepReadyWindow says when): one window made ahead and
// hidden, on top of the ones that are open. The next open takes it, and another is made after that. It is only the empty window:
// no folder is read or watched for it and no timer runs, so it can never show something old. A closed window is still destroyed.
internal sealed partial class FilesSurface
{
    static volatile bool _keep;
    static volatile FilesSurface? _live;
    FilesWindow? _spare;

    /// Said on the UI thread after an open while the switch is on: the hidden window was taken, or there was none.
    public static Action? Used { get; set; }

    /// Any thread: from now on one is kept (true) or none (false).
    public static void Keep(bool on) => _keep = on;

    /// Host thread: a window is made and stays hidden until the next open. Null = asked, else why not.
    public static string? Ahead()
    {
        if (_live is not { } s) return "Mantle's windows are resting";
        if (Mantle.Core.Features.Files.FilesFeature.Current == null) return "Mantle Files is switched off";
        return s._ctx.Dispatcher.TryEnqueue(s.MakeSpare) ? null : "Mantle is closing";
    }

    /// Any thread: the hidden window is let go. The ones on screen are not touched.
    public static void DropKept(string why)
    {
        if (_live is { } s) s._ctx.Dispatcher.TryEnqueue(() => s.DropSpare(why));
    }

    void MakeSpare()
    {
        if (Mantle.Core.Lifecycle.UiExitGate.App.Closed || !_keep || _spare != null || !ReferenceEquals(_live, this)) return;
        var w = NewWindow("spare");
        try
        {
            w.MakeAhead();
            _spare = w;
            _ctx.Log.Line("made ahead and kept hidden: keep ready is on");
        }
        catch (Exception x) when (x is not OutOfMemoryException)            // whatever it was: Files opens fresh, as it does with the switch off
        {
            _ctx.Log.Line($"could not be made ahead ({Mantle.Core.Platform.PlatformWords.Kind(x)}); it opens fresh");
            w.Drop("it could not be made ahead");
        }
    }

    FilesWindow? TakeSpare(string id)
    {
        if (_spare is not { } w) return null;
        _spare = null;
        w.Take(id);
        return w;
    }

    void DropSpare(string why)
    {
        if (_spare is not { } w) return;
        _spare = null;
        w.Drop(why);
    }
}
