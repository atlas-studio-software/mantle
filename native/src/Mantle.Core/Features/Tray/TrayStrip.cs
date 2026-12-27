using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Mantle.Core.Features.Notifications;

namespace Mantle.Core.Features.Tray;

/// <summary>
/// What the bar's notification-area strip draws from the "tray" event (ui/bar/bar.js renderTray), without a window: the
/// icons on the strip, the ones Windows keeps in its hidden-icons flyout (the More menu lists those), and the reason when
/// there is no list. An unreadable tray leaves the strip empty with no chip; the reason is the More menu's line.
/// </summary>
public sealed record TrayStrip(string? Unavailable, IReadOnlyList<JsonObject> Shown, IReadOnlyList<JsonObject> Hidden)
{
    public static TrayStrip Of(JsonObject? tray)
    {
        if (NotificationCentre.Str(tray?["status"]) == "unavailable")
            return new TrayStrip(NotificationCentre.Str(tray?["reason"]) is { Length: > 0 } why ? why : "Windows did not share its tray icons, so they are not shown here",
                Array.Empty<JsonObject>(), Array.Empty<JsonObject>());
        var items = (tray?["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
        return new TrayStrip(null, items.Where(t => !NotificationCentre.IsFalse(t["promoted"])).ToList(), items.Where(t => NotificationCentre.IsFalse(t["promoted"])).ToList());
    }

    /// The payload of a bar that could not subscribe to the list at all (bar.js on('tray', ..., onFail)).
    public static JsonObject NoRoad(string why) => new() {
        ["status"] = "unavailable",
        ["reason"] = "the tray could not connect to Mantle (" + why + "), so it will not update until Mantle restarts",
        ["items"] = new JsonArray(),
    };
}

/// <summary>One icon of the strip or of the More menu's hidden row (bar.js trayButton), without its picture.</summary>
/// <param name="Why">what a click on an icon Mantle cannot click says.</param>
/// <param name="Tip">the tooltip: the name, and why it cannot be clicked.</param>
public sealed record TrayIconFace(string Id, string Name, bool Can, string Why, string Tip, string? Icon)
{
    public static TrayIconFace Of(JsonObject it)
    {
        string id = Filled(it["id"]) ?? "";
        string name = Filled(it["title"]) ?? Filled(it["tooltip"]) ?? (id.Length > 0 ? id : "tray icon");
        bool can = !NotificationCentre.IsFalse(it["clickable"]);
        string why = NotificationCentre.PlainOr(NotificationCentre.Str(it["reason"]), "Mantle cannot click " + name + ", and Windows did not say why");
        return new TrayIconFace(id, name, can, why, can ? name : name + "\n\n" + why, Filled(it["icon"]));
    }

    /// The tooltip of an icon whose contrast could not be measured: it is drawn as it came, and says so.
    public string TipUnmeasured(string why) => Tip + "\n(its contrast could not be checked, so it is drawn as it came: " + why + ")";

    /// The plate goes under whichever tone the theme would swallow: a white icon on light glass, a black one on dark.
    public static bool Plate(bool dark, string tone) => tone == (dark ? "dark" : "light");

    static string? Filled(JsonNode? n) => NotificationCentre.Str(n) is { Length: > 0 } s ? s : null;
}
