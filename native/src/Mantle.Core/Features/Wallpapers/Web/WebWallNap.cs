// WebWallNap.cs - a held web wallpaper goes to sleep (lane n-wall-web). Better than Electron, where only the page's own clock stops.
//
// The page is stopped at once by the bridge. If it stays held, a picture of it is laid over it, and then Windows puts the page to
// sleep: it takes no CPU and lets its memory go, and what is seen does not change. Without that picture it stays awake.
using System;

namespace Mantle.Core.Features.Wallpapers.Web;

/// <summary>What the web view does for it.</summary>
public interface IWebWallBed
{
    /// Lays a picture of the page over it; answers on this thread whether that worked, or never.
    void Cover(Action<bool> then);
    /// Hides the page behind the picture and lets Windows suspend it.
    void Sleep();
    /// The page is there again, still behind the picture.
    void Wake();
    /// Takes the picture away.
    void Uncover();
}

/// <summary>When. One thread only (the UI thread).</summary>
/// <param name="after">a one-shot timer on this thread</param>
public sealed class WebWallNap(IWebWallBed bed, Func<TimeSpan, Action, IDisposable> after) : IDisposable
{
    /// Long enough for a last frame, and for a hold that is over at once.
    public static readonly TimeSpan SleepAfter = TimeSpan.FromSeconds(2);
    /// A page that was hidden needs a moment to draw again.
    public static readonly TimeSpan UncoverAfter = TimeSpan.FromMilliseconds(400);

    IDisposable? _wait;
    bool _held, _covered, _gone;
    int _turn;

    public bool Asleep { get; private set; }

    /// <summary>The page is there and is held, or runs.</summary>
    public void Rest(bool held)
    {
        if (_gone || _held == held) return;
        _held = held;
        Up();
    }

    /// <summary>Something changed in a held page (a setting): it is seen, and then it sleeps again.</summary>
    public void Touched()
    {
        if (_gone || !_held) return;
        Up();
    }

    void Next()
    {
        // the old picture goes first, or a change would not be seen
        if (_covered) { Later(UncoverAfter, () => { _covered = false; bed.Uncover(); Next(); }); return; }
        if (!_held) { _wait?.Dispose(); _wait = null; return; }
        Later(SleepAfter, () => {
            int turn = ++_turn;
            bed.Cover(ok => {
                if (turn != _turn || _gone) { if (ok && !_covered && !_gone) bed.Uncover(); return; }
                if (!ok) return;
                _covered = Asleep = true;
                bed.Sleep();
            });
        });
    }

    void Up()
    {
        _turn++;
        if (Asleep) { Asleep = false; bed.Wake(); }
        Next();
    }

    void Later(TimeSpan wait, Action then)
    {
        _wait?.Dispose();
        _wait = after(wait, () => { _wait = null; then(); });
    }

    public void Dispose()
    {
        _gone = true;
        _turn++;
        _wait?.Dispose(); _wait = null;
    }
}

/// <summary>Why a web wallpaper is not there, for its card.</summary>
public static class WebWallWords
{
    public const string NoRuntime = "Windows' web view (Microsoft Edge WebView2) is not on this PC, so web wallpapers cannot play";
    public const string TooOld = "Windows' web view (Microsoft Edge WebView2) on this PC is too old for web wallpapers; an update of Microsoft Edge WebView2 brings them back";
    public const string NotStarted = "Windows' web view did not start; choosing it again tries once more";
    public const string NoPage = "its page could not be opened; choosing it again tries once more";

    /// <summary>The web view's own code for not starting, as one of the above.</summary>
    public static string Start(int hresult) => (uint)hresult switch {
        0x80070002 or 0x80070003 => NoRuntime,                    // no such file: there is no web view here
        0x80004002 or 0x80004001 or 0x80040154 => TooOld,         // it does not know what was asked of it
        _ => NotStarted,
    };

    /// <summary>One of its processes ended. <paramref name="reason"/> is Windows' name for how.</summary>
    public static string Stopped(string reason) => $"the desktop page stopped while drawing it ({reason switch {
        "Crashed" => "it crashed",
        "OutOfMemory" => "it ran out of memory",
        "Terminated" => "it was ended",
        "LaunchFailed" => "it could not start",
        _ => "no reason was given",
    }}); choosing it again restarts it";
}
