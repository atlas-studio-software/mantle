using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Data;
using Mantle.Core.Features.Notifications;
using Mantle.Core.Features.Settings;
using Mantle.Core.Features.Toasts;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Updates;

/// <summary>
/// [Feature("updates")] (lib/features/updates.js for a copy installed with Mantle-Setup.exe): "a new Mantle is out".
/// It looks 2 min after start and every 6 h, 30 min after a failure, and when GitHub says after its limit.
/// With what the app gives for it (<see cref="UpdateParts"/>) and the switch <c>auto</c> on, a newer release is fetched, checked
/// against the size and sum GitHub gives, and installed at a quiet moment (<see cref="UpdateInstall"/>); what came of it is read
/// at the next start (<see cref="UpdateAfter"/>), once, on a card. With the switch off a card asks first. For a copy that cannot
/// install, and for a version that failed (<see cref="UpdateFails"/>), the card opens the installer or the release page in the browser.
/// Not in the way: while a game or something full screen is on nothing is asked (<see cref="InTheWay"/>), and the offer waits
/// because the toasts surface holds Mantle's own banners then. After sleep a due look waits a minute for the network.
/// A failed look is this feature's health; switched off, a test run and no-updates.local are not faults.
/// Commands: updates.state / check / show / update (now) / auto {on} / resume. Event: updates.state.
/// </summary>
[Feature("updates", "Check for Mantle updates", true)]
public sealed class UpdatesFeature : IFeature
{
    public const string StateEvent = "updates.state", ResumeCommand = "updates.resume";
    /// This file in Mantle's own folder turns the checks off for that copy.
    public const string OptOut = "no-updates.local";
    public const string OffSwitch = "Update checks are turned off", OffTest = "This is a test run, which never checks for updates",
        OffFolder = "Updates are turned off for this copy (" + OptOut + " is in its folder)",
        Refuses = UpdateCards.NotUpdated + "this copy does not install updates by itself. Download " + UpdateSource.Installer + " and run it.";
    /// "Install updates by itself", until somebody chooses.
    public const bool AutoDefault = true;
    /// An installer that has waited this long for a quiet moment is worth a word.
    public static readonly TimeSpan Waited = TimeSpan.FromDays(3);
    public const string Unfinished = "the last update is still being finished; try again in a few minutes";
    /// How often the folder is looked at while an update may still be under way.
    static readonly TimeSpan Settling = TimeSpan.FromSeconds(5);
    /// A look that comes this long after it was due means the PC slept.
    static readonly TimeSpan Slept = TimeSpan.FromSeconds(10);

    /// <summary>What the app (or a test) gives. No <paramref name="Banners"/>: the offer is in the tray and Settings only.</summary>
    /// <param name="Open">Opens a link in the browser; answers why it did not, or null.</param>
    /// <param name="Tray">The tray's row, or null for none.</param>
    /// <param name="Step">A line for update.log.</param>
    /// <param name="TestFile">What MANTLE_UPDATE_TEST says.</param>
    /// <param name="Install">What it takes to install an update; null for a copy the installer did not make. A test run without the hook never uses it.</param>
    public sealed record Host(HostClock? Clock = null, IUpdateWeb? Web = null, OwnBanners? Banners = null, Func<string, Task<string?>>? Open = null,
        Action<string?>? Tray = null, Action<string>? Step = null, string? TestFile = null, string? Version = null, string? AppDir = null, UpdateParts? Install = null);

    static Host? _configured;
    public static void Configure(Host h) => _configured = h;

    readonly Host? _given;
    public UpdatesFeature() { }
    public UpdatesFeature(Host h) { _given = h; }

