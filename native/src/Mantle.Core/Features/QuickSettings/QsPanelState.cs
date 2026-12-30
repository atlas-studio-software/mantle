using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Mantle.Core.Features.QuickSettings;

/// <summary>
/// What the quick settings panel holds (ui/bar/bar.js qsTake, qsSet, toggle): the parts as last read, the sets on their way
/// and one line per part that said no. The panel draws it and sends; which reading may land when is decided here. One thread.
/// </summary>
public sealed class QsPanelState
{
    readonly Dictionary<string, JsonObject> _parts = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> _busy = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, JsonObject> Parts => _parts;
    /// The lines under the tiles, by the part (or the panel piece) that said them.
    public Dictionary<string, string> Notes { get; } = new(StringComparer.Ordinal);

    public JsonObject? Part(string key) => _parts.TryGetValue(key, out var v) ? v : null;
    public bool Busy(string set) => _busy.ContainsKey(set);

    /// The panel part a set's read-back lands in.
    public static string KeyOf(string set) => set == "mute" ? "volume" : set;

    /// <summary>A reading of every part, or a push of some. A part with a set on its way keeps its guess (the read-back
    /// decides), and a held slider keeps the level under the hand. False for an answer that is no reading.</summary>
    public bool Take(JsonElement snap, Func<string, bool> held)
    {
        if (snap.ValueKind != JsonValueKind.Object) return false;
        Notes.Remove("qs");
        foreach (var p in QsParts.All) {
            if (!snap.TryGetProperty(p.Key, out var v) || Obj(v) is not JsonObject o) continue;
            if (Busy(p.Key) || (p.Key == "volume" && Busy("mute"))) continue;
            if (held(p.Key) && Part(p.Key)?["level"] is JsonNode lv) o["level"] = lv.DeepClone();
            _parts[p.Key] = o;
        }
        return true;
    }

    /// The panel could not be read at all: the old values stay, and it says so.
    public void Unread(string? why) => Notes["qs"] = "Quick Settings not reading: the settings could not be read, so the panel may show old values: " + why;

    /// A set leaves: the guess is drawn at once and an older refusal goes.
    public void Begin(string set, Action<JsonObject>? guess)
    {
        string key = KeyOf(set);
        if (guess != null && Part(key) is JsonObject cur) { var g = (JsonObject)cur.DeepClone(); guess(g); _parts[key] = g; }
        _busy[set] = (_busy.TryGetValue(set, out var n) ? n : 0) + 1;
        Notes.Remove(key);
    }

    /// <summary>Its answer: <c>state</c> is what the system reads now, <c>refused</c> why it was not done (null when it was).
    /// True when the system has to be read again: a refused set leaves a guess on screen that only a reading undoes.</summary>
    public bool End(string set, JsonNode value, JsonElement result, string? refused)
    {
        string key = KeyOf(set);
        if (_busy.TryGetValue(set, out var n)) { if (n <= 1) _busy.Remove(set); else _busy[set] = n - 1; }
        if (refused != null) {
            Notes[key] = set == "bluetooth" ? QsView.BluetoothRefused(refused, QsParts.IsTrue(value)) : QsView.SetNote(set, refused);
            return true;
        }
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("state", out var st) && Obj(st) is JsonObject s) { _parts[key] = s; return false; }
        return true;   // done, but nothing was read back
    }

    /// What a click on a switch does.
    public enum Press { Switch, ReadFirst, Nothing }

    /// <summary>A click on a switch: a part not read yet says so and is read again; a dead or absent one, or one already
    /// switching, does nothing (its reason is on the tile and under it).</summary>
    public Press Click(string key, string label, out bool want)
    {
        want = false;
        var p = Part(key);
        if (p == null) { Notes[key] = $"{label} is still being read, so it cannot be switched yet"; return Press.ReadFirst; }
        if (!QsParts.IsOk(p) || QsParts.IsFalse(p["present"]) || Busy(key)) return Press.Nothing;
        want = !QsParts.IsTrue(p["on"]);
        return Press.Switch;
    }

    static JsonObject? Obj(JsonElement e) => e.ValueKind == JsonValueKind.Object ? JsonNode.Parse(e.GetRawText()) as JsonObject : null;
}

/// <summary>
/// A slider under the hand and its sender (ui/bar/bar.js slider): one set on its way, only the newest level waiting, the level
/// the pointer stops on always sent. While it is held no reading moves it; <c>free</c> runs when the hand and the last set are
/// both done. A new press forgets the level sent last: Windows may have moved since, so going back to it is a new set.
/// </summary>
public sealed class HeldSlider
{
    public const double GapMs = 16;
    readonly Func<int, Task<bool>> _set;
    readonly Action<TimeSpan, Action> _later;
    readonly Func<double> _now;
    readonly Action _free;
    LatestSender<int> _send;

    public HeldSlider(Func<int, Task<bool>> set, Action<TimeSpan, Action> later, Func<double> nowMs, Action free)
    {
        _set = set; _later = later; _now = nowMs; _free = free;
        _send = New();
    }

    LatestSender<int> New() => new(_set, _later, _now, GapMs, () => { if (!Dragging) _free(); });

    public bool Dragging { get; private set; }
    public bool Held => Dragging || _send.Busy;

    public void Press()
    {
        Dragging = true;
        if (!_send.Busy) _send = New();
    }

    public void LetGo()
    {
        if (!Dragging) return;
        Dragging = false;
        if (!_send.Busy) _free();
    }

    public void Push(int v) => _send.Push(v);
}
