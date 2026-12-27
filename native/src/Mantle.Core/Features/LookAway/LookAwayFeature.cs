using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Unfold;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.LookAway;

/// <summary>
/// Blurs the screen when the user looks away and shows it again the moment he looks back (lib/features/lookaway.js).
/// <see cref="LookCamera"/> looks, <see cref="LookDecider"/> decides, <see cref="ScreenCover"/> blurs; this opens and
/// closes the camera, says what it does and why, and tries again when something fails. Off by default.
/// </summary>
/// <remarks>
/// The camera is only open while the switch is on and <see cref="PauseNow"/> has no reason. Everything runs on the host
/// thread; no picture ever reaches it. The log and the status carry numbers and decisions, never an app or a window.
/// </remarks>
[Feature("lookaway", "Blur the screen when I look away", false, Rest = true)]
public sealed partial class LookAwayFeature : IFeature
{
    /// <summary>What the App (or a test) brings.</summary>
    /// <param name="Camera">Makes the camera, called on the camera's own thread. Null: there is none, and <paramref name="NoCamera"/> says why.</param>
    /// <param name="Locked">Is the session locked, asked of Windows; null = it did not say, then the lock signals count.</param>
    /// <param name="SinceInputMs">Milliseconds since the last key or mouse input.</param>
    /// <param name="OthersUse">Windows' own record of who uses the camera. It also proves that ours was let go.</param>
    public sealed record Host(
        Func<ILookSource>? Camera = null,
        string? NoCamera = null,
        HostClock? Clock = null,
        ScreenCover? Cover = null,
        SessionSignals? Session = null,
        Func<bool?>? Locked = null,
        Func<long?>? SinceInputMs = null,
        Func<CameraUse>? OthersUse = null);

    private static Host s_host = new();

    /// Called once by the App before the features load.
    public static void Configure(Host host) => s_host = host;

    public const string DelayKey = "delay", TurnKey = "turn";

    public static readonly IReadOnlyList<FeatureOption> Options =
    [
        new FeatureOption(DelayKey, "Blur after looking away for", FeatureOptionKind.Number, 1.5)
        {
            Help = "Uses the camera while it is on, so the camera light stays on. Pictures never leave your PC.",
            Min = 0.5, Max = 10, Step = 0.5, Unit = "s",
        },
        new FeatureOption(TurnKey, "A turned head counts as away", FeatureOptionKind.Choice, "normal")
        {
            Choices = [new FeatureChoice("small", "Small turn"), new FeatureChoice("normal", "Clear turn"), new FeatureChoice("never", "Never, only when no face is seen")],
        },
    ];

    private const string Me = "lookaway";
    private const int Width = 320, Height = 240, TickMs = 1000, FreshReadMs = 3000;
    private const int OpenMs = 20_000, QuietCameraMs = 4000, StuckMs = 5000, MostStuck = 3, StopMs = 2000, RevealAgainMs = 1000;
    private static readonly int[] RetryMs = [10_000, 30_000, 120_000];

    /// <summary>One start of the camera, from Start until it was really let go.</summary>
    private sealed class Cam(ILookCamera camera, long now, bool provable)
    {
        public readonly ILookCamera Camera = camera;
        public readonly long StartedAt = now;
        /// Windows' record said "not in use" before this one opened, so it can prove the end too.
        public readonly bool Provable = provable;
        public readonly TaskCompletionSource Gone = new();
        public long HeardAt = now, LeftAt;
        public bool Watching, Released;
        public int Hz;
        public LookVideo Video;
        public bool Ended => Gone.Task.IsCompleted;
    }

    private enum Pausing { No, Off, Down, Calm, Failed }

    private readonly record struct Pause(Pausing Kind, string Why, string Words);

    private readonly Host _host;
    private readonly Func<ILookCamera>? _make;
    private readonly Dictionary<string, IDisposable> _timers = new(StringComparer.Ordinal);
    private readonly LookDecider _core = new();
    private readonly List<Cam> _leaving = [];
    private IFeatureContext _ctx = null!;
    private HostClock _clock = null!;
    private ScreenCover _cover = null!;
    private SessionSignals _session = null!;
    private Cam? _cam;
    private bool _stopped, _on, _syncing, _again;
    private bool _lockSignal, _lockRead, _asleep, _others, _full, _reading;
    private bool? _testFull, _testOthers;
    private string? _useError, _said, _coverSaid, _coverFault, _revealSaid, _failed;
    private int _fullFails, _ticks, _fails, _covers, _reveals;
    private long _readAt = long.MinValue / 2, _retryAt, _coverAt, _coverNotBefore, _revealNotBefore;
    private bool _revealing;