    IFeatureContext _ctx = null!;
    Host _h = null!;
    HostClock _clock = null!;
    IUpdateWeb _web = null!;
    UpdateSource _from = new();
    UpdatePace _pace = UpdatePace.Normal;
    UpdateBanners _cards = null!;
    UpdateView _view = UpdateView.Idle;
    string _version = "";
    string? _off, _row;                  // why this copy never looks; the tray's row now
    IDisposable? _timer;
    DateTimeOffset _due;
    CancellationTokenSource? _asking;    // one look at a time
    Task<UpdateView>? _look;
    bool _resting, _held, _stopped;
    UpdateParts? _parts;
    UpdateInstall? _install;             // null: this copy only offers
    UpdateFails _fails = new();
    UpdateRelease? _release;             // the one the last good look found
    UpdateAfter? _after;                 // what this start found out about an update before it
    string? _said, _counted;             // the update that was already reported; the one that counts as a failed try, its end still open
    string? _noSum, _readyTag;           // the tag whose missing sum was logged; the installer that is here
    double _readyAt;
    bool _auto = AutoDefault, _settled, _unsaved;
    IDisposable? _waited;
    Task<string?>? _now;                 // the last "Update now"

    static JsonElement El(JsonNode n) => JsonDocument.Parse(n.ToJsonString()).RootElement.Clone();

    DateTimeOffset Now => _clock.Time.GetUtcNow();

    sealed class Later(IStore store) : IUpdateLater
    {
        public (string? Tag, double UntilMs) Get() =>
            (store.TryGet("laterTag", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null,
             store.TryGet("laterUntil", out var u) && u.ValueKind == JsonValueKind.Number && u.TryGetDouble(out double ms) ? ms : 0);

        public async Task<string?> SaveAsync(string? tag, double untilMs)
        {
            var w = await store.UpdateAsync(o => { o["laterTag"] = tag; o["laterUntil"] = (long)untilMs; });
            return w.Ok ? null : w.Reason ?? "no reason came back";
        }
    }

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host();
        _clock = _h.Clock ?? new HostClock();
        var (hook, ignored) = UpdateHook.Read(_h.TestFile, ctx.Flags.Test);
        if (ignored is not null) ctx.Log(ignored);
        if (hook is not null) (_from, _pace) = (hook.From, hook.Pace);
        _version = hook?.Version ?? _h.Version ?? SettingsFeature.Build.Now().Version ?? "";
        _web = _h.Web ?? new UpdateNet(hook is not null);
        _off = ctx.Flags.Test && hook is null ? OffTest : File.Exists(Path.Combine(_h.AppDir ?? AppContext.BaseDirectory, OptOut)) ? OffFolder : null;
        _cards = new UpdateBanners(_h.Banners ?? new OwnBanners(), new Later(ctx.Settings), Open, new HostToastClock(_clock), Said,
            UpdateNow, () => _install?.Ready is { } r ? r == _release : _install?.State.Stage == UpdateStage.Starting);

        Prepare(hook is not null);
        ctx.Replay(StateEvent, () => El(State()));
        ctx.Command("state", _ => Done(State()));
        ctx.Command("check", Check);
        ctx.Command("show", ShowAgain);
        ctx.Command("update", Update);
        ctx.Command("auto", Auto);
        ctx.Command("resume", _ => { Resumed(); return Done(new JsonObject { ["ok"] = true }); });
        ctx.OnEnabled(Switched);
        if (ctx is IFeatureHostAccess more) more.OnRest(s => Rests(s.On));

        ctx.Health(true);
        if (_off is not null || !ctx.Enabled) { Take(new UpdateView(UpdateStatus.Off, _off ?? OffSwitch)); return ValueTask.CompletedTask; }
        long last = Cache().At;
        _view = last > 0 ? UpdateView.Idle with { CheckedAt = last } : UpdateView.Idle;
        Arm(_pace.First);
        return ValueTask.CompletedTask;
    }

