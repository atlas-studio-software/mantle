using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Data;
using Mantle.Core.Features.Updates;
using Xunit;

namespace Mantle.Core.Tests.Features.Updates;

// The way out, with a pretend sender: nothing here opens a connection.
public class UpdateNetTests
{
    static readonly Uri Start = new("https://api.github.com/repos/o/r/releases/latest");
    static readonly Dictionary<string, string> Ask = new() { ["User-Agent"] = "mantle-updater", ["If-None-Match"] = "\"e1\"" };

    static HttpResponseMessage Says(HttpStatusCode code, string body = "", string? to = null, params (string, string)[] headers)
    {
        var r = new HttpResponseMessage(code) { Content = new StringContent(body) };
        if (to is not null) r.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
        foreach (var (k, v) in headers) r.Headers.TryAddWithoutValidation(k, v);
        return r;
    }

    static async Task<(UpdateAnswer Answer, List<string> Asked)> Get(Func<HttpRequestMessage, HttpResponseMessage> says, bool loopback = false, Uri? from = null)
    {
        var asked = new List<string>();
        var net = new UpdateNet(loopback, (m, _) => { asked.Add(m.RequestUri!.AbsoluteUri); return Task.FromResult(says(m)); });
        return (await net.GetAsync(from ?? Start, Ask, TimeSpan.FromSeconds(5), default), asked);
    }

    [Theory]
    [InlineData("https://api.github.com/x", true, false)]
    [InlineData("http://api.github.com/x", false, false)]
    [InlineData("https://api.github.com:444/x", false, false)]
    [InlineData("https://api.github.com.example.com/x", false, false)]
    [InlineData("https://a@api.github.com/x", false, false)]
    [InlineData("https://example.com/x", false, false)]
    [InlineData("http://127.0.0.1:8080/x", false, true)]
    [InlineData("http://127.0.0.2/x", false, false)]
    [InlineData("http://localhost/x", false, false)]
    public void Only_GitHubs_api_may_be_asked_and_in_a_test_run_only_this_PC(string address, bool real, bool test)
    {
        Assert.Equal(real, UpdateNet.Allowed(new Uri(address), false));
        Assert.Equal(test, UpdateNet.Allowed(new Uri(address), true));
    }

    [Fact]
    public async Task The_answer_comes_back_with_the_headers_the_check_reads()
    {
        HttpRequestMessage? sent = null;
        var (a, _) = await Get(m => { sent = m; return Says(HttpStatusCode.OK, "{}", null, ("ETag", "W/\"e2\""), ("X-RateLimit-Remaining", "59"), ("X-RateLimit-Reset", "7")); });
        Assert.Equal(new UpdateAnswer(200, "{}", "W/\"e2\"", null, "59", "7"), a);
        Assert.Equal(("mantle-updater", "\"e1\""), (sent!.Headers.GetValues("User-Agent").Single(), sent.Headers.GetValues("If-None-Match").Single()));
        (a, _) = await Get(_ => Says(HttpStatusCode.TooManyRequests, "words nobody reads", null, ("Retry-After", "60")));
        Assert.Equal((429, "", "60"), (a.Status, a.Body, a.RetryAfter));
    }

    [Fact]
    public async Task A_renamed_repository_is_followed_and_nowhere_else()
    {
        var (a, asked) = await Get(m => m.RequestUri == Start ? Says(HttpStatusCode.MovedPermanently, to: "/repositories/7/releases/latest") : Says(HttpStatusCode.OK, "{}"));
        Assert.Equal((200, "https://api.github.com/repositories/7/releases/latest"), (a.Status, asked[^1]));

        (a, asked) = await Get(_ => Says(HttpStatusCode.Found, to: "https://example.com/x"));
        Assert.Equal((UpdateFault.Other, 1), (a.Fault, asked.Count));

        (a, asked) = await Get(_ => Says(HttpStatusCode.TemporaryRedirect, to: "/again"));
        Assert.Equal((UpdateFault.Other, UpdateNet.MaxHops + 1), (a.Fault, asked.Count));

        (a, asked) = await Get(_ => Says(HttpStatusCode.OK), loopback: true);   // a test run never asks the real one
        Assert.Equal((UpdateFault.Other, 0), (a.Fault, asked.Count));
    }

