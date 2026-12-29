// WebWallTalk.cs - what Mantle and a web wallpaper say to each other (lane n-wall-web; ui/desktop/desktop.js#mountWeb).
//
// To the page: its settings, the CPU and memory figures, the pointer, pause and go on. From the page: "ready" and at most five
// complaints a load. What it says is data from a stranger: known kinds only, cut short, never a command, never in the log.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Wallpapers.Web;

/// <summary>The talk with one loaded page. One thread only (the UI thread).</summary>
public sealed class WebWallTalk : IDisposable
{
    public static readonly TimeSpan BridgeWait = TimeSpan.FromSeconds(4);
    public const int MostNotes = 5, MostText = 500, MostMessage = 8192, MostLoads = 30;
    public const string NoBridge = "the page loaded but Mantle's Lively bridge never started in it, so it is not a page Mantle can drive (was it found?)";
    public const string NoListener = "it has settings but no livelyPropertyListener, so they cannot reach it";
    public const string NoReceiver = "it asks for system information but has no livelySystemInformation to receive it";
    public const string Reloads = "it kept loading itself again, more than 30 times in a minute";

    readonly Action<string> _post, _failed, _note, _log;
    readonly Func<TimeSpan, Action, IDisposable> _after;
    readonly Func<double> _nowMs;
    readonly WebWallFeeds _feeds;
    readonly Action _drawn;
    readonly Action? _leaving;
    readonly Queue<double> _loads = new();
    DeskItem _item;
    bool _held, _ready, _gone, _oddSaid;
    int _notes;
    IDisposable? _bridge;

    /// <param name="post">sends a JSON message to Mantle's page round the wallpaper</param>
    /// <param name="drawn">it is there, once</param>
    /// <param name="failed">it cannot be shown, and why</param>
    /// <param name="note">a complaint for its card: the page's own words, so not for the log</param>
    /// <param name="leaving">it wanted to go somewhere else and was stopped (<see cref="WebWallHost.Stay"/>)</param>
    public WebWallTalk(DeskItem item, bool held, Action<string> post, Func<TimeSpan, Action, IDisposable> after, Func<double> nowMs, WebWallFeeds feeds,
        Action drawn, Action<string> failed, Action<string> note, Action<string> log, Action? leaving = null)
        => (_leaving, _item, _held, _post, _after, _nowMs, _feeds, _drawn, _failed, _note, _log) = (leaving, item, held, post, after, nowMs, feeds, drawn, failed, note, log);

    /// <summary>A message out of the web view. The caller has checked that Mantle's own page sent it.</summary>
    public void Heard(string? json)
    {
        if (_gone) return;
        JsonObject? m = null;
        try { if (json is { Length: > 0 and <= MostMessage }) m = JsonNode.Parse(json, null, new JsonDocumentOptions { MaxDepth = 4 }) as JsonObject; }
        catch (JsonException) { }
        switch (Text(m, "kind")) {
            case "loaded": Loaded(); break;
            case "ready": Ready(Yes(m, "listener"), Yes(m, "sysinfo")); break;
            case "error": Complain(Text(m, "reason")); break;
            case "leave": _leaving?.Invoke(); break;
            default:
                if (!_oddSaid) { _oddSaid = true; _log("a message that is not one of the bridge's was left alone"); }
                break;
        }
    }

    // a key given twice makes JsonObject throw at the first look; that is not one of our messages either
    static JsonNode? Get(JsonObject? m, string key) { try { return m?[key]; } catch (ArgumentException) { return null; } }
    static string? Text(JsonObject? m, string key) => Get(m, key) is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    static bool Yes(JsonObject? m, string key) => Get(m, key) is JsonValue v && v.TryGetValue(out bool b) && b;

    void Loaded()
    {
        _notes = 0;
        double now = _nowMs();
        _loads.Enqueue(now);
        while (now - _loads.Peek() > 60_000) _loads.Dequeue();
        if (_loads.Count > MostLoads) { End(Reloads); return; }
        _bridge?.Dispose();
        _bridge = _ready ? null : _after(BridgeWait, () => { _bridge = null; if (!_ready && !_gone) End(NoBridge); });
    }

    void End(string reason) { Dispose(); _failed(reason); }

