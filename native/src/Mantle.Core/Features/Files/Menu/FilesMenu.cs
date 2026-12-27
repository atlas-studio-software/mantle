// FilesMenu.cs - what may cross between Mantle and the menu helper, and the words for it (FILES-202, FILES-203).
// The helper runs other programs' code, so nothing it says is trusted: every size is limited, every text is plain text,
// and an answer that does not fit is refused as a whole. Nothing here throws on a bad answer.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Files.Menu;

/// <summary>One command of another program's menu. A command with <see cref="Sub"/> is a submenu and cannot be run itself.</summary>
public sealed record MenuCommand(int Cmd, string Label, string Verb, IReadOnlyList<MenuCommand> Sub);

/// <summary>What the helper said, read and checked. <see cref="Kind"/>: "menu", "done", "no" (with <see cref="Why"/>) or "box".</summary>
public sealed record MenuAnswer(string Kind, string Why = "", bool Open = false, IReadOnlyList<MenuCommand>? Commands = null);

public static class FilesMenu
{
    /// The hidden switch that makes MantleNative.exe the helper instead of the shell.
    public const string Switch = "--files-menu-helper";

    /// A menu is good for 60 s, as the sidecar's was; then its commands belong to a state that may be gone.
    public static readonly TimeSpan Life = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan ListLimit = TimeSpan.FromSeconds(10), RunLimit = TimeSpan.FromSeconds(15), AfterLimit = TimeSpan.FromSeconds(60);
    /// Commands still busy (a box of theirs is open) at one time.
    public const int MaxBusy = 4;
    public const int MaxCommands = 500, MaxDepth = 3, MaxLabel = 100, FirstId = 1, LastId = 0x7FFF;
    /// The longest line either side reads, in bytes.
    public const int MaxAnswer = 256 * 1024, MaxQuestion = 4 * 1024 * 1024;

    public const string Nothing = "Windows offers nothing else for this";
    public const string AsAdmin = "Not available while Mantle runs as administrator: other apps' commands would run with those rights too";
    public const string OneFolder = "Other apps' commands need every item to be in one folder";
    public const string TooLong = "Too many items at once for other apps' commands. Select fewer.";
    public const string NoStart = "The other apps' commands could not be read, because Windows did not start Mantle's helper for them";
    public const string Late = "The other apps did not answer in 10 seconds, so Mantle stopped asking";
    public const string Crashed = "One of the other apps failed while its commands were read. Mantle is fine.";
    public const string Unreadable = "The other apps' commands came back in a form Mantle cannot use";
    public const string NoMenu = "Windows gave no commands for this item";
    public const string Missing = "The item is no longer there. Press F5 to refresh.";
    public const string Stopped = "Mantle Files is closing";
    public const string Stale = "that command is no longer available; right-click the item again";
    public const string RunLate = "the app did not answer in 15 seconds, so Mantle stopped it";
    public const string RunCrashed = "the app failed while it ran; Mantle is fine";
    public const string RunRefused = "the app refused it";
    public const string Busy = "other apps still have windows open from this menu; close one first";

    /// Mantle's own rows, never listed twice (files.js HIDE_VERBS). Delete, rename, cut and paste stay with Mantle's own
    /// confirmations and undo, so these are also refused when a command is run, here and in the helper.
    static readonly HashSet<string> Own = new(StringComparer.OrdinalIgnoreCase)
        { "open", "cut", "copy", "paste", "delete", "rename", "properties", "link", "copyaspath", "pintohome" };
    public static bool IsOwn(string verb) => Own.Contains(verb.Trim());

    // ---- questions (Mantle -> helper) and answers (helper -> Mantle), one JSON object on a line ------------------------

    public static string AskMenu(IEnumerable<string> paths) =>
        new JsonObject { ["ask"] = "menu", ["paths"] = new JsonArray(paths.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()) }.ToJsonString();
    public static string AskRun(int cmd, long near) => new JsonObject { ["ask"] = "run", ["pick"] = cmd, ["near"] = near }.ToJsonString();

    public static string SayNo(string why) => new JsonObject { ["say"] = "no", ["why"] = why }.ToJsonString();
    public static string SayDone() => """{"say":"done"}""";
    public static string SayBox(bool open) => new JsonObject { ["say"] = "box", ["open"] = open }.ToJsonString();
    public static string SayMenu(IReadOnlyList<MenuCommand> all) => new JsonObject { ["say"] = "menu", ["commands"] = Json(all, verbs: true) }.ToJsonString();

