using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mantle.Core.Features.Updates;

/// <summary>
/// The update check's only way out: one GET at a time, to api.github.com (<see cref="Allowed"/>), or to 127.0.0.1 while a
/// --test run says so (<see cref="UpdateHook"/>). It sends no cookie, account or token. A renamed repository answers with
/// a redirect, so those are followed here, each address checked first, and never by the client itself.
/// </summary>
public sealed class UpdateNet : IUpdateWeb
{
    public const string Host = "api.github.com";
    public const int MaxHops = 3, MaxBytes = 2 * 1024 * 1024;

    static readonly Lazy<HttpClient> Shared = new(() => new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = true })
        { Timeout = Timeout.InfiniteTimeSpan });

    readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;
    readonly bool _loopback;

    /// <param name="loopback">A --test run's pretend GitHub: http://127.0.0.1 may be asked, and nothing else.</param>
    /// <param name="send">null = the real network; every unit test hands in a pretend one.</param>
    public UpdateNet(bool loopback = false, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send = null)
    {
        _loopback = loopback;
        _send = send ?? (static (m, c) => Shared.Value.SendAsync(m, HttpCompletionOption.ResponseHeadersRead, c));
    }

    /// May this address be asked at all?
    public static bool Allowed(Uri? u, bool loopback) => u is { IsAbsoluteUri: true, UserInfo: "" }
        && (loopback ? u.Scheme == Uri.UriSchemeHttp && u.Host == "127.0.0.1" : u.Scheme == Uri.UriSchemeHttps && u.Host == Host && u.IsDefaultPort);

    public async Task<UpdateAnswer> GetAsync(Uri address, IReadOnlyDictionary<string, string> headers, TimeSpan limit, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(headers);
        using var late = CancellationTokenSource.CreateLinkedTokenSource(stop);
        late.CancelAfter(limit);   // the whole of it: every redirect and the answer's body
        try
        {
            for (int hop = 0; ; hop++)
            {
                if (hop > MaxHops || !Allowed(address, _loopback)) return new(0, Fault: UpdateFault.Other);
                using var ask = new HttpRequestMessage(HttpMethod.Get, address);
                foreach (var (name, value) in headers) ask.Headers.TryAddWithoutValidation(name, value);
                using var res = await _send(ask, late.Token).ConfigureAwait(false);
                int status = (int)res.StatusCode;
                if (status is 301 or 302 or 307 or 308 && res.Headers.Location is { } to) { address = new Uri(address, to); continue; }
                string? body = status == 200 ? await Body(res, late.Token).ConfigureAwait(false) : "";
                if (body is null) return new(0, Fault: UpdateFault.Other);
                return new(status, body, One(res, "ETag"), One(res, "Retry-After"), One(res, "X-RateLimit-Remaining"), One(res, "X-RateLimit-Reset"));
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return new(0, Fault: UpdateFault.Late); }
        catch (HttpRequestException e)
        {
            return new(0, Fault: e.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => UpdateFault.NotFound, HttpRequestError.ConnectionError => UpdateFault.Refused, _ => UpdateFault.Other,
            });
        }
        catch (IOException) { return new(0, Fault: UpdateFault.Other); }
    }

    static string? One(HttpResponseMessage res, string name) => res.Headers.TryGetValues(name, out var all) ? string.Join(",", all) : null;

    /// The answer's text, or null when it is far too long to be a release.
    static async Task<string?> Body(HttpResponseMessage res, CancellationToken stop)
    {
        if (res.Content.Headers.ContentLength > MaxBytes) return null;
        await using var from = await res.Content.ReadAsStreamAsync(stop).ConfigureAwait(false);
        using var all = new MemoryStream();
        var part = new byte[8192];
        for (int n; (n = await from.ReadAsync(part, stop).ConfigureAwait(false)) > 0;)
        {
            all.Write(part, 0, n);
            if (all.Length > MaxBytes) return null;
        }
        return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
    }
}
