using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Updates;

/// <summary>What came of fetching the installer. <see cref="Why"/> null = it is there, whole and checked. <see cref="Stopped"/>: Mantle itself called it off, which is no failure.</summary>
public sealed record UpdateFetched(string? Why = null, bool Stopped = false)
{
    public bool Ok => Why is null && !Stopped;
}

public interface IUpdateDownload
{
    Task<UpdateFetched> FetchAsync(UpdateRelease release, IUpdateFolder into, CancellationToken stop);
}

/// <summary>
/// Fetches a release's Mantle-Setup.exe. From <see cref="UpdateSource.SetupOf"/> only, over https, following GitHub's own
/// redirects by hand (<see cref="Allowed"/>); no cookie, account or token is sent. The file has another name until its size and
/// its sha256 are the ones GitHub gave for the release; anything else is deleted. That proves the file is the one GitHub has,
/// not who made it: the installer is not code-signed.
/// </summary>
public sealed class UpdateDownload : IUpdateDownload
{
    public const int MaxHops = 5;
    /// No answer, or no more bytes, for this long.
    public static readonly TimeSpan Stall = TimeSpan.FromSeconds(60);
    /// Room for the installer, what it unpacks and the copy it keeps until the new one is up.
    public const int Room = 3;

    static readonly Lazy<HttpClient> Shared = new(() => new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = true })
        { Timeout = Timeout.InfiniteTimeSpan });

    readonly UpdateSource _from;
    readonly bool _loopback;
    readonly TimeSpan _stall;
    readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;

    /// <param name="loopback">A --test run's pretend GitHub: http://127.0.0.1 may be asked, and nothing else.</param>
    /// <param name="send">null = the real network; every unit test hands in a pretend one.</param>
    public UpdateDownload(UpdateSource from, bool loopback = false, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send = null, TimeSpan? stall = null)
    {
        ArgumentNullException.ThrowIfNull(from);
        // a real run has one source, whatever it was given
        _from = loopback ? from : new UpdateSource();
        _loopback = loopback;
        _stall = stall ?? Stall;
        _send = send ?? (static (m, c) => Shared.Value.SendAsync(m, HttpCompletionOption.ResponseHeadersRead, c));
    }

    /// May this address be asked at all? GitHub and the hosts it keeps its files on.
    public static bool Allowed(Uri? u, bool loopback) => u is { IsAbsoluteUri: true, UserInfo: "" }
        && (loopback ? u.Scheme == Uri.UriSchemeHttp && u.Host == "127.0.0.1"
            : u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && (u.Host == "github.com" || u.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal)));

    public async Task<UpdateFetched> FetchAsync(UpdateRelease release, IUpdateFolder into, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(into);
        if (release.NoSum is { } no) return new(no);
        try
        {
            if (into.Free() is { } free && free < release.Size!.Value * Room)
                return new($"there is not enough free space (it needs {Mb(release.Size.Value * Room)}, and {Mb(free)} is free)");
            string? why;
            try { why = await Into(release, into, stop).ConfigureAwait(false); }
            catch { Tidy(into); throw; }
            if (why is null) into.KeepPart(); else Tidy(into);
            return new(why);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return new(Stopped: true); }
        catch (OperationCanceledException) { return new($"nothing came for {_stall.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} s"); }
        catch (HttpRequestException e)
        {
            return new(e.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError => "there was no internet connection",
                HttpRequestError.SecureConnectionError => "a secure connection could not be made",
                _ => "the connection broke",
            });
        }
        catch (UnauthorizedAccessException) { return new("Windows did not let Mantle write it"); }
        catch (IOException e) { return new(Full(e) ? "the disk is full" : e is HttpIOException ? "the connection broke" : "it could not be written to the disk"); }
    }

    async Task<string?> Into(UpdateRelease release, IUpdateFolder into, CancellationToken stop)
    {
        using var late = CancellationTokenSource.CreateLinkedTokenSource(stop);
        late.CancelAfter(_stall);
        using var res = await Follow(_from.SetupOf(release.Tag), late.Token).ConfigureAwait(false);
        if (res is null) return "GitHub sent Mantle to an address it does not use";
        if ((int)res.StatusCode != 200) return $"GitHub answered {((int)res.StatusCode).ToString(CultureInfo.InvariantCulture)}";
        long want = release.Size!.Value, got = 0;
        const string wrong = "the file does not have the size GitHub gave for it";
        if (res.Content.Headers.ContentLength is { } says && says != want) return wrong;

        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var part = into.NewPart())
        {
            await using var from = await res.Content.ReadAsStreamAsync(late.Token).ConfigureAwait(false);
            var bytes = new byte[128 * 1024];
            for (;;)
            {
                late.CancelAfter(_stall);
                int n;
                try { n = await from.ReadAsync(bytes, late.Token).ConfigureAwait(false); }
                catch (IOException) { return "the connection broke"; }
                if (n == 0) break;
                if ((got += n) > want) return wrong;
                sum.AppendData(bytes, 0, n);
                await part.WriteAsync(bytes.AsMemory(0, n), stop).ConfigureAwait(false);
            }
            await part.FlushAsync(stop).ConfigureAwait(false);
        }
        if (got != want) return wrong;
        return Convert.ToHexStringLower(sum.GetHashAndReset()) == release.Sha256 ? null : "the file does not have the sum GitHub gave for it";
    }

    /// The first answer that is not a redirect; null when one leads somewhere Mantle never asks.
    async Task<HttpResponseMessage?> Follow(Uri address, CancellationToken stop)
    {
        for (int hop = 0; hop <= MaxHops && Allowed(address, _loopback); hop++)
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, address);
            ask.Headers.TryAddWithoutValidation("User-Agent", "mantle-updater");
            ask.Headers.TryAddWithoutValidation("Accept", "application/octet-stream");
            var res = await _send(ask, stop).ConfigureAwait(false);
            if ((int)res.StatusCode is not (301 or 302 or 303 or 307 or 308) || res.Headers.Location is not { } to) return res;
            res.Dispose();
            address = new Uri(address, to);
        }
        return null;
    }

    static void Tidy(IUpdateFolder into)
    {
        try { into.DropPart(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next try starts the file anew */ }
    }

    static bool Full(IOException e) => (e.HResult & 0xFFFF) is 112 or 39;   // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL

    static string Mb(long bytes) => (bytes / 1024 / 1024).ToString(CultureInfo.InvariantCulture) + " MB";
}
