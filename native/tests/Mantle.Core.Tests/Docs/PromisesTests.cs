using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Mantle.Core.Tests.Docs;

/// What the README promises about the network and the camera, read from the source of the app and its helper. A new outside address, a new
/// file that opens a connection or a new package fails here first: then the README's Privacy part is read again before the list is changed.
public class PromisesTests
{
    static readonly string Native = FindNative();
    static readonly string Repo = Directory.GetParent(Native)!.FullName;

    static string FindNative()
    {
        DirectoryInfo? d = new(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "docs", "parity", "ship.md"))) d = d.Parent;
        return d?.FullName ?? throw new DirectoryNotFoundException("native/docs/parity/ship.md was not found above " + AppContext.BaseDirectory);
    }

    static bool Built(string path) => Regex.IsMatch(path.Replace('\\', '/'), @"/(bin|obj|bin-next|bin-int)/");

    /// Every source file that ends up in the program or its helper, with its path from the repository. Comment lines are left out.
    static List<(string Path, string Code)> Source()
    {
        var all = new[] { Path.Combine(Native, "src"), Path.Combine(Repo, "sidecar") }
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories)).Where(f => !Built(f))
            .Select(f => (Path.GetRelativePath(Repo, f).Replace('\\', '/'),
                string.Join("\n", File.ReadLines(f).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal))))).ToList();
        Assert.True(all.Count > 500, $"only {all.Count} source files were found");
        return all;
    }

    static readonly Regex Connects = new(@"\b(HttpClient|HttpListener|WebClient|HttpWebRequest|ClientWebSocket|TcpClient|TcpListener|UdpClient|SslStream|SmtpClient|MessageWebSocket|StreamSocket)\b|\bnew (Socket|Ping)\s*\(");

    [Fact]
    public void PKG020_every_outside_address_and_every_file_that_opens_a_connection_is_on_this_list()
    {
        var src = Source();
        Assert.Equal(new[] {
            "native/src/Mantle.App/Surfaces/Desktop/DesktopSurface.cs",          // is Mission Control answering, on this PC
            "native/src/Mantle.Core/Features/AutoPause/AutoPauseNet.cs",         // this PC only
            "native/src/Mantle.Core/Features/AutoPause/AutoPauseServer.cs",      // this PC only
            "native/src/Mantle.Core/Features/Calendar/GcalAuth.cs",              // the sign-in's answer, on this PC
            "native/src/Mantle.Core/Features/Calendar/GcalGoogle.cs",            // Google Calendar, after a sign-in
            "native/src/Mantle.Core/Features/Spotify/SpotifyNet.cs",             // this PC only
            "native/src/Mantle.Core/Features/Updates/UpdateDownload.cs",         // the newer Mantle's installer, from GitHub only
            "native/src/Mantle.Core/Features/Updates/UpdateNet.cs",              // is there a newer Mantle: one GET at a time, GitHub only
            "sidecar/PingTest.cs",                                               // the ping test, when it is run
            "sidecar/TopbarPing.cs",                                             // the top bar's PING
        }, src.Where(f => Connects.IsMatch(f.Code)).Select(f => f.Path).Order(StringComparer.Ordinal));

        var hosts = src.SelectMany(f => Regex.Matches(f.Code, @"https?://([\w.{}-]+)").Select(m => m.Groups[1].Value.TrimEnd('.').ToLowerInvariant())).Distinct();
        var local = new Regex(@"^(127(\.0\.0\.1)?|localhost|\{[\w.]+\})$");
        var names = new[] { "schemas.microsoft.com", "www.microsoft.com", "example.com", "proxy.example", "xpui" };   // names in XML, examples and a pattern: nothing is fetched
        Assert.Equal(new[] {
            "accounts.google.com",
            "api.github.com",                                                    // the newest release's number, its installer's size and sum
            "github.com",                                                        // that release's page, opened in the browser, and its installer
            "i.scdn.co", "oauth2.googleapis.com", "speed.cloudflare.com", "speedtest.{dc}.linode.com",
            "www.bing.com", "www.google.com",                                    // a search, opened in the browser
            "www.googleapis.com",
        }, hosts.Where(h => !local.IsMatch(h) && !names.Contains(h)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void PKG020_the_program_is_built_from_no_package_that_reports_home()
    {
        var used = Directory.EnumerateFiles(Path.Combine(Native, "src"), "*.csproj", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Native, "Directory.*.props"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "PackageReference Include=\"([^\"]+)").Select(m => m.Groups[1].Value)).Distinct();
        Assert.Equal(new[] { "Microsoft.CodeAnalysis.CSharp", "Microsoft.Windows.SDK.BuildTools", "Microsoft.WindowsAppSDK", "System.Data.OleDb", "System.Management", "System.ServiceProcess.ServiceController" },
            used.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void PKG022_the_top_bars_ping_asks_the_six_hosts_the_README_names_every_2_s_and_picks_again_every_10_min()
    {
        using var list = JsonDocument.Parse(File.ReadAllText(Path.Combine(Repo, "sidecar", "ping-targets.json")));
        var set = list.RootElement.GetProperty("sets").GetProperty(list.RootElement.GetProperty("use").GetString()!);
        Assert.Equal(10, set.GetProperty("pickEveryMin").GetInt32());
        var targets = set.GetProperty("targets").EnumerateArray().ToArray();
        Assert.Equal(new[] {
            "dynamodb.us-east-1.amazonaws.com", "dynamodb.us-west-1.amazonaws.com", "dynamodb.us-west-2.amazonaws.com",
            "speedtest.atlanta.linode.com", "speedtest.chicago.linode.com", "speedtest.dallas.linode.com",
        }, targets.Select(t => t.GetProperty("host").GetString()!).Order(StringComparer.Ordinal));
        Assert.All(targets, t => Assert.Equal(443, t.GetProperty("port").GetInt32()));
        Assert.Matches(@"\bEveryMs\s*=\s*2000\b", File.ReadAllText(Path.Combine(Repo, "sidecar", "TopbarPing.cs")));
    }

    [Fact]
    public void PKG023_the_calendar_syncs_a_few_seconds_after_the_start_and_then_every_10_min()
    {
        Assert.Equal(4_000, Mantle.Core.Features.Calendar.GcalEngine.FirstMs);
        Assert.Equal(600_000, Mantle.Core.Features.Calendar.GcalEngine.PeriodMs);
    }

    /// The README's camera part, as far as the source shows it: one file opens the camera, for video only, and nothing of the feature sends
    /// or writes anything. When it opens and lets go is in the Features/LookAway tests.
    [Fact]
    public void PKG025_only_look_away_opens_the_camera_for_video_only_and_its_files_send_and_write_nothing()
    {
        var src = Source();
        var opens = new Regex(@"\b(MediaCapture|MediaFrameReader|CameraCaptureUI|VideoCaptureDevice|MFEnumDeviceSources|MFCreateDeviceSource|capCreateCaptureWindow\w*)\b");
        var camera = Assert.Single(src, f => opens.IsMatch(f.Code));
        Assert.Equal("native/src/Mantle.App/Features/LookAway/WindowsCamera.cs", camera.Path);

        // Windows opens the microphone too unless it is told Video, so every opening has to say it
        Assert.Single(Regex.Matches(camera.Code, @"new MediaCapture\s*\("));
        Assert.Single(Regex.Matches(camera.Code, @"\.InitializeAsync\s*\("));
        Assert.Single(Regex.Matches(camera.Code, @"\.InitializeAsync\(new MediaCaptureInitializationSettings\s*\{\s*StreamingCaptureMode = StreamingCaptureMode\.Video,"));
        Assert.Equal("Video", Assert.Single(Regex.Matches(camera.Code, @"StreamingCaptureMode\.(\w+)")).Groups[1].Value);
        Assert.DoesNotMatch(@"(?i)audio", camera.Code);

        var feature = (Mantle.Core.Features.FeatureAttribute)Attribute.GetCustomAttribute(typeof(Mantle.Core.Features.LookAway.LookAwayFeature), typeof(Mantle.Core.Features.FeatureAttribute))!;
        Assert.False(feature.DefaultOn);

        var files = src.Where(f => f.Path.Contains("/Features/LookAway/", StringComparison.Ordinal)).ToArray();
        Assert.True(files.Length >= 14, $"only {files.Length} look-away files were found");
        var writes = new Regex(@"\bFile\.(Write|Append|Create|Open|Copy|Move|Replace)|\b(FileStream|FileInfo|StreamWriter|BinaryWriter|SafeFile\w*|AtomicFile|BitmapEncoder|StorageFile|StorageFolder|DataWriter|Clipboard)\b|\b(CapturePhoto|StartRecord|PrepareLowLag)\w*");
        Assert.Empty(files.Where(f => Connects.IsMatch(f.Code) || Regex.IsMatch(f.Code, "https?://")).Select(f => f.Path));
        Assert.Empty(files.Where(f => writes.IsMatch(f.Code)).Select(f => f.Path));
    }

    [Fact]
    public void PKG013_the_developer_switches_native_reads_are_the_ones_its_doc_names()
    {
        string code = string.Join("\n", Source().Select(f => f.Code)), doc = File.ReadAllText(Path.Combine(Native, "docs", "lanes", "install.md"));
        foreach (string name in new[] { "MANTLE_BROWSER_DIR", "MANTLE_NOTES_DIR", "LOOK_SYNC_DIR", "MANTLE_ELEVATE_DIR", "MANTLE_HELM_BADGE_FILE", "MANTLE_UPDATE_TEST" }) {
            Assert.Contains('"' + name + '"', code);
            Assert.Contains($"| `{name}` | yes |", doc);
        }
        foreach (string name in new[] { "MANTLE_DEV_CONFIG", "MANTLE_TEST_MIN_FREE_GB" }) {
            Assert.DoesNotContain(name, code);
            Assert.Contains($"| `{name}` | no |", doc);
        }
    }
}
