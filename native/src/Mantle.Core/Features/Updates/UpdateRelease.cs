using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.Core.Features.Updates;

/// <summary>Where releases are asked for: Mantle's own public repository, as the Electron Mantle has it. A test run may point it at 127.0.0.1.</summary>
public sealed record UpdateSource(string Owner = "atlas-studio-software", string Repo = "mantle", string Api = "https://api.github.com", string Web = "https://github.com")
{
    /// The installer's file name on a release.
    public const string Installer = "Mantle-Setup.exe";

    public Uri Latest => new($"{Api}/repos/{Owner}/{Repo}/releases/latest");
    public string Host => new Uri(Api).Host;
    public string PageOf(string tag) => $"{Web}/{Owner}/{Repo}/releases/tag/{Uri.EscapeDataString(tag)}";
}

/// <summary>One release as it is kept in features\updates.json, in the Electron Mantle's own shape.</summary>
/// <param name="SetupKnown">False for a saved copy from before the installer's link was kept: it is asked for again whole.</param>
public sealed record UpdateRelease(string Tag, string Name, string Url, string? PublishedAt, string? Target, string? Setup, string? SetupWhy, bool SetupKnown = true)
{
    public const int MaxName = 120;

    static string? Text(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    public static bool IsHttps(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;

    /// <summary>GitHub's answer as a release, or why it is not one.</summary>
    public static (UpdateRelease? Release, string? Why) Read(JsonElement j, UpdateSource from)
    {
        ArgumentNullException.ThrowIfNull(from);
        if (j.ValueKind != JsonValueKind.Object || Text(j, "tag_name") is not { Length: > 0 } tag) return (null, "GitHub's answer had no release tag");
        if (!UpdateVersion.SafeTag(tag)) return (null, $"the release's tag \"{Cut(tag, 60)}\" is not a tag name Mantle will use");
        string name = Cut((Text(j, "name") ?? "").Trim(), MaxName);
        string? page = Text(j, "html_url");
        var (setup, why) = Asset(j, tag);
        return (new UpdateRelease(tag, name.Length > 0 ? name : tag, IsHttps(page) ? page! : from.PageOf(tag), Text(j, "published_at"),
            Text(j, "target_commitish"), setup, why), null);
    }

    /// The installer's own link on the release, by its exact name.
    static (string? Url, string? Why) Asset(JsonElement j, string tag)
    {
        if (j.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
            {
                if (a.ValueKind != JsonValueKind.Object || Text(a, "name") != UpdateSource.Installer) continue;
                string? url = Text(a, "browser_download_url");
                return IsHttps(url) ? (url, null)
                    : (null, $"the {tag} release's {UpdateSource.Installer} link is not an https link ({(string.IsNullOrEmpty(url) ? "none given" : Cut(url, 80))})");
            }
        return (null, $"the {tag} release has no {UpdateSource.Installer} yet");
    }

    /// The saved copy, or null when it is missing or is not one Mantle would use.
    public static UpdateRelease? Saved(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object || Text(o, "tag") is not { } tag || !UpdateVersion.SafeTag(tag)) return null;
        string name = Cut((Text(o, "name") ?? "").Trim(), MaxName);
        return new UpdateRelease(tag, name.Length > 0 ? name : tag, Text(o, "url") ?? "", Text(o, "publishedAt"), Text(o, "target"),
            Text(o, "setup"), Text(o, "setupWhy"), o.TryGetProperty("setup", out _));
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["tag"] = Tag, ["name"] = Name, ["url"] = Url, ["publishedAt"] = PublishedAt, ["target"] = Target };
        if (SetupKnown) { o["setup"] = Setup; o["setupWhy"] = SetupWhy; }
        return o;
    }
}

/// <summary>The last answer and its ETag (the <c>cache</c> key): the next check then costs GitHub one short "nothing new".</summary>
public sealed record UpdateCache(string? ETag, UpdateRelease? Release, long At)
{
    public static readonly UpdateCache Empty = new(null, null, 0);

    public static UpdateCache Read(JsonElement? saved)
    {
        if (saved is not { ValueKind: JsonValueKind.Object } o) return Empty;
        string? tag = o.TryGetProperty("etag", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        long at = o.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.Number && a.TryGetDouble(out double ms) && ms is >= 0 and < 9e15 ? (long)ms : 0;
        return new UpdateCache(tag, o.TryGetProperty("release", out var r) ? UpdateRelease.Saved(r) : null, at);
    }

    /// What goes in If-None-Match: only while there is a saved release to fall back on, and it says where its installer is.
    public string? Match => Release is { SetupKnown: true } && !string.IsNullOrEmpty(ETag) ? ETag : null;

    public JsonObject ToJson() => new() { ["etag"] = ETag, ["release"] = Release?.ToJson(), ["at"] = At };
}
