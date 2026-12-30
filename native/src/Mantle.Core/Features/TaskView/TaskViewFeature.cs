using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.TaskView;

/// <summary>One Task View open as the service sees it: what the page may name in it (taskview.js learn()).</summary>
public sealed class TaskViewSession
{
    public TaskViewSession(long seq, string via) { Seq = seq; Via = via; }
    public long Seq { get; }
    /// What opened it: "Win+Tab", the hot corner, "bench".
    public string Via { get; }
    /// The list payload the sidecar gave (<c>taskview.list</c>'s result), for the surface to draw.
    public JsonElement Payload { get; internal set; }
    public HashSet<string> Hwnds { get; internal set; } = new(StringComparer.Ordinal);
    public HashSet<string> Desks { get; internal set; } = new(StringComparer.Ordinal);
    public int N => Hwnds.Count;
    /// The same list, read: what the surface draws.
    public TaskViewList List { get; internal set; } = TaskViewList.Failed("");
    /// Why there is no window list at all (said in the middle of the page); null when there is one.
    public string? ListReason { get; internal set; }

    // the numbers of the "opened" log line (TV-023), in ms since the key; the surface fills in its own three
    /// When the key came (the host clock's ms).
    public long AskedMs { get; internal set; }
    /// The window had to be made for this one.
    public bool Cold { get; internal set; }
    /// "read in 12 ms" or "last known (8 s old), fresh one not back yet".
    public string ListFrom { get; internal set; } = "";
    public double? ShownMs { get; set; }
    public double? PaintedMs { get; set; }
    /// The keyboard reached the window; null: it did not.
    public double? KeyboardMs { get; set; }
    /// The keyboard could not be taken: the page says so (<see cref="TaskViewRules.TypingLost"/>); the log gets this.
    public string? KeyboardWhy { get; set; }

    internal long Asked, Applied, LastKnownAtMs;
    internal bool Handed;                       // the surface has it
    internal string DrawnKey = "";
    internal Switcher.PhysRect? DrawnMonitor;   // what it was opened with
}

/// <summary>
/// The Task View window as the service needs it: the seam a surface (Surfaces/TaskView) implements: the parked
/// window, the keyboard ladder, the previews, the fold. Called on the host thread; never throws (failures are words).
/// </summary>
public interface ITaskViewSurface
{
    /// The window exists and can draw.
    bool Ready { get; }
    /// Make the window, parked and out of sight (it draws nothing, reads nothing). Null when it is ready, else the words.
    ValueTask<string?> MakeAsync(string via) => ValueTask.FromResult<string?>(Ready ? null : TaskViewFeature.NotReady);
    /// Bring the session on screen (take the keyboard, draw, reveal). Null when it opened, else the words.
    ValueTask<string?> OpenAsync(TaskViewSession s);
    /// Take it down: previews FIRST, then the fold, then the park; <paramref name="giveBack"/>: the keyboard goes
    /// back to the window that had it (never after a switch: it belongs where the user went).
    void End(TaskViewSession s, string why, bool giveBack);
    /// A message to the page: <c>taskview.update</c> with a <see cref="TaskViewUpdate"/>, <c>taskview.notice</c> with a
    /// <see cref="TaskViewNotice"/>. One for a session that is over is dropped.
    void Push(string name, object payload);
    /// Destroy the window and everything it holds (stop, rest, 3 minutes unused, a failed open).
    void Drop(string why);
}

/// <summary>
/// [Feature("taskview")] (lib/features/taskview.js): Win+Tab opens and closes Task View; the page's calls are checked
/// against THIS session (<see cref="TaskViewGuards"/>) before the sidecar is asked; every write is a dry run in a test
/// run; a close is re-checked and a window still there after 1.6 s is said on screen.
/// SAFETY: Win+Tab never does nothing. With no surface the feature reports itself unhealthy, so the host never takes
/// the key from Windows. When the window cannot be made or opened in <see cref="TaskViewGuards.ColdCapMs"/>, Windows'
/// own Task View opens instead and the key is Windows' for a minute, then it is tried again. No other key is touched.
/// The window and the last list are kept for 3 minutes after a close (or always, with Keep ready), then dropped.
/// </summary>
[Feature("taskview", "Task View (Win+Tab)", true, Chords = new[] { "Win+Tab" }, Rest = true)]
public sealed class TaskViewFeature : IFeature
{
    public const string NoSurface = "the Task View window is not drawn in native Mantle yet, so Win+Tab stays Windows' own";
    public const string NotReady = "Win+Tab came before the Task View page was ready; nothing was opened";
    public const int ListTimeoutMs = 1500, ActTimeoutMs = 2500;
    /// How long after "Windows kept another window in front" the front window is looked at again, and how often.
    public const int FrontWaitMs = 300, FrontStepMs = 50;
    const string KeptFront = "Windows kept another window in front";   // the helper's words (sidecar/Desktops.cs Activate)
    static readonly int[] CloseRecheckMs = { 350, 1600 };

