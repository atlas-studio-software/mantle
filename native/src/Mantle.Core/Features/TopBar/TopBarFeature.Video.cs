using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TopBar;

// A full-screen video and any other full-screen window (lib/features/topbar.js videoCheck, fullCheck, appidFor, onMedia,
// coverNote: TOP-273..280, 288). The bar steps aside and its strip STAYS, so nothing moves when the video ends. The
// media sessions come from Mantle's one media service; the log never names an app.
public sealed partial class TopBarFeature
{
    const string NoMedia = "this Mantle hands features no media sessions";

    static Func<JsonObject?>? _mediaLast;
    static Func<Action<JsonObject>, IDisposable>? _mediaOn;

    TopBarVideoHit? _video; TopBarFullHit? _full;
    string? _videoEnd, _fullEnd;
    List<JsonObject> _sessions = new();
    (bool Ok, string? Reason, long At) _media = (false, NoMedia, 0);
    bool _mediaHeard;
    IDisposable? _mediaSub;
    readonly Dictionary<string, string> _appids = new();
    string? _appidAsking;
    JsonObject? _cover; string? _coverLogged;

    public TopBarVideoHit? Video => _video;
    public TopBarFullHit? Full => _full;

    /// The app hands over the media service (App.xaml.cs, one line), before or after the top bar is installed.
    public static void ConfigureMedia(Func<JsonObject?> last, Func<Action<JsonObject>, IDisposable> on)
    {
        _mediaLast = last; _mediaOn = on;
        _current?.UseMedia(last, on);
    }

    /// One source per run of the feature; the tests hand in their own.
    public void UseMedia(Func<JsonObject?>? last, Func<Action<JsonObject>, IDisposable>? on)
    {
        if (_stopped || _mediaSub != null || on == null) return;
        _mediaSub = on(OnMedia);
        if (last?.Invoke() is { } now) OnMedia(now);
    }
    void MediaStop() { _mediaSub?.Dispose(); _mediaSub = null; }

    /// The media service's push: {ok, reason, sessions:[{aumid, playing, status}]}.
    public void OnMedia(JsonObject? p)
    {
        if (_stopped) return;
        bool ok = p != null && !(p["ok"] is JsonValue v && v.TryGetValue<bool>(out var b) && !b);
        string? why = ok ? null : S(p, "reason") is { Length: > 0 } r ? r : "the media sessions could not be read";
        if (!ok && (!_mediaHeard || why != _media.Reason)) _ctx.Log($"media sessions unavailable ({why}); full-screen video is recognised by known players only");
        _mediaHeard = true;
        _media = (ok, why, Now);
        _sessions = ok && p!["sessions"] is JsonArray list ? list.OfType<JsonObject>().Select(x => (JsonObject)x.DeepClone()).ToList() : new();
        // a paused video keeps its latch, so only a window that is not one yet can change anything
        if (TopBarVideo.FullScreen(_focus) && _video == null) _ = Run(async () => { await Refresh("media"); return null; }, "media");
    }

    /// The one way in for every change of the window in front: the app id, the latches, the decision, the cover note.
    async Task Refresh(string from)
    {
        bool asking = AppidFor(_focus);
        VideoCheck(); FullCheck();
        await Decide(from);
        // a playing session may still turn out to be this window's: its app id is on its way
        if (!(asking && _video == null && _sessions.Any(TopBarVideo.Playing))) CoverNote();
    }

    void VideoCheck()
    {
        var was = _video;
        _video = TopBarVideo.Own(_ownFull, _selfFront) ?? TopBarVideo.VideoFor(_focus, _sessions, was);
        if (was != null && _video == null) _videoEnd = was.How == TopBarVideo.OwnHow && !_ownFull ? "left full screen" : TopBarVideo.EndWord(_focus, was.Hwnd);
    }

    /// Mantle Player has the whole screen; a window of Mantle's is the one in front.
    bool _ownFull, _selfFront;

