using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Updates;
using Xunit;

namespace Mantle.Core.Tests.Features.Updates;

// The check as decisions (updater.test.js, updater-packaged.test.js): no clock and no network, a pretend answer goes in.
public class UpdateCheckTests
{
    const long Now = 1_800_000_000_000;   // 2027-01-15 08:00 UTC
    static readonly UpdateSource Src = new();

    internal static string Release(string tag = "v2.0.0", string? link = "https://example.com/Mantle-Setup.exe", string asset = "Mantle-Setup.exe", string? name = "A test release", JsonNode? size = null, string? digest = null) =>
        new JsonObject
        {
            ["tag_name"] = tag, ["name"] = name, ["html_url"] = "https://example.com/release", ["published_at"] = "2027-01-01T00:00:00Z", ["target_commitish"] = "master",
            ["assets"] = new JsonArray(new JsonObject { ["name"] = "notes.txt", ["browser_download_url"] = "https://example.com/notes.txt" }, new JsonObject { ["name"] = asset, ["browser_download_url"] = link, ["size"] = size, ["digest"] = digest }),
        }.ToJsonString();

    static (UpdateView View, UpdateCache? Save) Read(UpdateAnswer a, UpdateCache? cache = null, string version = "1.0.0") =>
        UpdateCheck.Read(a, Src, cache ?? UpdateCache.Empty, version, Now, TimeZoneInfo.Utc);

    static UpdateCache Json(string text) { using var d = JsonDocument.Parse(text); return UpdateCache.Read(d.RootElement); }

    sealed class Web(UpdateAnswer says) : IUpdateWeb
    {
        public Uri? Asked;
        public IReadOnlyDictionary<string, string> Headers = null!;
        public TimeSpan Limit;
        public Task<UpdateAnswer> GetAsync(Uri address, IReadOnlyDictionary<string, string> headers, TimeSpan limit, CancellationToken stop)
        {
            (Asked, Headers, Limit) = (address, headers, limit);
            return Task.FromResult(says);
        }
    }

    [Fact]
    public async Task It_asks_Mantles_own_repository_for_the_latest_release_and_says_which_answer_it_has()
    {
        var web = new Web(new(200, Release(), "\"e1\""));
        var (view, save) = await UpdateCheck.RunAsync(web, Src, UpdateCache.Empty, "1.0.0", Now, TimeZoneInfo.Utc, default);
        Assert.Equal("https://api.github.com/repos/atlas-studio-software/mantle/releases/latest", web.Asked!.AbsoluteUri);
        Assert.Equal(TimeSpan.FromSeconds(20), web.Limit);
        Assert.Equal(("application/vnd.github+json", "mantle-updater", "2022-11-28", 3), (web.Headers["Accept"], web.Headers["User-Agent"], web.Headers["X-GitHub-Api-Version"], web.Headers.Count));
        Assert.Equal(UpdateStatus.Available, view.Status);
        await UpdateCheck.RunAsync(web, Src, save!, "1.0.0", Now, TimeZoneInfo.Utc, default);
        Assert.Equal("\"e1\"", web.Headers["If-None-Match"]);
    }

    [Fact]
    public void Nothing_new_reads_the_saved_release_again()
    {
        var (_, save) = Read(new(200, Release(), "\"e1\""));
        var kept = Json(save!.ToJson().ToJsonString());
        Assert.Equal(save, kept);
        var (view, again) = Read(new(304), kept with { At = 5 });
        Assert.Equal((UpdateStatus.Available, "v2.0.0", "https://example.com/Mantle-Setup.exe"), (view.Status, view.Tag, view.Download));
        Assert.Equal(kept with { At = Now }, again);
        Assert.Equal("Couldn't check for updates: GitHub answered 304", Read(new(304)).View.Reason);   // nothing saved to fall back on
    }

