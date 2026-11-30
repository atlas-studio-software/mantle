using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Settings;

/// <summary>
/// Round 3a (SETM, Core half): Mantle Settings' PURE model, ported for FUNCTION from Electron master 6f5735bb
/// lib/features/settings.js (never its look): the sections, the navigation request (navFrom :130-139), the feature
/// record the page draws (featureView :181-185), the Keyboard shortcuts rows (shortcutsOf :164-178, labels WHAT
/// :110-119) and the Windows Settings link check (MS_RE :60, openWindows :788-794). No window, no I/O.
/// </summary>
public static class SettingsModel
{
    public const string Chord = "Win+I";
    public const string Title = "Mantle Settings";
    /// Many switches in one tick are one redraw (settings.js:68 CHANGE_MS).
    public const int ChangeMs = 120;
    public const int QueryMax = 100;

    /// The built-in sections (settings.js:59 SECTIONS), in Electron's order.
    public static readonly IReadOnlyList<string> Sections = new[] { "home", "display", "sound", "bluetooth", "network", "power", "notifications", "apps", "mantle", "shortcuts", "about" };

    static readonly Regex MsSettings = new("^ms-settings:[a-z0-9-]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);   // settings.js:60
    static readonly Regex RowRe = new("^[A-Za-z0-9_.+-]{1,80}$", RegexOptions.CultureInvariant);                                   // settings.js:61
    static readonly Regex SectionIdRe = new("^[a-z][a-z0-9-]{0,39}$", RegexOptions.CultureInvariant);                              // settings.js:65

    /// What each chord does, for the Keyboard shortcuts page (settings.js:110-119 WHAT). An unlisted chord shows as itself.
    public static readonly IReadOnlyDictionary<string, string> What = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Win+S"] = "Search", ["Win+V"] = "Clipboard history", ["Win+Tab"] = "Task view",
        ["Win+Left"] = "Snap the window left", ["Win+Right"] = "Snap the window right", ["Win+Up"] = "Maximise or snap up",
        ["Win+Down"] = "Restore or minimise", ["Win+Z"] = "Snap layouts", ["Win+Shift+S"] = "Screenshot (pick an area)",
        ["PrintScreen"] = "Screenshot", ["VolumeUp"] = "Volume up (Mantle pop-up)", ["VolumeDown"] = "Volume down (Mantle pop-up)",
        ["VolumeMute"] = "Mute (Mantle pop-up)", ["Win+Alt+T"] = "Hide or show the top bar", ["Win+Ctrl+T"] = "Keep the window on top",
        ["Win+Alt+N"] = "Quick notes", ["Win+I"] = "Mantle Settings", ["Ctrl+Shift+Esc"] = "Task manager",
        ["Win+R"] = "Run", ["Win+X"] = "Quick links",
    };

