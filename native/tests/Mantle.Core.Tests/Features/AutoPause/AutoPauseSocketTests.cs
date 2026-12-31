using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Mantle.Core.Features;
using Mantle.Core.Features.AutoPause;
using Mantle.Core.Tests.Platform;
using Xunit;

namespace Mantle.Core.Tests.Features.AutoPause;

/// <summary>
/// The auto-pause API and the helper's ping over a REAL loopback socket (AUTO-087, 128, 129), on a port Windows picks and
/// never one of 8787-8790, with a made-up Spotify. The real task read (AUTO-086) runs only on a CI runner.
/// </summary>
public class AutoPauseSocketTests
{
    static int FreePort()
    {
        while (true)
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            if (p is < 8787 or > 8790) return p;
        }
    }

    static (AutoPauseHost Host, int Port) Serving(Action<string>? log = null)
    {
        int port = FreePort();
        var clock = HostClock.Inline();
        var sp = new FakeSpotify();
        var engine = new AutoPauseEngine(sp.For("mantle", () => true), () => clock.NowMs, _ => { });
        var host = new AutoPauseHost(new AutoPauseHost.Deps(engine, () => (true, sp.State, "Spotify.exe"), () => null, _ => Task.FromResult(SpotifyResult.Done),
            _ => { }, () => clock.NowMs, clock, (p, h) => AutoPauseServer.TryStart(p, h, clock, log ?? (_ => { })), new[] { port }, "mantle"));
        Assert.Equal(port, host.Start());
        return (host, port);
    }

    /// One raw request; the whole answer as text.
    static async Task<string> Ask(int port, string head, string body = "")
    {
        using var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, port);
        var s = c.GetStream();
        await s.WriteAsync(Encoding.ASCII.GetBytes(head + "\r\n\r\n" + body));
        using var r = new StreamReader(s, Encoding.UTF8);
        return await r.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(15));
    }
    static string Head(string method, string target, int port, string more = "") => $"{method} {target} HTTP/1.1\r\nHost: 127.0.0.1:{port}{more}";

    [Fact]
    public async Task A_body_over_4_KB_is_refused_from_its_length_alone_AUTO_128()
    {
        var (host, port) = Serving();
        try
        {
            var over = await Ask(port, Head("POST", "/control?cmd=next", port, "\r\nContent-Length: 4097"));   // the body is never sent: nothing waits for it
            Assert.StartsWith("HTTP/1.1 413 ", over);
            Assert.EndsWith("{\"ok\":false,\"reason\":\"body over 4 KB\"}", over);
            Assert.StartsWith("HTTP/1.1 200 ", await Ask(port, Head("POST", "/control?cmd=next", port, "\r\nContent-Length: 4096"), new string(' ', 4096)));
            Assert.StartsWith("HTTP/1.1 413 ", await Ask(port, Head("POST", "/control?cmd=next", port, "\r\nTransfer-Encoding: chunked")));
        }
        finally { host.Stop("done"); }
    }

    [Fact]
    public async Task It_listens_on_this_PC_only_and_serves_none_of_the_old_bridges_extras_AUTO_129()
    {
        var (host, port) = Serving();
        try
        {
            var at = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == port).ToArray();
            Assert.Equal(new[] { IPAddress.Loopback }, at.Select(e => e.Address));
            Assert.Null(AutoPauseServer.TryStart(port, host, HostClock.Inline(), _ => { }));   // its port is its own: one host
            Assert.StartsWith("HTTP/1.1 200 ", await Ask(port, Head("GET", "/ping", port)));
            foreach (var old in new[] { "/debug", "/debug/state", "/log", "/duck", "/unduck", "/ad", "/volume" })
            {
                var a = await Ask(port, Head("GET", old, port));
                Assert.StartsWith("HTTP/1.1 404 ", a);
                Assert.Contains("not found", a);
            }
            Assert.Contains("\"adDuck\":{\"enabled\":false}", await Ask(port, Head("GET", "/config", port)));
        }
        finally { host.Stop("done"); }
        Assert.DoesNotContain(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners(), e => e.Port == port);
    }

    [Fact]
    public async Task Connections_that_are_dropped_before_they_are_taken_do_not_end_it()
    {
        var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var (host, port) = Serving(said.Enqueue);
        try
        {
            for (int round = 0; round < 20; round++)
            {
                await AcceptLoopTests.Burst(port);
                Assert.StartsWith("HTTP/1.1 200 ", await Ask(port, Head("GET", "/ping", port)));
            }
        }
        finally { host.Stop("done"); }
        Assert.All(said, l => Assert.Matches(@"^the bridge-compatible API could not take a connection \(\w+\); it goes on$", l));   // the code and nothing else
    }

    [Fact]
    public async Task The_ping_for_the_old_helper_says_who_asks_and_gives_up_after_700_ms_AUTO_087()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        TcpClient? quiet = null;
        try
        {
            var asked = Task.Run(async () =>
            {
                using var c = await l.AcceptTcpClientAsync();
                var s = c.GetStream();
                var buf = new byte[4096]; var text = "";
                while (!text.Contains("\r\n\r\n")) { int n = await s.ReadAsync(buf); if (n == 0) break; text += Encoding.ASCII.GetString(buf, 0, n); }
                const string json = "{\"ok\":true,\"app\":\"spotify-autopause\"}";
                await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n{json}"));
                return text;
            });
            var j = await AutoPauseNet.Reads().Ping(port).WaitAsync(TimeSpan.FromSeconds(15));
            var head = await asked.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.StartsWith("GET /ping HTTP/1.1\r\n", head);
            Assert.Contains("\r\nX-Mantle: coexist\r\n", head);
            Assert.True(AutoPauseCoexist.IsOldBridge(j, out _));

            var hold = Task.Run(async () => quiet = await l.AcceptTcpClientAsync());         // takes the call and never answers
            var took = System.Diagnostics.Stopwatch.StartNew();
            Assert.Null(await AutoPauseNet.Reads().Ping(port).WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.InRange(took.ElapsedMilliseconds, 600, 10000);                          // it waited its 700 ms (a busy PC adds to it), then went on
            Assert.Equal(700, AutoPauseCoexist.PingTimeoutMs);
            await hold;
        }
        finally { quiet?.Dispose(); l.Stop(); }
    }

    [Fact]
    public async Task The_four_ports_are_asked_together_and_only_when_the_task_is_not_on_AUTO_087()
    {
        var ports = Ap.Ports;
        int open = 0, most = 0, asked = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<JsonObject?> Ping(int p)
        {
            asked++; most = Math.Max(most, ++open);
            if (asked == ports.Count) gate.TrySetResult();                                  // only the fourth ask lets the first one go
            await gate.Task;
            open--;
            return null;
        }
        static byte[] Task_(bool on) => Encoding.UTF8.GetBytes($"<Task><Settings><Enabled>{(on ? "true" : "false")}</Enabled></Settings></Task>");
        Task<(bool, string?, string?)> Never() => throw new InvalidOperationException("the file could be read");
        var off = await AutoPauseCoexist.Check(new AutoPauseCoexist.Reads(() => Task_(false), Never, Ping, ports)).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal((false, 4, 4), (off.InCharge, asked, most));
        var on = await AutoPauseCoexist.Check(new AutoPauseCoexist.Reads(() => Task_(true), Never, Ping, ports)).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal((true, 4), (on.InCharge, asked));                                      // a task that is on settles it: nobody is asked
    }

    /// The real file read and the real schtasks run, on a runner that has no such task. Never on a person's PC.
    [CiFact]
    public async Task On_a_PC_without_the_helper_the_real_reads_find_no_task_AUTO_086()
    {
        var reads = AutoPauseNet.Reads();
        Assert.ThrowsAny<IOException>(() => { reads.ReadTaskFile(); });
        var took = System.Diagnostics.Stopwatch.StartNew();
        var q = await AutoPauseNet.Schtasks();
        Assert.True(q.Failed);
        Assert.False(string.IsNullOrWhiteSpace(q.Error));                                   // schtasks really ran and said so
        Assert.NotEqual("schtasks did not start", q.Error);
        Assert.InRange(took.ElapsedMilliseconds, 0, AutoPauseCoexist.SchtasksTimeoutMs + 5000);
        var v = await AutoPauseCoexist.Check(reads);
        Assert.Equal((false, "absent"), (v.InCharge, v.TaskState));
    }
}
