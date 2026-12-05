using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Clipboard;

/// <summary>Where the clipboard feature's <c>clip.*</c> calls go. Normally the sidecar's history
/// (<see cref="PlatformClipSource"/>); in a --test run with MANTLE_TEST_CLIP=&lt;a JSON file&gt;, that file
/// (<see cref="FileClipSource"/>), so a UI test can seed the history without touching the real clipboard.</summary>
public interface IClipSource
{
    ValueTask<PlatformReply> CallAsync(string verb, JsonObject args, TimeSpan timeout);
}

/// The sidecar's history: every call goes to the platform unchanged.
public sealed class PlatformClipSource : IClipSource
{
    readonly IPlatform _platform;
    public PlatformClipSource(IPlatform platform) { _platform = platform; }
    public ValueTask<PlatformReply> CallAsync(string verb, JsonObject args, TimeSpan timeout) => _platform.CallAsync(verb, args, timeout);
}

/// <summary>
/// lane test-clip: a JSON array of items in clip.list's item shape (sidecar/ClipHistory.cs ItemObj) is the history. It is
/// READ ONLY: the file is opened for reading on clip.start and clip.list (so a test may change it between opens) and never
/// written. clip.arm answers ok with no window (hwnd "0", no caret), a paste is always a dry run, and pin, delete, clear and
/// restore are refused ("not in the test source"). No call ever reaches the platform. No answer, error or log line carries
/// the file's path.
/// </summary>
public sealed class FileClipSource : IClipSource
{
    public const string Refused = "not in the test source";
    public const string NotAList = "the MANTLE_TEST_CLIP file is not a list of clipboard items";
    static readonly Regex ItemId = new(@"^c[0-9]+$", RegexOptions.CultureInvariant);

    readonly string _path;
    int _rev;
    public FileClipSource(string path) { _path = path; }

    static PlatformReply Ok(JsonObject o) => PlatformReply.Success(JsonDocument.Parse(o.ToJsonString()).RootElement.Clone());
    static PlatformReply No(string why) => PlatformReply.Fail(PlatformOutcome.Failed, why);

    public ValueTask<PlatformReply> CallAsync(string verb, JsonObject args, TimeSpan timeout) => new(verb switch {
        "clip.start" or "clip.status" => Status(false),
        "clip.list" => Status(true),
        "clip.stop" => Status(false),
        "clip.arm" => Ok(new JsonObject { ["hwnd"] = "0", ["pid"] = 0, ["caret"] = null, ["cursor"] = null, ["elevated"] = false, ["selfElevated"] = false }),
        "clip.paste" => Paste(args),
        _ => No(Refused),
    });

    /// The file's items, or why not (never the path).
    (JsonArray? Items, string? Why) Read()
    {
        string text;
        try {
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var rd = new StreamReader(fs);
            text = rd.ReadToEnd();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
            return (null, "the MANTLE_TEST_CLIP file could not be read (" + ex.GetType().Name + ")");
        }
        JsonNode? root;
        try { root = JsonNode.Parse(text); } catch (JsonException) { return (null, NotAList); }
        if (root is not JsonArray arr) return (null, NotAList);
        foreach (JsonNode? n in arr) {
            if (n is not JsonObject o) return (null, NotAList);
            if (o["id"] is not JsonValue id || !id.TryGetValue(out string? s) || !ItemId.IsMatch(s ?? "")) return (null, NotAList);
            if (o["kind"] is not JsonValue k || !k.TryGetValue(out string? _)) return (null, NotAList);
        }
        return (arr, null);
    }

    static bool Pinned(JsonNode? n) => n is JsonObject o && o["pinned"] is JsonValue v && v.TryGetValue(out bool b) && b;

    PlatformReply Status(bool withItems)
    {
        var (items, why) = Read();
        if (items == null) return No(why!);
        int pinned = 0;
        foreach (JsonNode? n in items) if (Pinned(n)) pinned++;
        var o = new JsonObject {
            ["rev"] = ++_rev, ["source"] = "test-file", ["mode"] = "test", ["passive"] = false, ["error"] = null, ["pinsError"] = null,
            ["count"] = items.Count, ["pinned"] = pinned, ["undo"] = 0,
        };
        if (withItems) o["items"] = items.DeepClone();
        return Ok(o);
    }

    PlatformReply Paste(JsonObject args)
    {
        string? id = args["item"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        var (items, why) = Read();
        if (items == null) return No(why!);
        foreach (JsonNode? n in items)
            if (n is JsonObject o && o["id"] is JsonValue iv && iv.TryGetValue(out string? got) && got == id)
                return Ok(new JsonObject { ["dryRun"] = true, ["pasted"] = false, ["id"] = id, ["kind"] = o["kind"]?.DeepClone(), ["formats"] = new JsonArray() });
        return No("that item is not in the test source");
    }
}