    /// <summary>Mantle Player went to full screen or left it (or its window closed). Host thread.</summary>
    public static void PlayerFull(bool on) => _current?.OwnFull(on);
    public void OwnFull(bool on)
    {
        if (_stopped || on == _ownFull) return;
        _ownFull = on;
        _ = Run(async () => { await Refresh("Mantle Player"); return null; }, "Mantle Player");
    }
    void FullCheck()
    {
        var was = _full;
        _full = TopBarVideo.FullFor(_focus, was);
        if (was != null && _full == null) _fullEnd = TopBarVideo.EndWord(_focus, was.Hwnd);
    }

    /// TOP-278: a store app or an installed web app is known by its app id, and the focus snapshot has none: ask once per
    /// window, one at a time. True while the answer is on its way.
    bool AppidFor(JsonObject? f)
    {
        if (!TopBarVideo.FullScreen(f) || S(f, "appid") is { Length: > 0 }) return false;
        var hwnd = S(f, "hwnd");
        if (string.IsNullOrEmpty(hwnd)) return false;
        if (_appids.TryGetValue(hwnd, out var known)) { if (known.Length > 0) f!["appid"] = known; return false; }
        if (_appidAsking != null) return _appidAsking == hwnd;
        _appidAsking = hwnd;
        // every way out goes through AppidDone: an answer, a no, a call that threw, and one that never comes back
        var cap = Later(AppidCapMs, () => AppidDone(hwnd, "", $"no answer in {AppidCapMs / 1000} s"));
        _ = Run(async () =>
        {
            string id = "", why = "";
            try
            {
                var r = await _ctx.Platform.CallAsync("jumplist.shortcut", new JsonObject { ["hwnd"] = hwnd }, TimeSpan.FromSeconds(3));
                if (r.Ok) id = Str(r.Result, "appid") ?? ""; else why = r.Error is { Length: > 0 } e ? e : "no reason given";
            }
            catch (Exception e) { why = PlatformWords.Why(e); }
            cap.Dispose();
            AppidDone(hwnd, id, why);
            return null;
        }, "app id");
        return _appidAsking == hwnd;   // it may have been answered on the spot
    }

    /// The call has its own 3 s; this is for one that breaks that promise.
    const int AppidCapMs = 5000;

    void AppidDone(string hwnd, string id, string why)
    {
        if (_appidAsking != hwnd) return;   // too late: it was given up
        _appidAsking = null;
        if (_stopped) return;
        if (_appids.Count > 50) _appids.Clear();
        _appids[hwnd] = id;   // "" too: a window is asked about once
        if (why.Length > 0) _ctx.Log($"could not ask Windows which app the full-screen window {hwnd} is ({why}); its video is matched by exe name only");
        if (_focus == null) return;
        // the window in front may be another by now: it asks for itself
        if (id.Length > 0 && S(_focus, "hwnd") == hwnd) _focus["appid"] = id;
        _ = Run(async () => { await Refresh("app id"); return null; }, "app id");
    }

    /// TOP-264: over a game on purpose ("keep the top bar over full-screen games"), said once per window.
    void CoverNote()
    {
        var f = _focus;
        if (f != null && B(f, "self")) return;
        if (f == null || _stepAside || !TopBarVideo.FullScreen(f)) { _cover = null; _coverLogged = null; return; }
        var hwnd = S(f, "hwnd");
        _cover = new JsonObject
        {
            ["hwnd"] = hwnd, ["app"] = TopBarModel.AppName(f), ["coveredDip"] = TopBarRules.BarDip,
            ["note"] = $"{TopBarModel.AppName(f)} is full screen; the top bar stays over its top {TopBarRules.BarDip} DIP (\"keep the top bar over full-screen games\" is on)",
        };
        if (_coverLogged == hwnd) return;
        _coverLogged = hwnd;
        _ctx.Log($"a full-screen game is in front and \"keep the top bar over full-screen games\" is on; the top bar stays over its top {TopBarRules.BarDip} DIP");
    }

    static JsonObject? VideoView(TopBarVideoHit? v) => v == null ? null : new JsonObject { ["app"] = v.App, ["how"] = v.How };
    JsonObject MediaView() => new()
    {
        ["ok"] = _media.Ok, ["reason"] = _media.Reason, ["at"] = _media.At,
        ["playing"] = new JsonArray(_sessions.Where(TopBarVideo.Playing).Select(s => (JsonNode?)JsonValue.Create(S(s, "aumid"))).ToArray()),
    };
}
