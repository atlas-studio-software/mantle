using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.TopBar;

/// <summary>What the Top bar row in quick settings shows. <c>Dead</c>: its button does nothing; <c>Hidden</c>: hidden by
/// hand (the button shows it); <c>Sub</c>: the one status line by the row's name; <c>Label</c> / <c>Title</c>: the
/// button's words and tooltip; <c>Why</c>: the line under it ("" = none); <c>Warn</c>: that line in warning ink.</summary>
public sealed record TopBarQsView(bool Dead, bool Hidden, string Sub, string Label, string Title, string Why, bool Warn);

/// <summary>
/// The Top bar row in the quick-settings panel (round 2 C): Electron master 6f5735bb ui/bar/topbarhide.js `view` (:25-72),
/// ported one to one. The top bar hides from its own Mantle menu or with Win+Alt+T and is then gone from the screen, so
/// this row is where "hidden" is said and undone: a Hide / Show top bar button (topbar.hidden {on, via}), one status
/// line, and a line naming the way back or the reason it cannot. It reads topbar.state (TopBarFeature.ViewObj, the same
/// shape as Electron's). PURE.
/// </summary>
public static class TopBarQsRow
{
    public const string Name = "Top bar", Hide = "Hide top bar", Show = "Show top bar";

    static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    static bool T(JsonNode? n) => n is JsonValue v && v.TryGetValue(out bool b) && b;
    static bool F(JsonNode? n) => n is JsonValue v && v.TryGetValue(out bool b) && !b;

    /// <summary>The state (topbar.state, or {error} when it did not answer) to what the row shows (topbarhide.js view).</summary>
    public static TopBarQsView Of(JsonObject? st)
    {
        string chord = S(st?["chord"]) is { Length: > 0 } c ? c : "Win+Alt+T";
        string? error = S(st?["error"]) is { Length: > 0 } e ? e : null;   // JS: a truthy st.error
        // resting while a game runs is Mantle's design, not a fault: said plainly, not as a warning (:29-32)
        if (error != null && Regex.IsMatch(error, "resting while", RegexOptions.IgnoreCase))
            return new(true, false, "Resting · a game runs", Hide, "", error, false);
        if (st == null || error != null)   // :34-39
            return new(true, false, "Unavailable", Hide, "", "The top bar did not answer" + (error != null ? ": " + error : ""), true);
        bool hidden = T(st["hidden"]);
        if (F(st["enabled"]))   // :41-48: hidden and switched off, showing it is still remembered for when it is on
            return new(!hidden, hidden, hidden ? "Hidden · switched off in the tray" : "Switched off in the tray", hidden ? Show : Hide,
                hidden ? "Show the top bar again when it is switched on" : "", "The top bar is switched off in Mantle's tray menu", true);
        if (hidden)   // :49-63
        {
            string title = "Show the top bar again and give it back its strip at the top of the screen (" + chord + ")";
            if (st["peek"] is JsonObject pk && F(pk["ok"]))
                return new(false, true, "Hidden · " + chord + " to show", Show, title,
                    "Pointing at the top edge cannot peek at it: " + (S(pk["reason"]) is { Length: > 0 } r ? r : "no reason came back"), true);
            return new(false, true, "Hidden · point at the top to peek", Show, title,
                "Resting the pointer on the top edge peeks at it; " + chord + " or Show top bar brings it back for good.", false);
        }
        // :64-71
        bool aside = T(st["stepAside"]);
        string kind = S(st["kind"]) ?? "";
        string App(string key, string fallback) => st[key] is JsonObject o && S(o["app"]) is { Length: > 0 } a ? a : fallback;
        string sub = aside && kind == "video" ? "Aside · " + App("video", "a video") + " full screen"
            : aside && kind == "full" ? "Aside · " + App("full", "a window") + " full screen"
            : aside && kind is "game" or "run" ? "Aside · a game"
            : aside && kind == "lock" ? "Aside · locked"
            : "Shown · " + chord + " hides it";
        string why = aside && S(st["signal"]) is { Length: > 0 } sig ? sig : "";
        return new(false, false, sub, Hide, "Hide the top bar; maximised windows get the whole screen (" + chord + " shows it again)", why, false);
    }

    /// <summary>What a press asks for: topbar.hidden {on: !hidden, via: "quick settings"}; null when the button is dead.</summary>
    public static bool? PressWants(TopBarQsView v, bool busy) => v.Dead || busy ? null : !v.Hidden;

    /// <summary>The line after a refused or failed press (topbarhide.js :105-110).</summary>
    public static string Failed(bool want, string? reason) => "The top bar could not be " + (want ? "hidden" : "shown") + ": " + (string.IsNullOrEmpty(reason) ? "no reason came back" : reason);
}
