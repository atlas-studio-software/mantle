using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.QuickSettings;
using Mantle.Core.Features.Toasts;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Osd;

/// <summary>One app in the volume pop-up's panel. The surface keeps one row on screen per object, for as long as the
/// app is listed, so nothing jumps under the pointer.</summary>
public sealed class OsdAppRow
{
    internal OsdAppRow(string key, JsonObject s) { Key = key; S = s; }

    public string Key { get; }
    /// What the app's session said last (or the change just asked for, until the answer).
    public JsonObject S { get; internal set; }
    public string? Error { get; internal set; }
    public bool MutePending { get; internal set; }
    /// The pointer is over it, or drags its level: the row stays although the app stopped, and no reading moves the level.
    public bool Hover, Drag;
    internal LatestSender<int> Send = null!;
    internal double? Asked;

    public bool Busy => Drag || Send.Busy;
    public bool InUse => Busy || Error != null || Hover;
    public string Name => QsMoreView.AppName(S);
    public bool Active => QsParts.IsTrue(S["active"]);
    public bool Muted => QsParts.IsTrue(S["muted"]);
    public bool System => QsParts.IsTrue(S["system"]);
    public int Level => (int)Math.Round(Math.Clamp((Busy ? Asked : null) ?? QsParts.Num(S["level"]) ?? 0, 0, 100));
    public string? Icon => QsParts.Str(S["icon"]) is { Length: > 0 } i ? i : null;
    public string Letter
    {
        get { char c = Name.FirstOrDefault(char.IsAsciiLetterOrDigit); return c == default ? "?" : char.ToUpperInvariant(c).ToString(); }
    }
    /// Why a letter stands where the icon would.
    public string NoIcon => System ? "Windows system sounds" : QsParts.Str(S["iconReason"]) is { Length: > 0 } r ? r : "no icon was given";
    public string Tip => Name + (QsParts.Str(S["path"]) is { Length: > 0 } p ? "\n" + p : "")
        + (QsParts.Num(S["sessions"]) is double n && n > 1 ? "\n" + n.ToString(CultureInfo.InvariantCulture) + " audio sessions, one slider" : "");
    public string MuteTip => (Muted ? "Unmute " : "Mute ") + Name;
}

/// <summary>
/// The apps in the open volume pop-up (ui/osd/osd.js readApps, renderApps, appRow, setApp). It reads the list when the
/// panel opens and every 1.5 s after an answer while it stays open; closed, there is no timer and an answer still on its
/// way is dropped. A click or a drag shows at once and what Windows reads back decides.
/// Used from one thread.
/// </summary>
public sealed class OsdApps
{
    public const int PollMs = 1500, GapMs = 16;

    readonly Func<string, JsonObject, Task<JsonObject>> _call;
    readonly IToastClock _clock;
    readonly Action _listed, _held;
    readonly Action<OsdAppRow> _changed;
    Dictionary<string, AppMemo> _memo = new(StringComparer.Ordinal);
    List<OsdAppRow> _rows = new();
    IDisposable? _poll;
    string? _keys;
    int _gen;

    /// <param name="call">A command and its arguments; a failed call comes back as <c>{ok:false, reason}</c>.</param>
    /// <param name="listed">Which rows there are changed, or the words in their place.</param>
    /// <param name="changed">One row says something else now.</param>
    /// <param name="held">A drag or a send started or ended (<see cref="Holding"/>).</param>
    public OsdApps(Func<string, JsonObject, Task<JsonObject>> call, IToastClock clock, Action listed, Action<OsdAppRow> changed, Action held)
    {
        _call = call; _clock = clock; _listed = listed; _changed = changed; _held = held;
    }

    public bool IsOpen { get; private set; }
    public IReadOnlyList<OsdAppRow> Rows => _rows;
    /// The playback device the apps play on ("" when it was not said).
    public string Device { get; private set; } = "";
    /// The words in place of the rows; null while there are rows, or before the first answer.
    public (string Title, string Text, bool Bad)? Block { get; private set; }
    /// The pop-up may not fade: a level is being dragged or is on its way.
    public bool Holding => _rows.Any(r => r.Busy);

    public void Open()
    {
        if (IsOpen) return;
        IsOpen = true;
        _gen++;
        _ = ReadAsync();
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        _gen++;
        _poll?.Dispose(); _poll = null;
        _rows = new(); _keys = null; Block = null;
        _listed();
    }

    /// "Try again": asked now, not at the next poll.
    public Task RetryAsync() => IsOpen ? ReadAsync() : Task.CompletedTask;

    async Task ReadAsync()
    {
        _poll?.Dispose(); _poll = null;
        int g = ++_gen;
        JsonObject r;
        try { r = await _call("qs.audio.sessions", new JsonObject()); }
        catch (Exception e) { r = No("the apps playing sound could not be asked for: " + PlatformWords.Why(e)); }
        if (g != _gen || !IsOpen) return;
        Take(r);
        _poll = _clock.Later(PollMs, () => { _poll = null; if (IsOpen) _ = ReadAsync(); });
    }

