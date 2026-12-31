using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mantle.UiTests.Updates;

/// <summary>
/// The release list of a made-up repository on 127.0.0.1, and the file (MANTLE_UPDATE_TEST) that sends a --test run's update
/// check there instead of to GitHub. It answers the latest release, or an error of its own while <see cref="Broken"/>, and gives
/// the installer out the way GitHub does: from the release's own address, by a redirect. That file is made-up bytes, no program.
/// </summary>
sealed class PretendGitHub : IDisposable
{
    public const string Tag = "v9.0.0";
    readonly TcpListener _at = new(IPAddress.Loopback, 0);
    readonly string _file, _api;
    readonly byte[]? _setup;
    int _asked, _fetched;
    public volatile bool Broken;

    /// <param name="installer">the release has Mantle-Setup.exe on it.</param>
    /// <param name="setup">its bytes, with their size and sum on the release; null: the release has neither, so Mantle does not fetch it itself.</param>
    /// <param name="sum">the sum the release gives, when it is not the one of the bytes.</param>
    public PretendGitHub(string profile, bool installer = true, byte[]? setup = null, string? sum = null)
    {
        _setup = setup;
        _at.Start();
        int port = ((IPEndPoint)_at.LocalEndpoint).Port;
        _file = Path.Combine(Path.GetTempPath(), "mantle-native-uitest-" + profile + "-github.json");
        _api = $"http://127.0.0.1:{port}";
        Installed("0.1.0");
        var asset = new JsonObject { ["name"] = "Mantle-Setup.exe", ["browser_download_url"] = "https://example.test/mantle/" + Tag + "/Mantle-Setup.exe" };
        if (setup is not null) (asset["size"], asset["digest"]) = (setup.Length, "sha256:" + (sum ?? Sum(setup)));
        string body = new JsonObject
        {
            ["tag_name"] = Tag, ["name"] = "Mantle 9", ["html_url"] = "https://example.test/mantle/releases/" + Tag, ["published_at"] = "2026-12-01T00:00:00Z",
            ["assets"] = installer ? new JsonArray(asset) : new JsonArray(),
        }.ToJsonString();
        _ = Task.Run(() => Serve(body));
    }

    public static string Sum(byte[] of) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(of));

    /// <summary>What the next start of the app is told: which Mantle it is, and when it looks by itself. An hour: not inside a
    /// test, so only the look a test presses for answers.</summary>
    public void Installed(string version, int firstMs = 3_600_000)
        => File.WriteAllText(_file, JsonSerializer.Serialize(new { apiBase = _api, owner = "example", repo = "mantle", firstMs, everyMs = 3_600_000, packaged = new { version } }));

    /// How often the installer was asked for.
    public int Fetched => Volatile.Read(ref _fetched);
    /// How often the release was asked for.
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
                    string path = first.Split(' ') is [_, var p, ..] ? p : "", more = "";
                    byte[] b = "{}"u8.ToArray();
                    string status = "404 Not Found";
                    if (_setup is not null && path == $"/example/mantle/releases/download/{Tag}/Mantle-Setup.exe")
                    {
                        Interlocked.Increment(ref _fetched);
                        (status, more) = ("302 Found", $"Location: {_api}/files/1\r\n");
                    }
                    else if (_setup is not null && path == "/files/1") (status, b) = ("200 OK", _setup);
                    else
                    {
                        Interlocked.Increment(ref _asked);
                        if (Broken) status = "500 Internal Server Error";
                        else if (path == "/repos/example/mantle/releases/latest") (status, b) = ("200 OK", Encoding.UTF8.GetBytes(body));
                    }
                    await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/octet-stream\r\n{more}Content-Length: {b.Length}\r\nConnection: close\r\n\r\n"));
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