    /// <summary>What the feature is given (tests: a fake surface, a manual clock). <c>KeepReady</c>: the user's switch
    /// for keeping the window made. <c>OpenWindowsOwn</c>: opens Windows' own Task View, null when it did, else the
    /// words; never called in a test run. <c>Lab</c>: a VISIBLE test run only: <c>taskview.lab</c> presses the key and names
    /// the made-up windows and desktops. <c>InFront</c>: the window in front is this one (its handle in digits) or belongs to
    /// it, as its dialog does; never asked in a test run.</summary>
    public sealed record Host(ITaskViewSurface? Surface = null, HostClock? Clock = null, Func<bool>? KeepReady = null, Func<string?>? OpenWindowsOwn = null, bool Lab = false, Func<string, bool>? InFront = null);

    static Host? _configured;
    public static void Configure(Host h) => _configured = h;
    readonly Host? _given;
    public TaskViewFeature() { }
    public TaskViewFeature(Host h) { _given = h; }

    IFeatureContext _ctx = null!;
    Host _h = null!;
    HostClock _clock = null!;
    bool _test, _stopped;
    long _seq;
    TaskViewSession? _sess;
    readonly List<IDisposable> _timers = new();    // this session's re-checks
    IDisposable? _linger, _warm, _retry;
    (JsonElement Payload, long AtMs)? _last;        // the last good list, only as long as the window

    /// The open session, if any.
    public TaskViewSession? Current => _sess;

