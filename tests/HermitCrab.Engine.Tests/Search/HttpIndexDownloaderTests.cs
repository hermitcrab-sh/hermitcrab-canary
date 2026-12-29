using System.Net;
using HermitCrab.Engine.Search;

namespace HermitCrab.Engine.Tests.Search;

/// <summary>The index downloader over a scripted HTTP handler: one retry for a download that failed on the way, none
/// for a server's answer, and what failed kept in full for the Log.</summary>
[TestClass]
public sealed class HttpIndexDownloaderTests
{
    private static readonly Uri Url = new("https://cdn.winget.microsoft.com/cache/source2.msix");

    /// <summary>Answers each request with the next of <paramref name="answers"/>: a response, or an exception to throw.
    /// A null answer never comes, as a server that's too slow.</summary>
    private sealed class Script(params Func<HttpResponseMessage?>[] answers) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var answer = answers[Math.Min(Requests++, answers.Length - 1)]();
            if (answer is null)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return answer!;
        }
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage Status(HttpStatusCode code) => new(code) { Content = new StringContent("") };

    private static HttpIndexDownloader Downloader(Script script) => new(script, TimeSpan.FromMilliseconds(200), TimeSpan.Zero);

    private static async Task<(IndexFetch Fetch, string? Body)> Get(Script script)
    {
        string? body = null;
        var fetch = await Downloader(script).GetAsync(Url, null, async (stream, ct) => body = await new StreamReader(stream).ReadToEndAsync(ct));
        return (fetch, body);
    }

    [TestMethod]
    public async Task A_download_that_fails_on_the_way_is_tried_once_more()
    {
        var script = new Script(
            () => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "The SSL connection could not be established, see inner exception.",
                new IOException("Received an unexpected EOF or 0 bytes from the transport stream.")),
            () => Ok("index"));

        var (fetch, body) = await Get(script);

        fetch.Status.Should().Be(IndexFetchStatus.Downloaded);
        body.Should().Be("index");
        script.Requests.Should().Be(2);
    }

    [TestMethod]
    public async Task A_timeout_is_tried_once_more()
    {
        var script = new Script(() => null, () => Ok("index"));

        var (fetch, _) = await Get(script);

        fetch.Status.Should().Be(IndexFetchStatus.Downloaded);
        script.Requests.Should().Be(2);
    }

    [TestMethod]
    public async Task A_server_error_is_tried_once_more_but_a_not_found_is_an_answer()
    {
        var unavailable = new Script(() => Status(HttpStatusCode.ServiceUnavailable), () => Ok("index"));
        var missing = new Script(() => Status(HttpStatusCode.NotFound), () => Ok("index"));

        (await Get(unavailable)).Fetch.Status.Should().Be(IndexFetchStatus.Downloaded);
        unavailable.Requests.Should().Be(2);
        var (notFound, _) = await Get(missing);
        notFound.Status.Should().Be(IndexFetchStatus.Failed);
        notFound.Problem.Should().Be("cdn.winget.microsoft.com answered 404 Not Found.");
        missing.Requests.Should().Be(1);
    }

    /// <summary>Failing both times, the problem is short and says what kind of failure it was; the detail has the address
    /// and every exception's type and message, both times.</summary>
    [TestMethod]
    public async Task Failing_twice_it_says_why_short_and_in_full()
    {
        var script = new Script(() => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "The SSL connection could not be established, see inner exception.",
            new System.Security.Authentication.AuthenticationException("The remote certificate is invalid according to the validation procedure.")));

        var (fetch, _) = await Get(script);

        fetch.Status.Should().Be(IndexFetchStatus.Failed);
        script.Requests.Should().Be(2);
        fetch.Problem.Should().Be("couldn't make a secure connection to cdn.winget.microsoft.com: The remote certificate is invalid according to the validation procedure.");
        fetch.Detail.Should().StartWith($"GET {Url}: HttpRequestException (SecureConnectionError): The SSL connection could not be established, see inner exception. ← AuthenticationException: The remote certificate is invalid")
            .And.Contain("(tried twice; the first time: GET ");
    }

    [TestMethod]
    public async Task Timing_out_twice_says_it_did_not_answer_in_time()
    {
        var script = new Script(() => null);

        var (fetch, _) = await Get(script);

        fetch.Status.Should().Be(IndexFetchStatus.Failed);
        fetch.Problem.Should().Be("cdn.winget.microsoft.com didn't answer in time.");
        fetch.Detail.Should().Contain("TaskCanceledException");
        script.Requests.Should().Be(2);
    }

    /// <summary>Where the body came from after redirects is reported, for a caller that accepts HTTPS only.</summary>
    [TestMethod]
    public async Task It_says_where_the_body_came_from_after_redirects()
    {
        var landed = new Uri("https://objects.githubusercontent.com/asset");
        var script = new Script(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("index"),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, landed),
        });

        var (fetch, _) = await Get(script);

        fetch.From.Should().Be(landed);
    }
}
