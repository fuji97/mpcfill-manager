using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class RateLimitRetryHandlerTests
{
    private sealed class StubHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string?> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            return respond(Bodies.Count);
        }
    }

    /// <summary>Reports synchronously, unlike <see cref="Progress{T}"/>, so asserts see every report.</summary>
    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Reports { get; } = [];

        public void Report(T value) => Reports.Add(value);
    }

    private static HttpResponseMessage TooManyRequests(TimeSpan retryAfter)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter);
        return response;
    }

    /// <summary>Records every wait instead of sleeping.</summary>
    private readonly List<TimeSpan> _waits = [];

    private HttpClient Client(StubHandler stub, TimeSpan? minimumDelay = null) =>
        new(new RateLimitRetryHandler(stub, minimumDelay ?? TimeSpan.Zero, (wait, _) =>
        {
            _waits.Add(wait);
            return Task.CompletedTask;
        }));

    private static HttpRequestMessage Search(RateLimitRetryPolicy? policy = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "https://example.test/search")
        {
            Content = JsonContent.Create(new { query = "forest" }),
        };
        if (policy is not null)
            request.Options.Set(RateLimitRetryHandler.PolicyOption, policy);
        return request;
    }

    [Fact]
    public async Task Throttled_RequestIsResentWithTheSameBody()
    {
        var stub = new StubHandler(n => n == 1
            ? TooManyRequests(TimeSpan.FromSeconds(10))
            : new HttpResponseMessage(HttpStatusCode.OK));
        using var client = Client(stub);

        using var response = await client.PostAsJsonAsync("https://example.test/search", new { query = "forest" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.Bodies.Count);
        Assert.Equal(stub.Bodies[0], stub.Bodies[1]);
        Assert.Contains("forest", stub.Bodies[1]);
        Assert.Equal(TimeSpan.FromSeconds(10), Assert.Single(_waits));
    }

    [Fact]
    public async Task RetryAfterZero_StillWaitsForTheMinimumDelay()
    {
        var stub = new StubHandler(n => n == 1
            ? TooManyRequests(TimeSpan.Zero)
            : new HttpResponseMessage(HttpStatusCode.OK));
        using var client = Client(stub, TimeSpan.FromMilliseconds(300));

        using var response = await client.PostAsJsonAsync("https://example.test/search", new { query = "forest" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TimeSpan.FromMilliseconds(300), Assert.Single(_waits));
    }

    [Fact]
    public async Task PersistentThrottling_GivesUpAfterMaxRetries()
    {
        var stub = new StubHandler(_ => TooManyRequests(TimeSpan.Zero));
        using var client = Client(stub);

        using var response = await client.PostAsJsonAsync("https://example.test/search", new { query = "forest" });

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(RateLimitRetryPolicy.Default.MaxRetries + 1, stub.Bodies.Count);
    }

    [Fact]
    public async Task RetryAfterBeyondTheCap_FailsImmediately()
    {
        var stub = new StubHandler(_ => TooManyRequests(TimeSpan.FromSeconds(45)));
        using var client = Client(stub);

        using var response = await client.PostAsJsonAsync("https://example.test/search", new { query = "forest" });

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Single(stub.Bodies);
        Assert.Empty(_waits);
    }

    [Fact]
    public async Task ImportPolicy_WaitsOutARetryAfterTheDefaultWouldReturn()
    {
        var stub = new StubHandler(n => n == 1
            ? TooManyRequests(TimeSpan.FromSeconds(45))
            : new HttpResponseMessage(HttpStatusCode.OK));
        using var client = Client(stub);

        using var response = await client.SendAsync(Search(RateLimitRetryPolicy.Import()));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(45), Assert.Single(_waits));
    }

    [Fact]
    public async Task ImportPolicy_RetryAfterBeyondSixtySeconds_FailsImmediately()
    {
        var stub = new StubHandler(_ => TooManyRequests(TimeSpan.FromSeconds(61)));
        using var client = Client(stub);

        using var response = await client.SendAsync(Search(RateLimitRetryPolicy.Import()));

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Single(stub.Bodies);
    }

    [Fact]
    public async Task ImportPolicy_PersistentThrottling_GivesUpAfterEightRetriesReportingEachWait()
    {
        var stub = new StubHandler(_ => TooManyRequests(TimeSpan.FromSeconds(10)));
        var waiting = new RecordingProgress<TimeSpan>();
        using var client = Client(stub);

        using var response = await client.SendAsync(Search(RateLimitRetryPolicy.Import(waiting)));

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(9, stub.Bodies.Count);
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromSeconds(10), 8), waiting.Reports);
        Assert.Equal(waiting.Reports, _waits);
    }

    /// <summary>Never answers until its token is cancelled.</summary>
    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    [Fact]
    public async Task ImportPolicy_RetryWaitsDoNotCountAgainstTheAttemptTimeout()
    {
        var stub = new StubHandler(n => n <= 7
            ? TooManyRequests(TimeSpan.FromSeconds(50))
            : new HttpResponseMessage(HttpStatusCode.OK));
        // Seven real 50 ms waits add up to well over the 100 ms per-attempt budget.
        using var client = new HttpClient(new RateLimitRetryHandler(
            stub, TimeSpan.Zero, (_, ct) => Task.Delay(TimeSpan.FromMilliseconds(50), ct), TimeSpan.FromMilliseconds(100)))
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        using var response = await client.SendAsync(Search(RateLimitRetryPolicy.Import()));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(8, stub.Bodies.Count);
    }

    [Fact]
    public async Task AttemptBeyondTheTimeout_ThrowsHttpRequestExceptionWrappingTimeout()
    {
        using var client = new HttpClient(new RateLimitRetryHandler(
            new HangingHandler(), attemptTimeout: TimeSpan.FromMilliseconds(50)))
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(Search()));

        Assert.IsType<TimeoutException>(ex.InnerException);
    }

    [Fact]
    public async Task CallerCancellation_StillThrowsOperationCanceled()
    {
        using var client = new HttpClient(new RateLimitRetryHandler(new HangingHandler()))
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(Search(), cts.Token));
    }
}