    public ValueTask InstallAsync(IFeatureContext ctx)
    {
        _ctx = ctx;
        _h = _given ?? _configured ?? new Host();
        _clock = _h.Clock ?? new HostClock();
        _test = ctx.Flags.Test;
        if (_h.Surface is null) ctx.Health(false, NoSurface);
        else WarmSoon();

        ctx.OnChord("Win+Tab", via => _ = OpenSafe(via));
        ctx.OnEnabled(on => { if (!on) { End("Task View was turned off"); LetGo("Task View was turned off"); } else WarmSoon(); });

        ctx.Command("dismiss", c => Guard(() =>
        {
            var a = c.Args;
            if (_sess is { } s && TaskViewGuards.IsCurrent(SeqOf(a), s.Seq))
            {
                string? why = Str(a, "why");
                End(why == "esc" ? "Esc" : why == "click-away" ? "clicked away" : string.IsNullOrEmpty(why) ? "dismissed" : why);
            }
            return Task.FromResult(Ok(new JsonObject { ["ok"] = true }));
        }));

        ctx.Command("activate", c => Guard(async () =>
        {
            if (Stale(c.Args) is not { } s) return Ok(new JsonObject { ["ok"] = true, ["stale"] = true });
            string? hwnd = Str(c.Args, "hwnd");
            if (TaskViewGuards.CheckHwnd(hwnd, s.Hwnds) is { } bad) return Fail(bad);
            var r = await Call("taskview.activate", new JsonObject { ["hwnd"] = hwnd, ["dry"] = _test },
                TimeSpan.FromMilliseconds(ActTimeoutMs)).ConfigureAwait(true);
            if (!r.Ok)
            {
                if (!await CameAfterAll(hwnd!, r.Error).ConfigureAwait(true)) return Fail(TaskViewGuards.Plain(r.Error));
                if (ReferenceEquals(_sess, s)) End("switched to a window (it or its dialog came to the front after all)", giveBack: false);
                return Ok(new JsonObject { ["ok"] = true, ["how"] = "late" });
            }
            if (_test) ctx.Log($"#{s.Seq}: dry run, would switch to a window");
            End(_test ? "switched to a window (dry run)" : $"switched to a window ({HowOf(r.Result)})", giveBack: false);
            return CommandResult.Success(r.Result);
        }));

        ctx.Command("close", c => Guard(async () =>
        {
            if (Stale(c.Args) is not { } s) return Ok(new JsonObject { ["ok"] = true, ["stale"] = true });
            string? hwnd = Str(c.Args, "hwnd");
            if (TaskViewGuards.CheckHwnd(hwnd, s.Hwnds) is { } bad) return Fail(bad);
            if (_test) return Fail("this is a test run, and a test run never closes your windows");
            var r = await ctx.Platform.CallAsync("close", new JsonObject { ["hwnd"] = hwnd }, TimeSpan.FromMilliseconds(ActTimeoutMs)).ConfigureAwait(true);
            if (!r.Ok) return Fail(TaskViewGuards.Plain(r.Error));
            Recheck(s, hwnd!, 0);
            return Ok(new JsonObject { ["ok"] = true });
        }));

        ctx.Command("desk", c => Guard(async () =>
        {
            var a = c.Args;
            if (Stale(a) is not { } s) return Ok(new JsonObject { ["ok"] = true, ["stale"] = true });
            object? name = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("name", out var nv)
                ? (nv.ValueKind == JsonValueKind.String ? nv.GetString() : (object)nv.ValueKind) : null;   // not text: refused in words
            string? op = Str(a, "op");
            var (req, err) = TaskViewGuards.Desk(op, Str(a, "desktop"), Str(a, "hwnd"), name, s.Hwnds, s.Desks, _test);
            if (err is not null) return Fail(err);
            var args = new JsonObject { ["dry"] = req!.Dry };
            if (req.Desktop is not null) args["desktop"] = req.Desktop;
            if (req.Hwnd is not null) args["hwnd"] = req.Hwnd;
            if (req.Name is not null) args["name"] = req.Name;
            var r = await Call(req.Verb, args, TimeSpan.FromMilliseconds(TaskViewGuards.DeskTimeoutMs)).ConfigureAwait(true);
            if (!r.Ok) return Fail(TaskViewGuards.Plain(r.Error));
            if (_test) ctx.Log($"dry run, {op}");
            bool already = r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("already", out var al) && al.ValueKind == JsonValueKind.True;
            if (op == "switch" && (!_test || _lab is not null) && !already) { End("switched desktop", giveBack: false); return Ok(new JsonObject { ["ended"] = true }); }
            var (fresh, listWhy) = await Relist(s).ConfigureAwait(true);
            if (fresh is null) return Fail("the window list could not be read again: " + listWhy);
            var o = JsonNode.Parse(fresh.Value.GetRawText()) as JsonObject ?? new JsonObject();
            if (op == "create" && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("id", out var id) && id.ValueKind != JsonValueKind.Null)
            {
                string created = id.ValueKind == JsonValueKind.String ? id.GetString() ?? "" : id.GetRawText();
                o["created"] = created;
                if (_sess == s) s.Desks.Add(created);
            }
            return Ok(o);
        }));
        if (_test && _h.Lab) ctx.Command("lab", c => Guard(() => Task.FromResult(Lab(c.Args))));
        return ValueTask.CompletedTask;
    }

