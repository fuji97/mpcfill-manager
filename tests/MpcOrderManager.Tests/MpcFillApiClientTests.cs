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
    public async Task SearchAsync_MultipleCardTypes_SendsOneRequestAndMergesInTypeOrder()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => Json(new
            {
                results = new Dictionary<string, Dictionary<string, List<string>>>
                {
                    ["Forest"] = new() { ["TOKEN"] = ["t1", "c1"], ["CARD"] = ["c1", "c2"] },
                },
            }),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        using var client = MakeClient(handler);
        var result = await client.SearchAsync("Forest", ["CARD", "TOKEN"]);

        Assert.Equal(["c1", "c2", "t1"], result);

        var searchRequest = handler.Requests.Single(r => r.Path == "/2/editorSearch/");
        using var doc = JsonDocument.Parse(searchRequest.Body!);
        var queries = doc.RootElement.GetProperty("queries");
        Assert.Equal(2, queries.GetArrayLength());
        Assert.Equal("Forest", queries[0].GetProperty("query").GetString());
        Assert.Equal("CARD", queries[0].GetProperty("cardType").GetString());
        Assert.Equal("Forest", queries[1].GetProperty("query").GetString());
        Assert.Equal("TOKEN", queries[1].GetProperty("cardType").GetString());
    }

    [Fact]
    public async Task SearchAsync_NoCardTypes_MakesNoRequest()
    {
        var handler = new FakeHandler();
        using var client = MakeClient(handler);

        var result = await client.SearchAsync("Forest", []);

        Assert.Empty(result);
        Assert.DoesNotContain(handler.Requests, r => r.Path == "/2/editorSearch/");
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
    public async Task SearchAsync_WithFilters_ForwardsEveryFilterField()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => Json(new
            {
                results = new Dictionary<string, Dictionary<string, List<string>>>
                {
                    ["Goblin"] = new() { ["TOKEN"] = ["tok1"] },
                },
            }),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };

        var filters = new SearchFilters
        {
            AllowedCardTypes = ["TOKEN"],
            MinimumDpi = 300,
            MaximumDpi = 600,
            MaximumSize = 10,
            Languages = ["DE"],
            IncludesTags = ["extended"],
            ExcludesTags = ["nsfw"],
            FuzzySearch = true,
            FilterCardbacks = true,
            ActiveSourcePks = [1],
        };

        using var client = MakeClient(handler);
        var result = await client.SearchAsync("Goblin", "TOKEN", filters);

        Assert.Equal(["tok1"], result);

        var searchRequest = handler.Requests.Single(r => r.Path == "/2/editorSearch/");
        using var doc = JsonDocument.Parse(searchRequest.Body!);
        var settings = doc.RootElement.GetProperty("searchSettings");

        var filterSettings = settings.GetProperty("filterSettings");
        Assert.Equal(300, filterSettings.GetProperty("minimumDPI").GetInt32());
        Assert.Equal(600, filterSettings.GetProperty("maximumDPI").GetInt32());
        Assert.Equal(10, filterSettings.GetProperty("maximumSize").GetInt32());
        Assert.Equal("DE", filterSettings.GetProperty("languages")[0].GetString());
        Assert.Equal("extended", filterSettings.GetProperty("includesTags")[0].GetString());
        Assert.Equal("nsfw", filterSettings.GetProperty("excludesTags")[0].GetString());

        var typeSettings = settings.GetProperty("searchTypeSettings");
        Assert.True(typeSettings.GetProperty("fuzzySearch").GetBoolean());
        Assert.True(typeSettings.GetProperty("filterCardbacks").GetBoolean());

        // Only pk 1 should be active; pk 2 must still be present but marked inactive.
        var sources = settings.GetProperty("sourceSettings").GetProperty("sources");
        Assert.Equal(2, sources.GetArrayLength());
        var activeFlags = sources.EnumerateArray()
            .ToDictionary(s => s[0].GetInt32(), s => s[1].GetBoolean());
        Assert.True(activeFlags[1]);
        Assert.False(activeFlags[2]);
    }

    [Fact]
    public async Task GetSourcesAsync_ReturnsNameAndSourceType()
    {
        var handler = new FakeHandler { Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        }};

        using var client = MakeClient(handler);
        var sources = await client.GetSourcesAsync();

        Assert.Equal(2, sources.Count);
        Assert.Contains(sources, s => s.Pk == 1 && s.Name == "A" && s.SourceType == "Google Drive");
        Assert.Contains(sources, s => s.Pk == 2 && s.Name == "B" && s.SourceType == "Google Drive");
    }

    [Fact]
    public async Task LookupAsync_DeserializesSourceIdAndTags()
    {
        var handler = new FakeHandler { Respond = req => Json(new
        {
            results = new Dictionary<string, object>
            {
                ["id"] = new { identifier = "id", sourceId = 17, tags = new[] { "Borderless", "Modern" } },
            },
        }) };
        using var client = MakeClient(handler);

        var result = await client.LookupAsync(["id"]);

        var info = result.Found["id"];
        Assert.Equal(17, info.SourceId);
        Assert.Equal(["Borderless", "Modern"], info.Tags);
    }

    [Fact]
    public async Task GetTagsAsync_ReturnsTheApiTagTree()
    {
        var handler = new FakeHandler { Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/tags/" => Json(new
            {
                tags = new[]
                {
                    new
                    {
                        name = "Frame",
                        children = new[]
                        {
                            new { name = "Borderless", children = new[] { new { name = "Post-2023 Borderless", children = Array.Empty<object>() } } },
                        },
                    },
                },
            }),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        }};

        using var client = MakeClient(handler);
        var tags = await client.GetTagsAsync();

        var frame = Assert.Single(tags);
        Assert.Equal("Frame", frame.Name);
        Assert.Equal("Borderless", Assert.Single(frame.Children).Name);
        Assert.Equal("Post-2023 Borderless", Assert.Single(frame.Children[0].Children).Name);
    }

    [Fact]
    public async Task GetTagsAsync_UnrecognisedEndpoint_ReturnsEmptyInsteadOfThrowing()
    {
        var handler = new FakeHandler { Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/tags/" => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        }};

        using var client = MakeClient(handler);
        var tags = await client.GetTagsAsync();

        Assert.Empty(tags);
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

    [Fact]
    public async Task Tags_AreFetchedOnceAndCached()
    {
        var handler = new FakeHandler
        {
            Respond = req => req.RequestUri!.AbsolutePath switch
            {
                "/2/tags/" => Json(new
                {
                    tags = new[] { new { name = "Frame", children = Array.Empty<object>() } },
                }),
                _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
            },
        };

        using var client = MakeClient(handler);

        await client.GetTagsAsync();
        await client.GetTagsAsync();

        Assert.Single(handler.Requests, request => request.Path == "/2/tags/");
    }

    [Fact]
    public async Task Tags_FailedWarmupCanBeRetried()
    {
        var attempts = 0;
        var handler = new FakeHandler
        {
            Respond = req => req.RequestUri!.AbsolutePath switch
            {
                "/2/tags/" when ++attempts == 1 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                "/2/tags/" => Json(new
                {
                    tags = new[] { new { name = "Frame", children = Array.Empty<object>() } },
                }),
                _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
            },
        };

        using var client = MakeClient(handler);

        Assert.Empty(await client.GetTagsAsync());
        Assert.Single(await client.GetTagsAsync());
        Assert.Equal(2, handler.Requests.Count(request => request.Path == "/2/tags/"));
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Reports { get; } = [];

        public void Report(T value) => Reports.Add(value);
    }

    /// <summary>Answers every query in the request body with one id, "{cardType}:{query}".</summary>
    private static HttpResponseMessage EchoSearch(string body)
    {
        using var doc = JsonDocument.Parse(body);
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

    private static int QueryCount(string body)
    {
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("queries").GetArrayLength();
    }

    [Fact]
    public async Task SearchManyAsync_SendsFiftyDistinctQueriesPerPost()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => EchoSearch(handler.Requests[^1].Body!),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };
        using var client = MakeClient(handler);
        var names = Enumerable.Range(0, 120).Select(i => ($"card {i}", "CARD")).ToList();
        var progress = new RecordingProgress<(int Done, int Total)>();

        var results = await client.SearchManyAsync([.. names, names[0]], progress: progress);

        Assert.Equal(
            [50, 50, 20],
            handler.Requests.Where(r => r.Path == "/2/editorSearch/").Select(r => QueryCount(r.Body!)));
        Assert.Equal(120, results.Count);
        Assert.All(names, key => Assert.Equal(["CARD:" + key.Item1], results[key]));
        Assert.Equal([(50, 120), (100, 120), (120, 120)], progress.Reports);
    }

    [Fact]
    public async Task SearchManyAsync_KeysResultsByQueryTextThenCardType()
    {
        var handler = new FakeHandler();
        handler.Respond = req => req.RequestUri!.AbsolutePath switch
        {
            "/2/sources/" => SourcesResponse(),
            "/2/editorSearch/" => Json(new
            {
                results = new Dictionary<string, Dictionary<string, List<string>>>
                {
                    ["Island"] = new() { ["CARD"] = ["island-card"] },
                    ["Goblin"] = new() { ["TOKEN"] = ["goblin-token"] },
                },
            }),
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestUri}"),
        };
        using var client = MakeClient(handler);

        var results = await client.SearchManyAsync([("Island", "CARD"), ("Island", "TOKEN"), ("Goblin", "TOKEN")]);

        Assert.Equal(["island-card"], results[("Island", "CARD")]);
        Assert.Empty(results[("Island", "TOKEN")]);
        Assert.Equal(["goblin-token"], results[("Goblin", "TOKEN")]);
        Assert.Single(handler.Requests, r => r.Path == "/2/editorSearch/");
    }
}
