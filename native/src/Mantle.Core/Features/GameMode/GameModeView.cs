using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Mantle.Core.Features.GameMode.GameModeJson;

namespace Mantle.Core.Features.GameMode;

/// <summary>One Details row: its key, label, status (set, already, left, failed, dry, info), badge and words.</summary>
public sealed record GameModeRowView(string Key, string Label, string Status, string Badge, string Text);

/// <summary>What the quick-settings Game mode row shows.</summary>
public sealed class GameModeTileView
{
    public bool Dead, On, Warn;
    public string Label = "Turn on", Tip = "", Sub = "", Why = "", Last = "";
    public List<GameModeRowView> Rows = new();
}

/// <summary>The Game mode row's pure half: the state (gamemode.state) -> its words. One status, one switch that says what a
/// click does, one line under it when a game is open or something needs reading, and Details.</summary>
public static class GameModeView
{
    /// A note (info) has no badge.
    public static readonly IReadOnlyDictionary<string, string> Badge = new Dictionary<string, string>
    {
        ["set"] = "Done", ["already"] = "No change", ["left"] = "Left as it is", ["failed"] = "Failed", ["dry"] = "Test run",
    };

    public const string Where = "What a game changes is chosen in Settings, Gaming, Game Mode. Until you choose something, a game changes nothing";

    /// <summary>BAR-808: a second click on the switch this soon after the last one is the same decision (a double click).</summary>
    public const long SwitchGapMs = 500;

    /// <summary>A click on the switch counts: not while dead or while a call is on its way, nor within <see cref="SwitchGapMs"/> of the last click.</summary>
    public static bool SwitchTakes(bool dead, bool inflight, long lastClickMs, long nowMs) => !dead && !inflight && nowMs - lastClickMs >= SwitchGapMs;

    /// <summary>A failed call's words under the switch; plumbing words never reach the row (BAR-817).</summary>
    public static string PlainWords(string? m) =>
        string.IsNullOrEmpty(m) || Regex.IsMatch(m, @"sidecar|ipc|undefined|null|timed? ?out|\bE[A-Z]{3,}\b", RegexOptions.IgnoreCase)
            ? "Mantle didn't answer. Try again in a moment" : m;

    public static string Cap(string? s) { s ??= ""; return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..]; }

    /// <param name="st">The state; null while the first read is on its way; <c>{"error": …}</c> alone when that read failed.</param>
    public static GameModeTileView Of(JsonObject? st)
    {
        var v = new GameModeTileView();
        if (st is null) { v.Dead = true; v.Sub = "Reading…"; v.Tip = "Game mode is being read"; return v; }
        if (st["enabled"] is null)
        {
            v.Dead = v.Warn = true; v.Sub = "Unavailable";
            v.Why = "Game mode didn't answer. Close and reopen quick settings to try again";
            v.Tip = "Game mode is unavailable right now";
            return v;
        }
        if (False(st["enabled"]))
        {
            v.Dead = true; v.Sub = "Switched off";
            v.Why = "Game mode is switched off in Mantle's tray menu. Turn it back on there to use it";
            v.Tip = "Switched off in Mantle's tray menu";
            return v;
        }
        v.On = True(st["on"]);
        v.Label = v.On ? "Turn off" : "Turn on";
        v.Tip = v.On ? "Games change nothing after this, and what one changed goes back" : "A game you listed gets the choices you made for it while you play";
        var open = (st["open"] as JsonArray ?? new JsonArray()).Select(Str).OfType<string>().ToArray();
        string front = Str(st["front"]) ?? "", line = Str(st["line"]) ?? "", why = Str(st["watchWhy"]) ?? "";
        bool blind = v.On && !True(st["watching"]), starting = why is "" or "starting";
        v.Sub = !v.On ? "Off" : blind ? (starting ? "Looking for games" : "Not watching") : front.Length > 0 ? front
            : open.Length switch { 0 => "No game open", 1 => open[0], var n => $"{n} games open" };

        var changes = (st["changes"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToArray();
        if (Str(st["warn"]) is { Length: > 0 } trouble) { v.Why = Cap(trouble); v.Warn = true; }
        else if (blind && !starting) { v.Why = line; v.Warn = true; }
        else if (v.On && open.Length > 0) { v.Why = line; v.Warn = changes.Any(c => Str(c["status"]) == "failed"); }
        else if (True(st["dry"])) v.Why = "Test run: everything is planned and shown, nothing on this PC is changed";

        foreach (var c in changes)
        {
            var status = Str(c["status"]) ?? "";
            v.Rows.Add(new(Str(c["key"]) ?? "", Str(c["label"]) ?? "", status, Badge.GetValueOrDefault(status, ""), Cap(Str(c["text"]))));
        }
        if (v.Rows.Count == 0) v.Rows.Add(new("none", "Nothing is changed", "info", "", Where));
        if (Str(st["last"]?["text"]) is { Length: > 0 } last) v.Last = "Last: " + last;
        return v;
    }
}