    [Fact]
    public void A_saved_release_with_links_of_the_repositorys_old_address_is_used_as_it_is()
    {
        const string old = "https://github.com/old-address/mantle/releases/";
        var kept = Json("{\"etag\":\"e\",\"at\":7,\"release\":{\"tag\":\"v2.0.0\",\"name\":\"n\",\"url\":\"" + old + "tag/v2.0.0\",\"publishedAt\":null,\"target\":\"master\",\"setup\":\"" + old + "download/v2.0.0/Mantle-Setup.exe\",\"setupWhy\":null,\"size\":null,\"digest\":null}}");
        Assert.Equal("e", kept.Match);
        var v = Read(new(304), kept).View;
        Assert.Equal((UpdateStatus.Available, old + "tag/v2.0.0", old + "download/v2.0.0/Mantle-Setup.exe", null), (v.Status, v.Page, v.Download, v.DownloadWhy));
    }

    [Fact]
    public void The_installers_size_and_sum_are_kept_and_without_them_Mantle_says_why_it_does_not_fetch_it_itself()
    {
        string sum = string.Concat(Enumerable.Repeat("0a1B", 16));
        var (_, save) = Read(new(200, Release(size: 1234, digest: "sha256:" + sum), "e"));
        Assert.Equal((1234L, sum.ToLowerInvariant(), null), (save!.Release!.Size, save.Release.Sha256, save.Release.NoSum));
        Assert.Equal(save, Json(save.ToJson().ToJsonString()));
        Assert.Equal("https://github.com/atlas-studio-software/mantle/releases/download/v2.0.0/Mantle-Setup.exe", Src.SetupOf("v2.0.0").AbsoluteUri);
        string? Why(JsonNode? size, string? digest, string? link = "https://example.com/Mantle-Setup.exe") => Read(new(200, Release(link: link, size: size, digest: digest))).Save!.Release!.NoSum;
        const string noSum = "GitHub gives no sha256 sum for the v2.0.0 release's Mantle-Setup.exe", noSize = "GitHub gives no usable size for the v2.0.0 release's Mantle-Setup.exe";
        foreach (string? d in new[] { null, "", sum, "sha256:", "sha256:" + sum + "0", "sha256:" + sum[1..], "sha512:" + sum, "sha256:" + sum + "\n", "sha256:g" + sum[1..], " sha256:" + sum }) Assert.Equal(noSum, Why(1, d));
        foreach (JsonNode? n in new JsonNode?[] { null, 0, -1, 1.5, "7", UpdateRelease.MaxSize + 1 }) Assert.Equal(noSize, Why(n, "sha256:" + sum));
        Assert.Null(Why(UpdateRelease.MaxSize, "sha256:" + sum));
        Assert.StartsWith("the v2.0.0 release's Mantle-Setup.exe link is not an https link", Why(1, "sha256:" + sum, "http://example.com/x"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_saved_release_from_before_the_installers_link_was_kept_is_asked_for_whole()
    {
        const string rel = "\"release\":{\"tag\":\"v2.0.0\",\"name\":\"n\",\"url\":\"https://example.com/r\",\"publishedAt\":null,\"target\":\"master\"";
        var old = Json("{\"etag\":\"e\",\"at\":7," + rel + "}}");
        Assert.Null(old.Match);
        Assert.Equal("the saved copy of the v2.0.0 release has no link to its Mantle-Setup.exe", UpdateCheck.Compare(old.Release!, "1.0.0", Now).DownloadWhy);
        Assert.Null(Json("{\"etag\":\"e\",\"at\":7," + rel + ",\"setup\":null,\"setupWhy\":\"w\"}}").Match);   // from before the sum was kept
        Assert.Equal("e", Json("{\"etag\":\"e\",\"at\":7," + rel + ",\"setup\":null,\"setupWhy\":\"w\",\"size\":null,\"digest\":null}}").Match);
        Assert.Null(Json("{\"etag\":\"e\",\"at\":7,\"release\":null}").Match);
        Assert.Equal(UpdateCache.Empty, Json("[]"));
        Assert.Null(Json("{\"etag\":\"e\",\"release\":{\"tag\":\"../x\"}}").Release);
    }

    [Theory]
    [InlineData("v1.0.0", "1.0.0", UpdateStatus.Current, "Mantle is up to date (v1.0.0)")]
    [InlineData("v1.0.0", "1.1.0", UpdateStatus.Current, "Mantle is up to date: this copy (1.1.0) is newer than the latest release (v1.0.0)")]
    [InlineData("v1.2.0", "1.1.9", UpdateStatus.Available, "Mantle v1.2.0 is out")]
    [InlineData("nightly", "1.0.0", UpdateStatus.Error, "Couldn't check for updates: Mantle cannot compare the latest release's tag \"nightly\" with this copy's version \"1.0.0\" (the tag is not a version number like 1.2.3)")]
    [InlineData("v1.0.0", "dev", UpdateStatus.Error, "Couldn't check for updates: Mantle cannot compare the latest release's tag \"v1.0.0\" with this copy's version \"dev\" (the version is not a version number like 1.2.3)")]
    [InlineData("nightly", "dev", UpdateStatus.Error, "Couldn't check for updates: Mantle cannot compare the latest release's tag \"nightly\" with this copy's version \"dev\" (neither is a version number like 1.2.3)")]
    public void The_release_is_set_against_this_copys_version(string tag, string version, UpdateStatus status, string reason)
    {
        var (v, save) = Read(new(200, Release(tag)), version: version);
        Assert.Equal((status, reason, tag), (v.Status, v.Reason, v.Tag));
        Assert.NotNull(save);
    }

    [Fact]
    public void A_release_without_a_usable_installer_link_says_why_and_keeps_its_page()
    {
        var v = Read(new(200, Release(asset: "mantle-setup.exe"))).View;   // the exact name only
        Assert.Equal((null, "the v2.0.0 release has no Mantle-Setup.exe yet", "https://example.com/release"), (v.Download, v.DownloadWhy, v.Page));
        Assert.Equal("the v2.0.0 release's Mantle-Setup.exe link is not an https link (http://example.com/x)", Read(new(200, Release(link: "http://example.com/x"))).View.DownloadWhy);
        Assert.Equal("the v2.0.0 release's Mantle-Setup.exe link is not an https link (none given)", Read(new(200, Release(link: null))).View.DownloadWhy);
        var bare = Read(new(200, "{\"tag_name\":\"v2.0.0+b/1\",\"html_url\":\"javascript:1\"}"));
        Assert.Equal("https://github.com/atlas-studio-software/mantle/releases/tag/v2.0.0%2Bb%2F1", bare.Save!.Release!.Url);
        Assert.Equal("v2.0.0+b/1", bare.Save.Release.Name);
        Assert.Equal(120, Read(new(200, Release(name: new string('n', 300)))).View.Name!.Length);
    }

    [Theory]
    [InlineData(500, "", "GitHub answered 500")]
    [InlineData(403, "", "GitHub answered 403")]
    [InlineData(200, "<html>", "GitHub's answer was not readable")]
    [InlineData(200, "[]", "GitHub's answer had no release tag")]
    [InlineData(200, "{\"tag_name\":7}", "GitHub's answer had no release tag")]
    [InlineData(200, "{\"tag_name\":\"a b\"}", "the release's tag \"a b\" is not a tag name Mantle will use")]
    public void An_answer_it_cannot_use_is_a_failure_in_words(int status, string body, string why)
    {
        var (v, save) = Read(new(status, body));
        Assert.Equal((UpdateStatus.Error, "Couldn't check for updates: " + why), (v.Status, v.Reason));
        Assert.Null(save);   // what was saved before stays
    }

    [Theory]
    [InlineData(UpdateFault.NotFound, "no internet connection (api.github.com could not be found)")]
    [InlineData(UpdateFault.Late, "no answer from api.github.com within 20 s (no internet connection, or it is slow)")]
    [InlineData(UpdateFault.Refused, "no internet connection (api.github.com could not be reached)")]
    [InlineData(UpdateFault.Other, "api.github.com could not be reached")]
    public void No_answer_at_all_is_a_failure_in_words(UpdateFault fault, string why) =>
        Assert.Equal("Couldn't check for updates: " + why, Read(new(0, Fault: fault)).View.Reason);

    [Fact]
    public void Nothing_published_yet_is_no_fault_and_forgets_the_saved_release()
    {
        var (v, save) = Read(new(404), new("e", Read(new(200, Release())).Save!.Release, 1));
        Assert.Equal((UpdateStatus.None, "No release of Mantle has been published yet"), (v.Status, v.Reason));
        Assert.Equal(new UpdateCache(null, null, Now), save);
    }

    [Theory]
    [InlineData(429, "120", null, null, 120_000, "08:02")]
    [InlineData(403, null, "0", 600, 600_000, "08:10")]
    [InlineData(403, "60", "5", null, 60_000, "08:01")]
    [InlineData(429, null, null, null, 3_600_000, "09:00")]
    [InlineData(429, "999999999", null, null, 86_400_000, "08:00")]
    public void GitHubs_limit_says_when_Mantle_asks_again(int status, string? after, string? left, int? resetIn, long waits, string clock)
    {
        string? reset = resetIn is { } s ? (Now / 1000 + s).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        var v = Read(new(status, RetryAfter: after, RateRemaining: left, RateReset: reset)).View;
        Assert.Equal("Couldn't check for updates: GitHub's limit on checks without an account was reached; Mantle tries again at " + clock, v.Reason);
        Assert.Equal(Now + waits, v.RetryAt);
        Assert.Equal(TimeSpan.FromMilliseconds(waits), UpdatePace.Normal.After(v, Now));
    }

    [Fact]
    public void The_next_look_is_six_hours_off_half_an_hour_after_a_failure_and_never_under_a_second()
    {
        var pace = UpdatePace.Normal;
        Assert.Equal(TimeSpan.FromMinutes(2), pace.First);
        foreach (var s in new[] { UpdateStatus.Current, UpdateStatus.Available, UpdateStatus.None })
            Assert.Equal(TimeSpan.FromHours(6), pace.After(new(s, ""), Now));
        Assert.Equal(TimeSpan.FromMinutes(30), pace.After(new(UpdateStatus.Error, ""), Now));
        Assert.Equal(TimeSpan.FromMinutes(1), pace.After(new(UpdateStatus.Error, "", RetryAt: Now - 5), Now));
        Assert.Equal(TimeSpan.FromSeconds(1), new UpdatePace(TimeSpan.Zero, TimeSpan.Zero).After(new(UpdateStatus.Current, ""), Now));
    }

    [Theory]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1")]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11")]
    [InlineData("1.0.0-rc.1", "v1.0.0")]
    [InlineData("1.9.0", "1.10.0")]
    [InlineData("0.99.99", "1.0.0+build.5")]
    public void Versions_compare_like_releases(string older, string newer)
    {
        Assert.True(UpdateVersion.Parse(older)!.CompareTo(UpdateVersion.Parse(newer)) < 0);
        Assert.True(UpdateVersion.Parse(newer)!.CompareTo(UpdateVersion.Parse(older)) > 0);
        Assert.Equal(0, UpdateVersion.Parse(older)!.CompareTo(UpdateVersion.Parse(older)));
    }

    [Theory]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("release-1.2.3")]
    [InlineData("1.2.3-")]
    [InlineData("1234567890.0.0")]
    [InlineData("")]
    [InlineData(null)]
    public void What_is_not_a_version_is_not_read_as_one(string? text) => Assert.Null(UpdateVersion.Parse(text));

    [Theory]
    [InlineData("v1.2.3", true)]
    [InlineData("release/1.0+x", true)]
    [InlineData("-rf", false)]
    [InlineData("a..b", false)]
    [InlineData("a.lock", false)]
    [InlineData("a/", false)]
    [InlineData("a.", false)]
    [InlineData("a\n", false)]
    [InlineData("a b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_plain_tag_name_is_used(string? tag, bool ok) => Assert.Equal(ok, UpdateVersion.SafeTag(tag));
}