    /// <summary>A navigation request from a chord, a menu, the launcher or a page (settings.js:130-139 navFrom). A section
    /// is kept only if it is built in or <paramref name="known"/> says a section module of that id exists; page and row
    /// only if they are plain ids; the query is cut at 100 characters.</summary>
    public static JsonObject Nav(JsonElement a, int seq, Func<string, bool>? known = null)
    {
        string? S(string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var section = S("section");
        var page = S("page");
        var row = S("row");
        var query = S("query") ?? "";
        var mod = section != null && SectionIdRe.IsMatch(section) && known != null && known(section);
        return new JsonObject
        {
            ["section"] = section != null && (Sections.Contains(section) || mod) ? section : null,
            ["page"] = page != null && SectionIdRe.IsMatch(page) ? page : null,
            ["row"] = row != null && RowRe.IsMatch(row) ? row : null,
            ["query"] = query.Length > QueryMax ? query[..QueryMax] : query,
            ["seq"] = seq,
        };
    }

    /// <summary>Home (a new window and a bare Win+I start there).</summary>
    public static JsonObject Home(int seq) => Nav(Parse("{\"section\":\"home\"}"), seq);

    /// True if the request names a place (settings.js:420 asked).
    public static bool Asked(JsonObject nav) =>
        nav["section"] != null || nav["page"] != null || nav["row"] != null || (nav["query"]?.GetValue<string>() ?? "").Length > 0;

    /// <summary>settings.openWindows' check (settings.js:788-790): only <c>ms-settings:[a-z0-9-]*</c>; nothing given is the
    /// Windows Settings home. Returns the uri to open, or the refusal.</summary>
    public static (string Uri, string? Reason) WindowsUri(JsonElement a)
    {
        var uri = a.ValueKind == JsonValueKind.Object && a.TryGetProperty("uri", out var u) && u.ValueKind == JsonValueKind.String && u.GetString()!.Length > 0
            ? u.GetString()! : "ms-settings:";
        return MsSettings.IsMatch(uri) ? (uri, null) : (uri, "that is not a Windows Settings page (ms-settings:...)");
    }

    /// <summary>A feature record as the page draws it (settings.js:181-185 featureView): features.list minus what the page has no use for.</summary>
    public static JsonObject FeatureView(FeatureInfo f)
    {
        var listed = FeatureCommands.ListJson(new[] { f })[0];   // the options exactly as features.list writes them
        var options = JsonNode.Parse(listed.GetProperty("options").GetRawText());
        return new JsonObject
        {
            ["name"] = f.Name, ["label"] = f.Label, ["enabled"] = f.Enabled, ["ok"] = f.Ok, ["reason"] = f.Reason ?? "",
            ["resting"] = f.Resting, ["running"] = f.Running, ["stopped"] = f.Stopped, ["loaded"] = f.Loaded,
            ["chords"] = new JsonArray(f.Chords.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
            ["keys"] = f.Keys, ["keysReason"] = f.KeysReason ?? "", ["broken"] = f.Broken, ["options"] = options,
        };
    }

    /// <summary>The Keyboard shortcuts rows (settings.js:164-178 shortcutsOf): every chord a feature owns, then the switcher's
    /// Alt+Tab, Win+N and Win+A when its view is ok. <paramref name="switcher"/> is switcher.settings' answer, or null.</summary>
    public static JsonArray Shortcuts(IEnumerable<FeatureInfo> features, JsonElement? switcher)
    {
        var out_ = new JsonArray();
        foreach (var f in features)
        {
            foreach (var c in f.Chords)
            {
                out_.Add((JsonNode)new JsonObject
                {
                    ["keys"] = c, ["what"] = What.TryGetValue(c, out var w) ? w : c, ["owner"] = f.Name, ["ownerLabel"] = f.Label,
                    ["on"] = f.Enabled, ["live"] = f.Keys,
                    ["why"] = f.Resting != null ? $"Windows' own while Mantle rests ({f.Resting})" : (f.KeysReason ?? ""),
                    ["toggle"] = new JsonObject { ["kind"] = "feature", ["feature"] = f.Name },
                });
            }
        }
        if (switcher is JsonElement sw && sw.ValueKind == JsonValueKind.Object && sw.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            bool B(string k) => sw.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
            string T(string k) => sw.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            JsonObject Row(string keys, string what, string label, string key, string live, string why) => new()
            {
                ["keys"] = keys, ["what"] = what, ["owner"] = "switcher", ["ownerLabel"] = label, ["on"] = B(key), ["live"] = B(live), ["why"] = T(why),
                ["toggle"] = new JsonObject { ["kind"] = "switcher", ["key"] = key },
            };
            out_.Add((JsonNode)Row("Alt+Tab", "Switch windows", "Mantle's window switcher", "altTab", "altTabLive", "altTabReason"));
            out_.Add((JsonNode)Row("Win+N", "Notifications", "Mantle's panels", "winKeys", "winKeysLive", "winKeysReason"));
            out_.Add((JsonNode)Row("Win+A", "Quick settings", "Mantle's panels", "winKeys", "winKeysLive", "winKeysReason"));
        }
        return out_;
    }

    /// <summary>How many switched-on features are not healthy (the "Mantle" warning dot, SETM-025).</summary>
    public static int NotHealthy(IEnumerable<FeatureInfo> features) => features.Count(f => f.Enabled && f.Loaded && !f.Stopped && !f.Ok);

    internal static JsonElement Parse(string json)
    {
        using var d = JsonDocument.Parse(json);
        return d.RootElement.Clone();
    }
}
