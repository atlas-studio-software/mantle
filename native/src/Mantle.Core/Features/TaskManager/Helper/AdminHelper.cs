using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.TaskManager.Kit;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskManager.Helper;

/// <summary>How the administrator helper stands. <paramref name="Reason"/> is always words for a person.</summary>
public sealed record AdminHelperStatus(bool Installed, bool Stale, string? Version, bool Running, string Reason)
{
    public bool Ready => Installed && !Stale;
}

/// <summary>
/// The client of <c>mantle.elevated.exe</c> (sidecar/elevated): what lets the task manager do what Windows keeps for
/// administrators, as Windows' own does, after one yes to Windows. Ported from lib/features/_taskmgr-elevated.js.
/// </summary>
/// <remarks>
/// Only <see cref="SetUpAsync"/> and <see cref="RemoveAsync"/> make Windows ask; everything else says why it cannot.
/// All of it lives on the host thread, so there are no locks. The log gets counts and states, never a name, a path or
/// the token.
/// </remarks>
public sealed class AdminHelper
{
    /// The helper this Mantle needs. sidecar/elevated/VERSION is the source; AdminHelperTests holds them together.
    public const string Expected = "3";

    internal const string TaskName = "Mantle Elevated Helper", PipeName = "Mantle.Elevated", ExeName = "mantle.elevated.exe";
    internal const string NotSetUp = "The administrator helper is not set up yet.", IsSetUp = "Administrator access is set up.";
    internal const string NoExe = "The helper is registered but its program is missing; set it up again.";
    internal const string NoVersion = "The helper program is present but not registered; set it up again.";
    internal const string NoChannel = "The administrator helper did not open its channel in time.";
    internal const string Closed = "The administrator helper closed the connection.";
    internal const string Refused = "The administrator helper refused the connection.";
    internal const string NoKit = "this copy of Mantle came without the administrator helper";

    internal static readonly TimeSpan JoinLimit = TimeSpan.FromSeconds(8), JoinEvery = TimeSpan.FromMilliseconds(120);
    // Windows ignores a start while an earlier helper is still closing, so one more is asked for
    internal static readonly TimeSpan StartAgain = TimeSpan.FromSeconds(2.5);
    // before the helper's own two minutes, so that it is never found just as it leaves
    internal static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(6), SetUpLimit = TimeSpan.FromMinutes(4);
    private const long LookMs = 2000;

    private readonly HostClock _clock;
    private readonly AdminHelperPaths _paths;
    private readonly IAdminHelperOs _os;
    private readonly Action<string> _log;

    private AdminHelperStatus? _status;
    private long _statusAt, _next;
    private Link? _link;
    private Task<Joined>? _joining;
    private Task<OpAnswer>? _changing;
    private IDisposable? _idle;

    internal AdminHelper(HostClock clock, AdminHelperPaths paths, IAdminHelperOs os, Action<string>? log = null)
    {
        (_clock, _paths, _os, _log) = (clock, paths, os, log ?? (_ => { }));
    }

    /// The real one, for the Mantle in <paramref name="appDir"/> (null = this program's folder). Make it on the host thread.
    public static AdminHelper ForWindows(HostClock clock, Action<string>? log = null, string? appDir = null) =>
        new(clock, AdminHelperPaths.ForWindows(appDir ?? AppContext.BaseDirectory), new WindowsAdminHelperOs(), log);

    // ------------------------------------------------------------------ is it there

    /// Three looks at files, at most every two seconds. Never asks, never starts anything.
    public AdminHelperStatus Status()
    {
        if (_status is { } known && _clock.NowMs - _statusAt < LookMs) return known with { Running = _link is not null };
        var exe = _os.Exists(Path.Combine(_paths.InstallDir, ExeName));
        var version = _os.Read(Path.Combine(_paths.InstallDir, "version.txt"))?.Trim();
        if (version is "") version = null;
        var installed = exe && version is not null;
        var stale = installed && version != Expected;
        var reason = !exe ? version is null ? NotSetUp : NoExe
            : version is null ? NoVersion
            : stale ? $"A newer administrator helper is available (installed {version}, need {Expected}); set it up again."
            : IsSetUp;
        _statusAt = _clock.NowMs;
        return _status = new AdminHelperStatus(installed, stale, version, _link is not null, reason);
    }

    // ------------------------------------------------------------------ set up and remove: Windows asks, once

    /// Installs the helper, or the newer one. Windows asks; a no is <see cref="OpAnswer.Cancel"/>.
    public ValueTask<OpAnswer> SetUpAsync() => ChangeAsync("install");

    /// Takes the helper off this PC again. Windows asks.
    public ValueTask<OpAnswer> RemoveAsync() => ChangeAsync("uninstall");

    private async ValueTask<OpAnswer> ChangeAsync(string mode)
    {
        if (_changing is not null) return OpAnswer.No("Windows is already asking for it");
        var change = ScriptAsync(mode);
        if (!change.IsCompleted) _changing = change;
        try { return await change.ConfigureAwait(true); }
        finally { _changing = null; }
    }

