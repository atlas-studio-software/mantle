using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mantle.Core.Features.Updates;

/// <summary>
/// A --test run's pretend GitHub: MANTLE_UPDATE_TEST names a JSON file, <c>{ apiBase, owner, repo, firstMs, everyMs,
/// packaged: { version } }</c>. It counts only with --test, and only when apiBase is http://127.0.0.1 with a port: a test run
/// can never ask the real one.
/// </summary>
public sealed partial record UpdateHook(UpdateSource From, UpdatePace Pace, string? Version)
{
    public const string Variable = "MANTLE_UPDATE_TEST";

    [GeneratedRegex(@"^http://127\.0\.0\.1:\d{1,5}(/\S*)?\z")]
    private static partial Regex Loopback();

    /// <summary>The hook, or why there is none (null: nothing was asked for). The words carry no path.</summary>
    public static (UpdateHook? Hook, string? Ignored) Read(string? file, bool test)
    {
        if (string.IsNullOrWhiteSpace(file)) return (null, null);
        if (!test) return (null, Variable + " is ignored: it is honoured only with --test");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object || Text(o, "apiBase") is not { } api || !Loopback().IsMatch(api) || !Uri.TryCreate(api, UriKind.Absolute, out _))
                return (null, Variable + " is ignored: its apiBase must be http://127.0.0.1:<port>");
            var plain = new UpdateSource();
            var pace = new UpdatePace(Ms(o, "firstMs") ?? UpdatePace.Normal.First, Ms(o, "everyMs") ?? UpdatePace.Normal.Every);
            return (new(new UpdateSource(Text(o, "owner") ?? plain.Owner, Text(o, "repo") ?? plain.Repo, api.TrimEnd('/')) { Files = api.TrimEnd('/') }, pace,
                o.TryGetProperty("packaged", out var p) && p.ValueKind == JsonValueKind.Object ? Text(p, "version") : null), null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return (null, Variable + " is ignored: its file could not be read");
        }
    }

    static string? Text(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    static TimeSpan? Ms(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int ms) && ms > 0 ? TimeSpan.FromMilliseconds(ms) : null;
}
