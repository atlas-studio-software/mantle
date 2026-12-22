using System;
using System.Collections.Generic;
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
///
/// lane n-launcher-clip: the file may instead be an object, so a UI test can press every control and see every caveat:
/// <c>{"items": [...], "status": {...}, "arm": {...}, "fail": {"clip.pin": "why"}}</c>. Then pin, delete and clear work, on
/// a memory of this run only (the file is still never written); <c>status</c> and <c>arm</c> are laid over the answers; a
/// verb named in <c>fail</c> is refused with that reason.
/// </summary>
public sealed class FileClipSource : IClipSource
{
    public const string Refused = "not in the test source";
    public const string NotAList = "the MANTLE_TEST_CLIP file is not a list of clipboard items";
    static readonly Regex ItemId = new(@"^c[0-9]+$", RegexOptions.CultureInvariant);

    readonly string _path;
    int _rev;
    // what this run did to an object file's items; never written anywhere
    readonly HashSet<string> _gone = new(StringComparer.Ordinal);
    readonly Dictionary<string, bool> _pins = new(StringComparer.Ordinal);
    public FileClipSource(string path) { _path = path; }

    static PlatformReply Ok(JsonObject o) => PlatformReply.Success(JsonDocument.Parse(o.ToJsonString()).RootElement.Clone());
    static PlatformReply No(string why) => PlatformReply.Fail(PlatformOutcome.Failed, why);

    public ValueTask<PlatformReply> CallAsync(string verb, JsonObject args, TimeSpan timeout)
    {
        var (file, why) = Read();
        if (file?.Told?["fail"] is JsonObject fail && fail[verb] is JsonValue f && f.TryGetValue(out string? said) && !string.IsNullOrEmpty(said)) return new(No(said));
        return new(verb switch {
            "clip.arm" => Ok(Over(new JsonObject { ["hwnd"] = "0", ["pid"] = 0, ["caret"] = null, ["cursor"] = null, ["elevated"] = false, ["selfElevated"] = false }, file?.Told?["arm"])),
            "clip.start" or "clip.status" or "clip.stop" => file == null ? No(why!) : Status(file, false),
            "clip.list" => file == null ? No(why!) : Status(file, true),
            "clip.paste" => file == null ? No(why!) : Paste(file, args),
            "clip.pin" or "clip.delete" or "clip.clear" when file?.Told != null => Edit(file, verb, args),
            _ => No(Refused),
        });
    }

    /// What the file holds now: the items (this run's edits applied) and, for an object file, the object.
    sealed record Held(JsonArray Items, JsonObject? Told);

    static JsonObject Over(JsonObject o, JsonNode? with)
    {
        if (with is JsonObject w) foreach (var (k, v) in w) o[k] = v?.DeepClone();
        return o;
    }

    /// The file's items, or why not (never the path).
    (Held? File, string? Why) Read()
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
        JsonObject? told = root as JsonObject;
        if ((told != null ? told["items"] : root) is not JsonArray arr) return (null, NotAList);
        foreach (JsonNode? n in arr) {
            if (n is not JsonObject o) return (null, NotAList);
            if (o["id"] is not JsonValue id || !id.TryGetValue(out string? s) || !ItemId.IsMatch(s ?? "")) return (null, NotAList);
            if (o["kind"] is not JsonValue k || !k.TryGetValue(out string? _)) return (null, NotAList);
        }
        if (told == null) return (new Held(arr, null), null);
        var now = new JsonArray();
        foreach (JsonNode? n in arr) {
            string id = Id(n);
            if (_gone.Contains(id)) continue;
            var o = (JsonObject)n!.DeepClone();
            if (_pins.TryGetValue(id, out bool p)) o["pinned"] = p;
            now.Add((JsonNode)o);
        }
        return (new Held(now, told), null);
    }

    static string Id(JsonNode? n) => n!["id"]!.GetValue<string>();

    /// Pin, delete or clear, as the sidecar would: clear leaves the pinned ones.
    PlatformReply Edit(Held file, string verb, JsonObject args)
    {
        if (verb == "clip.clear") {
            int removed = 0;
            foreach (JsonNode? n in file.Items) if (!Pinned(n) && _gone.Add(Id(n))) removed++;
            return Ok(new JsonObject { ["removed"] = removed });
        }
        string? id = args["item"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        bool here = false;
        foreach (JsonNode? n in file.Items) if (Id(n) == id) here = true;
        if (!here) return No("that item is no longer in the clipboard history");
        if (verb == "clip.delete") _gone.Add(id!);
        else _pins[id!] = args["pinned"] is JsonValue pv && pv.TryGetValue(out bool on) && on;
        return Ok(new JsonObject());
    }

    static bool Pinned(JsonNode? n) => n is JsonObject o && o["pinned"] is JsonValue v && v.TryGetValue(out bool b) && b;

    PlatformReply Status(Held file, bool withItems)
    {
        JsonArray items = file.Items;
        int pinned = 0;
        foreach (JsonNode? n in items) if (Pinned(n)) pinned++;
        var o = new JsonObject {
            ["rev"] = ++_rev, ["source"] = "test-file", ["mode"] = "test", ["passive"] = false, ["error"] = null, ["pinsError"] = null,
            ["count"] = items.Count, ["pinned"] = pinned, ["undo"] = 0,
        };
        Over(o, file.Told?["status"]);
        if (withItems) o["items"] = items.DeepClone();
        return Ok(o);
    }

    static PlatformReply Paste(Held file, JsonObject args)
    {
        string? id = args["item"] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        foreach (JsonNode? n in file.Items)
            if (n is JsonObject o && o["id"] is JsonValue iv && iv.TryGetValue(out string? got) && got == id)
                return Ok(new JsonObject { ["dryRun"] = true, ["pasted"] = false, ["id"] = id, ["kind"] = o["kind"]?.DeepClone(), ["formats"] = new JsonArray() });
        return No("that item is not in the test source");
    }
}
