using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mantle.Core.Features.Updates;
using Xunit;

namespace Mantle.Core.Tests.Features.Updates;

// Fetching the installer with a pretend sender and a folder of the test's own: nothing here opens a connection or starts a file.
public sealed class UpdateDownloadTests : IDisposable
{
    const string Setup = "https://github.com/atlas-studio-software/mantle/releases/download/v2.0.0/Mantle-Setup.exe", Store = "https://release-assets.githubusercontent.com/a/b?c=d";
    static readonly byte[] Bytes = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("a pretend installer. ", 20_000)));
    static readonly string Sum = Convert.ToHexStringLower(SHA256.HashData(Bytes));

    readonly string _dir = Directory.CreateTempSubdirectory("mantle-fetch-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    string At(string name) => Path.Combine(_dir, "U", name);
    string[] Left => Directory.Exists(At("")) ? Directory.GetFiles(At("")).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray() : [];

    internal static UpdateRelease Release(long? size = null, string? sum = null, string tag = "v2.0.0") =>
        new(tag, tag, "https://example.com/r", null, null, "https://example.com/never-asked.exe", null, Size: size ?? Bytes.Length, Sha256: sum ?? Sum);

    static HttpResponseMessage File200(byte[]? bytes = null, bool length = true)
    {
        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(bytes ?? Bytes)) };
        r.Content.Headers.ContentLength = length ? (bytes ?? Bytes).Length : null;
        return r;
    }

    static HttpResponseMessage To(string address, HttpStatusCode code = HttpStatusCode.Found)
    {
        var r = new HttpResponseMessage(code);
        r.Headers.Location = new Uri(address, UriKind.RelativeOrAbsolute);
        return r;
    }

    /// The real folder, but the disk says what a test wants.
    sealed class Disk(IUpdateFolder real) : IUpdateFolder
    {
        public string Dir => real.Dir;
        public long? Room = 1L << 40;
        public Func<Stream, Stream>? Part;
        public long? Free() => Room;
        public Stream NewPart() => Part is null ? real.NewPart() : Part(real.NewPart());
        public void KeepPart() => real.KeepPart();
        public void DropPart() => real.DropPart();
        public void DropSetup() => real.DropSetup();
        public Task<IDisposable?> HoldSetupAsync(long size, string sha256, CancellationToken stop) => real.HoldSetupAsync(size, sha256, stop);
        public string? Read(string name) => real.Read(name);
        public void Write(string name, string text) => real.Write(name, text);
        public void Remove(string name) => real.Remove(name);
        public bool Clear() => real.Clear();
    }

    /// A stream that gives some bytes and then what the test says.
    sealed class Broken(byte[] first, Func<CancellationToken, Task<int>> then) : MemoryStream(first)
    {
        public override bool CanSeek => false;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = await base.ReadAsync(buffer, cancellationToken);
            return n > 0 ? n : await then(cancellationToken);
        }
    }

    sealed class FullDisk(Stream real) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("full", unchecked((int)0x80070070));
        protected override void Dispose(bool disposing) { real.Dispose(); base.Dispose(disposing); }
    }

    async Task<(UpdateFetched Came, List<string> Asked)> Fetch(Func<HttpRequestMessage, HttpResponseMessage> says, UpdateRelease? release = null, Action<Disk>? disk = null,
        CancellationToken stop = default, bool loopback = false, UpdateSource? from = null, TimeSpan? stall = null)
    {
        var asked = new List<string>();
        var d = new Disk(new UpdateFolder(At("")));
        disk?.Invoke(d);
        var net = new UpdateDownload(from ?? new UpdateSource(), loopback, (m, _) => { asked.Add(m.RequestUri!.AbsoluteUri); return Task.FromResult(says(m)); }, stall);
        return (await net.FetchAsync(release ?? Release(), d, stop), asked);
    }

    [Fact]
    public async Task The_installer_is_kept_once_its_size_and_sum_are_right_and_only_Mantles_own_address_is_asked()
    {
        HttpRequestMessage? sent = null;
        var (came, asked) = await Fetch(m => { sent = m; return m.RequestUri!.Host == "github.com" ? To(Store) : File200(); });
        Assert.True(came.Ok, came.Why);
        Assert.Equal(new[] { Setup, Store }, asked);
        Assert.Equal(new[] { "Mantle-Setup.exe" }, Left);
        Assert.Equal(Bytes, File.ReadAllBytes(At("Mantle-Setup.exe")));
        Assert.Equal(new[] { "Accept", "User-Agent" }, sent!.Headers.Select(h => h.Key).Order(StringComparer.Ordinal));   // no cookie, no token

        (came, _) = await Fetch(_ => File200(length: false));   // no length said: the bytes are counted
        Assert.True(came.Ok, came.Why);
    }

    [Theory]
    [InlineData("https://github.com/x", true, false)]
    [InlineData("https://objects.githubusercontent.com/x", true, false)]
    [InlineData("http://github.com/x", false, false)]
    [InlineData("http://objects.githubusercontent.com/x", false, false)]
    [InlineData("https://github.com:8443/x", false, false)]
    [InlineData("https://a@github.com/x", false, false)]
    [InlineData("https://api.github.com/x", false, false)]
    [InlineData("https://github.com.example.com/x", false, false)]
    [InlineData("https://githubusercontent.com/x", false, false)]
    [InlineData("https://evilgithubusercontent.com/x", false, false)]
    [InlineData("https://a.githubusercontent.com.example.com/x", false, false)]
    [InlineData("file:///c:/x.exe", false, false)]
    [InlineData("http://127.0.0.1:8080/x", false, true)]
    [InlineData("https://127.0.0.1/x", false, false)]
    [InlineData("http://localhost/x", false, false)]
    public async Task Only_GitHub_over_https_is_followed_and_in_a_test_run_only_this_PC(string address, bool real, bool test)
    {
        Assert.Equal(real, UpdateDownload.Allowed(new Uri(address), false));
        Assert.Equal(test, UpdateDownload.Allowed(new Uri(address), true));
        if (real) return;
        var (came, asked) = await Fetch(m => m.RequestUri!.AbsoluteUri == Setup ? To(address) : File200());
        Assert.Equal(("GitHub sent Mantle to an address it does not use", 1), (came.Why, asked.Count));
        Assert.Empty(Left);
    }

    [Fact]
    public async Task A_real_run_never_asks_another_place_whatever_it_was_given_and_a_test_run_asks_only_its_own()
    {
        var other = new UpdateSource("o", "r", "http://127.0.0.1:81") { Files = "http://127.0.0.1:81" };
        Assert.Equal(Setup, Assert.Single((await Fetch(_ => File200(), from: other)).Asked));
        Assert.Equal("http://127.0.0.1:81/o/r/releases/download/v2.0.0/Mantle-Setup.exe", Assert.Single((await Fetch(_ => File200(), from: other, loopback: true)).Asked));
        var (came, asked) = await Fetch(_ => File200(), loopback: true);   // a test run that names GitHub asks nobody
        Assert.Empty(asked);
        Assert.False(came.Ok);
    }

    [Fact]
    public async Task Anything_but_the_right_file_is_deleted_and_the_reason_is_said()
    {
        async Task Not(string why, Func<HttpRequestMessage, HttpResponseMessage> says, UpdateRelease? release = null, Action<Disk>? disk = null, TimeSpan? stall = null)
        {
            var (came, _) = await Fetch(says, release, disk, stall: stall);
            Assert.Equal((why, false), (came.Why, came.Stopped));
            Assert.Empty(Left);
        }
        const string size = "the file does not have the size GitHub gave for it", broke = "the connection broke";
        await Not("the file does not have the sum GitHub gave for it", _ => File200(), Release(sum: new string('0', 64)));
        await Not(size, _ => File200(), Release(Bytes.Length + 1));
        await Not(size, _ => File200(), Release(Bytes.Length - 1));
        await Not(size, _ => File200(length: false), Release(Bytes.Length + 1));
        await Not(size, _ => File200(length: false), Release(Bytes.Length - 1));
        await Not("GitHub answered 404", _ => new HttpResponseMessage(HttpStatusCode.NotFound));
        await Not("GitHub sent Mantle to an address it does not use", _ => To(Setup));   // round and round
        await Not("there was no internet connection", _ => throw new HttpRequestException(HttpRequestError.NameResolutionError));
        await Not("a secure connection could not be made", _ => throw new HttpRequestException(HttpRequestError.SecureConnectionError));
        HttpResponseMessage Cut(Func<CancellationToken, Task<int>> then) => new(HttpStatusCode.OK) { Content = new StreamContent(new Broken(Bytes[..5000], then)) };
        await Not(broke, _ => Cut(_ => throw new HttpIOException(HttpRequestError.ResponseEnded)));
        await Not("nothing came for 0 s", _ => Cut(async c => { await Task.Delay(Timeout.Infinite, c); return 0; }), stall: TimeSpan.FromMilliseconds(100));
        await Not("the disk is full", _ => File200(), disk: d => d.Part = real => new FullDisk(real));
        await Not("there is not enough free space (it needs 300 MB, and 299 MB is free)", _ => File200(), Release(100L << 20), d => d.Room = 299L << 20);
    }

    [Fact]
    public async Task Called_off_is_no_failure_and_leaves_nothing_and_a_release_without_a_sum_is_not_asked_for()
    {
        using var stop = new CancellationTokenSource();
        var (came, _) = await Fetch(_ => new(HttpStatusCode.OK) { Content = new StreamContent(new Broken(Bytes[..5000], async c => { stop.Cancel(); await Task.Delay(Timeout.Infinite, c); return 0; })) }, stop: stop.Token);
        Assert.Equal((true, null, false), (came.Stopped, came.Why, came.Ok));
        Assert.Empty(Left);
        var (none, asked) = await Fetch(_ => File200(), Release() with { Sha256 = null });
        Assert.Equal("GitHub gives no sha256 sum for the v2.0.0 release's Mantle-Setup.exe", none.Why);
        Assert.Empty(asked);
    }

    [Fact]
    public async Task The_folder_holds_the_checked_installer_still_and_touches_only_an_updates_own_names()
    {
        var u = new UpdateFolder(At(""));
        Assert.Null(await u.HoldSetupAsync(Bytes.Length, Sum, default));
        Assert.Null(u.Read(UpdateFolder.Pending));
        Assert.True(u.Clear());
        Assert.False(Directory.Exists(At("")));   // looking makes nothing
        Assert.True((await Fetch(_ => File200())).Came.Ok);
        Assert.Null(await u.HoldSetupAsync(Bytes.Length, new string('0', 64), default));
        Assert.Null(await u.HoldSetupAsync(Bytes.Length + 1, Sum, default));

        File.WriteAllText(At("keep.txt"), "not Mantle's");
        u.Write(UpdateFolder.Pending, "{}");
        u.Write(UpdateFolder.UpOf("0123456789abcdef"), "");
        Assert.Equal("{}", u.Read(UpdateFolder.Pending));
        using (var held = await u.HoldSetupAsync(Bytes.Length, Sum, default))
        {
            Assert.NotNull(held);
            Assert.Throws<IOException>(() => File.WriteAllText(At("Mantle-Setup.exe"), "another file"));
            Assert.False(u.Clear());   // in use: a later start tries again
            Assert.Equal(new[] { "Mantle-Setup.exe", "keep.txt" }, Left);
        }
        Assert.True(u.Clear());
        Assert.Equal(new[] { "keep.txt" }, Left);
        foreach (string name in new[] { "keep.txt", "..\\x", "up-0123456789ABCDEF", "result-1.txt", "sub\\pending.json" }) Assert.Throws<IOException>(() => u.Remove(name));
    }
}
