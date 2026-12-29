// WebWallServe.cs - what a web wallpaper may read (lane n-wall-web; lib/wallpaper.js, the mantle-wp:// part).
//
// The page is somebody else's code. Every address it asks for ends here: its own folder, the Lively bridge, and nothing else.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Wallpapers.Web;

/// <summary>One answer to a web wallpaper. Whoever sends it on closes <paramref name="Body"/>.</summary>
public sealed record WebWallAnswer(int Status, string Phrase, IReadOnlyList<KeyValuePair<string, string>> Headers, Stream? Body)
{
    public string? Header(string name) => Headers.FirstOrDefault(h => h.Key == name).Value;
    /// As the web view wants them, one to a line.
    public string HeaderLines => string.Join("\r\n", Headers.Select(h => $"{h.Key}: {h.Value}"));
}

/// <summary>The addresses. Each wallpaper is an origin of its own, so no page sees what another one saved.</summary>
public static class WebWallAddress
{
    public const string Scheme = "mantle-wp";
    /// Mantle's own page round the wallpaper. No wallpaper can have this address: all of theirs end in <see cref="Tail"/>.
    public const string HostName = "mantle", Host = Scheme + "://" + HostName + "/";
    /// A host name that ends in a number is read as an internet address, and an id may end in one.
    const string Tail = ".wp";

    public static string Origin(string id) => $"{Scheme}://{id.ToLowerInvariant()}{Tail}";
    public static string Page(string id, string rel) => Origin(id) + "/" + string.Join('/', rel.Split('/', '\\').Select(Uri.EscapeDataString));

    /// The host and the path (still escaped) of one of our addresses; null for any other address.
    internal static (string Host, string Path)? Split(string? uri)
    {
        const string start = Scheme + "://";
        if (uri == null || !uri.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return null;
        string rest = uri[start.Length..];
        int end = rest.IndexOfAny(['?', '#']);
        if (end >= 0) rest = rest[..end];
        int slash = rest.IndexOf('/');
        return slash < 0 ? (rest, "/") : (rest[..slash], rest[slash..]);
    }

    /// Is this address one of wallpaper <paramref name="id"/>'s? Case does not count: the web view writes a host in small letters.
    public static bool Of(string id, string? uri) => Split(uri) is { } u && u.Host.Equals(id + Tail, StringComparison.OrdinalIgnoreCase);

    public static bool IsHost(string? uri) => Split(uri) is { } u && u.Host.Equals(HostName, StringComparison.OrdinalIgnoreCase) && u.Path == "/";
}

/// <summary>Answers for one wallpaper: its files, its page with the bridge put in, and Mantle's page round it. Any thread.</summary>
/// <param name="dir">the wallpaper's folder</param>
/// <param name="entry">its page, as the library names it</param>
public sealed partial class WebWallServe(string id, string dir, string entry)
{
    public const string ShimPath = "/__mantle__/lively-shim.js", ShimTag = "<script src=\"" + ShimPath + "\"></script>";
    public const string NotOurs = "that wallpaper is not in Mantle's library", Outside = "that path is outside the wallpaper's folder";
    /// A page is read whole to put the bridge in it.
    public const long MaxPage = 64L * 1024 * 1024;

    public string Id => id;
    public string PageUrl => WebWallAddress.Page(id, entry);

    /// <param name="range">the Range header, or null</param>
    public WebWallAnswer Answer(string? uri, string? range = null)
    {
        try {
            if (WebWallAddress.IsHost(uri)) return Text(200, "text/html; charset=utf-8", WebWallHost.Page(PageUrl), ("Content-Security-Policy", WebWallHost.Policy));
            if (WebWallAddress.Split(uri) is not { } u || !WebWallAddress.Of(id, uri)) return Say(404, NotOurs);
            if (u.Path.TrimStart('/') == ShimPath[1..]) return Text(200, "text/javascript", Shim + WebWallHost.Stay);
            if (Decode(u.Path) is not string rel) return Say(500, "Mantle could not serve that: URI malformed");
            string home = Path.GetFullPath(dir);
            string page = WallpaperPaths.Resolve(home, entry) ?? "";
            string? file = rel == "" ? page : Find(home, rel);
            if (string.IsNullOrEmpty(file) || LeadsOut(home, file)) return Say(403, Outside);
            return file.Equals(page, StringComparison.OrdinalIgnoreCase) ? PageWithShim(file) : FromFile(file, range);
        } catch (Exception e) { return Say(500, "Mantle could not serve that: " + WallpaperPaths.Why(e)); }
    }

