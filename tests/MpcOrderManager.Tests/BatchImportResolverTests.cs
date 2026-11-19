using System.Net;
using System.Net.Http.Json;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class BatchImportResolverTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Body)> Requests { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage>? Respond { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            lock (Requests)
            {
                Requests.Add((request.Method, request.RequestUri!.AbsolutePath, body));
            }

            return Respond?.Invoke(request)
                ?? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { }) };
        }
    }

    private static MpcFillApiClient MakeClient(FakeHandler handler) => new(new HttpClient(handler));

    private static HttpResponseMessage Json(object payload) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(payload) };

    private static HttpResponseMessage SourcesResponse() => Json(new
    {
        results = new Dictionary<string, object>
        {
            ["source-a"] = new { pk = 1, key = "source-a", name = "A", sourceType = "Google Drive", externalLink = "", description = "" },
        },
    });

    private static HttpResponseMessage EditorSearchResponse(string query, string cardType, params string[] ids) => Json(new
    {
        results = new Dictionary<string, Dictionary<string, List<string>>>
        {
            [query] = new() { [cardType] = ids.ToList() },
        },
    });

    [Fact]
    public async Task ResolveAsync_AllPinnedIds_FiresNoSearchCalls()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        using var client = MakeClient(handler);
        var resolver = new BatchImportResolver(client);

        var lines = new[]
        {
            new PendingImportLine(1, "island", "front-id-1", null, null, "CARD", 1),
        };

        var result = await resolver.ResolveAsync(lines, SearchFilters.Default, "batch");

        var resolved = Assert.Single(result.Resolved);
        Assert.Equal("front-id-1", resolved.Slot.FrontId);
        Assert.Empty(result.Unresolved);
        Assert.DoesNotContain(handler.Requests, r => r.Path == "/2/editorSearch/");
    }

    [Fact]
    public async Task ResolveAsync_MixedPinnedAndSearch_ResolvesBoth()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => EditorSearchResponse("goblin", "CARD", "searched-id"),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        using var client = MakeClient(handler);
        var resolver = new BatchImportResolver(client);

        var lines = new[]
        {
            new PendingImportLine(1, "island", "pinned-id", null, null, "CARD", 1),
            new PendingImportLine(1, "goblin", null, null, null, "CARD", 2),
        };

        var result = await resolver.ResolveAsync(lines, SearchFilters.Default, "batch");

        Assert.Equal(2, result.Resolved.Count);
        Assert.Contains(result.Resolved, r => r.Slot.FrontId == "pinned-id");
        Assert.Contains(result.Resolved, r => r.Slot.FrontId == "searched-id");
        Assert.Empty(result.Unresolved);
    }

    [Fact]
    public async Task ResolveAsync_ZeroResults_ProducesUnresolvedLine()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => Json(new { results = new Dictionary<string, Dictionary<string, List<string>>>() }),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        using var client = MakeClient(handler);
        var resolver = new BatchImportResolver(client);

        var lines = new[]
        {
            new PendingImportLine(1, "nonexistent card", null, null, null, "CARD", 1),
        };

        var result = await resolver.ResolveAsync(lines, SearchFilters.Default, "batch");

        Assert.Empty(result.Resolved);
        var unresolved = Assert.Single(result.Unresolved);
        Assert.Equal("nonexistent card", unresolved.Source.FrontQuery);
    }

    [Fact]
    public async Task ResolveAsync_DuplicateQueryAcrossExpandedQuantity_SearchesOnceProducesManySlots()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => EditorSearchResponse("Lightning Bolt", "CARD", "bolt-id"),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        using var client = MakeClient(handler);
        var resolver = new BatchImportResolver(client);

        var lines = new[]
        {
            new PendingImportLine(20, "Lightning Bolt", null, null, null, "CARD", 1),
        };

        var result = await resolver.ResolveAsync(lines, SearchFilters.Default, "batch");

        Assert.Equal(20, result.Resolved.Count);
        Assert.All(result.Resolved, r => Assert.Equal("bolt-id", r.Slot.FrontId));
        Assert.Single(handler.Requests, r => r.Path == "/2/editorSearch/");
    }

    [Fact]
    public async Task ResolveAsync_Cancellation_ThrowsOperationCanceled()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => EditorSearchResponse("island", "CARD", "id"),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        using var client = MakeClient(handler);
        var resolver = new BatchImportResolver(client);

        var lines = new[] { new PendingImportLine(1, "island", null, null, null, "CARD", 1) };

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => resolver.ResolveAsync(lines, SearchFilters.Default, "batch", cancellationToken: cts.Token));
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Reports { get; } = [];

        public void Report(T value) => Reports.Add(value);
    }

    /// <summary>Answers every query in the request body with one id, "{cardType}:{query}".</summary>
    private static HttpResponseMessage EchoSearch(string body)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        var results = new Dictionary<string, Dictionary<string, List<string>>>();
        foreach (var q in doc.RootElement.GetProperty("queries").EnumerateArray())
        {
            var query = q.GetProperty("query").GetString()!;
            var cardType = q.GetProperty("cardType").GetString()!;
            if (!results.TryGetValue(query, out var byType))
                results[query] = byType = new();
            byType[cardType] = [$"{cardType}:{query}"];
        }

        return Json(new { results });
    }

    [Fact]
    public async Task ResolveAsync_ManyDistinctNames_ResolveEachLineFromChunkedPosts()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => EchoSearch(handler.Requests[^1].Body!),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };
        using var client = MakeClient(handler);
        var lines = Enumerable.Range(0, 60)
            .Select(i => new PendingImportLine(1, $"card {i}", null, null, null, i % 2 == 0 ? "CARD" : "TOKEN", i + 1))
            .Append(new PendingImportLine(1, "card 0", null, "back", null, "CARD", 61))
            .ToList();

        var result = await new BatchImportResolver(client).ResolveAsync(lines, SearchFilters.Default, "batch");

        Assert.Empty(result.Unresolved);
        Assert.All(result.Resolved, r => Assert.Equal($"{r.Source.CardType}:{r.Source.FrontQuery}", r.Slot.FrontId));
        Assert.Equal("CARD:back", result.Resolved[^1].Slot.BackId);
        Assert.Equal(2, handler.Requests.Count(r => r.Path == "/2/editorSearch/"));
    }

    [Fact]
    public async Task ResolveAsync_LongRetryAfter_IsWaitedOutAndReported()
    {
        var searches = 0;
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" when ++searches == 1 => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(45)) },
            },
            "/2/editorSearch/" => EditorSearchResponse("island", "CARD", "island-id"),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };
        // The default policy hands a 45 s Retry-After straight back; import must wait it out.
        using var client = new MpcFillApiClient(new HttpClient(
            new RateLimitRetryHandler(handler, TimeSpan.Zero, (_, _) => Task.CompletedTask)));
        var waits = new RecordingProgress<TimeSpan>();

        var result = await new BatchImportResolver(client).ResolveAsync(
            [new PendingImportLine(1, "island", null, null, null, "CARD", 1)],
            SearchFilters.Default,
            "batch",
            rateLimitWait: waits);

        Assert.Equal("island-id", Assert.Single(result.Resolved).Slot.FrontId);
        Assert.Equal(TimeSpan.FromSeconds(45), Assert.Single(waits.Reports));
    }
}
