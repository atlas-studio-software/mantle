using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Layouts;

/// <summary>
/// The window layouts result pop-up's rules (lib/features/layouts.js toast, ui/layouts/layouts.js): what it says, how
/// tall it is, how long it stays. The surface is Mantle.App's Surfaces/Layouts/LayoutsToastSurface.cs.
/// </summary>
public static class LayoutsToast
{
    public const double PaneW = 460, Margin = 18, WindowW = PaneW + 2 * Margin, WindowH = 300;   // the tallest result: a two-line headline, four two-line reasons, "and N more"
    public const int LinesShown = 4, HoldMs = 2600, PerLineMs = 1400, UndoHoldMs = 6000, AfterLeaveMs = 2000, FadeMs = 260, BackstopExtraMs = 2500, IdleMs = 30000, UndoWaitMs = 30000;
    public const string UndoText = "Undo", UndoingText = "Undoing…", NotUndone = "Not undone", NoAnswer = "Mantle did not answer. Press Undo to try again.";

    /// One result as the pop-up draws it. Lines = at most four reasons, then "and N more".
    public sealed record Shown(string Text, IReadOnlyList<string> Lines, bool Warn, bool Undo)
    {
        /// How long it stays with the pointer elsewhere: longer with reasons to read, or an Undo to reach.
        public int HoldMs => LayoutsToast.HoldMs + PerLineMs * Lines.Count + (Undo ? UndoHoldMs : 0);
        /// Hidden by now, whatever the pane did.
        public int BackstopMs => HoldMs + BackstopExtraMs;
    }

    public static Shown Make(string text, IReadOnlyList<string>? lines = null, bool warn = false, bool undo = false)
    {
        IReadOnlyList<string> all = lines ?? [];
        if (all.Count > LinesShown) all = all.Take(LinesShown).Append($"and {all.Count - LinesShown} more").ToList();
        return new Shown(text, all, warn, undo);
    }

    /// The layouts.toast event. Null when it has no text (nothing to say).
    public static Shown? Read(JsonElement p) => LayoutJson.Str(p, "text") is { Length: > 0 } text
        ? Make(text, LayoutJson.Items(p, "lines").Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString()!).ToList(), LayoutJson.Text(p, "tone") == "warn", LayoutJson.Is(p, "undo"))
        : null;

    public static JsonObject Payload(string text, IReadOnlyList<string>? lines = null, string tone = "", bool undo = false) => new() {
        ["text"] = text, ["lines"] = new JsonArray((lines ?? []).Select(l => (JsonNode)JsonValue.Create(l)!).ToArray()), ["tone"] = tone, ["undo"] = undo,
    };

    /// What Undo's own answer adds: a refusal is said in the pop-up (no Undo any more), no answer keeps Undo; null =
    /// the feature sent a new pop-up of its own (<paramref name="told"/>).
    public static Shown? AfterUndo(bool answered, bool told, string? reason) => !answered ? Make(NotUndone, [NoAnswer], true, true)
        : told ? null : Make(NotUndone, [string.IsNullOrEmpty(reason) ? "Mantle did not say why" : reason], true);
}
