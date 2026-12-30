using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Features.Toasts;

namespace Mantle.Core.Features.Osd;

/// <summary>What the window does for <see cref="OsdHud"/>: it draws, it decides nothing.</summary>
public interface IOsdHudView
{
    void Paint();
    /// The user's own level, at once: the bar, the number and the glyph.
    void Level(int v);
    /// At full opacity, no way in: a fade under way is dropped.
    void Full();
    /// On the way out, over ms (0: gone from sight at once).
    void Out(int ms);
    /// The apps opened (their list is read, Esc and outside clicks are listened to) or closed (neither).
    void Panel(bool open);
    /// The window goes; <paramref name="faded"/>: by its own clock, which the feature must be told.
    void Gone(int seq, bool faded);
}

/// <summary>
/// The pop-up's own rules (ui/osd/osd.js show, level, fadeOut, onGlyph, onWheel, master): what it shows, when it goes, whose
/// level counts. Used from the surface's UI thread; the window half is <see cref="IOsdHudView"/>.
/// </summary>
public sealed class OsdHud
{
    /// --lg-dur-out.
    public const int OutMs = 260;
    /// Between two levels sent to Windows.
    public const int GapMs = 16;

    readonly IToastClock _clock;
    readonly IOsdHudView _view;
    readonly Func<string, object, Task<(bool Ok, VolumeState? State, string? Error)>> _set;
    readonly Func<bool> _reduced;
    readonly Dictionary<string, VolumeState> _st = new();
    readonly Dictionary<string, LatestSender<int>> _send = new();
    IDisposable? _fading;
    int? _asked;
    double _wheel;

    /// Another reason to stay up: an app's level is held or on its way.
    public Func<bool> AlsoHeld = () => false;
    public readonly OsdFader Fader;

    public OsdHud(IToastClock clock, IOsdHudView view, Func<string, object, Task<(bool Ok, VolumeState? State, string? Error)>> set, Func<bool> reducedMotion)
    {
        _clock = clock; _view = view; _set = set; _reduced = reducedMotion;
        Fader = new OsdFader(clock, FadeOut);
    }

    public string Kind { get; private set; } = "volume";
    public bool Shown { get; private set; }
    public bool Open { get; private set; }
    public bool Pinned { get; private set; }
    public bool Dragging { get; private set; }
    public bool MutePending { get; private set; }
    public int Seq { get; private set; }
    public string Label => Kind == "brightness" ? "Brightness" : "Volume";
    string? _why;

    public VolumeState Cur => _st.TryGetValue(Kind, out var s) ? s : new VolumeState(false, null, false, Label.ToLowerInvariant() + " has not been read yet");
    public OsdReading Reading { get { var s = Cur; return OsdModel.Describe(Kind, s.Ok, s.Level, s.Muted, s.Reason); } }

    /// The line under the pill; empty: none.
    public string Why => Reading.Dead ? Sentence(Label + " is unavailable: " + OsdModel.Plain(Cur.Reason)) : _why != null ? Sentence(_why) : "";

    /// What the speaker or the sun is called: the words of its tooltip and of a screen reader.
    public string GlyphName { get { var d = Reading; return d.Dead || Kind != "volume" ? d.Aria : d.Muted ? "Unmute (mute key)" : "Mute (mute key)"; } }
    public bool GlyphLive => Kind == "volume" && !Reading.Dead;

    /// The level is the user's now: no reading takes it from the pointer.
    public bool Sending => Dragging || SendingOf(Kind);
    bool SendingOf(string k) => _send.TryGetValue(k, out var s) && s.Busy;

    /// The level drawn: the user's own while it is on its way, else what Windows says.
    public int Level => Sending && _asked is int a ? a : Reading.Fill;

    public static string Sentence(string s) => s.Length == 0 || ".!?…".IndexOf(s[^1]) >= 0 ? s : s + ".";

    // ------------------------------------------------------------------ show, level, fade

    /// False: only the number was taken, nothing on screen changes. A brightness key does not pull the open panel from under
    /// the pointer; the number is still kept, or this pop-up's "faded" would name an older show.
    public bool Show(OsdShow p)
    {
        string k = p.Kind == "brightness" ? "brightness" : "volume";
        Take(k, p.State);
        Seq = p.Seq;
        if (Shown && Open && k != Kind && Fader.State.Hovered) return false;
        if (k != Kind) { _why = null; Kind = k; if (k != "volume") SetOpen(false); }
        StopFade();
        _view.Full();
        Shown = true;
        if (p.Expand && Kind == "volume") SetOpen(true);
        Pinned = p.Hold;
        Hold();
        _view.Paint();
        Fader.Poke();
        return true;
    }

