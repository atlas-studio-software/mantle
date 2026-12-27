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
/// It looks 2 min after start and every 6 h, 30 min after a failure, and when GitHub says after its limit. Mantle never
/// downloads or runs anything itself: the banner opens the installer or the release page in the browser.
/// Not in the way: while a game or something full screen is on nothing is asked (<see cref="InTheWay"/>), and the offer waits
/// because the toasts surface holds Mantle's own banners then. After sleep a due look waits a minute for the network.
/// A failed look is this feature's health; switched off, a test run and no-updates.local are not faults.
/// Commands: updates.state / check / show / update (refuses) / resume. Event: updates.state.
/// </summary>
[Feature("updates", "Check for Mantle updates", true)]
public sealed class UpdatesFeature : IFeature
{
    public const string StateEvent = "updates.state", ResumeCommand = "updates.resume";
    /// This file in Mantle's own folder turns the checks off for that copy.
    public const string OptOut = "no-updates.local";
    public const string OffSwitch = "Update checks are turned off", OffTest = "This is a test run, which never checks for updates",
        OffFolder = "Updates are turned off for this copy (" + OptOut + " is in its folder)",
        Refuses = "Mantle was not updated: this copy was installed with " + UpdateSource.Installer + "; download the new installer instead";
    /// A look that comes this long after it was due means the PC slept.
    static readonly TimeSpan Slept = TimeSpan.FromSeconds(10);

    /// <summary>What the app (or a test) gives. No <paramref name="Banners"/>: the offer is in the tray and Settings only.</summary>
    /// <param name="Open">Opens a link in the browser; answers why it did not, or null.</param>
    /// <param name="Tray">The tray's row, or null for none.</param>
    /// <param name="Step">A line for update.log.</param>
    /// <param name="TestFile">What MANTLE_UPDATE_TEST says.</param>
    public sealed record Host(HostClock? Clock = null, IUpdateWeb? Web = null, OwnBanners? Banners = null, Func<string, Task<string?>>? Open = null,
        Action<string?>? Tray = null, Action<string>? Step = null, string? TestFile = null, string? Version = null, string? AppDir = null);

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
        _cards = new UpdateBanners(_h.Banners ?? new OwnBanners(), new Later(ctx.Settings), Open, new HostToastClock(_clock), Said);

        ctx.Replay(StateEvent, () => El(State()));
        ctx.Command("state", _ => Done(State()));
        ctx.Command("check", Check);
        ctx.Command("show", ShowAgain);
        ctx.Command("update", _ => new ValueTask<CommandResult>(CommandResult.Fail(Refuses)));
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

    public ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        Disarm();
        _cards.Dispose();
        Row(null);
        return ValueTask.CompletedTask;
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
            _cards.Drop();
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
        if (_stopped || !_ctx.Enabled || v.Status == UpdateStatus.Off) return v;
        _cards.Show(v, asked);
        Row(_cards.TrayRow);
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

    async ValueTask<CommandResult> ShowAgain(CommandCall c)
    {
        if (_view.Status != UpdateStatus.Available) return CommandResult.Fail(_view.Reason);
        if (_h.Banners is null) return CommandResult.Fail("This Mantle cannot show banners");
        var (ok, why) = _cards.ShowAgain();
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
