using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Spotify;

/// <summary>What the port answered to /json/list. Fault: "refused" | "timeout" | anything else ("http", "json", "big").</summary>
public sealed record SpotifyListing(string? Body, string? Fault = null, string? Message = null);

/// <summary>One open debugging connection. Both calls are safe on a dead one.</summary>
public interface ISpotifySocket
{
    void Send(string text);
    void Close();
}

/// <summary>The loopback port, injected so no test ever touches the real Spotify. Callbacks may come on any thread.</summary>
public interface ISpotifyWire
{
    Task<SpotifyListing> List(double timeoutMs);
    /// <paramref name="closed"/> also says that the connection was refused.
    ISpotifySocket Connect(string url, Action opened, Action<string> message, Action closed);
}

/// <summary>Where Spotify's page is: exactly one of the three is set.</summary>
public sealed record SpotifyTarget(string? Url = null, string? Closed = null, string? Busy = null);

/// <summary>
/// The connection to Spotify's own page (_spotify-app.js findTarget, open, send): one shared socket on 127.0.0.1,
/// every wait bounded, nothing polled. Runs on the host thread.
/// </summary>
public sealed class SpotifyLink
{
    static readonly Regex PageUrl = new(@"\Ahttps://xpui\.app\.spotify\.com/", RegexOptions.CultureInvariant);
    static readonly Regex SocketUrl = new(@"\Aws://(?:127\.0\.0\.1|localhost):([0-9]+)(/devtools/page/[A-Za-z0-9._-]{1,80})\z", RegexOptions.CultureInvariant);

    sealed record Waiting(TaskCompletionSource<JsonNode?> Done, IDisposable Timer);

    readonly ISpotifyWire _wire;
    readonly HostClock _clock;
    readonly double _httpMs, _openMs;
    readonly Dictionary<long, Waiting> _pending = new();
    ISpotifySocket? _socket;
    string _url = "";
    long _nextId = 1, _lastRx;
    int _gen;
    (string Url, Task Task)? _connecting;

    public SpotifyLink(ISpotifyWire wire, HostClock clock, double httpTimeoutMs = 1500, double openTimeoutMs = 2500)
    {
        _wire = wire;
        _clock = clock;
        _httpMs = httpTimeoutMs;
        _openMs = openTimeoutMs;
    }

    /// Spotify closed the connection itself (it quit or reloaded).
    public Action Lost { get; set; } = () => { };
    public bool IsOpen => _socket != null;
    /// How long since Spotify last said anything on this connection.
    public double IdleMs => _socket == null ? 0 : _clock.NowMs - _lastRx;

    static string N(double n) => n.ToString("0", CultureInfo.InvariantCulture);

    public async Task<SpotifyTarget> Find()
    {
        var port = SpotifyRules.Port;
        var a = await _wire.List(_httpMs);
        if (a.Fault == "refused") return new SpotifyTarget(Closed: "nothing listens on the port");
        if (a.Fault == "timeout") return new SpotifyTarget(Closed: $"no answer within {N(_httpMs)} ms");
        JsonNode? list = null;
        var why = a.Fault == null ? null : a.Message ?? a.Fault;
        if (why == null) { try { list = JsonNode.Parse(a.Body ?? ""); } catch (JsonException) { why = "not JSON"; } }
        if (why != null) return new SpotifyTarget(Busy: $"port {port} answers, but not like a Chromium debugging port ({why})");
        if (list is not JsonArray pages) return new SpotifyTarget(Busy: $"port {port} answers, but not with a list of pages");
        // Only the desktop app's own page: a page that merely mentions Spotify would get the search text and the play commands.
        var page = pages.FirstOrDefault(p => SpotifyRules.Text(p, "type") == "page" && SpotifyRules.Text(p, "webSocketDebuggerUrl") != null
            && PageUrl.IsMatch(SpotifyRules.Text(p, "url") ?? ""));
        if (page == null) return new SpotifyTarget(Busy: $"port {port} is a debugging port, but none of its {pages.Count} page(s) is Spotify’s");
        var given = SpotifyRules.Text(page, "webSocketDebuggerUrl")!;
        var m = SocketUrl.Match(given);
        if (!m.Success || m.Groups[1].Value != port.ToString(CultureInfo.InvariantCulture))
            return new SpotifyTarget(Busy: $"Spotify’s page gave an unexpected socket address ({SpotifyRules.Clip(given, 80)})");
        return new SpotifyTarget($"ws://{SpotifyRules.Host}:{port}{m.Groups[2].Value}");
    }

    /// <summary>Forget the connection. Everything waiting on it fails with <paramref name="why"/>, and one still opening is closed when it lands.</summary>
    public void Drop(string why)
    {
        var s = _socket;
        _socket = null;
        _url = "";
        _gen++;
        _connecting = null;
        var waiting = _pending.Values.ToList();
        _pending.Clear();
        s?.Close();
        foreach (var w in waiting)
        {
            w.Timer.Dispose();
            w.Done.TrySetException(new SpotifyException(why, "ECLOSED"));
        }
    }

