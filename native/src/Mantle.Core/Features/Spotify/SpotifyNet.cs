using System;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Spotify;

/// <summary>
/// The REAL connection (not unit-tested: every test hands the service a pretend one). A GET of the page list and one
/// WebSocket, both to 127.0.0.1 only, with no proxy, no redirect and no Origin header, and nothing sent at rest. Plus the
/// one read that leaves this PC: a cover from Spotify's picture host, over https, capped.
/// </summary>
public sealed class SpotifyNet : ISpotifyWire
{
    public const int MaxList = 2 * 1024 * 1024, MaxMessage = 16 * 1024 * 1024;
    public const int ArtTimeoutMs = 5000;

    static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.Zero,
        ConnectTimeout = TimeSpan.FromSeconds(4),
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<SpotifyListing> List(double timeoutMs)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(Math.Max(1, timeoutMs)));
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri($"http://{SpotifyRules.Host}:{SpotifyRules.Port}/json/list"));
            req.Headers.ConnectionClose = true;
            using var res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if ((int)res.StatusCode != 200) return new SpotifyListing(null, "http", $"HTTP {(int)res.StatusCode}");
            var (body, _) = await Read(res, MaxList, cts.Token).ConfigureAwait(false);
            return body == null ? new SpotifyListing(null, "big", "answer too big") : new SpotifyListing(Encoding.UTF8.GetString(body));
        }
        catch (OperationCanceledException) { return new SpotifyListing(null, "timeout", "timeout"); }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConnectionError) { return new SpotifyListing(null, "refused", "refused"); }
        catch (Exception e) { return new SpotifyListing(null, "error", e.Message); }
    }

    /// The whole answer, or null and how many bytes had come when it passed the cap.
    static async Task<(byte[]? Body, long Bytes)> Read(HttpResponseMessage res, int cap, CancellationToken token)
    {
        if (res.Content.Headers.ContentLength is { } said && said > cap) return (null, said);
        await using var body = await res.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buf = new MemoryStream();
        var chunk = new byte[8192];
        int n;
        while ((n = await body.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            buf.Write(chunk, 0, n);
            if (buf.Length > cap) return (null, buf.Length);
        }
        return (buf.ToArray(), buf.Length);
    }

    /// <summary>A cover's type and bytes. Throws with the reason, which goes to the log; the card has its own words.</summary>
    public static async Task<(string Type, byte[] Bytes)?> Art(string url)
    {
        var uri = new Uri(url);
        if (uri.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("not an https picture");
        using var cts = new CancellationTokenSource(ArtTimeoutMs);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using var res = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if ((int)res.StatusCode != 200) throw new InvalidOperationException($"HTTP {(int)res.StatusCode}");
            var type = res.Content.Headers.ContentType?.MediaType;
            if (type == null || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"not an image ({type ?? "no type"})");
            var (body, bytes) = await Read(res, SpotifyRules.ArtMaxBytes, cts.Token).ConfigureAwait(false);
            return body == null ? throw new InvalidOperationException($"too big ({bytes} bytes)") : (type, body);
        }
        catch (OperationCanceledException) { throw new TimeoutException("timeout"); }
    }

    public ISpotifySocket Connect(string url, Action opened, Action<string> message, Action closed)
    {
        var s = new Socket();
        _ = s.Run(url, opened, message, closed);
        return s;
    }

    sealed class Socket : ISpotifySocket
    {
        readonly Channel<string> _out = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        // Never disposed: Close may come at any time, from any side, and a token source without a timer holds nothing.
        readonly CancellationTokenSource _stop = new();

        public void Send(string text) => _out.Writer.TryWrite(text);

        public void Close()
        {
            _out.Writer.TryComplete();
            _stop.Cancel();
        }

        public async Task Run(string url, Action opened, Action<string> message, Action closed)
        {
            await Task.Yield();   // the caller has its socket before anything can be called back
            var sending = Task.CompletedTask;
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.Proxy = null;
                ws.Options.KeepAliveInterval = TimeSpan.Zero;
                await ws.ConnectAsync(new Uri(url), _stop.Token).ConfigureAwait(false);
                opened();
                sending = Pump(ws);
                await Listen(ws, message).ConfigureAwait(false);
                Close();
                await sending.ConfigureAwait(false);
            }
            catch (Exception) { }   // refused, dropped or closed: "closed" says all three, and the service words it
            finally
            {
                Close();
                closed();
            }
        }

        async Task Pump(ClientWebSocket ws)
        {
            try
            {
                await foreach (var text in _out.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
                    await ws.SendAsync(Encoding.UTF8.GetBytes(text).AsMemory(), WebSocketMessageType.Text, true, _stop.Token).ConfigureAwait(false);
            }
            catch (Exception) { Close(); }   // a send that failed ends the listener too, which reports the close
        }

        async Task Listen(ClientWebSocket ws, Action<string> message)
        {
            var chunk = new byte[32 * 1024];
            using var whole = new MemoryStream();
            while (true)
            {
                var r = await ws.ReceiveAsync(chunk.AsMemory(), _stop.Token).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close) return;
                whole.Write(chunk, 0, r.Count);
                if (whole.Length > MaxMessage) return;
                if (!r.EndOfMessage) continue;
                if (r.MessageType == WebSocketMessageType.Text) message(Encoding.UTF8.GetString(whole.GetBuffer(), 0, (int)whole.Length));
                whole.SetLength(0);
            }
        }
    }
}
