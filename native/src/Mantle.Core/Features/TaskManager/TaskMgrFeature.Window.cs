using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.Files;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager;

// What the window's shell reaches through the feature. The window runs on its own thread and the sidecar, the settings and the
// icons belong to the host's, so each of these crosses over and back. Any thread may call them.
public sealed partial class TaskMgrFeature
{
    /// The sidecar's verbs the task manager may use: its own, the three that list windows and bring one up ("Switch to",
    /// minimise, maximise), and the two of Startup apps (what starts with Windows, and one of them on or off), each by its whole name.
    const string Verbs = "taskmgr.";
    static bool Allowed(string verb) => verb.StartsWith(Verbs, StringComparison.Ordinal)
        || verb is "layouts.windows" or "topbar.window" or "taskview.activate" or "startup.list" or "startup.set";

    public ValueTask<PlatformReply> CallAsync(string verb, JsonObject args, TimeSpan timeout)
    {
        if (!Allowed(verb)) return new(PlatformReply.Fail(PlatformOutcome.Refused, "that is not the task manager's to ask for"));
        if (verb == Pages.GameCore.CarryVerb) return OnHost(() => new ValueTask<PlatformReply>(_stopped ? PlatformReply.Fail(PlatformOutcome.Refused, StoppedWords) : TakeCarry(args)), e => PlatformReply.Fail(PlatformOutcome.Failed, "Mantle failed (" + e.GetType().Name + ")"));
        return OnHost(
            () => _stopped ? new(PlatformReply.Fail(PlatformOutcome.Refused, StoppedWords)) : _ctx.Platform.CallAsync(verb, args, timeout),
            e => PlatformReply.Fail(PlatformOutcome.Failed, PlatformWords.Why(e)));
    }

    /// A saved choice, or null.
    public JsonNode? LoadChoice(string key) => _ctx.Settings.TryGet(key, out var v) && v.ValueKind != JsonValueKind.Null ? JsonNode.Parse(v.GetRawText()) : null;

    /// Saves one: null, or why it was not saved. A choice that also stands in Mantle Settings goes the way Settings goes, so an open
    /// Settings window hears of it.
    public ValueTask<string?> SaveChoiceAsync(string key, JsonNode value) => OnHost(async () =>
    {
        if (key == Pages.GameCore.AutoKey && _ctx is IFeatureHostAccess more)
        {
            var o = await more.Features.SetOptionAsync(_ctx.Name, key, El(value)).ConfigureAwait(true);
            return o.Ok ? null : o.Reason ?? "the settings file did not take it";
        }
        var w = await _ctx.Settings.SetAsync(key, value).ConfigureAwait(true);
        return w.Ok ? null : w.Reason ?? "the settings file did not take it";
    }, e => PlatformWords.Why(e));

    // What the last window saw, for the first look of the next one. In memory only, one copy, and gone with the feature.
    private LastSeen? _lastSeen;

    /// Hands it over: the window that opens has it then, and nobody else.
    public LastSeen? TakeLastSeen() => System.Threading.Interlocked.Exchange(ref _lastSeen, null);

    /// A window that is let go leaves what it saw last.
    public void KeepLastSeen(LastSeen seen) => _clock.Post(() => { if (!_stopped) _lastSeen = seen; });

    /// An app's picture as a data: URL, or null.
    public ValueTask<string?> IconAsync(string path) => _h.Icon is not { } icon ? new((string?)null) : OnHost(() => icon(path), _ => null);

    /// One of Windows' own programs: null when it started, else why not.
    public ValueTask<string?> StartAsync(string exe) => OnHost(() => new ValueTask<string?>(Start(exe)), e => PlatformWords.Why(e));

    /// Pids, counts and states only.
    public void Say(string line) => _clock.Post(() => { if (!_stopped) _ctx.Log(line); });

    private string? Start(string exe)
    {
        try { return (_h.Spawn ?? (x => new Mantle.Core.Features.TopBar.ProcessTopBarShell().Spawn(x, Array.Empty<string>())))(exe); }
        catch (Exception e) { return PlatformWords.Why(e); }
    }

    private ValueTask<T> OnHost<T>(Func<ValueTask<T>> work, Func<Exception, T> failed)
    {
        var said = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _clock.Post(async () =>
        {
            try { said.TrySetResult(await work().ConfigureAwait(true)); }
            catch (Exception e) { said.TrySetResult(failed(e)); }
        });
        return new(said.Task);
    }

    /// For "Open file location": null when Mantle Files opened, else why it did not.
    public static string? FilesWhy(CommandResult a) =>
        a.Ok ? null
        : a.Error is null ? "it did not answer"
        : a.Error == FilesFeature.OffWords || a.Error == FilesFeature.StoppedWords || a.Error == CommandBus.Unknown("files.open") ? TaskShellHost.FilesOff
        : a.Error;
}
