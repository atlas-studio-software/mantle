using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features.Settings.Kit;

namespace Mantle.Core.Features.Settings.Sections;

/// <summary>What the Windows Update pages share: their three readings and how they write days, sizes and updates.</summary>
static class UpdateKit
{
    public const string InstallWhy = "Read only here: Windows Update downloads and installs these by itself outside your active hours; Mantle lists them and never installs or removes an update";
    public const string Lead = "Windows Update";

    public static Read Status => new("status", async p => Once(await p.Road.VerbAsync("update.status", null, 20000).ConfigureAwait(true), Lead));
    public static Read History => new("history", async p => Once(await p.Road.VerbAsync("update.history", new JsonObject { ["count"] = 60 }, 60000).ConfigureAwait(true), "The update history"));

    /// <summary>The updates Windows already knows of (a search of its own cache: no network, but slow). <paramref name="follow"/>
    /// = read once more when a check that ended after this reading was asked for has something new to say.</summary>
    public static Read List(string lead, bool follow) => new("list", async p =>
    {
        long asked = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var r = Once(await p.Road.VerbAsync("update.list", null, 90000).ConfigureAwait(true), lead);
        var body = r.Body.ValueKind == JsonValueKind.Object ? JsonNode.Parse(r.Body.GetRawText())!.AsObject() : new JsonObject();
        body["asked"] = asked;
        using var d = JsonDocument.Parse(body.ToJsonString());
        return r with { Body = d.RootElement.Clone() };
    })
    { Pace = r => follow && !Checking(r) && r["status"].Num("check.finished") is { } end && r["list"].Num("asked") is { } at && end > at ? TimeSpan.FromMilliseconds(250) : null };

    public static bool Checking(Readings r) => r["status"].Yes("check.running");

    /// A reason that already begins "&lt;lead&gt; could not be read" is not led in twice.
    static Reading Once(Reading r, string lead)
    {
        string said = lead + " could not be read";
        if (r.Reason is not { } why || !why.StartsWith(said, StringComparison.OrdinalIgnoreCase)) return r;
        why = why[said.Length..].TrimStart(':', ' ');
        return r with { Reason = why.Length > 0 ? why : "no reason came back" };
    }

    /// "Mon, September 28", or "Mon, 28 September" where the day comes first.
    public static string Day(double ms)
    {
        var c = CultureInfo.CurrentCulture;
        bool month = c.DateTimeFormat.ShortDatePattern.TrimStart('\'', ' ') is ['M' or 'y', ..];
        try { return DateTimeOffset.FromUnixTimeMilliseconds((long)ms).LocalDateTime.ToString(month ? "ddd, MMMM d" : "ddd, d MMMM", c); }
        catch (ArgumentOutOfRangeException) { return ms.ToString(CultureInfo.InvariantCulture); }
    }

    public static string Ago(double ms)
    {
        double m = Math.Floor((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - ms) / 60000 + 0.5);
        return m < 1 ? "just now" : m < 60 ? $"{m} min ago" : m < 1440 ? $"{Math.Floor(m / 60 + 0.5)} h ago" : ShortDate.Of(ms);
    }

    public static string Hour(double h) => ((int)h).ToString("00", CultureInfo.InvariantCulture) + ":00";

    static string? Size(double? b) => b switch
    {
        null => null,
        >= 1e9 => (b.Value / 1e9).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1e6 => Math.Floor(b.Value / 1e6 + 0.5).ToString(CultureInfo.InvariantCulture) + " MB",
        _ => Math.Max(1, Math.Floor(b.Value / 1e3 + 0.5)).ToString(CultureInfo.InvariantCulture) + " KB",
    };

    /// An update without a title, or with only its KB number for one, says what it is.
    public static string Named(string? title)
    {
        if (string.IsNullOrEmpty(title)) return "Windows update";
        var t = title.Trim();
        return t.Length > 2 && t.StartsWith("KB", StringComparison.OrdinalIgnoreCase) && t.Skip(2).All(char.IsAsciiDigit) ? "Windows update " + t.ToUpperInvariant() : title;
    }

    public static ListItem[] Items(IEnumerable<Reading> updates) => updates.Select(u => new ListItem(
        HashKey.Of(u.Text("uid") is { Length: > 0 } id ? id : u.Text("title") ?? ""), Named(u.Text("title")))
    {
        Help = string.Join(" · ", new[] { string.Join(", ", u.List("kb").Select(k => k.Text(""))), Size(u.Num("size")), u.Yes("downloaded") ? "Downloaded" : null }.Where(x => !string.IsNullOrEmpty(x))) is { Length: > 0 } h ? h : null,
        Value = u.Text("kind") switch { "driver" => "Driver", "definition" => "Definitions", "security" => "Security", "feature" => "Feature update", _ => "Update" },
    }).ToArray();
}
