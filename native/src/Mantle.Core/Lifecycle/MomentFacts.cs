using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Commands;
using Mantle.Core.Features.ScreenRec;
using Mantle.Core.Features.Timers;
using Mantle.Core.Platform;

namespace Mantle.Core.Lifecycle;

/// <summary>What Mantle's own state and Windows' answers say about "is it a quiet moment?". Null always means: not known.</summary>
public static class MomentFacts
{
    /// Seconds until the timer ends; infinity = none runs (a paused one and a stopwatch never end).
    public static double? TimerSeconds(JsonElement? state, long nowMs)
    {
        if (state is not { ValueKind: JsonValueKind.Object } s || !s.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String) return null;
        if (kind.GetString() != "timer" || (s.TryGetProperty("paused", out var p) && p.ValueKind == JsonValueKind.True)) return double.PositiveInfinity;
        return s.TryGetProperty("endAt", out var end) && end.ValueKind == JsonValueKind.Number ? Math.Max(0, (end.GetDouble() - nowMs) / 1000) : null;
    }

    /// The same of the timer's own state now. While the timer feature is off, none runs.
    public static double? TimerSeconds(EventHub events, long nowMs)
        => events.HasReplay(TimerFeature.StateEvent) ? TimerSeconds(Now(events, TimerFeature.StateEvent), nowMs) : double.PositiveInfinity;

    /// Is the screen being recorded, or a recording being written to its file?
    public static bool? ScreenRecording(JsonElement? view)
        => view is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty("phase", out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() is "checking" or "starting" or "recording" or "stopping" : null;

    /// The same of the recorder's own state now. While the recorder is off, it records nothing.
    public static bool? ScreenRecording(EventHub events)
        => events.HasReplay(ScreenRecFeature.ViewEvent) ? ScreenRecording(Now(events, ScreenRecFeature.ViewEvent)) : false;

    /// What a new subscriber is told at once; nothing stays subscribed.
    static JsonElement? Now(EventHub events, string name)
    {
        JsonElement? now = null;
        using (events.Subscribe<JsonElement>(name, e => now = e)) return now;
    }

    /// Which work of Mantle's own would be cut short; "" = none, null = not known.
    public static string? HalfDone(bool? note, bool? files)
        => note == true ? "a note is not saved yet" : files == true ? "Files is still working on a copy, a move or another job"
            : note is null || files is null ? null : "";

    /// Does any app's sound session play? <paramref name="media"/> = the last look at all of them.
    public static bool? Sound(JsonObject? media)
        => media?["sessions"] is JsonArray all ? all.OfType<JsonObject>().Any(s => s["playing"] is JsonValue v && v.TryGetValue(out bool on) && on) : null;

    /// toasts.quiet: something full screen (2), a game (3) or a presentation (4). Do not disturb alone is none of them.
    public static bool? FullScreen(PlatformReply r)
        => r.Ok && r.Result.ValueKind == JsonValueKind.Object && r.Result.TryGetProperty("quns", out var q) && q.ValueKind == JsonValueKind.Number
            && q.TryGetInt32(out int quns) ? quns is 2 or 3 or 4 : null;

    /// Is nobody looking at this screen? <paramref name="inFront"/> = this session is the one at the screen.
    public static bool? Away(bool? locked, bool? inFront, bool? screenOn) => Any(locked, Not(inFront), Not(screenOn));

    /// GetSystemPowerStatus' own numbers: 255 = Windows does not know; flag 128 = there is no battery.
    public static (bool? On, int? Percent) Battery(byte line, byte flag, byte percent)
        => flag != 255 && (flag & 128) != 0 ? (false, null) : (line switch { 0 => true, 1 => false, _ => null }, percent <= 100 ? percent : null);

    /// Smart App Control's state in the registry: 1 = on. 0 = off, 2 = it only watches and stops nothing, no value = a Windows without it.
    public static bool? SmartControl(object? state) => state switch { null => false, int n => n == 1, _ => null };

    /// One yes is a yes; a no needs every one of them.
    public static bool? Any(params ReadOnlySpan<bool?> facts)
    {
        bool known = true;
        foreach (var f in facts) { if (f == true) return true; known &= f is not null; }
        return known ? false : null;
    }

    static bool? Not(bool? fact) => fact is { } f ? !f : null;
}

/// <summary>
/// Reads one fact at a time and never throws: what cannot be read is null, with one line per fact and run that says which and
/// what kind of fault, never the fault's own text.
/// </summary>
public sealed class FactReader(Action<string> log, TimeProvider? time = null)
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    readonly TimeProvider _time = time ?? TimeProvider.System;
    readonly Lock _lock = new();
    readonly HashSet<string> _told = new(StringComparer.Ordinal);
    readonly Dictionary<string, Task> _slow = new(StringComparer.Ordinal);

    public T Here<T>(string what, Func<T> read)
    {
        try { return read(); }
        catch (Exception e) { Tell(what, e); return default!; }
    }

    /// The same for an answer that comes later, on the caller's thread.
    public async Task<T> HereAsync<T>(string what, Func<Task<T>> read)
    {
        try { return await read().ConfigureAwait(true); }
        catch (Exception e) { Tell(what, e); return default!; }
    }

    /// Off the caller's thread, for at most <see cref="Limit"/>. A read that hangs is not asked a second time while it does.
    public async Task<T> Aside<T>(string what, Func<Task<T>> read)
    {
        try
        {
            Task<T> now;
            lock (_lock)
            {
                if (_slow.TryGetValue(what, out var before) && !before.IsCompleted) return default!;
                _slow[what] = now = Task.Run(read);
            }
            return await now.WaitAsync(Limit, _time).ConfigureAwait(false);
        }
        catch (Exception e) { Tell(what, e); return default!; }
    }

    public Task<T> Aside<T>(string what, Func<T> read) => Aside(what, () => Task.FromResult(read()));

    void Tell(string what, Exception e)
    {
        lock (_lock) if (!_told.Add(what)) return;
        log($"could not find out about {what} ({PlatformWords.Kind(e)})");
    }
}
