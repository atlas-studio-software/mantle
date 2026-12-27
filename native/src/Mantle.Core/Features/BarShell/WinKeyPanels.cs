using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.BarShell;

/// <summary>
/// Win+N and Win+A on their way to the bar (main.js onWinKey and toasts' openList -> bar.js on('bar.winkey')). The sidecar's
/// hook keeps the letter from Windows only while <c>SwitcherFeature.Host.OnWinKey</c> is given, so the event below is what makes
/// the two keys Mantle's.
/// </summary>
public static class WinKeyPanels
{
    public const string Event = "bar.winkey";

    /// <summary><c>{key}</c>, or <c>{key, only:"open"}</c> for a click on one of Mantle's banners: open, never toggle shut.</summary>
    public static JsonElement Ask(string key, bool onlyOpen = false)
    {
        var o = new JsonObject { ["key"] = key };
        if (onlyOpen) o["only"] = "open";
        using var d = JsonDocument.Parse(o.ToJsonString());   // no reflection serialiser in an AOT build (IL2026)
        return d.RootElement.Clone();
    }

    /// <summary>What the event asks; anything that is no key is (null, false), which opens nothing.</summary>
    public static (string? Key, bool OnlyOpen) Read(JsonElement e)
    {
        string? Str(string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return (Str("key"), Str("only") == "open");
    }

    /// <summary>The letter of a chord a test asks for (--test-chord=Win+N); null: not one of the two.</summary>
    public static string? Letter(string? chord) => chord switch { "Win+N" => "n", "Win+A" => "a", _ => null };
}