    void Ready(bool listener, bool sysinfo)
    {
        _bridge?.Dispose(); _bridge = null;
        bool first = !_ready;
        _ready = true;
        if (first) _drawn();
        if (_gone) return;
        var list = new JsonArray();
        foreach (var (name, value) in Props) list.Add((JsonNode)new JsonArray(JsonValue.Create(name), value?.DeepClone()));
        int settings = list.Count;
        if (settings > 0) Post("props", ("list", list));
        if (_held) Post("pause");
        Feed();
        if (!first) return;
        var misses = new List<string>();
        if (settings > 0 && !listener) misses.Add(NoListener);
        if (_item.SysInfo && !sysinfo) misses.Add(NoReceiver);
        if (misses.Count > 0) _note(string.Join("; ", misses));
    }

    void Complain(string? reason)
    {
        if (_notes >= MostNotes) return;
        _notes++;
        _note(string.IsNullOrWhiteSpace(reason) ? "an error without a message" : WallpaperProps.Cut(reason, MostText));
    }

    IReadOnlyList<KeyValuePair<string, JsonNode?>> Props => _item.Props ?? Array.Empty<KeyValuePair<string, JsonNode?>>();

    /// <summary>The wallpaper as it is now: what changed in its settings is told one by one, without loading it again. A page that
    /// is not ready yet hears them all when it is.</summary>
    public void Item(DeskItem item)
    {
        if (_gone || item.Id != _item.Id) return;
        var was = Props.ToDictionary(p => p.Key, p => Json(p.Value), StringComparer.Ordinal);
        bool feeds = (_item.SysInfo, _item.Input) != (item.SysInfo, item.Input);
        _item = item;
        if (!_ready) return;
        foreach (var (name, value) in Props)
            if (!was.TryGetValue(name, out string? old) || old != Json(value)) Post("prop", ("name", JsonValue.Create(name)), ("value", value?.DeepClone()));
        if (feeds) Feed();
    }

    static string Json(JsonNode? v) => v?.ToJsonString() ?? "null";

    /// <summary>He pressed one of its buttons: nothing to save, so it is only told.</summary>
    public void Press(string id, string name, JsonNode? value)
    {
        if (!_gone && _ready && id == _item.Id) Post("prop", ("name", JsonValue.Create(name)), ("value", value?.DeepClone()));
    }

    public void Hold(bool held)
    {
        if (_gone || _held == held) return;
        _held = held;
        if (_ready) Post(held ? "pause" : "resume");
        Feed();
    }

    void Feed()
    {
        if (_ready && !_held && !_gone)
            _feeds.Run(_item.SysInfo ? s => Post("sysinfo", ("json", JsonValue.Create(s))) : null,
                _item.Input ? (x, y) => Post("cursor", ("x", JsonValue.Create(x)), ("y", JsonValue.Create(y))) : null);
        else _feeds.Stop();
    }

    void Post(string kind, params (string Key, JsonNode? Value)[] more)
    {
        if (_gone) return;
        var m = new JsonObject { ["mantle"] = "wp", ["kind"] = kind };
        foreach (var (k, v) in more) m[k] = v;
        _post(m.ToJsonString());
    }

    public void Dispose()
    {
        _gone = true;
        _bridge?.Dispose(); _bridge = null;
        _feeds.Stop();
    }
}

/// <summary>What a web wallpaper may do outside its own page: nothing. The web view asks here, and what was refused goes to the
/// log by kind, never what or where, and not again and again.</summary>
public sealed class WebWallGuard(string id, Action<string> log)
{
    public const int MostLines = 3;
    readonly Dictionary<string, int> _said = new(StringComparer.Ordinal);

    /// The web view itself shows Mantle's page round the wallpaper, and only that.
    public bool MayOpen(string? uri) => WebWallAddress.IsHost(uri) || Refuse("leaving its page");
    /// The wallpaper's frame stays in the wallpaper's own folder.
    public bool MayFrame(string? uri) => WebWallAddress.Of(id, uri) || Refuse("leaving its page");

    /// <summary>Always false. <paramref name="kind"/> is Mantle's word for what was asked, never the page's.</summary>
    public bool Refuse(string kind)
    {
        int n = _said[kind] = _said.GetValueOrDefault(kind) + 1;
        if (n <= MostLines) log($"wallpaper {id}: refused: {kind}" + (n == MostLines ? " (and it is not said again)" : ""));
        return false;
    }
}