    /// A level somebody else changed. True: it is on screen now and was drawn again.
    public bool Changed(OsdLevel p)
    {
        string k = p.Kind == "brightness" ? "brightness" : "volume";
        Take(k, p.State);
        if (!Shown || k != Kind) return false;
        _view.Paint();
        if (!Fader.State.Hovered) Fader.Poke();
        return true;
    }

    /// A reading that did not come from this pop-up's own sets. The sender forgets what it sent last, or going back to that
    /// level would look like nothing to send.
    void Take(string k, VolumeState st)
    {
        if (SendingOf(k) || (Dragging && k == Kind)) return;
        _send.Remove(k);
        _st[k] = st;
    }

    void FadeOut()
    {
        int s = Seq, ms = _reduced() ? 0 : OutMs;
        _view.Out(ms);
        _fading = _clock.Later(ms, () => { _fading = null; Go(s, true); });
    }

    void StopFade() { _fading?.Dispose(); _fading = null; }

    /// Away at once.
    public void Hide() { StopFade(); Go(Seq, false); _view.Full(); }

    void Go(int seq, bool faded)
    {
        Shown = false;
        LetGo();
        _why = null;
        _view.Gone(seq, faded);
    }

    /// Hidden: nothing of it runs any more.
    public void LetGo()
    {
        SetOpen(false);
        Pinned = false;
        Dragging = false;
        Fader.Reset();
    }

    public void SetOpen(bool on)
    {
        on = on && Kind == "volume";
        if (on == Open) return;
        Open = on;
        _view.Panel(on);
        _view.Paint();
        Hold();
    }

    // ------------------------------------------------------------------ what the user does on it

    public void Hold() => Fader.Hold(Pinned || Sending || AlsoHeld());

    /// The pointer took the level or let it go.
    public void Drag(bool on)
    {
        if (on == Dragging) return;
        if (on && !SendingOf(Kind)) _asked = null;
        Dragging = on;
        Hold();
        Fader.Poke();
        if (!on) _view.Paint();
    }

    public void Glyph()
    {
        Fader.Poke();
        if (Kind != "volume" || MutePending) return;
        var before = Cur;
        if (!before.Ok) return;
        bool want = !before.Muted;
        _st["volume"] = before with { Muted = want };   // the click shows at once...
        MutePending = true;
        _view.Paint();
        _ = SetAsync("mute", want, before, want ? "Mute" : "Unmute");
    }

    /// Wheel units, 120 to a notch, away from the user is up.
    public void Wheel(int delta)
    {
        if (!Cur.Ok) return;
        var w = OsdModel.Wheel(_wheel, -delta / 120.0 * OsdModel.Notch, 0);
        _wheel = w.Acc;
        if (w.Steps == 0) return;
        double v = Level;
        for (int i = 0; i < Math.Abs(w.Steps); i++) v = w.Steps > 0 ? Math.Floor(v / 2) * 2 + 2 : Math.Ceiling(v / 2) * 2 - 2;
        v = Math.Max(0, Math.Min(100, v));
        if (v == Level) { Fader.Poke(); return; }
        Step((int)v);
    }

    /// The user asked for this level: drawn at once; the newest value wins, at most one set in flight and one per 16 ms.
    public void Step(int v)
    {
        if (!Cur.Ok) return;
        _asked = v;
        _view.Level(v);
        Fader.Poke();
        string k = Kind, what = Label;
        if (!_send.TryGetValue(k, out var s))
            _send[k] = s = new LatestSender<int>(x => SetAsync(k, x, Cur, what), (t, a) => _clock.Later((int)Math.Ceiling(t.TotalMilliseconds), a),
                () => _clock.NowMs, GapMs, () => { if (Shown) { Hold(); _view.Paint(); } });
        s.Push(v);
    }

    /// A refusal is a line of why, never silent.
    async Task<bool> SetAsync(string part, object value, VolumeState before, string what)
    {
        var (ok, state, error) = await _set(part, value).ConfigureAwait(true);
        if (part == "mute") MutePending = false;
        if (ok && state != null) _st[part == "mute" ? "volume" : part] = state;
        else if (!ok && part == "mute") _st["volume"] = before;   // refused: spring back
        _why = ok ? null : what + (part == "mute" ? " did not take: " : " did not change: ") + OsdModel.Plain(error);
        _view.Paint();   // Sending: the level and the number stay the user's
        return ok;
    }
}
