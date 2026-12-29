using HermitCrab.Engine.Search;

namespace HermitCrab.Engine.Tests.Search;

/// <summary>Serves recorded index files instead of the network, and says what was asked for.</summary>
internal sealed class FakeDownloader : IIndexDownloader
{
    private readonly Dictionary<Uri, Func<string?, IndexFetch?>> _answers = [];
    private readonly Dictionary<Uri, byte[]> _bodies = [];
    private readonly List<(Uri Url, string? ETag)> _requests = [];
    private readonly Lock _gate = new();
    private Func<Uri, byte[]?>? _otherwise;

    public List<(Uri Url, string? ETag)> Requests
    {
        get { lock (_gate) { return [.. _requests]; } }
    }

    /// <summary>Answer <paramref name="url"/> with <paramref name="body"/> and <paramref name="etag"/>.</summary>
    public FakeDownloader Serve(Uri url, string body, string etag = "\"new\"") => Serve(url, System.Text.Encoding.UTF8.GetBytes(body), etag);

    public FakeDownloader Serve(Uri url, byte[] body, string etag = "\"new\"")
    {
        _bodies[url] = body;
        _answers[url] = _ => new IndexFetch(IndexFetchStatus.Downloaded, etag);
        return this;
    }

    /// <summary>Answer any other address with what <paramref name="files"/> has for it; offline when it has nothing.</summary>
    public FakeDownloader Otherwise(Func<Uri, byte[]?> files)
    {
        _otherwise = files;
        return this;
    }

    /// <summary>304 when the ETag sent is <paramref name="etag"/>.</summary>
    public FakeDownloader Unchanged(Uri url, string etag)
    {
        _answers[url] = sent => sent == etag ? new IndexFetch(IndexFetchStatus.NotModified, etag) : null;
        return this;
    }

    /// <summary>Never answer <paramref name="url"/>: a server that's slow past any wait.</summary>
    public FakeDownloader Hang(Uri url)
    {
        _hanging.Add(url);
        return this;
    }

    private readonly HashSet<Uri> _hanging = [];

    /// <summary>Answer nothing until <paramref name="release"/> completes: a download still running.</summary>
    public FakeDownloader HoldUntil(Task release)
    {
        _release = release;
        return this;
    }

    private Task _release = Task.CompletedTask;

    public async Task<IndexFetch> GetAsync(Uri url, string? etag, Func<Stream, CancellationToken, Task> read, CancellationToken ct = default)
    {
        lock (_gate)
        {
            _requests.Add((url, etag));
        }

        if (_hanging.Contains(url))
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        await _release.WaitAsync(ct);

        if (_answers.TryGetValue(url, out var answer) && answer(etag) is { } fetch)
        {
            if (fetch.Status == IndexFetchStatus.Downloaded)
            {
                await using var body = new MemoryStream(_bodies[url]);
                await read(body, ct);
            }

            return fetch;
        }

        if (!_answers.ContainsKey(url) && _otherwise?.Invoke(url) is { } file)
        {
            await using var body = new MemoryStream(file);
            await read(body, ct);
            return new IndexFetch(IndexFetchStatus.Downloaded);
        }

        return new IndexFetch(IndexFetchStatus.Failed, Problem: "couldn't reach formulae.brew.sh: offline");
    }
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}
