using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Mantle.UiTests.Updates;

/// <summary>
/// The release list of a made-up repository on 127.0.0.1, and the file (MANTLE_UPDATE_TEST) that sends a --test run's update
/// check there instead of to GitHub. It answers the latest release, or an error of its own while <see cref="Broken"/>.
/// </summary>
sealed class PretendGitHub : IDisposable
{
    public const string Tag = "v9.0.0";
    readonly TcpListener _at = new(IPAddress.Loopback, 0);
    readonly string _file;
    int _asked;
    public volatile bool Broken;

    /// <param name="installer">the release has Mantle-Setup.exe on it.</param>
    public PretendGitHub(string profile, bool installer = true)
    {
        _at.Start();
        int port = ((IPEndPoint)_at.LocalEndpoint).Port;
        _file = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile + "-github.json");
        // firstMs: no look by itself inside a test, so only the one a test presses for answers
        File.WriteAllText(_file, JsonSerializer.Serialize(new { apiBase = $"http://127.0.0.1:{port}", owner = "example", repo = "mantle", firstMs = 3_600_000, everyMs = 3_600_000, packaged = new { version = "0.1.0" } }));
        string body = JsonSerializer.Serialize(new
        {
            tag_name = Tag, name = "Mantle 9", html_url = "https://example.test/mantle/releases/" + Tag, published_at = "2026-12-01T00:00:00Z",
            assets = installer ? new[] { new { name = "Mantle-Setup.exe", browser_download_url = "https://example.test/mantle/" + Tag + "/Mantle-Setup.exe" } } : [],
        });
        _ = Task.Run(() => Serve(body));
    }

    public int Asked => Volatile.Read(ref _asked);
    public Dictionary<string, string> Env => new() { ["MANTLE_UPDATE_TEST"] = _file };

    async Task Serve(string body)
    {
        try
        {
            while (true)
            {
                using var c = await _at.AcceptTcpClientAsync();
                try
                {
                    using var s = c.GetStream();
                    using var r = new StreamReader(s, Encoding.ASCII, false, 1024, leaveOpen: true);
                    string first = await r.ReadLineAsync() ?? "";
                    while (await r.ReadLineAsync() is { Length: > 0 }) { }
                    Interlocked.Increment(ref _asked);
                    var (status, text) = Broken ? ("500 Internal Server Error", "{}")
                        : first.StartsWith("GET /repos/example/mantle/releases/latest ", StringComparison.Ordinal) ? ("200 OK", body) : ("404 Not Found", "{}");
                    byte[] b = Encoding.UTF8.GetBytes(text);
                    await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {b.Length}\r\nConnection: close\r\n\r\n"));
                    await s.WriteAsync(b);
                }
                catch (IOException) { }   // the app went away in the middle: the next one is served
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException) { }   // the test is over
    }

    public void Dispose()
    {
        _at.Stop();
        try { File.Delete(_file); } catch (IOException) { }
    }
}
