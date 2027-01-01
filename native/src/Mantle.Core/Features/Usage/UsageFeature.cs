using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Usage;

/// <summary>An app's picture as the host found it. <paramref name="Known"/> false = it could not ask now, so it is asked again later;
/// true with no picture = the program has none.</summary>
public sealed record UsageIcon(bool Known, string? DataUrl);

/// <summary>
/// Screen time and Power use (lib/features/usage.js): the switch, the watch for the app in front, a reading every 5 minutes, the
/// clean-ups. Its state and its files live behind ONE queue (<see cref="UsageQueue"/>), never on the host's thread: what comes
/// in (commands, events, timers) is posted there in order, what goes out (helper, settings, health, log) is posted back.
/// It keeps counting while a game runs: that is what it is for. Never an app's name, file or title in a log line or a reason.
/// </summary>
[Feature("usage", "Power use and screen time", true)]
public sealed partial class UsageFeature : IFeature
{
    internal const long Period = 300_000, Late = 150_000, First = 15_000, FlushEvery = 300_000, NowFresh = 10_000, NowGap = 1_000, Day = 86_400_000;
    internal const int IconsMax = 64;
    /// <summary>Pushed without content when the feature has started, or it or one of its options was switched: whoever shows its state asks again.</summary>
    public const string ChangedEvent = "usage.changed";
    internal const string
        Off = "Power use and screen time is off: turn it on in Mantle's tray menu",
        TooOld = "Mantle's helper program is older than this feature; restart Mantle",
        PowerOff = "Power use is off in Mantle Settings (Power use and screen time)",
        Restarting = "Mantle's helper program is restarting; try again in a moment",
        TestRun = "This is a test run: the helper program does not watch Windows",
        NoAnswer = "Windows did not answer in time; try again in a moment",
        NoReading = "Windows did not hand over the reading; try again in a moment",
        Unreadable = "Windows sent an unreadable reading; try again in a moment";

    public static IReadOnlyList<FeatureOption> Options { get; } = [
        new("power", "Power use in quick settings", FeatureOptionKind.Bool, true) { Help = "Which apps use the most power, from each app's processor and graphics use" },
        new("screentime", "Screen time", FeatureOptionKind.Bool, false) {
            Help = "Off until you turn it on. Keeps each app’s file name, product name, icon and time in front on this PC only, deleted after 30 days, plus its power estimate for 3 days while Power use is on. Never window titles or full paths." },
        new("idleMin", "Away after no input for", FeatureOptionKind.Number, 5) {
            Help = "Screen time stops counting after this long without a key or mouse move, unless a video keeps the screen on", Min = 1, Max = 60, Step = 1, Unit = "min" },
    ];

    /// <summary>What the host gives (App.xaml.cs, block "usage wiring"); tests make their own.</summary>
    /// <param name="DataRoot">Its files live in &lt;DataRoot&gt;\usage, where Electron Mantle kept them.</param>
    /// <param name="Files">The ONE write gate.</param>
    /// <param name="OwnWindow">One of Mantle's own windows by its handle, null = not known. Asked off the host's thread.</param>
    /// <param name="Icon">A program's picture by its path. Asked on the host's thread.</param>
    /// <param name="Queue">Tests: where its work runs, instead of a queue of its own.</param>
    /// <param name="Pid">Tests: Mantle's process.</param>
    public sealed record Host(string DataRoot, SafeFile Files, HostClock? Clock = null, Func<string, UsageOwnWindow?>? OwnWindow = null,
        Func<string, Task<UsageIcon>>? Icon = null, SynchronizationContext? Queue = null, int Pid = 0);
    static Host? _configured;
    public static void Configure(Host h) => _configured = h;

    readonly Host? _given;
    public UsageFeature() { }
    public UsageFeature(Host h) { _given = h; }

    /// <summary>The switches, read on the host's thread and handed over whole.</summary>
    sealed record Opts(bool Enabled, bool Power, bool ScreenTime, int IdleMin)
    {
        public bool Counts => Enabled && ScreenTime;
        public bool Measures => Enabled && Power;
        public bool Wanted => Counts || Measures;
        public long IdleMs => IdleMin * 60_000L;
    }

    // ---- set once at install
    IFeatureContext _ctx = null!;
    HostClock _clock = null!;
    SynchronizationContext _queue = null!;
    Host _h = null!;
    int _pid;
    UsageDays _days = null!;
    UsageStore _store = null!;

