using System;
using System.IO;
using System.Linq;
using System.Text;
using Mantle.Core.Features.Wallpapers;
using Mantle.Core.Features.Wallpapers.Web;
using Xunit;

namespace Mantle.Core.Tests.Features.Wallpapers;

/// What a web wallpaper may read: its own folder and the bridge (lib/wallpaper.test.js, the mantle-wp:// cases, and the hostile ones).
public class WebWallServeTests
{
    const string Page = "<!doctype html>\n<html><head><title>t</title></head><body>hi</body></html>";

    static (WallKit K, WebWallServe S) One(string entry = "index.html")
    {
        var k = new WallKit();
        k.Put(@"library\Rain1\" + entry.Replace('/', '\\'), Encoding.UTF8.GetBytes(Page));
        k.Put(@"library\Rain1\js\a b.js", Encoding.UTF8.GetBytes("0123456789"));
        k.Put(@"library\Rain1\empty.bin", Array.Empty<byte>());
        k.Put(@"library\other\secret.txt", Encoding.UTF8.GetBytes("secret"));
        k.Put(@"library\secret.txt", Encoding.UTF8.GetBytes("secret"));
        return (k, new WebWallServe("Rain1", Path.Combine(k.LibDir, "Rain1"), entry));
    }

    static string Body(WebWallAnswer a) { using var r = new StreamReader(a.Body!, Encoding.UTF8); return r.ReadToEnd(); }
    static (int, string) Said(WebWallAnswer a) => (a.Status, Body(a));

    [Fact]
    public void Each_wallpaper_is_an_origin_of_its_own_and_only_its_own_is_answered()
    {
        var (k, s) = One();
        using var _ = k;
        Assert.Equal("mantle-wp://rain1.wp/index.html", s.PageUrl);
        Assert.NotEqual(WebWallAddress.Origin("a"), WebWallAddress.Origin("b"));
        Assert.Equal("mantle-wp://a.wp/x%20y/%23.html", WebWallAddress.Page("a", @"x y\#.html"));
        foreach (var u in new[] { "mantle-wp://rain1.wp/js/a%20b.js", "MANTLE-WP://RAIN1.WP/js/a%20b.js?v=1#x", "mantle-wp://Rain1.wp//js/a b.js" }) Assert.Equal((200, "0123456789"), Said(s.Answer(u)));
        foreach (var u in new[] { "mantle-wp://other.wp/secret.txt", "mantle-wp://rain1/js/a%20b.js", "mantle-wp://rain1.wp.evil/x", "mantle-wp://x@rain1.wp/js/a%20b.js", "mantle-wp://rain1.wp:80/js/a%20b.js",
                     "https://rain1.wp/js/a%20b.js", "file:///C:/Windows/win.ini", "", null })
            Assert.Equal((404, "that wallpaper is not in Mantle's library"), Said(s.Answer(u)));
        Assert.True(WebWallAddress.Of("Rain1", "mantle-wp://rain1.wp/x"));
        Assert.False(WebWallAddress.Of("rain1", "mantle-wp://mantle/"));
        Assert.True(WebWallAddress.IsHost("mantle-wp://mantle/"));
        foreach (var u in new[] { "mantle-wp://mantle/x", "mantle-wp://mantle.wp/", "https://mantle/", "about:blank", "", null }) Assert.False(WebWallAddress.IsHost(u));
    }

    [Fact]
    public void A_wallpaper_called_mantle_is_not_Mantles_own_page()
        => Assert.False(WebWallAddress.IsHost(WebWallAddress.Origin("mantle") + "/"));

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("%2e%2e/secret.txt")]
    [InlineData("..%2fsecret.txt")]
    [InlineData("..%5csecret.txt")]
    [InlineData(@"..\secret.txt")]
    [InlineData("js/../../secret.txt")]
    [InlineData("js/%2E%2E/%2E%2E/other/secret.txt")]
    [InlineData("..%2F..%2F..%2F..%2FWindows%2Fwin.ini")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("C%3A/Windows/win.ini")]
    [InlineData("/C:%5cWindows%5cwin.ini")]
    [InlineData("//localhost/c$/Windows/win.ini/..")]
    [InlineData("%5c%5clocalhost%5cc$%5cWindows%5cwin.ini")]
    [InlineData("%5c%5c?%5cC:%5cWindows%5cwin.ini")]
    [InlineData("%5c%5c.%5cC:")]
    [InlineData("index.html::$DATA")]
    [InlineData("index.html:hidden")]
    [InlineData("index.html%00.png")]
    [InlineData("index.html.")]
    [InlineData("index.html%20")]
    [InlineData("js%20/a%20b.js")]
    [InlineData("...")]
    [InlineData("con")]
    [InlineData("NUL.txt")]
    [InlineData("js/com1")]
    [InlineData("js/COM%C2%B9.txt")]
    [InlineData("aux .js")]
    [InlineData("conin$")]
    public void A_name_that_means_anything_but_a_file_in_its_folder_is_refused(string path)
    {
        var (k, s) = One();
        using var _ = k;
        Assert.Equal((403, "that path is outside the wallpaper's folder"), Said(s.Answer("mantle-wp://rain1.wp/" + path)));
    }

