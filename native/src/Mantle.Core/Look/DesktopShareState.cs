using System;
using System.Text.Json.Nodes;
using Mantle.Core.Data;
using Mantle.Core.Features.Wallpapers;

namespace Mantle.Core.Look;

/// <summary>
/// lib/look-desktop.js's state object (state(), st.desktop / st.windows / st.lock) as words for Settings, Colors: is Mantle's wallpaper
/// shared with Helm and Quartz, does Windows' own wallpaper match it, and the lock screen's. The publisher and WindowsFollow do the work;
/// this only says what came of it. It never writes a path (<see cref="WallpaperPaths.Scrub"/>) and tells <c>changed</c> only when a word
/// or a number moved. Any thread.
/// </summary>
public sealed class DesktopShareState
{
    public const string Resting = "; kept while a game runs";
    readonly object _lock = new();
    readonly Action<JsonObject> _changed;
    JsonObject _base = Say(null, "Not shared yet: Mantle is reading its wallpaper");
    MatchState _windows = new(null, "Not checked yet"), _lockScreen = new(null, "Not checked yet");
    string _waiting = "", _last = "";
    bool _rests, _own;   // _own: Windows' own picture is the one shared

    /// <param name="changed">LookHost.SetDesktop: gets {desktop, windows, lock}, a new object each time</param>
    public DesktopShareState(Action<JsonObject> changed) { _changed = changed ?? throw new ArgumentNullException(nameof(changed)); }

    static JsonObject Say(bool? ok, string text, string? reason = null, double? rev = null, DesktopPick? pick = null) => new() {
        ["ok"] = ok, ["text"] = text, ["reason"] = string.IsNullOrEmpty(reason) ? null : WallpaperPaths.Scrub(reason),
        ["rev"] = rev is { } r ? LookSyncCore.N(r) : null, ["id"] = pick?.Id, ["title"] = pick?.Title, ["type"] = pick?.Type,
    };

    /// <summary>A check of the publisher ended. <paramref name="note"/>: why its picture is a second choice ("" = it is not).</summary>
    public void Shared(DesktopPick? pick, DesktopOutcome o, string? note = null) => Move(() => {
        _waiting = "";
        if (o.What == "kept") { _rests = true; return; }
        _rests = false;
        _own = pick?.Id.StartsWith("windows:", StringComparison.Ordinal) == true;
        if (_own) (_windows, _lockScreen) = (new(null, "Windows' own wallpaper is the one shared"), new(null, "The lock screen is left as it is"));
        if (o.What == "same") return;   // the wallpaper and the record are what they were: so are the words
        if (pick == null && o.What != "failed") { _base = Say(false, "Not shared: no Mantle wallpaper is chosen", o.Reason); return; }
        if (o.What == "failed") {
            _base = o.Threw || pick == null ? Say(false, "Not shared: publishing the wallpaper failed", o.Reason, null, pick)
                : Say(false, $"Not shared: \"{pick.Title}\" could not be written to the shared look file", o.Reason, null, pick);
            return;
        }
        if (o.Still == null) { _base = Say(false, $"Not shared: Mantle has no picture of \"{pick!.Title}\"", o.Reason, o.Rev, pick); return; }
        _base = Say(true, $"Shared with Helm and Quartz: \"{pick!.Title}\"" + (o.Rev is { } rev ? " (rev " + JsJson.Number(rev) + ")" : "")
            + (string.IsNullOrEmpty(note) ? "" : "; " + WallpaperPaths.Scrub(note)), null, o.Rev, pick);
    });

    /// "Waiting for … to start playing before sharing it"; "" = it is not waited for.
    public void Waiting(string text) => Move(() => _waiting = text ?? "");

    /// Mantle rests for a game: the shared record stays, and the line says so until the rest ends.
    public void Rest(bool on) => Move(() => _rests = on);

    /// How Windows' own wallpaper and the lock screen follow (WindowsFollow). Nothing said yet, or Windows' own picture shared: as it was.
    public void Windows(MatchState wallpaper, MatchState lockScreen) => Move(() => {
        if (_own) return;
        if (wallpaper.Text != "") _windows = wallpaper;
        if (lockScreen.Text != "") _lockScreen = lockScreen;
    });

    /// Nothing can be shared in this run: said on all three lines.
    public void NotStarted(string reason) => Move(() => {
        _waiting = ""; _rests = false;
        _base = Say(false, "Not shared: the publisher did not start", reason);
        _windows = _lockScreen = new MatchState(false, "Not matched: the publisher did not start", reason);
    });

    /// {desktop, windows, lock} now, a new object.
    public JsonObject View()
    {
        lock (_lock) return Now();
    }

    JsonObject Now()
    {
        var d = (JsonObject)_base.DeepClone();
        if (_waiting.Length > 0) d = Say(null, _waiting);
        else if (_rests && _base["ok"]?.GetValue<bool>() == true) d["text"] = (string?)d["text"] + Resting;
        static JsonObject M(MatchState m) => new() { ["ok"] = m.Ok, ["text"] = m.Text, ["reason"] = m.Reason.Length == 0 ? null : WallpaperPaths.Scrub(m.Reason) };
        return new JsonObject { ["desktop"] = d, ["windows"] = M(_windows), ["lock"] = M(_lockScreen) };
    }

    void Move(Action a)
    {
        JsonObject now;
        lock (_lock) {
            a();
            now = Now();
            string s = now.ToJsonString();
            if (s == _last) return;
            _last = s;
        }
        _changed(now);
    }
}