    // ---- on the queue only
    ScreenTime _st = null!;
    Opts _o = new(false, true, false, 5);
    bool _stopped, _ready;
    string? _watchSent, _watchWhy, _watchNote, _healthCmds, _healthWatch, _told;
    long? _lastTickAt, _testNow;
    long _lastFlush;
    int _beat;
    IDisposable? _tick, _house;
    bool _stripped, _cleared;
    bool _mayWatch;                                                  // the helper may be watching: told to, and not yet heard that it stopped
    readonly HashSet<string> _iconAsking = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _saidFailed = new(StringComparer.Ordinal);

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        // nobody said where its files live: a folder of its own, and a gate that refuses, so nothing is ever kept
        _h = _given ?? _configured ?? new Host(Path.GetTempPath(), new SafeFile(WriteGate.Never("this Mantle did not say where its usage files live")));
        _clock = _h.Clock ?? new HostClock();
        _queue = _h.Queue ?? new UsageQueue(e => Say("a step failed: " + PlatformWords.Kind(e)));
        _pid = _h.Pid != 0 ? _h.Pid : Environment.ProcessId;
        _days = new(_clock.Time.LocalTimeZone);
        _store = new(Path.Combine(_h.DataRoot, "usage"), _h.Files, _days, Say);
        _cost = new(Wall());

        var start = Read();
        Post(() => { Start(start); return Task.CompletedTask; });