    // ---- which file ----

    /// The path in plain letters, or null when its escapes make no sense.
    static string? Decode(string path)
    {
        for (int i = path.IndexOf('%'); i >= 0; i = path.IndexOf('%', i + 1))
            if (i + 2 >= path.Length || !char.IsAsciiHexDigit(path[i + 1]) || !char.IsAsciiHexDigit(path[i + 2])) return null;
        // an escaped / or \ is one name with a stroke in it, which no file has: marked, so that Find refuses it
        string s = path.TrimStart('/').Replace("%2f", "%00", StringComparison.OrdinalIgnoreCase).Replace("%5c", "%00", StringComparison.OrdinalIgnoreCase);
        return Uri.UnescapeDataString(s);
    }

    /// The file by that name inside the folder, or null when the name could mean something else to Windows than it says.
    static string? Find(string home, string rel)
    {
        foreach (string part in rel.Split('/')) {
            if (part == "") continue;
            if (part[^1] is '.' or ' ') return null;   // ".", ".." and the ends Windows drops
            foreach (char c in part) if (c < ' ' || c is ':' or '\\') return null;   // ':' is a drive or a hidden stream
            if (DeviceRe().IsMatch(part)) return null;
        }
        return WallpaperPaths.Resolve(home, rel.Trim('/'));
    }