    /// <summary>Connect to the page, or share the connection that is open or opening. Throws <see cref="SpotifyException"/>.</summary>
    public Task Open(string url)
    {
        if (_socket != null && _url == url) return Task.CompletedTask;
        if (_connecting is { } c && c.Url == url) return c.Task;
        if (_socket != null) Drop("Spotify’s page changed");
        var t = OpenNew(url);
        if (!t.IsCompleted) _connecting = (url, t);
        return t;
    }

    async Task OpenNew(string url)
    {
        var gen = _gen;
        var landed = new TaskCompletionSource<string?>();
        ISpotifySocket? s = null;
        var gone = false;
        using var timer = _clock.Later(TimeSpan.FromMilliseconds(_openMs),
            () => landed.TrySetResult($"Spotify’s page did not accept the connection within {N(_openMs)} ms"));
        // Everything the wire says is taken in order on the host thread.
        s = _wire.Connect(url,
            () => _clock.Post(() => landed.TrySetResult(null)),
            text => _clock.Post(() => Heard(s, text)),
            () => _clock.Post(() => { gone = true; if (!landed.TrySetResult("Spotify’s page refused the connection")) Gone(s); }));
        var bad = await landed.Task;
        if (gen == _gen) _connecting = null;
        if (bad != null)
        {
            s.Close();
            throw new SpotifyException(bad);
        }
        if (gen != _gen)
        {
            s.Close();
            throw new SpotifyException("the connection was dropped while it opened", "ECLOSED");
        }
        if (gone) throw new SpotifyException("Spotify’s page refused the connection");
        _socket = s;
        _url = url;
        _lastRx = _clock.NowMs;
    }

    void Gone(ISpotifySocket? s)
    {
        if (s == null || !ReferenceEquals(_socket, s)) return;
        Drop("Spotify closed the connection (it quit or reloaded)");
        Lost();
    }

    void Heard(ISpotifySocket? s, string text)
    {
        if (s == null || !ReferenceEquals(_socket, s)) return;
        _lastRx = _clock.NowMs;
        JsonNode? m;
        try { m = JsonNode.Parse(text); } catch (JsonException) { return; }
        if (SpotifyRules.At(m, "id") is not JsonValue v || !v.TryGetValue<long>(out var id) || !_pending.Remove(id, out var w)) return;
        w.Timer.Dispose();
        if (SpotifyRules.At(m, "error") is { } e)
            w.Done.TrySetException(new SpotifyException($"Spotify’s debugger said: {SpotifyRules.Clip(SpotifyRules.Text(e, "message") ?? e.ToJsonString(), 160)}", "ECDP"));
        else w.Done.TrySetResult(SpotifyRules.At(m, "result"));
    }

    /// <summary>One question. A page that does not answer in time costs the connection: the next call starts from scratch.</summary>
    public Task<JsonNode?> Send(string method, JsonObject args, double timeoutMs)
    {
        var done = new TaskCompletionSource<JsonNode?>();
        if (_socket is not { } s)
        {
            done.SetException(new SpotifyException("Spotify closed the connection", "ECLOSED"));
            return done.Task;
        }
        var id = _nextId++;
        var timer = _clock.Later(TimeSpan.FromMilliseconds(timeoutMs), () =>
        {
            if (!_pending.Remove(id)) return;
            Drop("timed out");
            done.TrySetException(new SpotifyException($"Spotify did not answer within {N(Math.Round(timeoutMs / 1000))} s", "ETIMEDOUT"));
        });
        _pending[id] = new Waiting(done, timer);
        s.Send(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = args }.ToJsonString());
        return done.Task;
    }

    /// <summary>Run <paramref name="expression"/> in the page: its value, or a {code} answer when it threw or said nothing.</summary>
    public async Task<JsonObject> Evaluate(string expression, double timeoutMs)
    {
        var r = await Send("Runtime.evaluate",
            new JsonObject { ["expression"] = expression, ["returnByValue"] = true, ["awaitPromise"] = true, ["silent"] = true }, timeoutMs);
        if (SpotifyRules.At(r, "exceptionDetails") is { } d)
        {
            var text = SpotifyRules.Text(SpotifyRules.At(d, "exception"), "description") ?? SpotifyRules.Text(d, "text") ?? "no detail";
            return new JsonObject { ["ok"] = false, ["code"] = "threw", ["reason"] = $"Spotify’s page threw: {SpotifyRules.Clip(text, 200)}" };
        }
        return SpotifyRules.At(SpotifyRules.At(r, "result"), "value") is JsonObject v
            ? (JsonObject)v.DeepClone()
            : new JsonObject { ["ok"] = false, ["code"] = "noanswer", ["reason"] = "Spotify’s page gave no answer" };
    }
}
