using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Mantle.UiTests.Media;

/// <summary>
/// GET /now end to end with a REAL Windows media session: a fake player (Windows PowerShell 5.1 + WinRT's MediaPlayer
/// SMTC, started by this test, no network, no real app) publishes a track with a known 64x48 thumbnail. The app reads it
/// through the real sidecar and serves it on the test port (MANTLE_AUTOPAUSE_PORT), so /now must carry art, artMime and
/// artHash. The sidecar re-encodes every picture (Media.cs Encode: opaque -> JPEG q90, at most 192 px), so the bytes are
/// NOT the PNG's: the check is the decoded size (64x48, under 192 px so never scaled) and the mime. Then the player drops
/// its thumbnail, and the app log must say why once: "media: no artwork from &lt;app id&gt;: the app did not publish artwork".
/// </summary>
[TestClass]
public class NowArtworkTests
{
    const string Player = """
        param([string]$Png, [string]$Next, [string]$Status)
        $ErrorActionPreference = 'Stop'
        function Say([string]$t) { Set-Content -LiteralPath $Status -Value $t -Encoding UTF8 }
        try {
            Add-Type -AssemblyName System.Runtime.WindowsRuntime
            $null = [Windows.Media.Playback.MediaPlayer, Windows.Media.Playback, ContentType = WindowsRuntime]
            $null = [Windows.Media.MediaPlaybackStatus, Windows.Media, ContentType = WindowsRuntime]
            $null = [Windows.Media.MediaPlaybackType, Windows.Media, ContentType = WindowsRuntime]
            $null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
            $null = [Windows.Storage.Streams.RandomAccessStreamReference, Windows.Storage.Streams, ContentType = WindowsRuntime]
            $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
            $op = [Windows.Storage.StorageFile]::GetFileFromPathAsync($Png)
            $task = $asTask.MakeGenericMethod([Windows.Storage.StorageFile]).Invoke($null, @($op))
            if (-not $task.Wait(10000)) { throw 'opening the thumbnail file took over 10 s' }
            $file = $task.Result
            $player = New-Object Windows.Media.Playback.MediaPlayer
            $player.CommandManager.IsEnabled = $false
            $smtc = $player.SystemMediaTransportControls
            $smtc.IsEnabled = $true
            $smtc.IsPlayEnabled = $true
            $smtc.IsPauseEnabled = $true
            $smtc.PlaybackStatus = [Windows.Media.MediaPlaybackStatus]::Playing
            $du = $smtc.DisplayUpdater
            $du.Type = [Windows.Media.MediaPlaybackType]::Music
            $du.MusicProperties.Title = 'Fixture Track'
            $du.MusicProperties.Artist = 'The Testers'
            $du.Thumbnail = [Windows.Storage.Streams.RandomAccessStreamReference]::CreateFromFile($file)
            $du.Update()
            Say 'ready'
            $switched = $false
            while ($true) {
                Start-Sleep -Milliseconds 200
                if (-not $switched -and (Test-Path -LiteralPath $Next)) {
                    $du.MusicProperties.Title = 'Fixture Track Two'
                    $du.Thumbnail = $null
                    $du.Update()
                    $switched = $true
                    Say 'no-thumbnail'
                }
            }
        } catch {
            Say ('error: ' + $_.Exception.GetType().Name + ': ' + $_.Exception.Message)
        }
        """;