    [Fact]
    public void A_link_in_the_folder_leads_nowhere_and_neither_does_a_folder_that_is_one()
    {
        var (k, s) = One();
        using var _ = k;
        WallKit.Junction(Path.Combine(k.LibDir, "Rain1", "out"), Path.Combine(k.LibDir, "other"));
        Assert.Equal((403, WebWallServe.Outside), Said(s.Answer("mantle-wp://rain1.wp/out/secret.txt")));
        Assert.Equal((403, WebWallServe.Outside), Said(s.Answer("mantle-wp://rain1.wp/out")));
        WallKit.Junction(Path.Combine(k.LibDir, "whole"), Path.Combine(k.LibDir, "other"));
        var w = new WebWallServe("whole", Path.Combine(k.LibDir, "whole"), "secret.txt");
        Assert.Equal((403, WebWallServe.Outside), Said(w.Answer("mantle-wp://whole.wp/secret.txt")));
        Assert.Equal((403, WebWallServe.Outside), Said(w.Answer("mantle-wp://whole.wp/")));
        // and an entry that points out of the folder is no page
        Assert.Equal(403, new WebWallServe("Rain1", Path.Combine(k.LibDir, "Rain1"), @"..\secret.txt").Answer("mantle-wp://rain1.wp/").Status);
    }

    [Fact]
    public void What_is_not_there_says_so_by_its_own_name_only()
    {
        var (k, s) = One();
        using var _ = k;
        Assert.Equal((404, "not found: b.png"), Said(s.Answer("mantle-wp://rain1.wp/js/b.png")));
        Assert.Equal((404, "not a file: js"), Said(s.Answer("mantle-wp://rain1.wp/js")));
        Assert.Equal((404, "not a file: js"), Said(s.Answer("mantle-wp://rain1.wp/js/")));
        Assert.Equal((500, "Mantle could not serve that: URI malformed"), Said(s.Answer("mantle-wp://rain1.wp/a%zz")));
        Assert.Equal(500, s.Answer("mantle-wp://rain1.wp/a%4").Status);
        using (new FileStream(k.Dir.File(@"library\Rain1\js\a b.js"), FileMode.Open, FileAccess.Read, FileShare.None)) {
            var (status, why) = Said(s.Answer("mantle-wp://rain1.wp/js/a%20b.js"));
            Assert.Equal(500, status);
            Assert.StartsWith("Mantle could not serve that: ", why);
            Assert.DoesNotContain(k.LibDir, why);
        }
        using (new FileStream(k.Dir.File(@"library\Rain1\index.html"), FileMode.Open, FileAccess.Read, FileShare.None)) {
            var (status, why) = Said(s.Answer(s.PageUrl));
            Assert.Equal(404, status);
            Assert.StartsWith("the wallpaper page could not be read: ", why);
            Assert.DoesNotContain(k.LibDir, why);
        }
        File.Delete(k.Dir.File(@"library\Rain1\index.html"));
        Assert.Equal(404, s.Answer(s.PageUrl).Status);
    }