    [Fact]
    public async Task An_answer_far_too_long_is_dropped()
    {
        var (a, _) = await Get(_ => Says(HttpStatusCode.OK, new string('x', UpdateNet.MaxBytes + 1)));
        Assert.Equal((UpdateFault.Other, ""), (a.Fault, a.Body));
        (a, _) = await Get(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Endless()) });   // no length given
        Assert.Equal(UpdateFault.Other, a.Fault);
    }

    sealed class Endless : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) { Array.Fill(buffer, (byte)'x', offset, count); return count; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError, UpdateFault.NotFound)]
    [InlineData(HttpRequestError.ConnectionError, UpdateFault.Refused)]
    [InlineData(HttpRequestError.SecureConnectionError, UpdateFault.Other)]
    public async Task No_connection_is_a_fault_not_a_crash(HttpRequestError error, UpdateFault fault) =>
        Assert.Equal(fault, (await Get(_ => throw new HttpRequestException(error))).Answer.Fault);

    [Fact]
    public async Task No_answer_in_time_is_late_and_a_stop_is_a_stop()
    {
        var net = new UpdateNet(false, async (_, c) => { await Task.Delay(Timeout.Infinite, c); return null!; });
        Assert.Equal(UpdateFault.Late, (await net.GetAsync(Start, Ask, TimeSpan.FromMilliseconds(20), default)).Fault);
        using var stop = new CancellationTokenSource(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => net.GetAsync(Start, Ask, TimeSpan.FromSeconds(30), stop.Token));
    }

    // ---- MANTLE_UPDATE_TEST and update.log

    static string Folder() => Directory.CreateTempSubdirectory("mantle-updates-").FullName;

    [Fact]
    public void The_test_hook_counts_only_in_a_test_run_and_only_for_this_PC()
    {
        string dir = Folder(), file = Path.Combine(dir, "hook.json");
        try
        {
            Assert.Equal((null, null), UpdateHook.Read(null, true));
            File.WriteAllText(file, "{\"apiBase\":\"http://127.0.0.1:8123/\",\"owner\":\"o\",\"repo\":\"r\",\"firstMs\":50,\"everyMs\":900,\"packaged\":{\"version\":\"1.0.0\"}}");
            var h = UpdateHook.Read(file, true).Hook!;
            Assert.Equal("http://127.0.0.1:8123/repos/o/r/releases/latest", h.From.Latest.AbsoluteUri);
            Assert.Equal("http://127.0.0.1:8123/o/r/releases/download/v2.0.0/Mantle-Setup.exe", h.From.SetupOf("v2.0.0").AbsoluteUri);
            Assert.Equal((TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(900), "1.0.0"), (h.Pace.First, h.Pace.Every, h.Version));
            Assert.Equal((null, "MANTLE_UPDATE_TEST is ignored: it is honoured only with --test"), UpdateHook.Read(file, false));
            foreach (string api in new[] { "https://api.github.com", "http://127.0.0.1.example.com:80", "http://127.0.0.1:80@example.com", "x http://127.0.0.1:80", "http://127.0.0.1" })
            {
                File.WriteAllText(file, $"{{\"apiBase\":\"{api}\"}}");
                Assert.Equal((null, "MANTLE_UPDATE_TEST is ignored: its apiBase must be http://127.0.0.1:<port>"), UpdateHook.Read(file, true));
            }
            File.WriteAllText(file, "{");
            Assert.Equal((null, "MANTLE_UPDATE_TEST is ignored: its file could not be read"), UpdateHook.Read(file, true));
            Assert.Equal((null, "MANTLE_UPDATE_TEST is ignored: its file could not be read"), UpdateHook.Read(Path.Combine(dir, "none.json"), true));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class UpdateLogTests
{
    [Fact]
    public async Task Update_log_keeps_its_newest_lines_in_order_and_a_failed_write_is_not_a_crash()
    {
        string dir = Directory.CreateTempSubdirectory("mantle-updates-").FullName;
        try
        {
            var log = new UpdateLog(new SafeFile(WriteGate.Scratch(dir)), dir);
            Task last = Task.CompletedTask;
            for (int i = 1; i <= UpdateLog.Keep + 5; i++) last = log.Step(i == 6 ? "step 6\nin two lines" : "step " + i);
            await last;
            string[] lines = File.ReadAllLines(Path.Combine(dir, "update.log"));
            Assert.Equal(UpdateLog.Keep, lines.Length);
            Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ step 6 in two lines$", lines[0]);
            Assert.EndsWith(" step 205", lines[^1], StringComparison.Ordinal);
            Assert.Single(Directory.GetFiles(dir));
            File.Delete(Path.Combine(dir, "update.log"));
            Directory.CreateDirectory(Path.Combine(dir, "update.log"));   // it cannot be written
            await log.Step("lost");
        }
        finally { Directory.Delete(dir, true); }
    }
}