    public async ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        Disarm();
        _waited?.Dispose();
        _cards.Dispose();
        Row(null);
        if (_install is not null) await _install.DisposeAsync();
    }

    // ---- what is known, and who is told

    UpdateCache Cache() => UpdateCache.Read(_ctx.Settings.TryGet("cache", out var saved) ? saved : null);

    void Said(string line) { _ctx.Log(line); _h.Step?.Invoke(line); }

    void Row(string? row)
    {
        if (row == _row) return;
        _row = row;
        _h.Tray?.Invoke(row);
    }

    void Tell() { if (!_stopped) _ctx.Broadcast(StateEvent, El(State())); }

    void Take(UpdateView v)
    {
        _view = v;
        _ctx.Health(v.Status != UpdateStatus.Error, v.Status == UpdateStatus.Error ? v.Reason : null);
    }

    JsonObject State() => new()
    {
        ["ok"] = true, ["enabled"] = _ctx.Enabled, ["off"] = _off, ["version"] = _version, ["checking"] = _look is not null,
        ["view"] = new JsonObject
        {
            ["status"] = _view.Word, ["reason"] = _view.Reason, ["tag"] = _view.Tag, ["name"] = _view.Name, ["download"] = _view.Download,
            ["downloadWhy"] = _view.DownloadWhy, ["page"] = _view.Page, ["checkedAt"] = _view.CheckedAt, ["retryAt"] = _view.RetryAt,
        },
        ["nextAt"] = _timer is null ? null : _due.ToUnixTimeMilliseconds(), ["posted"] = _cards.Posted, ["log"] = UpdateLog.Name,
        ["install"] = Installing(),
    };

    static ValueTask<CommandResult> Done(JsonObject o) => new(CommandResult.Success(El(o)));

    // ---- when to look

    void Arm(TimeSpan wait)
    {
        _timer?.Dispose();
        _timer = null;
        if (_stopped || _off is not null || !_ctx.Enabled) return;
        wait = UpdatePace.AtLeast(wait);
        _due = Now + wait;
        _timer = _clock.Later(wait, Due);
    }

    void Disarm()
    {
        _timer?.Dispose();
        _timer = null;
        _held = false;
        _asking?.Cancel();
    }

    async void Due()
    {
        _timer = null;
        if (_stopped) return;
        try
        {
            if (Now - _due > Slept) { Arm(UpdatePace.AfterWake); return; }   // the timer ran out while the PC slept: the network is not back yet
            if (_resting || await InTheWay())
            {
                if (_stopped || !_ctx.Enabled || _look is not null) return;
                _held = true;
                Arm(UpdatePace.Retry);
                Said("not looked: a game or something full screen is on, so it waits");
                Tell();
                return;
            }
            if (!_stopped && _ctx.Enabled) await Look(false);
        }
        catch (Exception e)
        {
            _ctx.Log($"the update check broke ({PlatformWords.Kind(e)})");
            Take(new UpdateView(UpdateStatus.Error, UpdateCheck.NotChecked + "something went wrong inside Mantle"));
            Arm(UpdatePace.Retry);
            Tell();
        }
    }

    /// Windows says something is full screen, presenting or a game (quns 2, 3, 4). Do not disturb alone does not stop a look. No answer: look.
    async Task<bool> InTheWay()
    {
        var r = await _ctx.Platform.CallAsync("toasts.quiet", new JsonObject(), TimeSpan.FromSeconds(2));
        return r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("quns", out var q)
            && q.ValueKind == JsonValueKind.Number && q.TryGetInt32(out int quns) && quns is 2 or 3 or 4;
    }

    void Rests(bool on)
    {
        _resting = on;
        if (on) _install?.Rest();
        if (!on && _held && !_stopped) Arm(UpdatePace.Soon);
    }

    /// The PC woke up: a look that is due (or nearly) waits for the network, any other keeps its time.
    void Resumed()
    {
        if (_timer is null) return;
        var left = _due - Now;
        Arm(left < UpdatePace.AfterWake ? UpdatePace.AfterWake : left);
    }

    void Switched(bool on)
    {
        if (_stopped || _off is not null) return;
        if (on)
        {
            Take(UpdateView.Idle with { CheckedAt = Cache().At is > 0 and var at ? at : null });
            Arm(UpdatePace.Soon);
        }
        else
        {
            Take(new UpdateView(UpdateStatus.Off, OffSwitch));   // first: a look stopped by Disarm answers with what is known now
            Disarm();
            _cards.Off();
            _install?.Drop();
            if (NoWait()) _ = Remember();
            Row(null);
        }
        Said(on ? "update checks were turned on" : "update checks were turned off");
        Tell();
    }

    // ---- the look

    /// One look at a time: whoever asks while one runs gets its answer.
    async Task<UpdateView> Look(bool asked)
    {
        var look = _look ??= Ask();
        Tell();
        var v = await look;
        if (_stopped) return v;
        if (_unsaved) await Remember();
        if (_stopped || !_ctx.Enabled || v.Status == UpdateStatus.Off) return v;
        Act(v, asked);
        Tell();
        return v;
    }

    async Task<UpdateView> Ask()
    {
        await Task.Yield();   // so _look is set before anything can finish
        using var asking = CancellationTokenSource.CreateLinkedTokenSource(_ctx.Stopping);
        _asking = asking;
        _held = false;
        _timer?.Dispose();
        _timer = null;
        try
        {
            var (v, save) = await UpdateCheck.RunAsync(_web, _from, Cache(), _version, Now.ToUnixTimeMilliseconds(), _clock.Time.LocalTimeZone, asking.Token);
            if (asking.IsCancellationRequested) return _view;
            if (save is not null && await _ctx.Settings.UpdateAsync(o => o["cache"] = save.ToJson()) is { Ok: false } bad)
                _ctx.Log($"the answer was not kept ({bad.Reason}), so the next check asks for all of it again");
            if (asking.IsCancellationRequested) return _view;
            Take(v);
            if (save is not null) _release = save.Release;
            Said($"looked: {v.Word}: {v.Reason}");
            Arm(_pace.After(v, Now.ToUnixTimeMilliseconds()));
            return v;
        }
        catch (OperationCanceledException) when (asking.IsCancellationRequested) { return _view; }
        finally { _asking = null; _look = null; }
    }

    async ValueTask<CommandResult> Check(CommandCall c)
    {
        if (_off is not null) return CommandResult.Fail(_off);
        if (!_ctx.Enabled) return CommandResult.Fail(OffSwitch);
        var v = await Look(true);
        if (v.Status is UpdateStatus.Error or UpdateStatus.Off) return CommandResult.Fail(v.Reason);
        return CommandResult.Success(El(State()));
    }

    // ---- installing it

    void Prepare(bool hooked)
    {
        _auto = _ctx.Settings.TryGet("auto", out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False ? on.GetBoolean() : AutoDefault;
        _parts = _ctx.Flags.Test && !hooked ? null : _h.Install;
        if (_parts is null) { _settled = true; return; }
        _fails = UpdateFails.Read(_ctx.Settings.TryGet("failed", out var f) ? f : null);
        _said = Word("said");
        _counted = Word("counted");
        _readyTag = Word("readyTag");
        _readyAt = _ctx.Settings.TryGet("readyAt", out var at) && at.ValueKind == JsonValueKind.Number && at.TryGetDouble(out double ms) ? ms : 0;
        _install = new UpdateInstall(_parts, _parts.Download ?? new UpdateDownload(_from, hooked), _clock, _version, Said, Tell, Told);
        Settle(_parts);
    }

    string? Word(string key) => _ctx.Settings.TryGet(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    JsonObject Installing()
    {
        var s = _install?.State;
        return new()
        {
            ["can"] = _install is not null, ["auto"] = _auto, ["itself"] = Itself(_view), ["byHand"] = ByHand(_view),
            ["step"] = s?.Word ?? "none", ["tag"] = s?.Tag, ["reason"] = s?.Why, ["finishing"] = !_settled,
            ["readyAt"] = Waiting ? (long)_readyAt : null, ["waited"] = Overdue,
            ["after"] = _after is not { Was: { } w } a ? null : new JsonObject
            {
                ["kind"] = a.Kind switch
                {
                    UpdateOutcome.Updated => "updated", UpdateOutcome.RolledBack => "rolled-back", UpdateOutcome.Refused => "refused",
                    UpdateOutcome.Broken => "broken", _ => "cut-off",
                },
                ["from"] = w.From, ["to"] = w.To, ["tag"] = w.Tag, ["reason"] = a.Why,
            },
        };
    }

    /// The installer that is here has a day since when it waits.
    bool Waiting => _install?.State is { Stage: UpdateStage.Ready } s && s.Tag == _readyTag;
    bool Overdue => Waiting && Now.ToUnixTimeMilliseconds() - _readyAt >= Waited.TotalMilliseconds;

    /// Why Mantle does not install this release by itself although it would like to; null: nothing to say.
    string? ByHand(UpdateView v) => _install is null || v.Status != UpdateStatus.Available || v.Tag is null || _release?.Tag != v.Tag ? null
        : _release.NoSum ?? _fails.GivenUp(v.Tag);

    bool Can(UpdateView v) => _install is not null && v.Status == UpdateStatus.Available && _release?.Tag == v.Tag && ByHand(v) is null;
    bool Itself(UpdateView v) => _auto && Can(v);

    UpdateRoad Road(UpdateView v) => new(Can(v), _auto, _install is not null && v.Tag is { } tag ? _fails.GivenUp(tag) : null, Overdue && _readyTag == v.Tag, Held(v));

    /// What keeps this release from being installed until somebody changes it in Windows.
    string? Held(UpdateView v) => _install?.State is { Why: UpdateMoment.SmartControlOn } s && s.Tag == v.Tag ? s.Why : null;

    /// What a look found, put to work: Mantle installs it, or a card asks.
    void Act(UpdateView v, bool asked)
    {
        bool itself = Itself(v);
        _cards.Show(v, asked, Road(v));
        Row(_cards.TrayRow);
        if (_install is null || v.Status == UpdateStatus.Error) return;   // a failed look says nothing about an installer that is here
        if (itself) { if (_settled) Hand(_release!); return; }
        _install.Drop();
        if (_auto && v.Status == UpdateStatus.Available && _release?.Tag == v.Tag && _release!.NoSum is { } no && _noSum != v.Tag)
        {
            _noSum = v.Tag;
            Said("not installed by itself: " + no);
        }
    }

    async void Hand(UpdateRelease r)
    {
        try
        {
            await _install!.TakeAsync(r);
            if (_install.Ready is { } here && here.Tag != _readyTag && _auto && _ctx.Enabled)   // fetched for an "Update now" while the switch was off
            {
                Waits(here.Tag);
                await Remember();
                Tell();
            }
            if (_stopped || !_install.PutOff || _timer is null || _install.State.Why == UpdateMoment.SmartControlOn) return;   // that one does not pass soon: the next check is early enough
            _held = true;   // after a game it is asked for again at once
            if (_due - Now > UpdatePace.Retry) Arm(UpdatePace.Retry);
        }
        catch (Exception e) { _ctx.Log($"the update could not be taken on ({PlatformWords.Kind(e)})"); }
    }

    async Task Told(UpdateTold what, string tag, string? why, string? id)
    {
        if (what == UpdateTold.Fetched)
        {
            _fails.Fetched(tag);
            if (_auto && _ctx.Enabled) Waits(tag);
        }
        else if (what == UpdateTold.FetchFailed) _fails.Fetch(tag, why!);
        else
        {
            _fails.Stop(tag, why!);
            if (what == UpdateTold.StartFailed) _said = id ?? _said; else _counted = id;
        }
        await Remember();
        if (!_stopped && _ctx.Enabled && _view.Tag == tag && _fails.GivenUp(tag) is { } gave)
        {
            Said($"{tag} is not installed by itself any more: {gave}");
            Act(_view, false);
        }
        if (id is not null) _cards.Failed(why!);   // started from a card, and it closed nothing: that card said Mantle would close
        Tell();
    }

    /// An installer waits for its moment from now on, or since an earlier start.
    void Waits(string tag)
    {
        if (_readyTag != tag) (_readyTag, _readyAt) = (tag, Now.ToUnixTimeMilliseconds());
        _waited?.Dispose();
        var left = TimeSpan.FromMilliseconds(_readyAt - Now.ToUnixTimeMilliseconds()) + Waited;
        _waited = left > TimeSpan.Zero && left <= Waited && !_stopped ? _clock.Later(left, Long) : null;
        if (left <= TimeSpan.Zero) Long();   // over since before this start
    }

    /// It waited too long for a quiet moment: the card asks.
    void Long()
    {
        if (_stopped || !_ctx.Enabled) return;
        if (Itself(_view)) _cards.Show(_view, road: Road(_view));
        Tell();
    }

    /// Switched off, nothing waits: on again, the three days begin anew. False: nothing had waited.
    bool NoWait()
    {
        _waited?.Dispose();
        _waited = null;
        bool had = _readyTag is not null;
        (_readyTag, _readyAt) = (null, 0);
        return had;
    }

    async Task Remember()
    {
        var w = await _ctx.Settings.UpdateAsync(o =>
        {
            o["failed"] = _fails.ToJson();
            o["said"] = _said;
            o["counted"] = _counted;
            o["readyTag"] = _readyTag;
            o["readyAt"] = (long)_readyAt;
        });
        _unsaved = !w.Ok;   // then with the next look
        if (!w.Ok) _ctx.Log($"what became of the update was not saved ({w.Reason})");
    }

    /// <summary>Was an update under way before this start? Says what became of it, once, and clears the folder. The new copy of an
    /// update first says that it is up; until all that is over no other update begins.</summary>
    async void Settle(UpdateParts parts)
    {
        long began = _clock.Time.GetTimestamp();
        bool up = false, waits = false, broke = false;
        try
        {
            for (;;)
            {
                bool stuck = false, waited = false;
                try
                {
                    var a = await parts.Aside(() => UpdateAfter.Read(parts.Folder, _version, Now.ToUnixTimeMilliseconds()));
                    if (_stopped) return;
                    if (a.Kind != UpdateOutcome.Waiting) { await Ended(parts, a); break; }
                    if (!waits) Said($"an update to {a.Was!.To} is still under way (update {a.Was.Id})");
                    waits = true;
                    if (a.Mine && !up)
                    {
                        stuck = waited = !parts.Up.IsCompleted;
                        if (waited) await Task.WhenAny(parts.Up, Task.Delay(Settling, _clock.Time, _ctx.Stopping));
                        _ctx.Stopping.ThrowIfCancellationRequested();
                        if (parts.Up.IsCompleted)
                        {
                            await parts.Up;
                            await parts.Off(() => { parts.Folder.Write(UpdateFolder.UpOf(a.Was!.Id), ""); return Task.CompletedTask; });
                            up = true;
                            stuck = false;
                            Said("this Mantle is up, and the installer was told so");
                        }
                    }
                }
                catch (Exception e) when (!_ctx.Stopping.IsCancellationRequested)
                {
                    if (!broke) _ctx.Log(e is IOException or UnauthorizedAccessException ? $"the update folder could not be used ({PlatformWords.Kind(e)})"
                        : $"what became of the last update could not be found out ({PlatformWords.Kind(e)})");
                    stuck = broke = true;
                }
                // No installer works this long. The folder stays as it is: the next start looks at it again.
                if (stuck && _clock.Time.GetElapsedTime(began) > UpdateAfter.Over)
                {
                    if (!broke) Said("this Mantle never got to say that it is up, so what became of the last update stays open");
                    break;
                }
                if (!waited) await Task.Delay(Settling, _clock.Time, _ctx.Stopping);
            }
            if (_stopped) return;
            _settled = true;
            if (_ctx.Enabled && _view.Status == UpdateStatus.Available) Act(_view, false);
            Tell();
        }
        catch (OperationCanceledException) when (_ctx.Stopping.IsCancellationRequested) { }
        catch (Exception e) { _ctx.Log($"going on after the last update broke ({PlatformWords.Kind(e)})"); }
    }

    async Task Ended(UpdateParts parts, UpdateAfter a)
    {
        if (a.Kind != UpdateOutcome.Nothing && a.Was is { } w && w.Id != _said)
        {
            _after = a;
            _said = w.Id;
            _unsaved = true;
            bool again = w.Id == _counted;
            string line;
            switch (a.Kind)
            {
                case UpdateOutcome.Updated: _fails.Forget(w.Tag); line = $"Mantle was updated from {w.From} to {w.To}"; break;
                case UpdateOutcome.RolledBack:
                    _fails.Never(w.Tag, $"it did not start, so {w.From} was put back");
                    line = $"Mantle {w.To} did not start, so {w.From} was put back";
                    break;
                case UpdateOutcome.Broken:
                    _fails.Never(w.Tag, $"it did not start, and {w.From} could not be put back: {a.Why}");
                    line = $"Mantle {w.To} did not start, and {w.From} could not be put back: {a.Why}";
                    break;
                case UpdateOutcome.Refused:
                    _fails.Stop(w.Tag, a.Why!, again);
                    line = $"the installer for {w.To} stopped before it changed anything: {a.Why}";
                    break;
                default:
                    _fails.Stop(w.Tag, "the installation was cut off", again);
                    line = $"the update to {w.To} was cut off";
                    break;
            }
            Said($"{line} (update {w.Id})");
            _cards.After(a, _from);
        }
        if (_unsaved) await Remember();   // first: once the folder is empty nobody else knows
        if (a.Left && !_unsaved && !await parts.Aside(parts.Folder.Clear)) Said("a file of the last update is still in use, so it is deleted later");
    }

    async ValueTask<CommandResult> Update(CommandCall c)
    {
        string? tag = _view.Tag;
        return await UpdateNow() is { } why ? CommandResult.Fail(why) : CommandResult.Success(El(new JsonObject { ["ok"] = true, ["tag"] = _install!.State.Tag ?? tag }));
    }

    /// Pressed on a card and in Settings at once, it is one update with one answer.
    Task<string?> UpdateNow() => _now is { IsCompleted: false } same ? same : _now = Go();

    /// Null: the installer was started; otherwise why not, as a sentence.
    async Task<string?> Go()
    {
        if (_install is null) return Refuses;
        if (_off is not null) return _off;
        if (!_ctx.Enabled) return OffSwitch;
        if (!_settled) return UpdateCards.NotUpdated + Unfinished;
        if ((_view.Status == UpdateStatus.Available && _release?.Tag == _view.Tag ? _release : _install.Ready) is not { } r) return _view.Reason;
        if (r.NoSum is { } no) return $"{UpdateCards.NotUpdated}{no}, so the download could not be checked";
        Said($"\"Update now\" was pressed for {r.Tag}");
        string? why = await _install.NowAsync(r);
        if (why is not null && !_ctx.Enabled) _install.Drop();   // turned off meanwhile: nothing stays ready
        Tell();
        return why is null ? null : UpdateCards.NotUpdated + why;
    }

    async ValueTask<CommandResult> Auto(CommandCall c)
    {
        if (c.Args.ValueKind != JsonValueKind.Object || !c.Args.TryGetProperty("on", out var v) || v.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return CommandResult.Fail("on must be true or false");
        bool on = v.GetBoolean();
        if (await _ctx.Settings.UpdateAsync(o => o["auto"] = on) is { Ok: false } bad) return CommandResult.Fail($"The switch was not saved: {bad.Reason}");
        if (on != _auto)
        {
            _auto = on;
            Said(on ? "installing updates by itself was turned on" : "installing updates by itself was turned off");
            if (!on)
            {
                _install?.Drop();
                if (NoWait()) await Remember();
            }
            if (_install is not null && _off is null && _ctx.Enabled && _view.Status == UpdateStatus.Available) Act(_view, false);
            Tell();
        }
        return CommandResult.Success(El(State()));
    }

    async ValueTask<CommandResult> ShowAgain(CommandCall c)
    {
        if (_view.Status != UpdateStatus.Available) return CommandResult.Fail(_view.Reason);
        if (_h.Banners is null) return CommandResult.Fail("This Mantle cannot show banners");
        var (ok, why) = _cards.ShowAgain(Road(_view));
        if (await new Later(_ctx.Settings).SaveAsync(_view.Tag, 0) is { } bad) _ctx.Log($"the end of \"Later\" was not saved ({bad})");
        Tell();
        return ok ? CommandResult.Success(El(new JsonObject { ["ok"] = true })) : CommandResult.Fail(why!);
    }

    async Task<string?> Open(string link)
    {
        if (_h.Open is null) return "this Mantle cannot open links in the browser";
        string? why = await _h.Open(link);
        if (why is null) Said("a link was opened in the browser");
        return why;
    }
}