    [Theory]
    [InlineData("bytes=0-3", 206, "0123", "bytes 0-3/10")]
    [InlineData("bytes=4-", 206, "456789", "bytes 4-9/10")]
    [InlineData("bytes=-3", 206, "789", "bytes 7-9/10")]
    [InlineData("bytes=-99", 206, "0123456789", "bytes 0-9/10")]
    [InlineData("bytes=8-99", 206, "89", "bytes 8-9/10")]
    [InlineData("bytes=9-9", 206, "9", "bytes 9-9/10")]
    [InlineData("bytes=10-", 416, null, "bytes */10")]
    [InlineData("bytes=5-4", 416, null, "bytes */10")]
    [InlineData("bytes=-0", 416, null, "bytes */10")]
    [InlineData("bytes=99999999999999999999999-", 416, null, "bytes */10")]
    [InlineData("bytes=0-99999999999999999999999", 206, "0123456789", "bytes 0-9/10")]
    [InlineData("bytes=-", 200, "0123456789", null)]
    [InlineData("bytes=0-1,4-5", 200, "0123456789", null)]
    [InlineData("lines=0-1", 200, "0123456789", null)]
    [InlineData(null, 200, "0123456789", null)]
    public void A_part_of_a_file_is_a_part_of_a_file(string? range, int status, string? body, string? says)
    {
        var (k, s) = One();
        using var _ = k;
        var a = s.Answer("mantle-wp://rain1.wp/js/a%20b.js", range);
        Assert.Equal((status, says), (a.Status, a.Header("Content-Range")));
        if (body == null) { Assert.Null(a.Body); return; }
        Assert.Equal(body.Length.ToString(), a.Header("Content-Length"));
        Assert.Equal("bytes", a.Header("Accept-Ranges"));
        Assert.Equal(body, Body(a));
        File.Delete(k.Dir.File(@"library\Rain1\js\a b.js"));   // whoever read it let go of it
        Assert.False(File.Exists(k.Dir.File(@"library\Rain1\js\a b.js")));
    }

    [Fact]
    public void An_empty_file_is_empty_and_has_no_parts()
    {
        var (k, s) = One();
        using var _ = k;
        Assert.Equal((200, ""), Said(s.Answer("mantle-wp://rain1.wp/empty.bin")));
        foreach (var r in new[] { "bytes=0-", "bytes=0-0", "bytes=-5" }) {
            var a = s.Answer("mantle-wp://rain1.wp/empty.bin", r);
            Assert.Equal((416, "bytes */0"), (a.Status, a.Header("Content-Range")));
        }
    }

    [Fact]
    public void A_part_can_be_read_again_from_its_start()
    {
        var (k, s) = One();
        using var _ = k;
        using var b = s.Answer("mantle-wp://rain1.wp/js/a%20b.js", "bytes=2-5").Body!;
        var got = new byte[10];
        Assert.Equal(4, b.ReadAtLeast(got, 10, false));
        b.Seek(1, SeekOrigin.Begin);
        Assert.Equal(3, b.ReadAtLeast(got, 10, false));
        Assert.Equal("345", Encoding.ASCII.GetString(got, 0, 3));
        Assert.Equal((4, 4), (b.Length, b.Seek(0, SeekOrigin.End)));
        Assert.Throws<IOException>(() => b.Position = -1);
        Assert.False(b.CanWrite);
    }

    [Fact]
    public void Every_answer_is_open_to_the_page_and_kept_by_nobody()
    {
        var (k, s) = One();
        using var _ = k;
        foreach (var (u, r) in new[] { ("mantle-wp://rain1.wp/", (string?)null), ("mantle-wp://rain1.wp/js/a%20b.js", null), ("mantle-wp://rain1.wp/js/a%20b.js", "bytes=0-1"), ("mantle-wp://rain1.wp/js/a%20b.js", "bytes=50-"),
                     ("mantle-wp://rain1.wp/no", null), ("mantle-wp://rain1.wp/..%2f", null), ("mantle-wp://x.wp/", null), ("mantle-wp://rain1.wp/%", null), ("mantle-wp://rain1.wp/__mantle__/lively-shim.js", null) }) {
            var a = s.Answer(u, r);
            using var b = a.Body;
            Assert.Equal(("*", "no-cache"), (a.Header("Access-Control-Allow-Origin"), a.Header("Cache-Control")));
            Assert.Contains("Cache-Control: no-cache", a.HeaderLines);
            Assert.True(a.Phrase.Length > 0);
        }
    }

