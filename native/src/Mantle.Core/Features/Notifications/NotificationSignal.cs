using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Mantle.Core.Features.Toasts;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Notifications;

// The seam between the ONE reader of Windows' notification list (NotificationCentre) and Mantle's banners
// (Features/Toasts), and the early "a notification is coming" signal (lib/notifications.js TOAST INCOMING): the sidecar
// says {ev:"notifications.coming", aumid, rev} before it reads the list (70-800 ms), so the banner window can be made
// while that read runs. Only ids, counts and app ids pass here in words: never a title or a text.

/// <summary>One read of the list: the toasts, and what it says about access (lib/notifications.js publish payload).</summary>
public sealed record NotificationList(bool Ok, bool Available, string? Access, string? Reason, IReadOnlyList<IncomingToast> Toasts)
{
    public static NotificationList Failed(string reason) => new(false, false, null, reason, Array.Empty<IncomingToast>());

    public static NotificationList Parse(PlatformReply r) => r.Ok ? Parse(r.Result) : Failed(r.Error ?? "the notification list did not answer");

    public static NotificationList Parse(JsonElement x)
    {
        if (x.ValueKind != JsonValueKind.Object) return Failed("the notification list answered with nothing");
        bool ok = !(x.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.False);
        bool available = !(x.TryGetProperty("available", out var a) && a.ValueKind == JsonValueKind.False);
        string? access = x.TryGetProperty("access", out var ac) && ac.ValueKind == JsonValueKind.String ? ac.GetString() : null;
        string? reason = x.TryGetProperty("reason", out var re) && re.ValueKind == JsonValueKind.String ? re.GetString() : null;
        var list = new List<IncomingToast>();
        if (x.TryGetProperty("toasts", out var ts) && ts.ValueKind == JsonValueKind.Array)
            foreach (var t in ts.EnumerateArray()) if (IncomingToast.FromJson(t) is { } it) list.Add(it);
        return new NotificationList(ok, available, access, reason, list);
    }
}

/// <summary>A new notification was seen, its list read still to come. Aumid null = the helper could not tell the app.</summary>
public sealed record ComingToast(string? Aumid, string? Rev, double At);

/// <summary>How new notifications reach Mantle right now (lib/notifications.js watchState); Coming null = the watch was never armed.</summary>
public sealed record WatchState(bool Watching, string? WatchReason = null, int FallbackPollMs = NotificationCentre.PollMs, bool? Coming = null,
    string? Changes = null, string? Why = null, double? PollMs = null, string? Looks = null, string? LooksWhy = null, int Missed = 0, string? LastMiss = null);

/// <summary>The notification list as Mantle's banners hear it; there is one reader (NotificationCentre) and this is its other listener.</summary>
public interface INotificationSource
{
    /// The last list, or null before the first read.
    NotificationList? LastList { get; }
    WatchState Watch { get; }
    /// Every list, as it is published.
    IDisposable Listen(Action<NotificationList> heard);
    /// Every early signal.
    IDisposable OnComing(Action<ComingToast> heard);
}

/// <summary>The early signal's health: what the watch reply said about it, and every new toast that came without it.</summary>
public sealed class NotificationSignal
{
    /// A "coming" this recent accounts for the new toast a list brings.
    public const int FreshMs = 5000;

    readonly Func<double> _now;
    readonly Action<string> _log;
    readonly List<Action<ComingToast>> _heard = new();
    HashSet<long>? _lastIds;
    double _lastAt = double.NegativeInfinity, _listEvAt = double.NegativeInfinity;

    public NotificationSignal(Func<double> nowMs, Action<string> log) { _now = nowMs; _log = log; }

    public bool? Coming { get; private set; }
    public string? Changes { get; private set; }
    public string? Why { get; private set; }
    public double? PollMs { get; private set; }
    public string? Looks { get; private set; }
    public string? LooksWhy { get; private set; }
    public int Comings { get; private set; }
    public int Missed { get; private set; }
    public string? LastMiss { get; private set; }

    static string? S(JsonElement x, string k) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    /// What the watch reply says about the early signal (null = the watch did not start); logged when it changes.
    public void Learn(JsonElement? reply)
    {
        string before = Words();
        var x = reply ?? default;
        bool obj = x.ValueKind == JsonValueKind.Object;
        bool said = obj && x.TryGetProperty("coming", out _);
        Coming = obj && x.TryGetProperty("coming", out var c) && c.ValueKind == JsonValueKind.True;
        Changes = S(x, "changes");
        PollMs = obj && x.TryGetProperty("pollMs", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;
        Looks = S(x, "looks");
        LooksWhy = S(x, "looksWhy");
        Why = !obj ? "the watch is not armed"
            : !said ? "this helper is older than the early signal"
            : Coming == false ? (S(x, "detail") is { } d ? $"the notification database is not in use ({d})" : "the helper sends no early signal")
            : S(x, "changesWhy");
        string now = Words();
        if (now != before) _log($"early signal: {now}{(Coming == true && Why != null ? $" ({Why})" : "")}");
    }

    /// A change-check shortcut the helper switched off mid-run ({ev:"notifications.looks"}).
    public void LearnLooks(JsonElement ev)
    {
        if (S(ev, "looks") is not { } l) return;
        Looks = l; LooksWhy = S(ev, "looksWhy");
    }

    public IDisposable OnComing(Action<ComingToast> heard) { _heard.Add(heard); return new Off(() => _heard.Remove(heard)); }

    /// {ev:"notifications.coming"}: every listener hears it; one that fails is logged and stops nobody.
    public void Heard(JsonElement ev)
    {
        double at = _now();
        Comings++; _lastAt = at;
        var info = new ComingToast(S(ev, "aumid"), ev.ValueKind == JsonValueKind.Object && ev.TryGetProperty("rev", out var r) ? r.GetRawText() : null, at);
        foreach (var fn in _heard.ToArray())
            try { fn(info); } catch (Exception e) { _log($"an early-signal listener failed ({e.GetType().Name}: {e.Message})"); }
    }

    /// The helper said the list changed: the next list's new toasts should have had an early signal.
    public void ListChanged() => _listEvAt = _now();

    /// A new toast in a list the helper announced, with no "coming" before it: counted and logged, never silent.
    public void Check(NotificationList l)
    {
        if (!l.Ok) return;
        var was = _lastIds;
        _lastIds = new HashSet<long>(l.Toasts.Select(t => t.Id));
        if (was == null || Coming != true) return;
        double now = _now();
        int fresh = _lastIds.Count(id => !was.Contains(id));
        if (fresh == 0 || now - _listEvAt > FreshMs || now - _lastAt <= FreshMs) return;
        Missed += fresh;
        LastMiss = $"{fresh} new notification{(fresh == 1 ? "" : "s")} reached the list with no early signal";
        _log($"early signal missed: {LastMiss} ({Missed} so far); their banners made the window late");
    }

    /// The early signal in words, for the notifications state and the log.
    public string Words()
    {
        if (Coming == null) return "not known yet (the watch is not armed)";
        if (Coming == false) return $"banners wait for the full list: {Why ?? "this helper sends no early signal"}";
        string how = Changes == "event" ? "Windows tells Mantle about new notifications"
            : $"Mantle checks for new notifications every {(PollMs ?? 100).ToString("0", CultureInfo.InvariantCulture)} ms";
        return $"banners start early: {how}{(Missed > 0 ? $"; {Missed} arrived without it ({LastMiss})" : "")}";
    }

    internal sealed class Off(Action a) : IDisposable { Action? _a = a; public void Dispose() { var x = _a; _a = null; x?.Invoke(); } }
}