    /// <summary><c>taskview.lab {list, press}</c>, only in a <c>--test</c> run whose windows are visible: the list its test
    /// made up (every later read gives it, and nothing is asked of Windows about it), then Win+Tab. Answers how many calls the
    /// page has made by name.</summary>
    CommandResult Lab(JsonElement a)
    {
        if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("list", out var l) && l.ValueKind == JsonValueKind.Object) _lab = l.Clone();
        if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty("press", out var p) && p.ValueKind == JsonValueKind.True) _ = OpenSafe("Win+Tab (a UI test)");
        var asked = new JsonObject();
        foreach (var (verb, n) in _labAsked) asked[verb] = n;
        return Ok(new JsonObject { ["ok"] = true, ["open"] = _sess is not null, ["asked"] = asked });
    }

    /// The helper looks at the front window the moment it asked, and Windows may be a little later, above all with a dialog the
    /// app has open: the window that was asked for, or one that belongs to it, in front a moment later is a switch that worked.
    async Task<bool> CameAfterAll(string hwnd, string? refusal)
    {
        if (_test || _h.InFront is not { } inFront || refusal?.StartsWith(KeptFront, StringComparison.Ordinal) != true) return false;
        for (int waited = 0; ; waited += FrontStepMs)
        {
            if (inFront(hwnd)) return true;
            if (waited >= FrontWaitMs || _stopped) return false;
            await Task.Delay(TimeSpan.FromMilliseconds(FrontStepMs), _clock.Time).ConfigureAwait(true);
        }
    }

    JsonElement? _lab;
    readonly Dictionary<string, int> _labAsked = new(StringComparer.Ordinal);

    /// The sidecar, or a visible test's made-up answers.
    ValueTask<PlatformReply> Call(string verb, JsonObject args, TimeSpan cap)
    {
        if (_lab is not { } made) return _ctx.Platform.CallAsync(verb, args, cap);
        _labAsked[verb] = _labAsked.GetValueOrDefault(verb) + 1;
        return ValueTask.FromResult(PlatformReply.Success(verb == "taskview.list" ? made : JsonDocument.Parse("{\"how\":\"a UI test\"}").RootElement.Clone()));
    }

    public ValueTask StopAsync(FeatureStop stop)
    {
        _stopped = true;
        _warm?.Dispose();
        _retry?.Dispose();
        string why = string.IsNullOrEmpty(stop.Reason) ? "Mantle is putting Windows back" : stop.Reason;
        End(why);
        // TV-029 / TV-032: the window goes (and its previews with it) on a stop and on a rest.
        LetGo(why);
        return ValueTask.CompletedTask;
    }

    /* ---- open / end ---------------------------------------------------------------------------- */

    bool KeepReady => _h.KeepReady?.Invoke() ?? false;

    async Task OpenSafe(string via)
    {
        try { await Open(via).ConfigureAwait(true); }
        catch (Exception e) { Failed(_sess, via, $"it stopped: {PlatformWords.Kind(e)}", "Task View stopped while it was opening"); }
    }

    /// <summary>open(): Win+Tab again closes (TV-002), also while it is still opening; off or stopped: nothing. The
    /// window is made if it is not there, the list read (or the last one drawn while it is read), and the surface
    /// brings it up. Anything that fails or takes too long ends in Windows' own Task View.</summary>
    public async Task Open(string via)
    {
        if (!_ctx.Enabled || _stopped) return;
        if (_sess is not null) { End("Win+Tab again"); return; }
        var surface = _h.Surface;
        if (surface is null) { _ctx.Log($"{via}: {NoSurface}"); return; }
        _linger?.Dispose();
        _warm?.Dispose();
        var s = new TaskViewSession(++_seq, via) { AskedMs = _clock.NowMs, Cold = !surface.Ready };
        _sess = s;
        if (s.Cold)
        {
            var bad = await Capped(surface.MakeAsync(via).AsTask(), "its window took too long to be made").ConfigureAwait(true);
            if (_sess != s) return;                                // a second Win+Tab or a stop came first
            if (bad is not null) { Failed(s, via, bad, "Task View's window could not be made"); return; }
        }
        var late = await FirstList(s).ConfigureAwait(true);
        if (_sess != s) return;
        s.Handed = true;
        (s.DrawnKey, s.DrawnMonitor) = (s.List.Key(), s.List.Monitor);
        var why = await Capped(surface.OpenAsync(s).AsTask(), "it took too long to come up").ConfigureAwait(true);
        if (_sess != s) return;
        if (why is not null) { Failed(s, via, why, "Task View could not open"); return; }
        _ctx.Log(TaskViewRules.OpenedLine(s));
        if (late is not null) await Late(s, late).ConfigureAwait(true);
    }

    /// The words, or <paramref name="slow"/> when it has not answered in the cold cap (its later answer is ignored).
    async Task<string?> Capped(Task<string?> work, string slow)
    {
        if (!work.IsCompleted && !await InTime(work, TaskViewGuards.ColdCapMs).ConfigureAwait(true)) return slow;
        return await work.ConfigureAwait(true);
    }

    async Task<bool> InTime(Task work, int ms)
    {
        var due = new TaskCompletionSource();
        using var t = _clock.Later(TimeSpan.FromMilliseconds(ms), () => due.TrySetResult());
        return await Task.WhenAny(work, due.Task).ConfigureAwait(true) == work;
    }

    /// <summary>It could not open: whatever came up goes, Windows' own Task View opens for this key, and the key is
    /// Windows' for a minute.</summary>
    void Failed(TaskViewSession? s, string via, string detail, string plain)
    {
        if (_stopped) return;
        _ctx.Log($"{(s is null ? "" : $"#{s.Seq} ")}{via}: Task View could not open: {detail}");
        bool ours = s is not null && _sess == s;
        if (ours && s!.Handed) End("open failed");
        if (ours) _sess = null;
        LetGo("open failed");
        _ctx.Health(false, plain + ", so Win+Tab opens Windows' own for a minute");
        _retry?.Dispose();
        _retry = _clock.Later(TimeSpan.FromMilliseconds(TaskViewGuards.RetryMs), () => { if (!_stopped) { _ctx.Health(true); WarmSoon(); } });
        if (_test || _h.OpenWindowsOwn is null) return;
        string? bad;
        try { bad = _h.OpenWindowsOwn(); } catch (Exception e) { bad = PlatformWords.Kind(e); }
        _ctx.Log(bad is null ? "Windows' own Task View was opened instead" : $"Windows' own Task View could not be opened either: {bad}");
    }

    /// <summary>end(): once; the surface takes it down; the keyboard goes back unless a switch sent it elsewhere (TV-015).</summary>
    public void End(string why, bool giveBack = true)
    {
        var s = _sess;
        if (s is null) return;
        _sess = null;
        foreach (var t in _timers) t.Dispose();
        _timers.Clear();
        if (s.Handed) _h.Surface?.End(s, why, giveBack && !_test);
        _ctx.Log($"#{s.Seq} ({s.Via}): {s.N} windows; ended: {why}");
        if (_stopped) return;
        _linger?.Dispose();
        _linger = _clock.Later(TimeSpan.FromMilliseconds(TaskViewGuards.LingerMs), () => { if (_sess is null && !KeepReady) LetGo("not used for 3 minutes"); });
    }

    /// The window and the last list go together: nothing of the user's stays in memory without the window.
    void LetGo(string why)
    {
        _linger?.Dispose();
        _warm?.Dispose();
        _last = null;
        _h?.Surface?.Drop(why);
    }

    void WarmSoon()
    {
        _warm?.Dispose();
        if (_h.Surface is not null && KeepReady) _warm = _clock.Later(TimeSpan.FromMilliseconds(TaskViewGuards.WarmDelayMs), () => _ = Warm());
    }

    /// <summary>Keep ready: the window is made a few seconds after the start, out of sight. No list is read and no
    /// picture asked for.</summary>
    async Task Warm()
    {
        if (_stopped || _sess is not null || !_ctx.Enabled || _h.Surface is not { Ready: false } f) return;
        try
        {
            if (await f.MakeAsync("keep ready").ConfigureAwait(true) is { } why) _ctx.Log($"warm-up: {why}");
        }
        catch (Exception e) { _ctx.Log($"warm-up: it stopped with {e.GetType().Name}"); }
    }

    /* ---- the list ------------------------------------------------------------------------------ */

    /// <summary>
    /// The list the page opens with. A last-known list waits only <see cref="TaskViewGuards.ListWaitMs"/> for the fresh
    /// one and is drawn if that is late (TV-017); without one the fresh one is waited for. A list that cannot be read
    /// opens an empty page with the reason. Returns the fresh read still on its way, or null.
    /// </summary>
    async Task<Task<(JsonElement?, string?)>?> FirstList(TaskViewSession s)
    {
        long t0 = _clock.NowMs;
        var fresh = Relist(s);
        var had = _last;
        if (had is not { } old)
        {
            var (_, why) = await fresh.ConfigureAwait(true);
            if (why is not null) { s.List = TaskViewList.Failed(why); s.ListReason = why; }
            s.ListFrom = why is null ? $"read in {_clock.NowMs - t0} ms" : "not read";
            return null;
        }
        long age = (Math.Max(0, t0 - old.AtMs) + 500) / 1000;
        if (await InTime(fresh, TaskViewGuards.ListWaitMs).ConfigureAwait(true) && fresh.Result.Item2 is null)
        {
            s.ListFrom = $"read in {_clock.NowMs - t0} ms";
            return null;
        }
        if (_sess == s) Learn(s, old.Payload);
        s.ListFrom = $"last known ({age} s old)";
        s.LastKnownAtMs = old.AtMs;
        return fresh;
    }

    /// <summary>The fresh list came after the last-known one was drawn: drawn only when it differs (TV-019); when it
    /// could not be read, the screen says the list is old, and why (TV-018).</summary>
    async Task Late(TaskViewSession s, Task<(JsonElement?, string?)> fresh)
    {
        var (_, why) = await fresh.ConfigureAwait(true);
        if (_sess != s) return;
        if (why is not null) { Say(s, TaskViewRules.OldListWords(_clock.NowMs - s.LastKnownAtMs, why)); return; }
        if (s.List.Key() != s.DrawnKey || s.List.Monitor != s.DrawnMonitor) Update(s);
    }

    void Update(TaskViewSession s) => _h.Surface?.Push("taskview.update", new TaskViewUpdate(s.Seq, s.List));
    void Say(TaskViewSession s, string words) => _h.Surface?.Push("taskview.notice", new TaskViewNotice(s.Seq, words, Info: true));

    /// The fresh list for a session (taskview.list, 1.5 s): learns what the page may name. The words when it failed
    /// (the technical reason goes in the log). An answer older than one already used is not learned.
    async Task<(JsonElement? List, string? Why)> Relist(TaskViewSession s)
    {
        long ask = ++s.Asked;
        var r = await Call("taskview.list", new JsonObject(), TimeSpan.FromMilliseconds(ListTimeoutMs)).ConfigureAwait(true);
        if (!r.Ok) { _ctx.Log($"window list: {r.Error}"); return (null, TaskViewGuards.Plain(r.Error)); }
        if (_sess == s && ask > s.Applied) { s.Applied = ask; Learn(s, r.Result); _last = (r.Result, _clock.NowMs); }
        return (r.Result, null);
    }

    /// <summary>learn(): the windows (list[].hwnd) and desktops (desktops.list[].id) this session may name.</summary>
    public static void Learn(TaskViewSession s, JsonElement pl)
    {
        var hw = new HashSet<string>(StringComparer.Ordinal);
        var dk = new HashSet<string>(StringComparer.Ordinal);
        if (pl.ValueKind == JsonValueKind.Object)
        {
            if (pl.TryGetProperty("list", out var l) && l.ValueKind == JsonValueKind.Array)
                foreach (var it in l.EnumerateArray())
                    if (it.ValueKind == JsonValueKind.Object && it.TryGetProperty("hwnd", out var h))
                        hw.Add(h.ValueKind == JsonValueKind.String ? h.GetString() ?? "" : h.GetRawText());
            if (pl.TryGetProperty("desktops", out var d) && d.ValueKind == JsonValueKind.Object && d.TryGetProperty("list", out var dl) && dl.ValueKind == JsonValueKind.Array)
                foreach (var it in dl.EnumerateArray())
                    if (it.ValueKind == JsonValueKind.Object && it.TryGetProperty("id", out var id))
                        dk.Add(id.ValueKind == JsonValueKind.String ? id.GetString() ?? "" : id.GetRawText());
        }
        s.Payload = pl;
        s.List = TaskViewList.Parse(pl);
        s.Hwnds = hw;
        s.Desks = dk;
    }

    /// After a close the list is read again at 350 ms and 1.6 s; still there then = the app is asking something.
    void Recheck(TaskViewSession s, string hwnd, int i)
    {
        int wait = CloseRecheckMs[i] - (i > 0 ? CloseRecheckMs[i - 1] : 0);
        _timers.Add(_clock.Later(TimeSpan.FromMilliseconds(wait), () => _ = RecheckNow(s, hwnd, i)));
    }

    async Task RecheckNow(TaskViewSession s, string hwnd, int i)
    {
        if (_sess != s || _stopped) return;
        var (fresh, _) = await Relist(s).ConfigureAwait(true);
        if (_sess != s || fresh is null) return;
        Update(s);
        if (!s.Hwnds.Contains(hwnd)) return;
        if (i + 1 < CloseRecheckMs.Length) { Recheck(s, hwnd, i + 1); return; }
        Say(s, TaskViewRules.StillOpenWords(s.List.Windows.FirstOrDefault(w => w.Hwnd == hwnd)?.Title ?? ""));
    }

    /* ---- helpers ------------------------------------------------------------------------------ */

    TaskViewSession? Stale(JsonElement a) => _sess is { } s && TaskViewGuards.IsCurrent(SeqOf(a), s.Seq) ? s : null;

    static long? SeqOf(JsonElement a) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty("seq", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    /// A string, or a number's digits (an hwnd may come as a number); anything else is null.
    static string? Str(JsonElement a, string k) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null
            : null;

    static string HowOf(JsonElement r) =>
        r.ValueKind == JsonValueKind.Object && r.TryGetProperty("how", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() ?? "undefined" : "undefined";

    // JsonDocument, not JsonSerializer: Core is IsAotCompatible and the app ships Native AOT (no reflection JSON)
    static CommandResult Ok(JsonObject o) => CommandResult.Success(JsonDocument.Parse(o.ToJsonString()).RootElement.Clone());
    static CommandResult Fail(string words) => CommandResult.Fail(words);

    static async ValueTask<CommandResult> Guard(Func<Task<CommandResult>> body)
    {
        try { return await body().ConfigureAwait(true); }
        catch (Exception e) { return CommandResult.Fail(TaskViewGuards.Plain(PlatformWords.Why(e))); }
    }
}
