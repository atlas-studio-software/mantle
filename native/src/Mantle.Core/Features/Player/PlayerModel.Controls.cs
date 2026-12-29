using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Player;

// The controls: play, seek, sound, speed, order, subtitles, sound tracks, menus.
public sealed partial class PlayerModel
{
    public static readonly IReadOnlyList<double> Speeds = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2];
    const double BackRestarts = 3, NearEnd = 0.05;

    // ---- play and pause ----

    /// <summary>Want null: the other of the two. While a file is still opening it decides whether it starts.</summary>
    public void PlayPause(bool? want = null)
    {
        if (_closed || Cant is not null) return;
        if (Current is null) {
            if (Loading) { _wantPlay = want ?? !_wantPlay; Raise(PlayerPart.Transport); }
            else if (_items.Count > 0 && want != false) _ = PlayAtAsync(Math.Max(0, Index));
            return;
        }
        if (!_opened) { _wantPlay = want ?? !_wantPlay; Raise(PlayerPart.Transport); return; }
        bool go = want ?? !Playing;
        if (!go) { _wantPlay = false; _engine.Pause(); return; }
        if (Ended) { Ended = false; Position = 0; _engine.Seek(0); }
        _wantPlay = true;
        _engine.Play();
    }

    /// <summary>Windows' Stop: paused, with the place kept.</summary>
    public void Stop() { PlayPause(false); SavePlace(true); }

    /// <summary>What the play button shows: a file that is opening and will start already shows Pause.</summary>
    public bool ShowsPause => Playing || (Loading && _wantPlay);
    public string PlayTitle => ShowsPause ? "Pause (Space)" : "Play (Space)";
    public string PlayName => ShowsPause ? "Pause" : "Play";
    /// <summary>The big play button over a video that is paused.</summary>
    public bool ShowsBigPlay => Current is { IsVideo: true } && _opened && Cant is null && !Playing;

    // ---- seek ----

    double? _drag;
    /// <summary>Where the bar's knob and the clock are: the drag, else the playing place.</summary>
    public double ShownPosition => _drag ?? Position;
    public double Fraction => Duration > 0 ? Math.Clamp(ShownPosition / Duration, 0, 1) : 0;
    public string PositionText => PlayerFormats.Clock(ShownPosition);
    public string DurationText => Duration > 0 ? PlayerFormats.Clock(Duration) : "--:--";
    public string PositionName => PositionText + " of " + DurationText;
    /// <summary>The clock over the bar at a place along it, or null when the length is not known.</summary>
    public string? PreviewText(double fraction) => Duration > 0 ? PlayerFormats.Clock(Math.Clamp(fraction, 0, 1) * Duration) : null;
    public bool CanSeek => _opened && Duration > 0 && Cant is null;

    public void SeekDrag(double fraction) { if (!CanSeek) return; _drag = Math.Clamp(fraction, 0, 1) * Duration; Raise(PlayerPart.Position); }
    public void SeekDrop() { if (_drag is not { } to) return; _drag = null; SeekTo(to); }
    public void SeekCancel() { if (_drag is null) return; _drag = null; Raise(PlayerPart.Position); }

    public void SeekTo(double seconds)
    {
        if (!CanSeek || !double.IsFinite(seconds)) return;
        Position = Math.Clamp(seconds, 0, Duration);
        if (Position < Duration) Ended = false;
        _engine.Seek(Position);
        Raise(PlayerPart.Position | PlayerPart.Session | SubtitleStep());
    }
    public void SeekBy(double by) { if (CanSeek) SeekTo(Math.Clamp(Position + by, 0, Math.Max(0, Duration - NearEnd))); }
    public void SeekEnd() { if (CanSeek) SeekTo(Math.Max(0, Duration - 0.1)); }

    // ---- volume ----

    public void SetVolume(double volume)
    {
        if (!double.IsFinite(volume)) return;
        double v = Math.Clamp(Math.Round(volume, 2, MidpointRounding.AwayFromZero), 0, 1);
        Volume(v, State.Muted && v <= 0);
    }
    /// <summary>Turning it down while muted stays muted; turning it up is heard.</summary>
    public void VolumeBy(double by)
    {
        double v = Math.Clamp(Math.Round(State.Volume + by, 2, MidpointRounding.AwayFromZero), 0, 1);
        Volume(v, State.Muted && by < 0);
    }
    public void ToggleMute()
    {
        if (!State.Muted && State.Volume > 0) Volume(State.Volume, true);
        else Volume(State.Volume > 0 ? State.Volume : 0.5, false);
    }
    void Volume(double v, bool muted)
    {
        SetState(State with { Volume = v, Muted = muted });
        _engine.SetVolume(v, muted);
        Raise(PlayerPart.Transport);
    }
    /// <summary>What the slider shows: nothing while muted.</summary>
    public double ShownVolume => State.Muted ? 0 : State.Volume;
    public string VolumeText => (int)Math.Round(ShownVolume * 100) + "%";
    /// <summary>"mute", "low" or "high": which of the three icons.</summary>
    public string VolumeIcon => ShownVolume <= 0 ? "mute" : ShownVolume < 0.5 ? "low" : "high";
    public string MuteTitle => ShownVolume <= 0 ? "Unmute (M)" : "Mute (M)";

    // ---- speed ----

    public static string SpeedWord(double s) => s.ToString("0.##", CultureInfo.InvariantCulture) + "×";
    public string SpeedText => SpeedWord(State.Speed);
    public void SetSpeed(double speed)
    {
        if (!Speeds.Contains(speed)) return;
        SetState(State with { Speed = speed });
        _engine.SetSpeed(speed);
        Raise(PlayerPart.Transport | PlayerPart.Session);
    }
    public void StepSpeed(int by)
    {
        int at = 0;
        for (int i = 0; i < Speeds.Count; i++) if (Math.Abs(Speeds[i] - State.Speed) < Math.Abs(Speeds[at] - State.Speed)) at = i;
        double to = Speeds[Math.Clamp(at + by, 0, Speeds.Count - 1)];
        SetSpeed(to);
        Say(to == 1 ? "Speed normal" : "Speed " + SpeedWord(to));
    }

    // ---- order ----

    public bool CanPrevious => _items.Count > 0;
    public bool CanNext => _items.Count > 1 || (_items.Count > 0 && State.Repeat != RepeatMode.Off);
    public string ShuffleTitle => State.Shuffle ? "Shuffle: on (S)" : "Shuffle: off (S)";
    public string RepeatTitle => "Repeat: " + (State.Repeat switch { RepeatMode.All => "all", RepeatMode.One => "this one", _ => "off" }) + " (R)";

    public void ToggleShuffle(bool say = false) => SetShuffle(!State.Shuffle, say);
    void SetShuffle(bool on, bool say)
    {
        if (on != State.Shuffle) { SetState(State with { Shuffle = on }); _order = null; Raise(PlayerPart.Transport); }
        if (say) Say(on ? "Shuffle on" : "Shuffle off");
    }
    public void StepRepeat(bool say = false)
    {
        var to = State.Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        SetState(State with { Repeat = to });
        Raise(PlayerPart.Transport | PlayerPart.Session);
        if (say) Say(to switch { RepeatMode.All => "Repeat all", RepeatMode.One => "Repeat this one", _ => "Repeat off" });
    }

    /// The order shuffle plays in: the current one first, the rest mixed; made again when the queue changes.
    List<int>? Order()
    {
        if (!State.Shuffle) return null;
        if (_order is null || _order.Count != _items.Count) {
            var rest = Enumerable.Range(0, _items.Count).Where(i => i != Index).ToList();
            for (int i = rest.Count - 1; i > 0; i--) { int j = _random.Next(i + 1); (rest[i], rest[j]) = (rest[j], rest[i]); }
            if (Index >= 0) rest.Insert(0, Index);
            _order = rest;
        }
        return _order;
    }
    int Step(int dir)
    {
        int n = _items.Count;
        if (n == 0) return -1;
        var o = Order();
        int to = (o is null ? Index : o.IndexOf(Index)) + dir;
        if (to < 0 || to >= n) { if (State.Repeat != RepeatMode.All) return -1; to = (to + n) % n; }
        return o is null ? to : o[to];
    }

    /// <summary>Auto: the item ended by itself.</summary>
    public void Next(bool auto = false)
    {
        if (_closed || _items.Count == 0) return;
        if (auto && State.Repeat == RepeatMode.One) { SeekTo(0); _wantPlay = true; _engine.Play(); return; }
        int to = Step(1);
        if (to >= 0) _ = PlayAtAsync(to);
        else if (!auto) Say("That was the last item in the play queue");
    }
    public void Previous()
    {
        if (_closed || _items.Count == 0) return;
        int to = Position > BackRestarts ? -1 : Step(-1);
        if (to >= 0) _ = PlayAtAsync(to); else SeekTo(0);
    }

    // ---- subtitles ----

    readonly List<(SubtitleFile File, SubtitleText Text)> _subs = [];
    public IReadOnlyList<string> Subtitles => _subs.Select(s => s.File.Label).ToList();
    /// <summary>Which one is on; -1: off.</summary>
    public int SubtitleChoice { get; private set; } = -1;
    /// <summary>The words on screen now, or null.</summary>
    public string? SubtitleLine { get; private set; }
    /// <summary>When the words change next, so the window can wake for it instead of asking; null: no more.</summary>
    public double? SubtitleNext { get; private set; }
    int BuiltInText => Current?.Probe.Tracks.Count(t => t.Type == TrackType.Text) ?? 0;
    public bool CanSubtitles => _subs.Count > 0 || BuiltInText > 0;
    public bool SubtitlesOn => SubtitleChoice >= 0;
    public string SubtitlesTitle => CanSubtitles ? "Subtitles (C)" : "No subtitles for this file: put a .srt or .vtt with the same name next to it";

    async Task LoadSubtitlesAsync(PreparedFile f, int gen)
    {
        if (f.Subtitles.Count == 0) return;
        string? bad = null;
        var good = new List<(SubtitleFile, SubtitleText)>();
        foreach (var s in f.Subtitles) {
            SubtitleText t;
            try { t = await _back.SubtitleAsync(s.Path); } catch (Exception e) when (e is not OutOfMemoryException) { t = new([], Plain(e)); }
            if (_closed || gen != _gen) return;
            if (t.Cues.Count > 0) good.Add((s, t)); else bad ??= t.Reason ?? "there are no lines in it";
        }
        _subs.AddRange(good);
        SubtitleChoice = State.Subtitles && _subs.Count > 0 ? 0 : -1;
        Raise(PlayerPart.Transport | PlayerPart.Subtitle | SubtitleStep());
        if (bad is not null) Say("A subtitle file could not be used: " + bad, warn: true);
    }

    PlayerPart SubtitleStep()
    {
        string? line = null; double? next = null;
        if (SubtitleChoice >= 0 && SubtitleChoice < _subs.Count) {
            var t = _subs[SubtitleChoice].Text;
            line = t.At(Position); next = t.NextChange(Position);
        }
        bool same = line == SubtitleLine;
        SubtitleLine = line; SubtitleNext = next;
        return same ? PlayerPart.None : PlayerPart.Subtitle;
    }

    /// <summary>-1: off. It is remembered for the next file.</summary>
    public void PickSubtitles(int i)
    {
        SubtitleChoice = i >= 0 && i < _subs.Count ? i : -1;
        SetState(State with { Subtitles = SubtitleChoice >= 0 });
        SubtitleStep();
        Raise(PlayerPart.Transport | PlayerPart.Subtitle);
    }
    public void ToggleSubtitles()
    {
        if (_subs.Count == 0) { Say("No subtitles for this file"); return; }
        PickSubtitles(SubtitlesOn ? -1 : 0);
        Say(SubtitlesOn ? "Subtitles: " + _subs[SubtitleChoice].File.Label : "Subtitles off");
    }

    // ---- sound tracks ----

    public IReadOnlyList<SoundTrack> Sounds { get; private set; } = [];
    public int Sound { get; private set; }
    public bool CanSound => Sounds.Count > 1;
    public string SoundTitle => CanSound ? "Sound track (" + Sounds.Count + ")" : _silent ? "No speakers or headphones are connected" : "This file has one sound track";
    public static string SoundName(SoundTrack t, int i) =>
        !string.IsNullOrWhiteSpace(t.Label) ? t.Label.Trim() : !string.IsNullOrWhiteSpace(t.Language) ? t.Language.Trim().ToUpperInvariant() : "Track " + (i + 1);
    public void PickSound(int i)
    {
        if (i < 0 || i >= Sounds.Count || i == Sound) return;
        Sound = i;
        _engine.PickSound(i);
        Raise(PlayerPart.Transport);
    }

    // ---- menus ----

    public PlayerMenu? Menu { get; private set; }
    /// <summary>Open a menu, or close it when it is the one that is open.</summary>
    public void ToggleMenu(PlayerMenuKind kind)
    {
        if (Menu?.Kind == kind) { CloseMenu(); return; }
        if (kind == PlayerMenuKind.Sound && !CanSound || kind == PlayerMenuKind.Subtitles && !CanSubtitles) return;
        Menu = kind switch {
            PlayerMenuKind.Speed => new(kind, "Speed", Speeds.Select(s => Item(s == 1 ? "Normal" : SpeedWord(s), s == State.Speed, () => SetSpeed(s))).ToList(), null),
            PlayerMenuKind.Sound => new(kind, "Sound track", Sounds.Select((t, i) => Item(SoundName(t, i), i == Sound, () => PickSound(i))).ToList(), null),
            _ => new(kind, "Subtitles", [Item("Off", !SubtitlesOn, () => PickSubtitles(-1)), .. _subs.Select((s, i) => Item(s.File.Label, i == SubtitleChoice, () => PickSubtitles(i)))], SubtitleNote()),
        };
        IdleArm();
        Raise(PlayerPart.Menu);
    }
    PlayerMenuItem Item(string label, bool on, Action pick) => new(label, on, () => { CloseMenu(); pick(); });
    string? SubtitleNote()
    {
        if (BuiltInText is > 0 and var n) {
            string kind = Current!.Probe.Tracks.First(t => t.Type == TrackType.Text).Label;
            return "This file has " + n + " built-in subtitle track" + (n == 1 ? "" : "s") + " (" + kind + ") Mantle Player can't show yet";
        }
        return _subs.Count == 0 ? "Put a .srt or .vtt file with the same name next to the video" : null;
    }
    public void CloseMenu() { if (Menu is null) return; Menu = null; IdleArm(); Raise(PlayerPart.Menu); }
}