        ctx.Platform.On("usage", e => Post(() => OnEvent(EventOf(e.Body))));
        ctx.Platform.On("battery", e => { if (Text(e.Body, "via") == "ac") Post(() => { _acFlip = true; return Task.CompletedTask; }); });
        ctx.Platform.OnStatus(s => { bool ready = s.Ready; Post(() => { _ready = ready; if (!ready) Away(); return Task.CompletedTask; }); });
        ctx.Platform.OnReady(() => { var o = Read(); Post(() => OnHelper(o)); });
        ctx.OnEnabled(_ => Changed());
        ctx.OnOption("*", (_, _) => Changed());
        Commands();
        Tell();                                                      // a panel that asked before this was up asks again
        return default;
    }

    /// <summary>On the host's thread: what is open is closed and saved once, and the host's thread is free meanwhile.</summary>
    public async ValueTask StopAsync(FeatureStop stop)
    {
        bool watching = await Run(() => {
            bool was = _ready && _mayWatch;
            long now = Now();
            _stopped = true;
            Unschedule();
            _house?.Dispose();
            _house = null;
            CheckGap(now);
            _st.Cut(now);
            Save();
            return Task.FromResult(was);
        }).ConfigureAwait(true);
        if (!watching) return;
        // not waited for: a helper that is slow or gone must not hold up the stop
        try { _ = _ctx.Platform.CallAsync("usage.watch", new JsonObject { ["on"] = false }, TimeSpan.FromMilliseconds(1500)).AsTask()
            .ContinueWith(static t => _ = t.Exception, TaskScheduler.Default); }
        catch (Exception e) { _ctx.Log("usage: the watch could not be ended: " + PlatformWords.Kind(e)); }
    }

    // ---------------------------------------------------------------- the two threads

    /// <summary>Work on the queue, in order. Never throws to the caller; a failure is said without an app's name.</summary>
    void Post(Func<Task> work) => _queue.Post(async _ => {
        try { await work(); }
        catch (Exception e) { Say("a step failed: " + PlatformWords.Kind(e)); }
    }, null);

    /// <summary>Work on the queue whose answer someone waits for.</summary>
    Task<T> Run<T>(Func<Task<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Post(async _ => {
            try { done.TrySetResult(await work()); }
            catch (Exception e) { done.TrySetException(e); }
        }, null);
        return done.Task;
    }

    /// <summary>Work on the host's thread, awaited from the queue.</summary>
    Task<T> OnHost<T>(Func<ValueTask<T>> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _clock.Post(async () => {
            try { done.TrySetResult(await work().ConfigureAwait(true)); }
            catch (Exception e) { done.TrySetException(e); }
        });
        return done.Task;
    }

    async Task<PlatformReply> Call(string verb, JsonObject? args = null, int ms = 4000)
    {
        try { return await OnHost(() => _ctx.Platform.CallAsync(verb, args, TimeSpan.FromMilliseconds(ms))); }
        catch (Exception e) { return PlatformReply.Fail(PlatformOutcome.Failed, e.GetType().Name); }
    }

    Task Wait(long ms)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _clock.Later(TimeSpan.FromMilliseconds(ms), () => done.TrySetResult());
        return done.Task;
    }

    void Say(string text) { string line = "usage: " + UsageWords.Scrub(text); _clock.Post(() => _ctx.Log(line)); }

    long Wall() => _clock.Time.GetUtcNow().ToUnixTimeMilliseconds();
    long Now() => _testNow ?? Wall();

    // ---------------------------------------------------------------- the switches

    /// <summary>On the host's thread.</summary>
    Opts Read()
    {
        var s = _ctx.Settings;
        double idle = s.TryGet("idleMin", out var m) && m.ValueKind == JsonValueKind.Number && m.TryGetDouble(out double d) && double.IsFinite(d) ? d : 5;
        return new(_ctx.Enabled, !(s.TryGet("power", out var p) && p.ValueKind == JsonValueKind.False),
            s.TryGet("screentime", out var t) && t.ValueKind == JsonValueKind.True, (int)Math.Clamp(Math.Round(idle), 1, 60));
    }

    void Changed()
    {
        var o = Read();
        Post(() => { Apply(o); return Task.CompletedTask; });
        Tell();                                                      // who asks now is answered after the step above
    }

    void Tell() => _ctx.Broadcast(ChangedEvent, FeatureOptions.Parse("{}"));

    void Start(Opts o)
    {
        long now = Now();
        _st = new(_days, _store.LoadScreentime());
        _st.SetOn(false, now);                                       // it starts switched on by itself
        _lastFlush = now;
        if (o.Power && _store.Migrate(now) is { } why) Say("the older power history was not taken over: " + why);
        Apply(o);
        Housekeep();
    }

    Task OnHelper(Opts o)
    {
        _ready = true;
        _watchSent = null;
        Apply(o);
        return RefreshFg(restarted: true);
    }

    /// <summary>The helper is gone: nobody sees what is in front, so nothing counts until it is back and says so (Electron counted on).</summary>
    void Away()
    {
        _watchSent = null;
        _mayWatch = false;
        if (!_stopped) _st.Apply(new("shell"), Now());
    }

    /// <summary>The switches as they are now. Harmless when nothing changed.</summary>
    void Apply(Opts o)
    {
        if (_stopped) return;
        long now = Now();
        var was = _o;
        _o = o;
        bool on = o.Counts && !was.Counts;
        if (on) NewBase();                                           // no app row for the time before the switch
        if (!o.Measures) { NewBase(); _last = null; }
        if (!o.Wanted) _livePaths.Clear();
        PrivacyPass();
        _st.SetOn(o.Counts, now);
        if (o.Wanted) { Go(() => SendWatch(true)); Schedule(now); }
        else {
            if (_mayWatch) Go(() => SendWatch(false));
            Unschedule();
            _lastTickAt = null;
        }
        if (on) Go(() => RefreshFg());
        if (was.Counts && !o.Counts) Flush(now, force: true);
        TellHealth();
    }

    /// <summary>Started from the queue, not waited for.</summary>
    async void Go(Func<Task> work)
    {
        try { await work(); }
        catch (Exception e) { Say("a step failed: " + PlatformWords.Kind(e)); }
    }

    /// <summary>What a switch that is off may not leave on the disk. Tried again at the next change and every day until it is done.</summary>
    void PrivacyPass()
    {
        if (!_o.Power) {
            _stripped = false;
            if (_cleared) return;
            bool had = _store.HasPower();
            var why = _store.ClearPower();
            _cleared = why == null;
            if (why != null) Say("power use is off, but its history is not deleted yet: " + why);
            else if (had) Say("power use is off: power history deleted");
            return;
        }
        _cleared = false;
        if (_o.ScreenTime) { _stripped = false; return; }
        if (_stripped) return;
        var left = _store.StripPower();
        _stripped = left == null;
        if (left != null) Say("screen time is off, but the power history still has app rows: " + left);
    }

    // ---------------------------------------------------------------- the beat, the files

    void Schedule(long now)
    {
        if (_tick != null || _stopped) return;
        int beat = ++_beat;
        long due = _lastTickAt is { } last ? Math.Clamp(last + Period - now, 1000, Period) : First;
        _tick = _clock.Later(TimeSpan.FromMilliseconds(due), () => Post(async () => {
            if (beat != _beat || _stopped) return;
            try { await Tick(Now()); }
            finally {
                if (beat == _beat) { _tick = null; if (_o.Wanted) Schedule(Now()); }
            }
        }));
    }

    void Unschedule() { _beat++; _tick?.Dispose(); _tick = null; }

    async Task<string?> Tick(long now)
    {
        CheckGap(now);
        _lastTickAt = now;
        _st.Settle(now, _o.IdleMs);
        string? said = null;
        if (_o.Measures) {
            var (cur, why) = await TakeSample();
            if (_stopped) return null;
            if (cur != null && _o.Measures) said = Bucket(cur, Now());
            else said = why;
        }
        if (_watchSent == null && _o.Wanted) await SendWatch(true);
        if (!_stopped) Flush(Now(), force: false);
        return said;
    }

    /// <summary>A beat that is long overdue: the PC slept and nobody said so. Nothing counts from the last beat on.</summary>
    void CheckGap(long now)
    {
        if (_lastTickAt is not { } last || now - last <= Period + Late) return;
        _st.Cut(Math.Max(last, _st.OpenSince ?? 0), now);
        _slept = true;
        _lastTickAt = now;
    }

    void Flush(long now, bool force)
    {
        if (!force && now >= _lastFlush && now - _lastFlush < FlushEvery - 5000) return;
        _lastFlush = now;
        _st.Prune(now);
        _store.Prune(now);
        Save();
    }

    /// <summary>Null = saved, or nothing to save. A file that refuses is tried again at the next beat.</summary>
    string? Save()
    {
        if (!_st.Dirty) return null;
        var why = _store.SaveScreentime(_st.Data);
        if (why == null) _st.Dirty = false;
        return why;
    }

    /// <summary>At the start and every day, whatever the switches say: what is too old goes.</summary>
    void Housekeep()
    {
        if (_stopped) return;
        PrivacyPass();
        if (!_o.Wanted && _mayWatch) Go(() => SendWatch(false));     // an "off" that was not answered
        long now = Now();
        _st.Prune(now);
        _store.Prune(now);
        Save();
        _house?.Dispose();
        _house = _clock.Later(TimeSpan.FromMilliseconds(Day), () => Post(() => { Housekeep(); return Task.CompletedTask; }));
        _houseRuns++;
    }
    int _houseRuns;

    // ---------------------------------------------------------------- the helper

    /// <summary>A failed call in words for a page; the health and the log get theirs.</summary>
    string Refused(PlatformReply r, string what)
    {
        string err = r.Error ?? "";
        if (OldHelper().IsMatch(err)) { _healthCmds = TooOld; TellHealth(); return TooOld; }
        if (err.Contains("passive", StringComparison.OrdinalIgnoreCase)) return TestRun;
        string line = UsageWords.Scrub(err);
        if (!_saidFailed.TryGetValue(what, out var before) || before != line) { _saidFailed[what] = line; Say(what + " failed: " + line); }
        return r.Outcome is PlatformOutcome.TimedOut or PlatformOutcome.Expired ? NoAnswer : !_ready ? Restarting : NoReading;
    }

    void Answered(string what)
    {
        _saidFailed.Remove(what);
        if (_healthCmds == null) return;
        _healthCmds = null;
        TellHealth();
    }

    [GeneratedRegex("unknown command|unknown cmd|no such command", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OldHelper();

    void TellHealth()
    {
        string? why = !_o.Wanted ? null : _healthCmds ?? _healthWatch;
        if (why == _told || _stopped) return;
        _told = why;
        _clock.Post(() => _ctx.Health(why == null, why));
    }

    async Task SendWatch(bool on)
    {
        if (!_ready) { _watchSent = null; return; }                  // OnHelper sends it
        if (on) _mayWatch = true;
        string key = on ? "on:" + _o.IdleMin : "off";
        if (_watchSent == key) return;
        _watchSent = key;
        var r = await Call("usage.watch", new JsonObject { ["on"] = on, ["idleMs"] = _o.IdleMs });
        if (_stopped || _watchSent != key) return;                   // a newer one is under way
        if (!r.Ok) { _watchSent = null; _watchWhy = Refused(r, "usage.watch"); _watchNote = null; return; }
        if (!on) _mayWatch = false;
        Answered("usage.watch");
        string? reason = Text(r.Result, "reason") is { Length: > 0 } s ? UsageWords.Scrub(s) : null;
        bool refused = on && Prop(r.Result, "ok").ValueKind == JsonValueKind.False;
        _watchWhy = refused ? "Windows did not let Mantle watch which app is in front (" + (reason ?? "no reason given") + "), so screen time is not counted" : null;
        _healthWatch = refused ? "screen time cannot watch the window in front: " + (reason ?? "no reason given") : null;
        _watchNote = on && !refused && reason != null ? "Screen time may count too much: " + reason : null;
        TellHealth();
    }

    /// <summary>Ask what is in front now: at the start, after the lock screen or a sleep, and after the helper restarted.</summary>
    async Task RefreshFg(bool restarted = false)
    {
        if (_stopped || !_o.Counts || !_ready) return;
        var r = await Call("usage.fg");
        if (_stopped || !_o.Counts || !_ready) return;
        if (!r.Ok) { Refused(r, "usage.fg"); return; }
        Answered("usage.fg");
        var ev = EventOf(r.Result);
        bool shell = ev.Kind == "shell" || Prop(r.Result, "shell").ValueKind == JsonValueKind.True || ev.Pid <= 0;
        if (restarted) {
            // the helper was away: it missed the wake-up, or the unlock, that would have said so
            if (_st.Paused == "asleep") _st.Apply(new("resume"), Now());
            if (_st.Paused == "locked" && !shell && !UsageApps.ShellApp(ev)) _st.Apply(new("unlock"), Now());
        }
        OnFront(shell ? new("shell") : ev with { Kind = "fg" }, Now());
        double idle = ev.IdleMs ?? 0;
        if (idle >= _o.IdleMs) _st.Apply(new("idle") { IdleMs = idle }, Now());
        else if (_st.Paused == "idle") _st.Apply(new("active") { AgoMs = idle }, Now());
    }

    async Task OnEvent(UsageEvent ev)
    {
        if (_stopped) return;
        long now = Now();
        CheckGap(now);
        switch (ev.Kind) {
            case "fg": _cost.FgEvents++; OnFront(ev, now); return;
            case "suspend" or "resume": _slept = true; break;
        }
        _st.Apply(ev, now);
        if (ev.Kind is "unlock" or "resume") await RefreshFg();
    }

    /// <summary>The window in front: another app, Mantle's Settings or Files ("Mantle"), or Mantle's own bar and pop-ups (the shell).</summary>
    void OnFront(UsageEvent ev, long now)
    {
        if (ev.Kind == "fg") {
            var own = ev.Pid == _pid && ev.Hwnd != null ? _h.OwnWindow?.Invoke(ev.Hwnd) : null;
            string? mine = UsageApps.MantleWindow(ev.Hwnd, ev.Pid, own != null ? [own] : [], _pid);
            ev = mine == "shell" ? new("shell")
                : new("fg") { Pid = ev.Pid, File = ev.File, Path = ev.Path, Desc = ev.Desc, Cls = ev.Cls, Mantle = mine };
        }
        _st.Apply(ev, now);
        if (ev.Kind == "fg") Go(FetchIcon);
    }

    /// <summary>The picture of the app in front, once per app and only while it is counted.</summary>
    async Task FetchIcon()
    {
        if (_h.Icon is not { } ask || _st.InFront is not { Path: { Length: > 0 } path, Key: var key } || key == UsageApps.Unknown) return;
        if (!_st.Counting || !_o.Counts || _st.IconKnown(key) || !_ready || !_iconAsking.Add(key)) return;
        int gen = _st.Gen;
        try {
            var got = await OnHost(() => new ValueTask<UsageIcon>(ask(path)));
            if (_stopped || gen != _st.Gen || !_o.Counts || !got.Known) return;
            _st.SetIcon(key, got.DataUrl);
        }
        finally { _iconAsking.Remove(key); }
    }

    static JsonElement Prop(JsonElement o, string k) => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(k, out var v) ? v : default;
    static string? Text(JsonElement o, string k) => Prop(o, k) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    static double? Num(JsonElement o, string k) => Prop(o, k) is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out double d) && double.IsFinite(d) ? d : null;

    static UsageEvent EventOf(JsonElement b) => new(Text(b, "kind") ?? "") {
        Hwnd = Prop(b, "hwnd") is { ValueKind: JsonValueKind.Number } n ? n.GetRawText() : Text(b, "hwnd"),
        Pid = Num(b, "pid") is { } pid and > 0 and <= int.MaxValue ? (int)pid : 0,
        File = Text(b, "file"), Path = Text(b, "path"), Desc = Text(b, "desc"), Cls = Text(b, "cls"),
        IdleMs = Num(b, "idleMs"), AgoMs = Num(b, "agoMs"),
    };
}