    /// The commands as JSON; the window needs no verbs, only numbers and words.
    public static JsonArray Json(IReadOnlyList<MenuCommand> all, bool verbs = false)
    {
        var a = new JsonArray();
        foreach (var c in all)
        {
            var o = new JsonObject { ["cmd"] = c.Cmd, ["label"] = c.Label };
            if (verbs) o["verb"] = c.Verb;
            o["sub"] = Json(c.Sub, verbs);
            a.Add((JsonNode)o);
        }
        return a;
    }

    /// <summary>The helper's line, or null when it is not an answer Mantle can use.</summary>
    public static MenuAnswer? Read(string line)
    {
        if (line.Length > MaxAnswer) return null;
        try
        {
            using var d = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 2 * MaxDepth + 6 });
            var e = d.RootElement;
            if (e.ValueKind != JsonValueKind.Object) return null;
            switch (Text(e, "say"))
            {
                case "done": return new("done");
                case "no": return new("no", Text(e, "why") ?? "");
                case "box": return e.TryGetProperty("open", out var b) && b.ValueKind is JsonValueKind.True or JsonValueKind.False ? new("box", Open: b.GetBoolean()) : null;
                case "menu":
                    int left = MaxCommands;
                    return e.TryGetProperty("commands", out var c) && Commands(c, 0, ref left) is { } list ? new("menu", Commands: list) : null;
                default: return null;
            }
        }
        catch (Exception x) when (x is JsonException or InvalidOperationException or FormatException or ArgumentException) { return null; }
    }

    static List<MenuCommand>? Commands(JsonElement a, int depth, ref int left)
    {
        if (a.ValueKind != JsonValueKind.Array || depth > MaxDepth) return null;
        var list = new List<MenuCommand>();
        foreach (var e in a.EnumerateArray())
        {
            if (--left < 0 || e.ValueKind != JsonValueKind.Object) return null;
            if (!e.TryGetProperty("cmd", out var n) || n.ValueKind != JsonValueKind.Number || !n.TryGetInt64(out long id)) return null;
            if (Text(e, "label") is not { } label || Text(e, "verb") is not { } verb) return null;
            IReadOnlyList<MenuCommand> sub = Array.Empty<MenuCommand>();
            if (e.TryGetProperty("sub", out var s)) { if (Commands(s, depth + 1, ref left) is not { } l) return null; sub = l; }
            if (sub.Count == 0 && id is < FirstId or > LastId) return null;
            list.Add(new((int)Math.Clamp(id, 0, int.MaxValue), Label(label), verb.Length > 256 ? "" : verb, sub));
        }
        return list;
    }

    static string? Text(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>What is left for the "More" submenu: without Mantle's own rows, without rows that have no words, and
    /// without a submenu that has nothing left in it.</summary>
    public static IReadOnlyList<MenuCommand> Shown(IReadOnlyList<MenuCommand> all)
    {
        var list = new List<MenuCommand>();
        foreach (var c in all)
        {
            if (IsOwn(c.Verb) || c.Label.Length == 0) continue;
            if (c.Sub.Count == 0) { list.Add(c); continue; }
            var sub = Shown(c.Sub);
            if (sub.Count > 0) list.Add(c with { Sub = sub });
        }
        return list;
    }

    /// The numbers that may be run: those that are shown.
    public static HashSet<int> Runnable(IReadOnlyList<MenuCommand> shown)
    {
        var ids = new HashSet<int>();
        foreach (var c in shown) if (c.Sub.Count == 0) ids.Add(c.Cmd); else ids.UnionWith(Runnable(c.Sub));
        return ids;
    }

    /// A Win32 menu's text as words: "&amp;Open" is "Open", "A &amp;&amp; B" is "A &amp; B", a "\tShortcut" tail is dropped.
    public static string Unmark(string s)
    {
        int tab = s.IndexOf('\t');
        if (tab >= 0) s = s[..tab];
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '&') { if (i + 1 < s.Length && s[i + 1] == '&') { sb.Append('&'); i++; } continue; }
            sb.Append(s[i]);
        }
        return Label(sb.ToString());
    }

    /// Another program's words, as plain text on one line: no control or direction-changing characters, 100 at most.
    public static string Label(string s)
    {
        var sb = new StringBuilder();
        bool gap = false;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { gap = sb.Length > 0; continue; }
            if (char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) continue;
            if (gap) { sb.Append(' '); gap = false; }
            sb.Append(c);
            if (sb.Length > MaxLabel) break;
        }
        if (sb.Length <= MaxLabel) return sb.ToString();
        int cut = MaxLabel - 1;
        if (char.IsHighSurrogate(sb[cut - 1])) cut--;
        return sb.ToString(0, cut).TrimEnd() + "…";
    }
}