    private async Task<OpAnswer> ScriptAsync(string mode)
    {
        if (_paths.Kit is not { } kit) return OpAnswer.No(NoKit);
        var install = mode == "install";
        if (install && await KitWhyNotAsync(kit).ConfigureAwait(true) is { } why) return OpAnswer.No(why);
        Disconnect();   // a program that runs cannot be replaced
        var end = await _os.RunAsync(new ProgramRun(_paths.PowerShell,
            new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(kit, AdminHelperPaths.Script), "-Mode", mode },
            Elevated: true, SetUpLimit)).ConfigureAwait(true);
        _status = null;
        if (end.Declined) { _log("task manager: administrator access was declined"); return OpAnswer.Cancel; }
        if (end.Error is not null) return OpAnswer.No(end.Error);
        if (end.Exit != 0) return OpAnswer.No($"the {(install ? "set-up" : "removal")} stopped (code {end.Exit})");
        var now = Status();
        _log($"task manager: administrator helper {mode} done, installed {now.Installed}, stale {now.Stale}");
        if (install) return now.Ready ? OpAnswer.Yes : OpAnswer.No(now.Reason);
        return now.Installed ? OpAnswer.No("the helper is still there") : OpAnswer.Yes;
    }

    /// Looked at before Windows asks: a set-up that cannot work is not worth a yes.
    private async ValueTask<string?> KitWhyNotAsync(string kit)
    {
        var exe = Path.Combine(kit, AdminHelperPaths.KitExe);
        if (!_os.Exists(Path.Combine(kit, AdminHelperPaths.Script)) || !_os.Exists(exe)) return NoKit;
        var says = _os.Read(Path.Combine(kit, AdminHelperPaths.KitVersion))?.Trim();
        if (says == Expected)
        {
            // the program itself too: one built before the last change would be installed under the new number
            var v = await _os.RunAsync(new ProgramRun(exe, new[] { "--version" }, Elevated: false, StartLimit)).ConfigureAwait(true);
            if (v.Exit != 0) return $"the administrator helper beside this Mantle does not run ({v.Error ?? "code " + v.Exit})";
            says = v.Output.Trim();
        }
        return says == Expected ? null
            : $"the administrator helper beside this Mantle is version {(string.IsNullOrEmpty(says) ? "unknown" : says)}, and it needs {Expected}";
    }

    // ------------------------------------------------------------------ asking it something

    /// One question to the helper. Never makes Windows ask: not set up or out of date is a plain no.
    public async ValueTask<PlatformReply> RunAsync(string verb, JsonObject args, TimeSpan timeout)
    {
        if (Status() is { Ready: false } no) return PlatformReply.Fail(PlatformOutcome.Failed, no.Reason);
        var joined = _link is { } there ? new Joined(there, null) : await JoinAsync().ConfigureAwait(true);
        if (joined.Link is not { } link || link.Over is not null)
            return PlatformReply.Fail(PlatformOutcome.Failed, joined.Why ?? joined.Link?.Over ?? Closed);

        var id = ++_next;
        var line = (JsonObject)args.DeepClone();
        (line["id"], line["cmd"]) = (id, verb);
        var answer = new TaskCompletionSource<PlatformReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        link.Waiting[id] = answer;
        _idle?.Dispose();
        using var late = _clock.Later(timeout, () =>
        {
            if (link.Waiting.Remove(id))
                answer.TrySetResult(PlatformReply.Fail(PlatformOutcome.TimedOut, $"The administrator helper did not answer \"{verb}\" in time."));
            Rest(link);
        });
        _ = SendAsync(link, line.ToJsonString());
        return await answer.Task.ConfigureAwait(true);
    }

    /// Lets the helper go: it closes itself. The next question starts it again.
    public void Disconnect()
    {
        if (_link is { } link) Drop(link, Closed);
    }

    private async Task SendAsync(Link link, string text)
    {
        await link.Turn.WaitAsync().ConfigureAwait(true);
        try
        {
            if (link.Over is null && await link.Line.WriteAsync(text).ConfigureAwait(true) is { } why)
                Drop(link, "Could not send to the administrator helper: " + why);
        }
        finally { link.Turn.Release(); }
    }

    private async Task ListenAsync(Link link)
    {
        while (link.Over is null)
        {
            if (await link.Line.ReadAsync().ConfigureAwait(true) is not { } text) { Drop(link, Closed); return; }
            if (link.Over is null) Take(link, text);
        }
    }

    private void Take(Link link, string text)
    {
        JsonElement o;
        try { using var doc = JsonDocument.Parse(text); o = doc.RootElement.Clone(); }
        catch (JsonException) { _log("task manager: the administrator helper sent a line that is not JSON"); return; }
        if (o.ValueKind != JsonValueKind.Object) return;
        var ok = Json.Bool(o, "ok") == true;
        var why = Json.Str(o, "reason") ?? Json.Str(o, "error");
        if (!o.TryGetProperty("id", out var raw) || raw.ValueKind != JsonValueKind.Number)
        {
            // no number and a no: it is the caller that was refused, not one question
            if (Json.Bool(o, "ok") == false) Drop(link, string.IsNullOrWhiteSpace(why) ? Refused : why);
            return;
        }
        if (!raw.TryGetInt64(out var id) || !link.Waiting.Remove(id, out var answer)) return;   // too late: already given up
        answer.TrySetResult(ok ? PlatformReply.Success(o.TryGetProperty("result", out var result) ? result : o)
            : PlatformReply.Fail(PlatformOutcome.Failed, string.IsNullOrWhiteSpace(why) ? "the administrator helper said no and gave no reason" : why));
        Rest(link);
    }

    private void Rest(Link link)
    {
        if (link.Over is not null || link.Waiting.Count > 0) return;
        _idle?.Dispose();
        _idle = _clock.Later(IdleLimit, () => { if (link.Waiting.Count == 0) Drop(link, Closed); });
    }

    private void Drop(Link link, string why)
    {
        if (link.Over is not null) return;
        link.Over = why;
        if (_link == link) { _link = null; _idle?.Dispose(); _idle = null; }
        link.Line.Dispose();
        _log($"task manager: the administrator helper let go, {link.Waiting.Count} waiting");
        var waiting = new List<TaskCompletionSource<PlatformReply>>(link.Waiting.Values);
        link.Waiting.Clear();
        foreach (var w in waiting) w.TrySetResult(PlatformReply.Fail(PlatformOutcome.Failed, why));
    }

    // ------------------------------------------------------------------ starting it and getting in

    /// One at a time: whoever asks meanwhile waits for the same helper.
    private Task<Joined> JoinAsync()
    {
        if (_joining is { } going) return going;
        var join = OpenAsync();
        if (!join.IsCompleted) _joining = join;
        return join;
    }

    private async Task<Joined> OpenAsync()
    {
        try
        {
            // the helper reads this file once and deletes it: only who could write it, as this process, gets in
            var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            if (_os.WriteNew(_paths.Handshake, new JsonObject { ["pid"] = _os.Pid, ["token"] = token }.ToJsonString()) is { } why)
                return new Joined(null, "Could not write the handshake file: " + why);
            var (link, no) = await ReachAsync().ConfigureAwait(true);
            if (link is null) { _os.Delete(_paths.Handshake); _log("task manager: the administrator helper was not reached"); return new Joined(null, no); }
            _link = link;
            _log("task manager: connected to the administrator helper");
            _ = SendAsync(link, new JsonObject { ["hello"] = token }.ToJsonString());
            _ = ListenAsync(link);
            return new Joined(link, null);
        }
        finally { _joining = null; }
    }

    private async Task<Joined> ReachAsync()
    {
        var from = _clock.NowMs;
        if (await StartAsync().ConfigureAwait(true) is { } why) return new Joined(null, why);
        var again = false;
        while (true)
        {
            if (await _os.ConnectAsync(PipeName).ConfigureAwait(true) is { } line) return new Joined(new Link(line), null);
            var gone = _clock.NowMs - from;
            if (gone + JoinEvery.TotalMilliseconds > JoinLimit.TotalMilliseconds) return new Joined(null, NoChannel);
            if (!again && gone >= StartAgain.TotalMilliseconds) { again = true; await StartAsync().ConfigureAwait(true); }
            var beat = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (_clock.Later(JoinEvery, () => beat.TrySetResult())) await beat.Task.ConfigureAwait(true);
        }
    }

    private async ValueTask<string?> StartAsync()
    {
        var end = await _os.RunAsync(new ProgramRun(_paths.Tasks, new[] { "/Run", "/TN", TaskName }, Elevated: false, StartLimit)).ConfigureAwait(true);
        return end.Exit == 0 ? null : "Could not start the administrator helper: " + (end.Error ?? $"schtasks /Run exited {end.Exit}");
    }

    private sealed record Joined(Link? Link, string? Why);

    private sealed class Link(IAdminLine line)
    {
        public IAdminLine Line { get; } = line;
        public Dictionary<long, TaskCompletionSource<PlatformReply>> Waiting { get; } = new();
        /// One line at a time onto the pipe.
        public SemaphoreSlim Turn { get; } = new(1, 1);
        /// Why it is over; null while it is up.
        public string? Over { get; set; }
    }
}

/// <summary>The one call that gives a task manager its administrator helper.</summary>
public static class AdminHelperHost
{
    /// <summary>Fills <see cref="TaskShellHost.Admin"/>, <see cref="TaskShellHost.SetUpAdmin"/> and
    /// <see cref="TaskShellHost.AdminReady"/>. Nothing starts and nobody is asked by this. A test Mantle gets none of it.</summary>
    public static TaskShellHost WithAdminHelper(this TaskShellHost host, AdminHelper? helper = null)
    {
        if (host.Test) return host;
        var h = helper ?? AdminHelper.ForWindows(host.Clock, host.Log);
        return host with { Admin = h.RunAsync, SetUpAdmin = h.SetUpAsync, AdminReady = () => h.Status().Ready };
    }
}
