using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class MpcFillApiClientTests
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

            Requests.Add((request.Method, request.RequestUri!.AbsolutePath, body));

            return Respond?.Invoke(request)
                ?? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { }),
                };
        }
    }

    private static MpcFillApiClient MakeClient(FakeHandler handler) =>
        new(new HttpClient(handler));

    private static HttpResponseMessage Json(object payload) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(payload) };

    private static HttpResponseMessage SourcesResponse() => Json(new
    {
        results = new Dictionary<string, object>
        {
            ["source-a"] = new { pk = 1, key = "source-a", name = "A", sourceType = "Google Drive", externalLink = "", description = "" },
            ["source-b"] = new { pk = 2, key = "source-b", name = "B", sourceType = "Google Drive", externalLink = "", description = "" },
        },
    });

    [Fact]
    public async Task SearchAsync_SendsCorrectRequestShape()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            // Real API keys the response by the literal query text, then by card type.
            "/2/editorSearch/" => Json(new
            {
                results = new Dictionary<string, Dictionary<string, List<string>>>
                {
                    ["Lightning Bolt"] = new() { ["CARD"] = ["id1", "id2"] },
                },
            }),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        using var client = MakeClient(handler);
        var result = await client.SearchAsync("Lightning Bolt");

        Assert.Equal(["id1", "id2"], result);

        var searchRequest = handler.Requests.Single(r => r.Path == "/2/editorSearch/");
        Assert.Equal(HttpMethod.Post, searchRequest.Method);

        using var doc = JsonDocument.Parse(searchRequest.Body!);
        var root = doc.RootElement;

        // The real API rejects a dict-keyed "queries" (400 "Input should be a valid list") —
        // it must be a plain array of query objects.
        var queries = root.GetProperty("queries");
        Assert.Equal(JsonValueKind.Array, queries.ValueKind);
        Assert.Equal("Lightning Bolt", queries[0].GetProperty("query").GetString());
        Assert.Equal("CARD", queries[0].GetProperty("cardType").GetString());
        Assert.True(root.TryGetProperty("searchSettings", out _));
        Assert.Equal(0, root.GetProperty("searchSettings").GetProperty("filterSettings").GetProperty("minimumDPI").GetInt32());
        Assert.Equal(1500, root.GetProperty("searchSettings").GetProperty("filterSettings").GetProperty("maximumDPI").GetInt32());

        // Sources must be forwarded as real [pk, true] pairs — searching with an empty
        // sources list silently returns zero results from every source.
        var sources = root.GetProperty("searchSettings").GetProperty("sourceSettings").GetProperty("sources");
        Assert.Equal(2, sources.GetArrayLength());
    }

    [Fact]
    public async Task SearchAsync_EmptyResultsKey_ReturnsEmptyList()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => Json(new { results = new Dictionary<string, Dictionary<string, List<string>>>() }),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        using var client = MakeClient(handler);
        var result = await client.SearchAsync("Nonexistent Card");

        Assert.Empty(result);
    }

    [Fact]
    public async Task GetCardbacksAsync_ParsesFlatList()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/cardbacks/" => Json(new { cardbacks = new List<string> { "back1", "back2", "back3" } }),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        using var client = MakeClient(handler);
        var result = await client.GetCardbacksAsync();

        Assert.Equal(["back1", "back2", "back3"], result);

        var cardbacksRequest = handler.Requests.Single(r => r.Path == "/2/cardbacks/");
        Assert.Equal(HttpMethod.Post, cardbacksRequest.Method);

        using var doc = JsonDocument.Parse(cardbacksRequest.Body!);
        Assert.True(doc.RootElement.TryGetProperty("searchSettings", out _));
    }

    [Fact]
    public async Task SourceSettings_IsFetchedOnceAndCached()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => Json(new
            {
                results = new Dictionary<string, Dictionary<string, List<string>>>
                {
                    ["Card One"] = new() { ["CARD"] = ["id1"] },
                },
            }),
            "/2/cardbacks/" => Json(new { cardbacks = new List<string> { "back1" } }),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        using var client = MakeClient(handler);
        await client.SearchAsync("Card One");
        await client.GetCardbacksAsync();

        Assert.Single(handler.Requests, r => r.Path == "/2/sources/");
    }
}