    [GeneratedRegex(@"^(?:con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])\s*(?:\.|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex DeviceRe();

    /// Is the folder, or anything on the way from it to the file, a link? What it points at is not the wallpaper's.
    static bool LeadsOut(string home, string file)
    {
        for (string? p = file; p != null && p.Length >= home.TrimEnd('\\').Length; p = Path.GetDirectoryName(p)) {
            FileSystemInfo f = Directory.Exists(p) ? new DirectoryInfo(p) : new FileInfo(p);
            // a dangling link does not "exist", so the attributes decide, not Exists
            if ((int)f.Attributes != -1 && WallpaperPaths.IsLink(f)) return true;
        }
        return false;
    }

    // ---- answers ----

    static WebWallAnswer Make(int status, string type, Stream? body, params (string, string)[] more)
    {
        var h = new List<KeyValuePair<string, string>> { new("Content-Type", type), new("Access-Control-Allow-Origin", "*"), new("Cache-Control", "no-cache") };
        foreach (var (k, v) in more) h.Add(new(k, v));
        if (body != null) h.Add(new("Content-Length", body.Length.ToString(CultureInfo.InvariantCulture)));
        return new(status, status switch { 200 => "OK", 206 => "Partial Content", 403 => "Forbidden", 404 => "Not Found", 416 => "Range Not Satisfiable", _ => "Internal Server Error" }, h, body);
    }

    static WebWallAnswer Text(int status, string type, string text, params (string, string)[] more) => Make(status, type, new MemoryStream(Encoding.UTF8.GetBytes(text), false), more);
    static WebWallAnswer Say(int status, string text) => Text(status, "text/plain; charset=utf-8", text);

    static WebWallAnswer FromFile(string file, string? range)
    {
        if (Directory.Exists(file)) return Say(404, "not a file: " + Path.GetFileName(file));
        if (!File.Exists(file)) return Say(404, "not found: " + Path.GetFileName(file));
        // open for others too: he may remove the wallpaper while its page still reads
        var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        try {
            long size = fs.Length;
            switch (Ranged(range, size)) {
                case null: return Make(200, Mime(file), fs, ("Accept-Ranges", "bytes"));
                case { } r when r.Start > r.End || r.Start >= size:
                    fs.Dispose();
                    return Make(416, "text/plain; charset=utf-8", null, ("Content-Range", string.Create(CultureInfo.InvariantCulture, $"bytes */{size}")));
                case { } r:
                    return Make(206, Mime(file), new PartStream(fs, r.Start, r.End - r.Start + 1), ("Accept-Ranges", "bytes"),
                        ("Content-Range", string.Create(CultureInfo.InvariantCulture, $"bytes {r.Start}-{r.End}/{size}")));
            }
        } catch { fs.Dispose(); throw; }
    }

    [GeneratedRegex(@"^bytes=([0-9]*)-([0-9]*)\z")] private static partial Regex RangeRe();

    /// First and last byte of the one part asked for; null for "the whole file" (also when the header is anything else).
    internal static (long Start, long End)? Ranged(string? range, long size)
    {
        if (range == null || RangeRe().Match(range.Trim()) is not { Success: true } m) return null;
        string a = m.Groups[1].Value, b = m.Groups[2].Value;
        if (a == "" && b == "") return null;
        static long N(string s) => long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : long.MaxValue;
        if (a == "") return (Math.Max(0, size - N(b)), size - 1);
        return (N(a), b == "" ? size - 1 : Math.Min(N(b), size - 1));
    }

    static WebWallAnswer PageWithShim(string file)
    {
        byte[] bytes;
        try {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > MaxPage) return Say(404, "the wallpaper page could not be read: it is bigger than 64 MB");
            bytes = new byte[fs.Length];
            fs.ReadExactly(bytes);
        } catch (Exception e) { return Say(404, "the wallpaper page could not be read: " + WallpaperPaths.Why(e)); }
        return Text(200, "text/html; charset=utf-8", WithShim(Encoding.UTF8.GetString(bytes)));
    }

    [GeneratedRegex(@"<head(\s[^>]*)?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex HeadRe();
    [GeneratedRegex(@"<html(\s[^>]*)?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex HtmlRe();
    [GeneratedRegex(@"^\s*<!doctype[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex DoctypeRe();

    /// <summary>The page with the bridge as its first script. Never ahead of the doctype: that would change how the page is laid out.</summary>
    public static string WithShim(string html)
    {
        if (html.StartsWith('\uFEFF')) html = html[1..];
        foreach (var re in new[] { HeadRe(), HtmlRe(), DoctypeRe() })
            if (re.Match(html) is { Success: true } m) return html.Insert(m.Index + m.Length, ShimTag);
        return ShimTag + html;
    }

    static readonly Lazy<string> _shim = new(() => {
        using var s = typeof(WebWallServe).Assembly.GetManifestResourceStream("Mantle.Core.Wallpapers.lively-shim.js") ?? throw new SaidException("the Lively bridge is missing from Mantle");
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    });
    /// <summary>Electron's own <c>ui/wallpapers/lively-shim.js</c>, unchanged.</summary>
    public static string Shim => _shim.Value;

    public static string Mime(string file) => WallpaperKinds.Ext(file) switch {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript",
        ".css" => "text/css",
        ".json" or ".map" => "application/json",
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp",
        ".svg" => "image/svg+xml", ".ico" => "image/x-icon", ".bmp" => "image/bmp", ".avif" => "image/avif",
        ".mp4" or ".m4v" => "video/mp4", ".webm" => "video/webm", ".ogv" => "video/ogg", ".mov" => "video/quicktime",
        ".mp3" => "audio/mpeg", ".ogg" => "audio/ogg", ".wav" => "audio/wav", ".wasm" => "application/wasm",
        ".woff" => "font/woff", ".woff2" => "font/woff2", ".ttf" => "font/ttf", ".otf" => "font/otf",
        ".txt" or ".frag" or ".vert" or ".glsl" => "text/plain; charset=utf-8",
        ".xml" => "application/xml",
        _ => "application/octet-stream",
    };

    /// <summary>A part of a file as a stream of its own. Closing it closes the file.</summary>
    sealed class PartStream(FileStream file, long from, long length) : Stream
    {
        long _at;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _at; set => _at = value < 0 ? throw new IOException("before the start") : value; }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> to)
        {
            long left = length - _at;
            if (left <= 0) return 0;
            if (to.Length > left) to = to[..(int)left];
            file.Position = from + _at;
            int n = file.Read(to);
            _at += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _at + offset, _ => length + offset };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) file.Dispose(); base.Dispose(disposing); }
    }
}

/// <summary>
/// Mantle's page round the wallpaper: one frame, and a door between it and Mantle. The wallpaper sits in that frame with
/// Electron's locks (scripts and its own origin, nothing else); it can post to the door and that is all it can do.
/// </summary>
public static class WebWallHost
{
    /// At most this many messages of one load are passed on. A page that floods is cut off here, before it costs Mantle anything.
    public const int MostPerLoad = 20;

    static readonly string Script = """
        (function () {
          'use strict';
          var view = window.chrome && window.chrome.webview;
          if (!view) return;
          var frame = document.createElement('iframe'), passed = 0;
          frame.setAttribute('sandbox', 'allow-scripts allow-same-origin');
          frame.setAttribute('allow', 'autoplay');
          frame.setAttribute('scrolling', 'no');
          frame.setAttribute('tabindex', '-1');
          function tell(m) { view.postMessage(JSON.stringify(m)); }
          function painted(then) {
            var done = false, go = function () { if (!done) { done = true; then(); } };
            requestAnimationFrame(function () { requestAnimationFrame(go); });
            setTimeout(go, 500);
          }
          window.addEventListener('message', function (e) {
            var m = e.data;
            if (e.source !== frame.contentWindow || !m || typeof m !== 'object' || m.mantle !== 'wp') return;
            if (passed++ >= MOST) return;
            if (m.kind === 'ready') painted(function () { tell({ kind: 'ready', listener: m.listener === true, sysinfo: m.sysinfo === true }); });
            else if (m.kind === 'error') tell({ kind: 'error', reason: typeof m.reason === 'string' ? m.reason.slice(0, 500) : '' });
            else tell({ kind: m.kind === 'leave' ? 'leave' : 'other' });
          });
          view.addEventListener('message', function (e) {
            var m = e.data;
            if (m && m.mantle === 'wp' && frame.contentWindow) frame.contentWindow.postMessage(m, '*');
          });
          frame.addEventListener('load', function () { passed = 0; tell({ kind: 'loaded' }); });
          frame.src = document.body.getAttribute('data-page');
          document.body.appendChild(frame);
        })();
        """.Replace("\r", "").Replace("MOST", MostPerLoad.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Sent behind the bridge, so it runs before the wallpaper's own scripts. A page that wants to go somewhere else is stopped before it
    /// starts: refused later (<see cref="WebWallGuard.MayFrame"/> and the policy below, which both still stand), the web view puts an
    /// empty white page in its place. Only a page that is not in our frame, or a web view without this, is left to those two.
    /// </summary>
    public static string Stay { get; } = """

        (function () {
          'use strict';
          var nav = window.navigation, up = window.parent, own = location.protocol + '//' + location.host + '/', said = false;
          if (!nav || !location.host || up === window) return;
          nav.addEventListener('navigate', function (e) {
            if (!e.cancelable || e.destination.url.indexOf(own) === 0) return;
            e.preventDefault();
            if (said) return;
            said = true;
            up.postMessage({ mantle: 'wp', kind: 'leave' }, '*');
          });
        })();
        """.Replace("\r", "");

    static readonly string Style = "html,body,iframe{margin:0;padding:0;border:0;width:100%;height:100%;overflow:hidden;display:block;background:transparent}";

    static string Hash(string s) => "'sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(s))) + "'";

    /// This page may hold a wallpaper's frame and run its own few lines; it loads nothing, and nothing can hold it.
    public static string Policy { get; } = $"default-src 'none'; script-src {Hash(Script)}; style-src {Hash(Style)}; frame-src {WebWallAddress.Scheme}:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    public static string Page(string url)
        => $"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Mantle</title><style>{Style}</style></head><body data-page=\"{WebUtility.HtmlEncode(url)}\"><script>{Script}</script></body></html>";
}
