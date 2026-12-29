using System.Net;
using System.Net.Http.Headers;
using HermitCrab.Engine.Backends;
using HermitCrab.Engine.Transport;

namespace HermitCrab.Engine.Search;

public enum IndexFetchStatus
{
    /// <summary>The body was read.</summary>
    Downloaded,

    /// <summary>The server says the copy whose ETag was sent is still current; nothing was read.</summary>
    NotModified,

    Failed,
}

/// <param name="Status">How it went.</param>
/// <param name="ETag">The server's ETag for what was read (or is still current), to send next time.</param>
/// <param name="Problem">Why it failed, in a sentence.</param>
public sealed record IndexFetch(IndexFetchStatus Status, string? ETag = null, string? Problem = null)
{
    /// <summary>What failed, in full, for the Log: the address, and each exception's type and message, outermost
    /// first. Null when it didn't fail, or there's no more to say than <see cref="Problem"/>.</summary>
    public string? Detail { get; init; }

    /// <summary>Where the body came from, after any redirects. Null when nothing was read, or the downloader can't say.</summary>
    public Uri? From { get; init; }
}

/// <summary>An index, or why there isn't one: <paramref name="Problem"/> short enough for a note ("WinGet's index didn't
/// download: cdn.winget.microsoft.com didn't answer in time."), <paramref name="Detail"/> in full, for the Log.</summary>
internal sealed record IndexLoad<T>(T? File, string? Problem = null, string? Detail = null)
    where T : class;

/// <summary>Downloads a package index. The index is the same for every machine, so it's fetched by HermitCrab itself,
/// not run on the target; tests pass recorded files.</summary>
public interface IIndexDownloader
{
    /// <summary>GET <paramref name="url"/>, sending <paramref name="etag"/> so an unchanged index isn't downloaded again,
    /// and hand the body to <paramref name="read"/> as it streams in. Never throws for a network failure: that's
    /// <see cref="IndexFetchStatus.Failed"/>.</summary>
    Task<IndexFetch> GetAsync(Uri url, string? etag, Func<Stream, CancellationToken, Task> read, CancellationToken ct = default);
}

/// <summary><see cref="IIndexDownloader"/> over HTTPS, gzip-compressed on the wire (formulae.brew.sh's 32 MB
/// <c>formula.json</c> is 5 MB that way). A download that fails on the way (no connection, a timeout, a 5xx) is tried
/// once more after <see cref="RetryDelay"/>; an answer like 404 isn't.</summary>
public sealed class HttpIndexDownloader : IIndexDownloader
{
    public static HttpIndexDownloader Shared { get; } = new();

    private readonly HttpClient _client;

    public HttpIndexDownloader()
        : this(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        }, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1))
    {
    }

    internal HttpIndexDownloader(HttpMessageHandler handler, TimeSpan timeout, TimeSpan retryDelay)
    {
        _client = new HttpClient(handler) { Timeout = timeout };
        _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("hermitcrab", typeof(HttpIndexDownloader).Assembly.GetName().Version?.ToString(3) ?? "0"));
        RetryDelay = retryDelay;
    }

    /// <summary>How long a failed download waits before its one retry.</summary>
    internal TimeSpan RetryDelay { get; }

    public async Task<IndexFetch> GetAsync(Uri url, string? etag, Func<Stream, CancellationToken, Task> read, CancellationToken ct = default)
    {
        var (fetch, again) = await TryGetAsync(url, etag, read, ct).ConfigureAwait(false);
        if (!again)
        {
            return fetch;
        }

        await Task.Delay(RetryDelay, ct).ConfigureAwait(false);
        var (retried, _) = await TryGetAsync(url, etag, read, ct).ConfigureAwait(false);
        return retried.Status == IndexFetchStatus.Failed
            ? retried with { Detail = $"{retried.Detail ?? retried.Problem} (tried twice; the first time: {fetch.Detail ?? fetch.Problem})" }
            : retried;
    }

    // Again: it failed on the way, so asking once more may get it.
    private async Task<(IndexFetch Fetch, bool Again)> TryGetAsync(Uri url, string? etag, Func<Stream, CancellationToken, Task> read, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (etag is not null && EntityTagHeaderValue.TryParse(etag, out var tag))
        {
            request.Headers.IfNoneMatch.Add(tag);
        }

        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return (new IndexFetch(IndexFetchStatus.NotModified, etag), false);
            }

            if (!response.IsSuccessStatusCode)
            {
                var status = $"{url.Host} answered {(int)response.StatusCode} {response.ReasonPhrase}.";
                return (new IndexFetch(IndexFetchStatus.Failed, Problem: status) { Detail = $"GET {url}: {status}" }, (int)response.StatusCode >= 500);
            }

            await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await read(body, ct).ConfigureAwait(false);
            return (new IndexFetch(IndexFetchStatus.Downloaded, response.Headers.ETag?.ToString()) { From = response.RequestMessage?.RequestUri }, false);
        }
        catch (Exception e) when (e is HttpRequestException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            var problem = e is TaskCanceledException ? $"{url.Host} didn't answer in time." : $"{Reach(e, url.Host)}: {SearchText.Clean(Innermost(e).Message)}";
            return (new IndexFetch(IndexFetchStatus.Failed, Problem: problem) { Detail = $"GET {url}: {Chain(e)}" }, true);
        }
    }

    private static string Reach(Exception e, string host) => (e as HttpRequestException)?.HttpRequestError switch
    {
        HttpRequestError.NameResolutionError => $"couldn't find {host}",
        HttpRequestError.SecureConnectionError => $"couldn't make a secure connection to {host}",
        HttpRequestError.ProxyTunnelError => $"the proxy wouldn't connect to {host}",
        HttpRequestError.ConnectionError => $"couldn't connect to {host}",
        _ => $"couldn't reach {host}",
    };

    private static Exception Innermost(Exception e) => e.InnerException is { } inner ? Innermost(inner) : e;

    /// <summary>Each exception's type and message, outermost first: <c>HttpRequestException (SecureConnectionError): The
    /// SSL connection could not be established ← AuthenticationException: …</c>.</summary>
    internal static string Chain(Exception e)
    {
        var parts = new List<string>();
        for (var at = e; at is not null; at = at.InnerException)
        {
            var kind = at is HttpRequestException { HttpRequestError: not HttpRequestError.Unknown } h ? $"{at.GetType().Name} ({h.HttpRequestError})" : at.GetType().Name;
            parts.Add($"{kind}: {at.Message}");
        }

        return string.Join(" ← ", parts);
    }
}

/// <summary>Where HermitCrab keeps what it can download again: <c>~/Library/Caches/hermitcrab</c> on a Mac,
/// <c>~/.cache/hermitcrab</c> on Linux, <c>%LOCALAPPDATA%\hermitcrab\cache</c> on Windows.</summary>
public static class HermitCrabCache
{
    public static string Directory(TargetInfo target) => target.Os switch
    {
        TargetOs.MacOS => BackendResults.Combine(target.HomeDirectory, "Library/Caches/hermitcrab", target),
        TargetOs.Windows => BackendResults.Combine(target.HomeDirectory, "AppData/Local/hermitcrab/cache", target),
        _ => BackendResults.Combine(target.HomeDirectory, ".cache/hermitcrab", target),
    };
}