    static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }
    static string Read(string path) { try { return File.ReadAllText(path).Trim(); } catch (IOException) { return ""; } }
    static string Tail(string dir) { var l = FrameProbe.Log(dir).Split('\n'); return string.Join("\n", l.Skip(Math.Max(0, l.Length - 40))); }

    static JsonObject? Now(HttpClient http, int port)
    {
        try { return JsonNode.Parse(http.GetStringAsync($"http://127.0.0.1:{port}/now").GetAwaiter().GetResult()) as JsonObject; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return null; }
    }
    static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s ?? "" : "";
    static string Shown(JsonObject? n)
    {
        if (n == null) return "(no answer)";
        var c = (JsonObject)n.DeepClone();
        if (S(c["art"]).Length > 0) c["art"] = $"({S(c["art"]).Length} base64 chars)";
        return c.ToJsonString();
    }

    [TestMethod]
    public void Now_carries_the_art_of_a_real_media_session_and_a_missing_picture_is_logged_once()
    {
        string dir = FrameProbe.NewDir("now-art");
        string png = Path.Combine(dir, "fixture-thumb.png"), script = Path.Combine(dir, "fake-player.ps1");
        string next = Path.Combine(dir, "fake-next"), status = Path.Combine(dir, "fake-status.txt");
        using (var bmp = new Bitmap(64, 48, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.FromArgb(255, 20, 120, 200)); g.FillRectangle(Brushes.White, 24, 16, 16, 16); }
            bmp.Save(png, ImageFormat.Png);
        }
        long pngBytes = new FileInfo(png).Length;
        File.WriteAllText(script, Player);
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Png", png, "-Next", next, "-Status", status }) psi.ArgumentList.Add(a);
        var player = Host.Track(Process.Start(psi)!);
        try {
            Assert.IsTrue(Host.Until(() => Read(status).Length > 0, 20000), "the fake player said nothing in 20 s");
            if (Read(status).StartsWith("error", StringComparison.Ordinal))
                Assert.Inconclusive("this runner cannot publish a media session from Windows PowerShell: " + Read(status));
            Assert.AreEqual("ready", Read(status));

            int port = FreePort();
            var app = BarApp.Launch("now-art", env: new Dictionary<string, string> { ["MANTLE_AUTOPAUSE_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                extra: new[] { "--bench-out=" + dir });
            using var _ = app;
            Assert.IsTrue(FrameProbe.LogHas(dir, $"serving the bridge-compatible API on 127.0.0.1:{port}", 20000), "the app did not serve /now on the test port. Log:\n" + Tail(dir));

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            JsonObject? n = null;
            bool got = Host.Until(() => { n = Now(http, port); return S(n?["source"]).Length > 0 && S(n?["art"]).Length > 0; }, 20000, 500);
            Assert.IsTrue(got, "/now never carried the fake player's art. Last /now: " + Shown(n) + "\nLog:\n" + Tail(dir));
            var first = n!;
            string source = S(first["source"]), mime = S(first["artMime"]), hash = S(first["artHash"]);
            byte[] art = Convert.FromBase64String(S(first["art"]));
            int w, h;
            using (var ms = new MemoryStream(art)) using (var img = Image.FromStream(ms)) { w = img.Width; h = img.Height; }
            Console.WriteLine($"NOW-ART: source {source}, artMime {mime}, {art.Length} bytes (the {pngBytes}-byte PNG as the sidecar re-encoded it), {w}x{h}, artHash {hash}");
            Assert.AreEqual("image/jpeg", mime, "an opaque picture is sent as JPEG");
            Assert.AreNotEqual("", hash, "artHash");
            Assert.IsTrue(art.Length > 0, "art bytes");
            Assert.AreEqual((64, 48), (w, h), "the picture's size (under 192 px, so never scaled)");
            Assert.AreEqual("Fixture Track", S(first["title"]));

            // the player drops its picture: /now sends none, and the log says why, once, with the app id only
            int mark = FrameProbe.Log(dir).Length;   // lines from the first track (a read before its picture landed) are not counted
            File.WriteAllText(next, "go");
            Assert.IsTrue(Host.Until(() => Read(status) == "no-thumbnail", 10000), "the fake player did not drop its thumbnail: " + Read(status));
            string line = $"media: no artwork from {source}: the app did not publish artwork";
            Assert.IsTrue(Host.Until(() => { var l = FrameProbe.Log(dir); return l[Math.Min(mark, l.Length)..].Contains(line, StringComparison.Ordinal); }, 20000),
                $"no \"{line}\" line after the drop. Log:\n" + Tail(dir));
            got = Host.Until(() => { n = Now(http, port); return S(n?["title"]) == "Fixture Track Two" && n?["art"] == null && S(n?["artMime"]) == ""; }, 15000, 500);
            Assert.IsTrue(got, "/now still sent a picture for the artless track. Last /now: " + Shown(n));
            Console.WriteLine("NOW-ART: after the drop: " + line);
            Thread.Sleep(2500);   // the sidecar's art retry (1 s) reads the same track again: still one line
            string after = FrameProbe.Log(dir);
            int lines = after[Math.Min(mark, after.Length)..].Split('\n').Count(l => l.Contains(line, StringComparison.Ordinal));
            Assert.AreEqual(1, lines, "the missing picture is logged once per track. Log:\n" + Tail(dir));

            // lane exe-icon: with no artwork the card falls back to the APP's icon. A Win32 player reports a bare exe
            // name as its app id (Spotify.exe; this console player too), and the sidecar now reads that icon from the
            // running process's own exe, so the card's picture is "app", not the note glyph ("none").
            var chip = app.Find("bar.media.chip");
            var r = chip.BoundingRectangle;
            ZOrder.Click(r.Left + r.Width / 2, r.Top + r.Height / 2);
            IntPtr hc = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => FrameProbe.Showing(hc = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Now playing")), 5000), "the media card did not open. Log:\n" + Tail(dir));
            var card = Host.Uia.FromHandle(hc);
            var pic = Host.Until(() => card.FindFirstDescendant(cf => cf.ByAutomationId("media.card.art")), 5000);
            Assert.IsNotNull(pic, "no media.card.art");
            string kind = "";
            bool isApp = Host.Until(() => (kind = pic!.Properties.HelpText.ValueOrDefault ?? "") == "app", 8000);
            Console.WriteLine($"NOW-ART: card picture after the drop: {kind} (source {source})");
            if (source.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                Assert.IsTrue(isApp, $"the card's picture for {source} with no artwork is \"{kind}\", not \"app\" (its exe icon). Log:\n" + Tail(dir));
            // no file path reaches the log from the media / icon side
            var pathLines = FrameProbe.Log(dir).Split('\n').Where(l => l.Contains("\\Users\\", StringComparison.OrdinalIgnoreCase)).ToList();
            Console.WriteLine($"NOW-ART: {pathLines.Count} log line(s) name a \\Users\\ path in all");
            var leaks = pathLines.Where(l => l.Contains("media", StringComparison.OrdinalIgnoreCase) || l.Contains("icon", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.AreEqual(0, leaks.Count, "a media or icon log line names a \\Users\\ path:\n" + string.Join("\n", leaks.Take(5)));
        } finally {
            try { if (!player.HasExited) player.Kill(true); } catch (InvalidOperationException) { }
        }
    }

    /// lane now-art-late (proof, no product change): a player that publishes its title FIRST and its thumbnail later (as
    /// Spotify does now and then) gets its picture on the OPEN card without a song change. The card shows the app's exe
    /// icon ("app") while there is no artwork; 2 s after the thumbnail lands it must show the artwork ("art") within 6 s.
    /// Every precondition is asserted: a bare-exe app id, and "app" seen first.
    [TestMethod]
    public void A_thumbnail_published_after_the_title_replaces_the_app_icon_on_the_open_card()
    {
        const string LatePlayer = """
            param([string]$Png, [string]$Next, [string]$Status)
            $ErrorActionPreference = 'Stop'
            function Say([string]$t) { Set-Content -LiteralPath $Status -Value $t -Encoding UTF8 }
            try {
                Add-Type -AssemblyName System.Runtime.WindowsRuntime
                $null = [Windows.Media.Playback.MediaPlayer, Windows.Media.Playback, ContentType = WindowsRuntime]
                $null = [Windows.Media.MediaPlaybackStatus, Windows.Media, ContentType = WindowsRuntime]
                $null = [Windows.Media.MediaPlaybackType, Windows.Media, ContentType = WindowsRuntime]
                $null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
                $null = [Windows.Storage.Streams.RandomAccessStreamReference, Windows.Storage.Streams, ContentType = WindowsRuntime]
                $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
                $op = [Windows.Storage.StorageFile]::GetFileFromPathAsync($Png)
                $task = $asTask.MakeGenericMethod([Windows.Storage.StorageFile]).Invoke($null, @($op))
                if (-not $task.Wait(10000)) { throw 'opening the thumbnail file took over 10 s' }
                $file = $task.Result
                $player = New-Object Windows.Media.Playback.MediaPlayer
                $player.CommandManager.IsEnabled = $false
                $smtc = $player.SystemMediaTransportControls
                $smtc.IsEnabled = $true
                $smtc.IsPlayEnabled = $true
                $smtc.IsPauseEnabled = $true
                $smtc.PlaybackStatus = [Windows.Media.MediaPlaybackStatus]::Playing
                $du = $smtc.DisplayUpdater
                $du.Type = [Windows.Media.MediaPlaybackType]::Music
                $du.MusicProperties.Title = 'Late Fixture Track'
                $du.MusicProperties.Artist = 'The Testers'
                $du.Thumbnail = $null
                $du.Update()
                Say 'ready'
                $added = $false
                while ($true) {
                    Start-Sleep -Milliseconds 200
                    if (-not $added -and (Test-Path -LiteralPath $Next)) {
                        $du.Thumbnail = [Windows.Storage.Streams.RandomAccessStreamReference]::CreateFromFile($file)
                        $du.Update()
                        $added = $true
                        Say 'thumbnail'
                    }
                }
            } catch {
                Say ('error: ' + $_.Exception.GetType().Name + ': ' + $_.Exception.Message)
            }
            """;
        string dir = FrameProbe.NewDir("now-art-late");
        string png = Path.Combine(dir, "fixture-thumb.png"), script = Path.Combine(dir, "late-player.ps1");
        string next = Path.Combine(dir, "late-next"), status = Path.Combine(dir, "late-status.txt");
        using (var bmp = new Bitmap(64, 48, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.FromArgb(255, 200, 90, 30)); g.FillRectangle(Brushes.White, 24, 16, 16, 16); }
            bmp.Save(png, ImageFormat.Png);
        }
        File.WriteAllText(script, LatePlayer);
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Png", png, "-Next", next, "-Status", status }) psi.ArgumentList.Add(a);
        var player = Host.Track(Process.Start(psi)!);
        try {
            Assert.IsTrue(Host.Until(() => Read(status).Length > 0, 20000), "PRECONDITION: the late player said nothing in 20 s");
            Assert.AreEqual("ready", Read(status), "PRECONDITION: the late player could not publish a media session");

            int port = FreePort();
            var app = BarApp.Launch("now-art-late", env: new Dictionary<string, string> { ["MANTLE_AUTOPAUSE_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                extra: new[] { "--bench-out=" + dir });
            using var _ = app;
            Assert.IsTrue(FrameProbe.LogHas(dir, $"serving the bridge-compatible API on 127.0.0.1:{port}", 20000), "PRECONDITION: the app did not serve /now on the test port. Log:\n" + Tail(dir));

            // the session is up, with its title and no picture yet; its app id must be a bare exe (the icon fallback's case)
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            JsonObject? n = null;
            bool seen = Host.Until(() => { n = Now(http, port); return S(n?["title"]) == "Late Fixture Track"; }, 20000, 500);
            Assert.IsTrue(seen, "PRECONDITION: /now never showed the late player's track. Last /now: " + Shown(n) + "\nLog:\n" + Tail(dir));
            string source = S(n!["source"]);
            Assert.IsTrue(source.EndsWith(".exe", StringComparison.OrdinalIgnoreCase), $"PRECONDITION: the player's app id \"{source}\" is not a bare exe, so the card has no app icon to show first");
            Assert.IsNull(n!["art"], "PRECONDITION: /now already carried a picture before the thumbnail was published. Last /now: " + Shown(n));

            var chip = app.Find("bar.media.chip");
            var r = chip.BoundingRectangle;
            ZOrder.Click(r.Left + r.Width / 2, r.Top + r.Height / 2);
            IntPtr hc = IntPtr.Zero;
            Assert.IsTrue(Host.Until(() => FrameProbe.Showing(hc = FrameProbe.Find(app.Proc.Id, "Mantle pop-up: Now playing")), 5000), "PRECONDITION: the media card did not open. Log:\n" + Tail(dir));
            var card = Host.Uia.FromHandle(hc);
            var pic = Host.Until(() => card.FindFirstDescendant(cf => cf.ByAutomationId("media.card.art")), 5000);
            Assert.IsNotNull(pic, "PRECONDITION: no media.card.art");
            string kind = "";
            bool isApp = Host.Until(() => (kind = pic!.Properties.HelpText.ValueOrDefault ?? "") == "app", 8000);
            Console.WriteLine($"NOW-ART-LATE: card picture before the thumbnail: {kind} (source {source})");
            Assert.IsTrue(isApp, $"PRECONDITION: the card's picture before the thumbnail is \"{kind}\", not \"app\". Log:\n" + Tail(dir));

            // 2 s later the player publishes its thumbnail; the open card must swap the icon for the artwork within 6 s
            Thread.Sleep(2000);
            File.WriteAllText(next, "go");
            Assert.IsTrue(Host.Until(() => Read(status) == "thumbnail", 10000), "PRECONDITION: the late player did not publish its thumbnail: " + Read(status));
            var sw = Stopwatch.StartNew();
            bool isArt = Host.Until(() => (kind = pic!.Properties.HelpText.ValueOrDefault ?? "") == "art", 6000);
            Console.WriteLine($"NOW-ART-LATE: card picture after the thumbnail: {kind} after {sw.ElapsedMilliseconds} ms");
            Assert.IsTrue(isArt, $"the open card still shows \"{kind}\" 6 s after the thumbnail was published, not \"art\". Last /now: " + Shown(Now(http, port)) + "\nLog:\n" + Tail(dir));
        } finally {
            try { if (!player.HasExited) player.Kill(true); } catch (InvalidOperationException) { }
        }
    }
}
