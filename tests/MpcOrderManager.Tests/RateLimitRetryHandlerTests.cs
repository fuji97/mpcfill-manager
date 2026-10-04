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

    private static HttpResponseMessage TooManyRequests(TimeSpan retryAfter)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter);
        return response;
    }

    private static HttpClient Client(StubHandler stub) => new(new RateLimitRetryHandler(stub, TimeSpan.Zero));

    [Fact]
    public async Task Throttled_RequestIsResentWithTheSameBody()
    {
        var stub = new StubHandler(n => n == 1
            ? TooManyRequests(TimeSpan.Zero)
            : new HttpResponseMessage(HttpStatusCode.OK));
        using var client = Client(stub);

        using var response = await client.PostAsJsonAsync("https://example.test/search", new { query = "forest" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.Bodies.Count);
        Assert.Equal(stub.Bodies[0], stub.Bodies[1]);
        Assert.Contains("forest", stub.Bodies[1]);
    }

    [Fact]
    public async Task RetryAfterZero_StillWaitsForTheMinimumDelay()
    {
        var stub = new StubHandler(n => n == 1
            ? TooManyRequests(TimeSpan.Zero)
            : new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(new RateLimitRetryHandler(stub, TimeSpan.FromMilliseconds(300)));

        var started = DateTime.UtcNow;
        using var response = await client.PostAsJsonAsync("https://example.test/search", new { query = "forest" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public async Task PersistentThrottling_GivesUpAfterMaxRetries()
    {
        var stub = new StubHandler(_ => TooManyRequests(TimeSpan.Zero));
        using var client = Client(stub);

        using var response = await client.PostAsJsonAsync("https://example.test/search", new { query = "forest" });

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(RateLimitRetryHandler.MaxRetries + 1, stub.Bodies.Count);
    }

    [Fact]
    public async Task RetryAfterBeyondTheCap_FailsImmediately()
    {
        var stub = new StubHandler(_ => TooManyRequests(TimeSpan.FromSeconds(120)));
        using var client = Client(stub);

        using var response = await client.PostAsJsonAsync("https://example.test/search", new { query = "forest" });

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Single(stub.Bodies);
    }
}
