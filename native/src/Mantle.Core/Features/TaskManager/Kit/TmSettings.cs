using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.TaskManager.Kit;

/// <summary>The task manager's own settings, one object saved as "tm". A saved value it does not know is its default.</summary>
public sealed record TmSettings
{
    /// Behind other windows it is never faster than this.
    public const int BehindMs = 3000;
    public static readonly IReadOnlyList<string> Pages = new[]
    { "processes", "performance", "apphistory", "startup", "users", "details", "services", "game", "settings" };
    private static readonly string[] Themes = { "system", "light", "dark" };
    private static readonly string[] Speeds = { "high", "normal", "low", "paused" };
    public static TmSettings Default { get; } = new();

    /// Kept so an older file reads the same; the window follows Mantle's own look.
    public string Theme { get; private init; } = "system";
    public string StartPage { get; private init; } = "processes";
    public string UpdateSpeed { get; private init; } = "normal";
    public bool AlwaysOnTop { get; private init; }
    public bool MinimizeOnUse { get; private init; }
    public bool HideWhenMinimized { get; private init; }
    public bool FullAccountName { get; private init; }
    public bool HistoryAllProcesses { get; private init; }
    public bool AskBeforeEfficiency { get; private init; } = true;

    /// The page's id: "apps" is the old name of Processes, and so is anything unknown.
    public static string PageOf(string? id)
    {
        foreach (var p in Pages) if (p == id) return p;
        return "processes";
    }

    public static TmSettings Read(JsonNode? saved)
    {
        var s = Default;
        if (saved is JsonObject o)
            foreach (var kv in o) s = s.With(kv.Key, kv.Value).Settings ?? s;
        return s;
    }

    public JsonObject Write() => new()
    {
        ["theme"] = Theme, ["startPage"] = StartPage, ["updateSpeed"] = UpdateSpeed, ["alwaysOnTop"] = AlwaysOnTop,
        ["minimizeOnUse"] = MinimizeOnUse, ["hideWhenMinimized"] = HideWhenMinimized, ["fullAccountName"] = FullAccountName,
        ["historyAllProcesses"] = HistoryAllProcesses, ["askBeforeEfficiency"] = AskBeforeEfficiency,
    };

    /// One setting changed, or why it was not.
    public (TmSettings? Settings, string? Why) With(string key, JsonNode? value)
    {
        var kind = value?.GetValueKind();
        var text = kind == JsonValueKind.String ? value!.GetValue<string>() : null;
        bool? on = kind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
        (TmSettings?, string?) Flag(Func<bool, TmSettings> set) => on is { } b ? (set(b), null) : (null, $"{key} is on or off (true/false)");
        switch (key)
        {
            case "theme": return Array.IndexOf(Themes, text) >= 0 ? (this with { Theme = text! }, null) : (null, "theme is system, light or dark");
            case "updateSpeed":
                return Array.IndexOf(Speeds, text) >= 0 ? (this with { UpdateSpeed = text! }, null) : (null, "update speed is high, normal, low or paused");
            case "startPage":
                return text is not null && text != "settings" && PageOf(text) == text ? (this with { StartPage = text }, null) : (null, "that is not a page");
            case "alwaysOnTop": return Flag(b => this with { AlwaysOnTop = b });
            case "minimizeOnUse": return Flag(b => this with { MinimizeOnUse = b });
            case "hideWhenMinimized": return Flag(b => this with { HideWhenMinimized = b });
            case "fullAccountName": return Flag(b => this with { FullAccountName = b });
            case "historyAllProcesses": return Flag(b => this with { HistoryAllProcesses = b });
            case "askBeforeEfficiency": return Flag(b => this with { AskBeforeEfficiency = b });
            default: return (null, $"\"{(key.Length > 40 ? key[..40] : key)}\" is not a Task Manager setting");
        }
    }

    /// Milliseconds from one sample to the next; 0 = none.
    public int TickMs(bool focused)
    {
        var ms = UpdateSpeed switch { "high" => 500, "low" => 4000, "paused" => 0, _ => 1000 };
        return ms == 0 || focused ? ms : Math.Max(ms, BehindMs);
    }
}
