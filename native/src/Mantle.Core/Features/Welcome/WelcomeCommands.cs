using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Lifecycle;

namespace Mantle.Core.Features.Welcome;

/// <summary>What the welcome's road needs from the app.</summary>
public sealed record WelcomeWires
{
    public required WelcomeHost Host { get; init; }
    public required ISurfaceControl Surfaces { get; init; }
    public required HostClock Clock { get; init; }
    /// Why the first start must not show its cards now (a game, a pause, a lock), in words for the log; null = nothing is in the way.
    public Func<string?> Busy { get; init; } = () => null;
    public Action<string>? Log { get; init; }
}

/// <summary>
/// The welcome's road from a decision to a window: <c>welcome.show</c> (Settings, About), <c>welcome.state</c>,
/// <c>welcome.done</c>, and what the surface tells back (<c>welcome.shown</c>, <c>welcome.failed</c>, <c>welcome.closed</c>).
/// <see cref="WelcomeHost"/> decides and records; the "welcome" surface draws.
/// <list type="bullet">
/// <item>The first start waits <see cref="FirstRun.ShowDelayMs"/> after the bar is up. Something in the way then (a game, a
/// pause, a lock) makes it wait for <see cref="Changed"/>: no poll, and never a card over a game.</item>
/// <item>Asked for by the user it does not wait: a rest refuses it with the reason, as it refuses every window.</item>
/// <item>A window that went away with nobody answering (a game began, it broke) leaves the welcome owed; a rest ending
/// shows it again.</item>
/// </list>
/// Marked [Command]; registered through the generated catalog. Host thread.
/// </summary>
public sealed class WelcomeCommands : IDisposable
{
    public const string Owner = "welcome", Surface = "welcome";
    readonly WelcomeWires _w;
    readonly WelcomeHost _host;
    IDisposable? _timer;
    bool _owed, _asking, _ended;
    string? _waitingFor;

    public WelcomeCommands(WelcomeWires wires) { _w = wires; _host = wires.Host; }

    /// Is a first start still owed its cards?
    public bool Owed => _owed;
    /// What it waits for now, for the log and the tests; null = nothing.
    public string? WaitingFor => _waitingFor;

    void Log(string line) => _w.Log?.Invoke(line);

    /// <summary>The bar is up: a due welcome opens after the delay. Not due: the verdict's line, and no timer.</summary>
    public void BarReady()
    {
        if (_ended || _host.Start() is not { } delay) return;
        _owed = true;
        Later(delay);
    }

    void Later(int ms)
    {
        _timer?.Dispose();
        _timer = _w.Clock.Later(TimeSpan.FromMilliseconds(ms), () => { _timer = null; _ = TryFirstStart(); });
    }

    /// <summary>A rest, a pause or a lock began or ended: a waiting welcome looks again, after the same short delay.</summary>
    public void Changed()
    {
        if (_ended || !_owed || _waitingFor == null || _timer != null || _w.Busy() != null) return;
        Later(FirstRun.ShowDelayMs);
    }

    async Task TryFirstStart()
    {
        if (_ended || !_owed || _host.IsOpen) return;
        if (_w.Busy() is { } why)
        {
            if (_waitingFor != why) Log("the welcome waits: " + why);
            _waitingFor = why;
            return;
        }
        _waitingFor = null;
        if (await OpenAsync(_host.Open("first start"), "first start").ConfigureAwait(true) != null) _owed = false;   // logged; judged again at the next start
    }

    /// Null when the window is up, else why it is not.
    async Task<string?> OpenAsync(WelcomeOpen open, string why)
    {
        if (!open.Ok) return open.Reason ?? "no reason came back";
        if (_asking) return null;                                          // the same window, still being made
        _asking = true;
        SurfaceAnswer a;
        try { a = await _w.Surfaces.RunAsync("show", Surface, why).ConfigureAwait(true); }
        finally { _asking = false; }
        if (a.Ok) return null;
        if (open.Opened) _host.WindowFailed(a.Said);
        return a.Said;
    }

    static CommandResult Answer(JsonObject o)
    {
        using var d = JsonDocument.Parse(o.ToJsonString());
        return CommandResult.Success(d.RootElement.Clone());
    }

    static string? Str(JsonElement args, string key)
        => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static bool Flag(JsonElement args, string key)
        => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;

    /// <c>{via}</c> -> <c>{ok, already}</c>. Works on any profile; already open = the same window brought to the front.
    [Command("welcome.show")]
    public async ValueTask<CommandResult> Show(CommandCall call)
    {
        var open = _host.Show(Str(call.Args, "via"));
        if (await OpenAsync(open, _host.Via ?? "asked").ConfigureAwait(true) is { } no) return CommandResult.Fail(no);
        return Answer(new JsonObject { ["ok"] = true, ["already"] = open.Already });
    }

    [Command("welcome.state")]
    public CommandResult State(CommandCall call)
    {
        var s = _host.State();
        return Answer(new JsonObject {
            ["ok"] = s.Ok, ["via"] = s.Via, ["test"] = s.Test, ["packaged"] = s.Packaged, ["firstRun"] = s.FirstRun, ["reason"] = s.Reason,
        });
    }

    /// <c>{how}</c>: finished or skipped. A record that failed is a failed answer, and the window stays with the reason.
    [Command("welcome.done")]
    public CommandResult Done(CommandCall call)
    {
        var a = _host.Done(Str(call.Args, "how"));
        if (!a.Result.Ok) return CommandResult.Fail(a.Result.Reason ?? "no reason came back");
        _owed = false;
        return Answer(new JsonObject { ["ok"] = true, ["recorded"] = a.Result.Recorded, ["close"] = a.CloseWindow });
    }

    /// The window is on screen. <c>{keyboard, why}</c>: whether it got the keyboard, for the log.
    [Command("welcome.shown")]
    public CommandResult Shown(CommandCall call)
    {
        _host.ReadyToShow();
        if (call.Args.ValueKind == JsonValueKind.Object && call.Args.TryGetProperty("keyboard", out var k) && k.ValueKind == JsonValueKind.False)
            _host.FocusHelpResult(false, Str(call.Args, "why"));
        return CommandResult.Success();
    }

    /// The window could not be made or drawn: <c>{why}</c>. The welcome stays owed to the next start.
    [Command("welcome.failed")]
    public CommandResult Failed(CommandCall call)
    {
        if (_host.IsOpen) _host.WindowFailed(Str(call.Args, "why") ?? "no reason came back");
        _owed = false;
        return CommandResult.Success();
    }

    /// The window is gone. <c>{taken}</c>: Mantle took it away (a game began, Mantle closes), so nobody answered it.
    [Command("welcome.closed")]
    public CommandResult Closed(CommandCall call)
    {
        if (!_host.IsOpen) return CommandResult.Success();
        bool taken = _ended || Flag(call.Args, "taken");
        var r = _host.Closed(taken);
        if (!taken) _owed = false;
        else if (_owed && !_ended) { _waitingFor = "a game or a pause took it away"; Log("the welcome was taken away unanswered; it comes back when nothing is in the way"); Changed(); }
        return r.Ok ? CommandResult.Success() : CommandResult.Fail(r.Reason ?? "no reason came back");
    }

    /// Mantle closes: nothing opens any more, and an open window counts as unanswered.
    public void Dispose()
    {
        if (_ended) return;
        _ended = true;
        _timer?.Dispose(); _timer = null;
        if (_host.IsOpen) _host.Closed(quitting: true);
    }
}