    [Theory]
    [InlineData("a.html", "text/html; charset=utf-8")]
    [InlineData("A.HTM", "text/html; charset=utf-8")]
    [InlineData("a.mjs", "text/javascript")]
    [InlineData("a.css", "text/css")]
    [InlineData("a.json", "application/json")]
    [InlineData("a.svg", "image/svg+xml")]
    [InlineData("a.webm", "video/webm")]
    [InlineData("a.wasm", "application/wasm")]
    [InlineData("a.woff2", "font/woff2")]
    [InlineData("a.frag", "text/plain; charset=utf-8")]
    [InlineData("a.exe", "application/octet-stream")]
    [InlineData("a", "application/octet-stream")]
    public void Files_say_what_they_are(string name, string type) => Assert.Equal(type, WebWallServe.Mime(name));

    [Theory]
    [InlineData("<!DOCTYPE html><html lang=x><HEAD a='1'><script>x</script>", "<!DOCTYPE html><html lang=x><HEAD a='1'>|<script>x</script>")]
    [InlineData("<html><body>", "<html>|<body>")]
    [InlineData("\n <!doctype html>\n<p>", "\n <!doctype html>|\n<p>")]
    [InlineData("<p>bare", "|<p>bare")]
    [InlineData("", "|")]
    [InlineData("\uFEFF<!doctype html><p>", "<!doctype html>|<p>")]
    [InlineData("<header>x</header>", "|<header>x</header>")]
    public void The_bridge_is_the_first_script_and_never_ahead_of_the_doctype(string html, string want)
        => Assert.Equal(want.Replace("|", WebWallServe.ShimTag), WebWallServe.WithShim(html));

    [Fact]
    public void The_page_comes_with_the_bridge_whatever_way_it_is_asked_for()
    {
        var (k, s) = One("sub/Main Page.html");
        using var _ = k;
        string want = WebWallServe.WithShim(Page);
        foreach (var u in new[] { s.PageUrl, "mantle-wp://rain1.wp/", "mantle-wp://rain1.wp", "mantle-wp://rain1.wp/SUB/main%20page.html" }) Assert.Equal((200, want), Said(s.Answer(u, "bytes=0-3")));
    }

    [Fact]
    public void The_bridge_is_Electrons_own_file_under_every_wallpaper()
    {
        var (k, s) = One();
        using var _ = k;
        string own = File.ReadAllText(Path.Combine(WallKit.RepoRoot(), "ui", "wallpapers", "lively-shim.js"));
        var a = s.Answer("mantle-wp://rain1.wp/__mantle__/lively-shim.js");
        Assert.Equal("text/javascript", a.Header("Content-Type"));
        Assert.Equal((200, own + WebWallHost.Stay), Said(a));      // Electron's bridge as it is, and the stop behind it
        Assert.Contains("mantle", own);
    }

    [Fact]
    public void Mantles_own_page_holds_one_locked_frame_and_may_load_nothing_else()
    {
        var (k, s) = One();
        using var _ = k;
        var a = s.Answer("mantle-wp://mantle/");
        string csp = a.Header("Content-Security-Policy")!, html = Body(a);
        Assert.StartsWith("default-src 'none'; script-src 'sha256-", csp);
        foreach (var no in new[] { "unsafe", "http", "*", "blob:", "data:" }) Assert.DoesNotContain(no, csp);
        Assert.Contains("frame-ancestors 'none'", csp);
        Assert.Contains("'allow-scripts allow-same-origin'", html);
        foreach (var no in new[] { "allow-popups", "allow-top-navigation", "allow-downloads", "allow-modals", "allow-forms", "allow-pointer-lock" }) Assert.DoesNotContain(no, html);
        Assert.Contains("data-page=\"mantle-wp://rain1.wp/index.html\"", html);
        Assert.DoesNotContain("<b>", WebWallHost.Page("x\"><b>"));
        // the locks in the policy fit the script as it is sent
        string script = html[(html.IndexOf("<script>", StringComparison.Ordinal) + 8)..html.IndexOf("</script>", StringComparison.Ordinal)];
        Assert.Contains(Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(script))), csp);
    }
}