    void Take(JsonObject r)
    {
        Device = (r["device"] as JsonObject)?["name"] is { } n ? QsParts.Str(n) ?? "" : "";
        bool failed = QsParts.IsFalse(r["ok"]);
        var by = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var said = new List<AudioSession>();
        foreach (var s in failed ? Enumerable.Empty<JsonObject>() : (r["sessions"] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            if (QsParts.Str(s["key"]) is { Length: > 0 } k && by.TryAdd(k, s))
                said.Add(new AudioSession(k, QsParts.Str(s["name"]), QsParts.IsTrue(s["active"]), QsParts.Num(s["level"]) ?? 0, QsParts.IsTrue(s["muted"]), QsParts.IsTrue(s["system"])));
        var (list, memo) = OsdModel.ListApps(said, _memo, _clock.NowMs, k => _rows.Any(x => x.Key == k && x.InUse));
        _memo = memo;
        string? why = QsParts.Str(r["reason"]);
        string keys = (failed ? "x:" + why : "") + "|" + Device + "|" + string.Join("|", list.Select(s => s.Key));
        bool set = keys != _keys;
        if (set)
        {
            _keys = keys;
            var old = _rows;
            _rows = list.Select(s => old.FirstOrDefault(o => o.Key == s.Key) ?? NewRow(s.Key, by[s.Key])).ToList();
            Block = failed ? ("The apps can’t be read", OsdModel.Plain(why ?? "no reason was given"), true)
                : _rows.Count == 0 ? ("No apps are playing sound", "An app appears here while it plays sound" + (Device.Length > 0 ? " on " + Device : ""), false)
                : null;
        }
        foreach (var row in _rows)
        {
            var s = by[row.Key];
            Keep(row, s);
            if (row.MutePending) s["muted"] = row.Muted;   // the click stands until its own answer
            row.S = s;
        }
        if (set) _listed();
        foreach (var row in _rows) _changed(row);
    }

    /// An answer without a picture keeps the one the row has.
    static void Keep(OsdAppRow row, JsonObject s)
    {
        foreach (string k in new[] { "icon", "iconReason" })
            if (s[k] == null && row.S[k] is { } had) s[k] = had.DeepClone();
    }

    OsdAppRow NewRow(string key, JsonObject s)
    {
        var row = new OsdAppRow(key, s);
        row.Send = new LatestSender<int>(v => SetAsync(row, v, null), (t, a) => _clock.Later((int)Math.Ceiling(t.TotalMilliseconds), a), () => _clock.NowMs, GapMs, () => {
            if (Alive(row)) _changed(row);
            _held();
        });
        return row;
    }

    bool Alive(OsdAppRow row) => IsOpen && _rows.Contains(row);

    /// The pointer took the level, or let go of it.
    public void Drag(OsdAppRow row, bool on)
    {
        if (row.Drag == on) return;
        row.Drag = on;
        if (!on && Alive(row)) _changed(row);
        _held();
    }

    public void Level(OsdAppRow row, int v)
    {
        if (!Alive(row)) return;
        row.Asked = Math.Clamp(v, 0, 100);
        row.Send.Push((int)row.Asked);
        _changed(row);
        _held();
    }

    /// The click shows at once; a second one waits for the first one's answer.
    public Task Mute(OsdAppRow row)
    {
        if (!Alive(row) || row.MutePending) return Task.CompletedTask;
        bool want = !row.Muted;
        row.MutePending = true;
        row.S["muted"] = want;
        _changed(row);
        return SetAsync(row, null, want);
    }

    async Task<bool> SetAsync(OsdAppRow row, int? level, bool? muted)
    {
        var a = new JsonObject { ["key"] = row.Key };
        if (level is int l) a["level"] = l;
        if (muted is bool m) a["muted"] = m;
        JsonObject r;
        try { r = await _call("qs.audio.session", a); }
        catch (Exception e) { r = No("the change could not be asked for: " + PlatformWords.Why(e)); }
        if (muted != null) row.MutePending = false;
        bool ok = !QsParts.IsFalse(r["ok"]);
        if (!Alive(row)) return ok;
        string what = muted is bool w ? (w ? "Mute" : "Unmute") : "The level";
        bool dry = ok && QsParts.IsTrue(r["dryRun"]);
        row.Error = !ok ? what + " did not take: " + OsdModel.Plain(QsParts.Str(r["reason"]) ?? "no reason was given")
            : dry ? "A test run: " + (QsParts.Str(r["reason"]) ?? "nothing was sent") : null;
        // what the session holds now wins over the click; a refused mute goes back
        if (r["session"] is JsonObject got)
        {
            var s = (JsonObject)row.S.DeepClone();
            foreach (var (k, v) in got) if (k is not ("icon" or "iconReason")) s[k] = v?.DeepClone();
            row.S = s;
        }
        else if (dry) { if (level != null) row.S["level"] = level; }   // a test run shows it moving; Windows did not
        else if (muted is bool was) row.S["muted"] = !was;
        _changed(row);
        return ok;
    }

    static JsonObject No(string why) => new() { ["ok"] = false, ["reason"] = why };
}