    public LookAwayFeature() : this(null) { }

    /// Tests bring their own host.
    public LookAwayFeature(Host? host) : this(host, null) { }

    /// ... and may bring the whole camera, thread and all.
    internal LookAwayFeature(Host? host, Func<ILookCamera>? make)
    {
        _host = host ?? s_host;
        _make = make ?? (_host.Camera is { } source ? () => new LookCamera(source) : null);
    }

    /* ---- start and stop ---- */

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _clock = _host.Clock ?? new HostClock();
        _cover = _host.Cover ?? ScreenCover.Shared;
        _session = _host.Session ?? SessionSignals.Shared;
        _on = ctx.Enabled;
        ReadOptions();
        _cover.Changed += OnCover;
        _session.Locked += OnSession;
        ctx.Platform.On("unfold", e => OnPower(e.Body));
        ctx.OnOption("*", (_, _) => { ReadOptions(); Act(); });
        ctx.OnEnabled(on =>
        {
            (_on, _fails, _failed) = (on, 0, null);
            Sync();
        });
        ctx.Command("status", _ => new(Commands.CommandResult.Success(Status())));
        if (ctx.Flags.Test) TestCommands();
        Sync();
        return ValueTask.CompletedTask;
    }

    /// The screen is shown and the camera let go before this returns, or the log says it was not.
    public async ValueTask StopAsync(FeatureStop stop)
    {
        if (_stopped) return;
        _on = false;
        if (_cam is { } cam) Leave(cam);
        _core.Pause("stopped");
        bool blurred = _core.Covered || _cover.State is { Covered: true, By: Me };
        _stopped = true;
        foreach (IDisposable t in _timers.Values) t.Dispose();
        _timers.Clear();
        _cover.Changed -= OnCover;
        _session.Locked -= OnSession;
        var ends = _leaving.Select(c => c.Gone.Task).ToList();
        if (blurred) ends.Add(_cover.RevealAsync(Me));
        Task all = Task.WhenAll(ends);
        if (!all.IsCompleted)
        {
            var late = new TaskCompletionSource();
            using IDisposable t = _clock.Later(TimeSpan.FromMilliseconds(StopMs), late.SetResult);
            await Task.WhenAny(all, late.Task).ConfigureAwait(true);
        }
        if (_leaving.Any(c => !c.Ended || !c.Released)) _ctx.Log("the camera had not let go when look-away stopped: its light may still be on");
    }

    /* ---- what stops it ---- */

    /// The first reason why the camera must be off now, in Electron's order.
    private Pause PauseNow()
    {
        if (!_on) return new(Pausing.Off, "off", "");
        if (_cover.State is { Available: false } gone) return Down(gone.Reason ?? ScreenCover.None);
        if (_make == null) return Down(_host.NoCamera ?? "Mantle has no way to open a camera here");
        if (_lockSignal || _lockRead) return Calm("locked", "the screen is locked");
        if (_asleep) return Calm("asleep", "the PC sleeps");
        if (_testOthers ?? _others) return Calm("another app uses the camera", "another app uses the camera");
        if (_testFull ?? _full) return Calm("full screen", "a full-screen app is in front");
        if (_failed is { } f && _clock.NowMs < _retryAt) return new(Pausing.Failed, f, $"{f}. Trying again in {RetryMs[Math.Clamp(_fails - 1, 0, RetryMs.Length - 1)] / 1000} s");
        return default;

        static Pause Down(string why) => new(Pausing.Down, why, why);
        static Pause Calm(string why, string words) => new(Pausing.Calm, why, $"Paused while {words}");
    }

    private void OnSession(bool locked)
    {
        _lockSignal = locked;
        if (!locked) (_lockRead, _asleep) = (false, false);   // nobody unlocks a sleeping PC
        Sync();
    }

    private void OnPower(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("what", out JsonElement w) || w.ValueKind != JsonValueKind.String) return;
        switch (w.GetString())
        {
            case "suspend": _asleep = true; break;
            case "resume": _asleep = false; break;
            default: return;
        }
        Sync();
    }

    /// Asks Windows what has no signal: the lock (in case one was missed), other apps' use of the camera, a full-screen app.
    private async Task ReadAsync(bool camera, bool front)
    {
        _reading = true;
        try
        {
            if (_host.Locked?.Invoke() is { } locked) _lockRead = locked;
            if (camera && _host.OthersUse?.Invoke() is { } use) (_others, _useError) = (use.Error == null && use.Others > 0, use.Error);
            if (front && _ctx.Flags.Live)
            {
                var r = await _ctx.Platform.CallAsync("foreground", null, TimeSpan.FromMilliseconds(1500)).ConfigureAwait(true);
                bool said = r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("fullscreen", out JsonElement f) && f.ValueKind is JsonValueKind.True or JsonValueKind.False;
                _full = said && r.Result.GetProperty("fullscreen").ValueKind == JsonValueKind.True;
                _fullFails = said ? 0 : _fullFails + 1;
            }
            if (camera && front) _readAt = _clock.NowMs;
        }
        finally { _reading = false; }
        if (!_stopped) Sync();
    }

    private async void Read(bool camera, bool front)
    {
        if (_reading) return;
        try { await ReadAsync(camera, front).ConfigureAwait(true); }
        catch (Exception e) { if (!_stopped) _ctx.Log($"a check failed: {PlatformWords.Kind(e)}"); }
    }

    /* ---- the one place that decides ---- */

    /// Opens or closes the camera, blurs or shows, arms or drops the timers, says it. Called after every change.
    private void Sync()
    {
        if (_stopped) return;
        if (_syncing) { _again = true; return; }
        _syncing = true;
        try
        {
            do
            {
                _again = false;
                Sweep();
                Pause p = PauseNow();
                if (p.Kind != Pausing.No)
                {
                    if (_cam is { } cam) Leave(cam);
                    if (_core.Paused != p.Why) _core.Pause(p.Why);
                }
                else if (_cam == null && _leaving.All(Stuck) && _leaving.Count < MostStuck)
                {
                    if (_clock.NowMs - _readAt > FreshReadMs) Read(true, true);   // first look whether anything speaks against it
                    else Open();
                }
                Act();
                // A lock and a sleep end with a signal; everything else is asked about once a second.
                if (p.Kind is Pausing.Off or Pausing.Down || _lockSignal || _asleep) Cancel("tick");
                else if (!_timers.ContainsKey("tick")) After("tick", TickMs, Tick);
                Report(PauseNow());
            } while (_again && !_stopped);
        }
        finally { _syncing = false; }
    }

    private void Tick()
    {
        After("tick", TickMs, Tick);
        _ticks++;
        long now = _clock.NowMs;
        if (_cam is { } cam)
        {
            if (!cam.Watching && now - cam.StartedAt > OpenMs) Fail("the camera did not answer");
            else if (cam.Watching && now - cam.HeardAt > QuietCameraMs) Fail("the camera stopped answering");
        }
        Read(_ticks % 3 == 0, _ticks % 2 == 0);
        Sync();
    }

    /* ---- the camera ---- */

    private void Open()
    {
        bool provable = _leaving.Count == 0 && _host.OthersUse?.Invoke() is { Error: null, Self: false };
        Cam cam;
        try { cam = new Cam(_make!(), _clock.NowMs, provable); }
        catch (Exception e) { Fail(LookCameraException.Failed, PlatformWords.Kind(e)); return; }
        _cam = cam;
        _core.Pause("starting");
        HostClock clock = _clock;
        cam.Camera.Start(Width, Height, cam.Hz = 3, n => clock.Post(() => Heard(cam, n)));
    }

    private void Leave(Cam cam)
    {
        if (ReferenceEquals(_cam, cam)) _cam = null;
        cam.LeftAt = _clock.NowMs;
        _leaving.Add(cam);
        cam.Camera.Stop();
    }

    private void Heard(Cam cam, LookNews n)
    {
        if (n.What == LookSay.Stopped)
        {
            cam.Released = n.Released;
            cam.Gone.TrySetResult();
            if (_stopped) return;
            if (ReferenceEquals(cam, _cam)) Fail("the camera stopped by itself");
            Sync();
            return;
        }
        if (_stopped || !ReferenceEquals(cam, _cam)) return;   // it was closed meanwhile
        cam.HeardAt = _clock.NowMs;
        switch (n.What)
        {
            case LookSay.Watching:
                (cam.Watching, cam.Video) = (true, n.Video);
                _core.Start(_clock.NowMs);
                _ctx.Log($"the camera is on, {n.Video.Width}x{n.Video.Height}");
                Sync();
                break;
            case LookSay.Seen when cam.Watching:
                (_fails, _failed) = (0, null);
                _core.See(n.Sight, _clock.NowMs);
                Act();
                break;
            case LookSay.Failed:
                Fail(n.Reason ?? LookCameraException.Failed, n.Detail);
                Sync();
                break;
        }
    }

    /// <param name="detail">For the log only.</param>
    private void Fail(string reason, string? detail = null)
    {
        int wait = RetryMs[Math.Min(_fails++, RetryMs.Length - 1)];
        (_failed, _retryAt) = (reason, _clock.NowMs + wait);
        _ctx.Log($"camera stopped: {reason}{(detail == null ? "" : $" ({detail})")}; trying again in {wait / 1000} s");
        if (_cam is { } cam) Leave(cam);
        After("retry", wait, Sync);
    }

    /// It did not let go, or not in time: its light may still be on.
    private bool Stuck(Cam c) => c.Ended && !c.Released || _clock.NowMs - c.LeftAt >= StuckMs;

    /// Forgets the cameras that are really off, and looks again while one is not. Off = its thread closed it without a
    /// fault, and Windows' own record agrees where it can tell.
    private void Sweep()
    {
        if (_leaving.Count == 0) { Cancel("leave"); return; }
        bool? inUse = _cam == null && _leaving.Any(c => c.Ended && c.Provable) && _host.OthersUse?.Invoke() is { Error: null } use ? use.Self : null;
        _leaving.RemoveAll(c => c.Ended && (inUse is { } used && c.Provable ? !used : c.Released));
        if (_leaving.Count == 0) Cancel("leave");
        else if (!_timers.ContainsKey("leave") && (_leaving.Any(c => !Stuck(c)) || _leaving.Any(c => c.Ended && c.Provable)))
            After("leave", _leaving.All(Stuck) ? StuckMs : 250, Sync);
    }

    /* ---- the blur ---- */

    /// Takes in the last key or mouse input, then does what the decision says.
    private void Act(bool byTimer = false)
    {
        if (_stopped) return;
        long now = _clock.NowMs;
        if (_on && _host.SinceInputMs?.Invoke() is { } since and >= 0)
        {
            _core.Input(now - since);
            // The cover ends itself on any input. If it is still up well after one, it is taken down from here.
            if (_core.Covered && !_revealing && now - since > _coverAt && since >= 700 && _cover.State.Covered)
            {
                _core.CoverChanged(false, false);
                RevealNow("a key or the mouse was used, and the cover did not go by itself");
            }
        }
        Wanted w = _core.Tick(now);
        if (w.Want == Want.Reveal) { if (now >= _revealNotBefore) RevealNow(w.Why); }
        else if (w.Want == Want.Cover && !_revealing && now >= _coverNotBefore) CoverNow(w.Why);

        if (_cam is { Watching: true } cam && _core.Rate(now) is > 0 and var hz && hz != cam.Hz) cam.Camera.Rate(cam.Hz = hz);
        // The blur comes when the delay is up, not with the next picture after it.
        if (_core.DueIn(now) is { } due) After("due", (int)Math.Max(byTimer ? 250 : due + 2, _coverNotBefore - now), () => Act(true));
        else Cancel("due");
    }

    private async void CoverNow(string why)
    {
        long at = _coverAt = _clock.NowMs;
        _core.CoverChanged(true, true);
        _ctx.Log($"cover: {why}");
        CoverAnswer a = await _cover.CoverAsync(Me, _ctx.Stopping).ConfigureAwait(true);
        if (_stopped) return;
        if (a.Ok)
        {
            _covers++;
            _coverFault = a.Partial;
            _coverSaid = null;
            if (!_core.Covered && !_revealing && _cover.State is { Covered: true, By: Me }) RevealNow("he was back before the blur was up");
        }
        else if (_core.Covered && _coverAt == at)
        {
            bool input = _host.SinceInputMs?.Invoke() is { } since && _clock.NowMs - since > at;
            _core.CoverChanged(false, !input);
            if (!input)
            {
                _coverNotBefore = _clock.NowMs + 2000;
                _coverFault = a.Reason ?? "the screen cover gave no reason";
                if (_coverSaid != _coverFault) _ctx.Log($"cover failed: {_coverSaid = _coverFault}");
            }
        }
        Sync();
    }

    private async void RevealNow(string why)
    {
        if (_revealing) return;
        _revealing = true;
        if (_revealSaid == null) _ctx.Log($"reveal: {why}");
        CoverAnswer a = await _cover.RevealAsync(Me).ConfigureAwait(true);
        _revealing = false;
        if (_stopped) return;
        if (a.Ok || !_cover.State.Covered)
        {
            _reveals++;
            _core.CoverChanged(false, true);
            Shown();
        }
        else
        {
            // The decision still says "show it". Without this wait the Sync below would ask again at once, for ever.
            _revealNotBefore = _clock.NowMs + RevealAgainMs;
            if (_revealSaid != (a.Reason ?? "")) _ctx.Log($"reveal failed: {_revealSaid = a.Reason ?? ""}; trying again every second");
            After("reveal", RevealAgainMs, () =>
            {
                if (_cover.State is { Covered: true, By: Me }) { RevealNow(why); return; }
                Shown();
                if (_core.Covered) _core.CoverChanged(false, true);   // it is somebody else's now
                Sync();
            });
        }
        Sync();
    }

    /// Nothing is left to try again, so a later cover is not taken down by an old retry.
    private void Shown()
    {
        (_revealNotBefore, _revealSaid) = (0, null);
        Cancel("reveal");
    }

    private void OnCover(CoverState s)
    {
        if (_stopped) return;
        if (!s.Covered) Shown();
        if (!s.Covered && _core.Covered)
        {
            _core.CoverChanged(false, _revealing);
            if (!_revealing && s.Available) _ctx.Log("the cover was taken down by input or the provider: waiting for a fresh look away");
        }
        Sync();
    }

    /* ---- what it says ---- */

    private void Report(Pause p)
    {
        const string stuck = "The camera did not let go: its light may still be on";
        bool held = _leaving.Any(Stuck);
        (bool ok, string? text) = p.Kind switch
        {
            Pausing.Off => (!held, held ? stuck : null),
            Pausing.Calm => (!held, $"{p.Words}. {(held ? stuck : _leaving.Count > 0 || _cam != null ? "Switching the camera off" : "The camera is off")}"),
            Pausing.No when held && _cam == null => (false, stuck),
            Pausing.No => (true, (_cam is { Watching: true } ? "Watching. The camera light is on" : "Starting the camera") + Notes()),
            _ => (false, held ? $"{p.Words}. {stuck}" : p.Words),
        };
        string now = text ?? "off (camera off)";
        if (now == _said) return;
        _said = now;
        _ctx.Health(ok, text);
        _ctx.Log("now: " + now);
    }

    private string Notes()
    {
        var notes = new List<string>(3);
        if (_fullFails >= 2) notes.Add("a full-screen app does not pause it: Mantle's helper did not answer");
        if (_useError is { } e) notes.Add($"it cannot tell when another app uses the camera: {e}");
        if (_coverFault is { } c) notes.Add($"the last blur did not work: {c}");
        return notes.Count == 0 ? "" : ". Note: " + string.Join("; ", notes);
    }

    private void ReadOptions()
    {
        _core.DelayMs = _ctx.Settings.TryGet(DelayKey, out JsonElement d) && d.ValueKind == JsonValueKind.Number && d.TryGetDouble(out double s) ? (long)(Math.Clamp(s, 0.5, 10) * 1000) : 1500;
        _core.Turn = _ctx.Settings.TryGet(TurnKey, out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "normal";
    }

    private void After(string name, int ms, Action then)
    {
        Cancel(name);
        _timers[name] = _clock.Later(TimeSpan.FromMilliseconds(ms), () => { _timers.Remove(name); if (!_stopped) then(); });
    }

    private void Cancel(string name) { if (_timers.Remove(name, out IDisposable? t)) t.Dispose(); }
}
