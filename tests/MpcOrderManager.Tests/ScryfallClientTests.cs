using System.Net;
using System.Text;
using System.Text.Json;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class ScryfallClientTests : IDisposable
{
    private const string SolRingId = "0afa0e33-4804-4b00-b625-c2d6b61090fc";
    private const string DelverId = "28059d09-2c7d-4c61-af55-8942107a7c1f";

    /// <summary>Trimmed from a real <c>/cards/search?q=sol+ring</c> response.</summary>
    private const string SolRingJson = """
        {"object":"card","id":"0afa0e33-4804-4b00-b625-c2d6b61090fc","oracle_id":"6ad8011d-3471-4369-9d68-b264cc027487",
         "name":"Sol Ring","layout":"normal","mana_cost":"{1}","type_line":"Artifact",
         "oracle_text":"{T}: Add {C}{C}.","set":"c21","set_name":"Commander 2021","collector_number":"263",
         "rarity":"uncommon","artist":"Mike Bierek","scryfall_uri":"https://scryfall.com/card/c21/263/sol-ring",
         "image_uris":{"small":"https://cards.scryfall.io/small/front/0/a/x.jpg","normal":"https://cards.scryfall.io/normal/front/0/a/x.jpg",
                       "large":"https://cards.scryfall.io/large/front/0/a/x.jpg","png":"https://cards.scryfall.io/png/front/0/a/x.png"}}
        """;

    /// <summary>Trimmed from a real transform DFC: no top-level image_uris, faces carry them.</summary>
    private const string DelverJson = """
        {"object":"card","id":"28059d09-2c7d-4c61-af55-8942107a7c1f","name":"Delver of Secrets // Insectile Aberration",
         "layout":"transform","set":"isd","collector_number":"51","rarity":"common",
         "card_faces":[
           {"object":"card_face","name":"Delver of Secrets","mana_cost":"{U}","type_line":"Creature — Human Wizard",
            "oracle_text":"At the beginning of your upkeep, look at the top card of your library.","power":"1","toughness":"1",
            "image_uris":{"normal":"https://cards.scryfall.io/normal/front/2/8/d.jpg","png":"https://cards.scryfall.io/png/front/2/8/d.png"}},
           {"object":"card_face","name":"Insectile Aberration","mana_cost":"","type_line":"Creature — Human Insect",
            "oracle_text":"Flying","power":"3","toughness":"2",
            "image_uris":{"normal":"https://cards.scryfall.io/normal/back/2/8/d.jpg","png":"https://cards.scryfall.io/png/back/2/8/d.png"}}]}
        """;

    private const string NotFoundJson = """
        {"object":"error","code":"not_found","status":404,"details":"No cards found matching your query."}
        """;

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, body));
            return respond(request, body);
        }
    }

    private readonly ManualClock _clock = new();
    private readonly List<TimeSpan> _waits = [];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "scryfall-client-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (DirectoryNotFoundException) { }
        catch (IOException) { /* A leaked temp directory must not fail the suite. */ }
        GC.SuppressFinalize(this);
    }

    private ScryfallClient Client(RecordingHandler handler) =>
        new(handler, _clock, (wait, _) =>
        {
            _waits.Add(wait);
            _clock.Now += wait;
            return Task.CompletedTask;
        });

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Page(bool hasMore, string? nextPage, params string[] cards) =>
        $$"""{"object":"list","total_cards":2,"has_more":{{(hasMore ? "true" : "false")}},{{(nextPage is null ? "" : $"\"next_page\":\"{nextPage}\",")}}"data":[{{string.Join(",", cards)}}]}""";

    [Fact]
    public async Task Search_ParsesPage_AndFollowsNextPageUntilExhausted()
    {
        const string next = "https://api.scryfall.com/cards/search?format=json&page=2&q=sol+ring&unique=cards";
        var handler = new RecordingHandler((request, _) => request.RequestUri!.Query.Contains("page=2")
            ? Json(Page(false, null, DelverJson))
            : Json(Page(true, next, SolRingJson)));
        using var client = Client(handler);

        var first = await client.SearchAsync("sol ring");
        var second = await client.GetNextPageAsync(first);
        var third = await client.GetNextPageAsync(second);

        Assert.Equal("https://api.scryfall.com/cards/search?q=sol%20ring&unique=cards", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
        Assert.True(first.HasMore);
        var solRing = Assert.Single(first.Data);
        Assert.Equal((SolRingId, "Sol Ring", "Commander 2021", "263", "uncommon", "Mike Bierek"),
            (solRing.Id, solRing.Name, solRing.SetName, solRing.CollectorNumber, solRing.Rarity, solRing.Artist));
        Assert.Equal("https://cards.scryfall.io/png/front/0/a/x.png", solRing.FrontImageUris?.Png);
        Assert.Equal(next, handler.Requests[1].Request.RequestUri!.AbsoluteUri);
        Assert.Equal(DelverId, Assert.Single(second.Data).Id);
        Assert.Empty(third.Data);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Search_NoMatches404_IsAnEmptyPage()
    {
        using var client = Client(new RecordingHandler((_, _) => Json(NotFoundJson, HttpStatusCode.NotFound)));

        var page = await client.SearchAsync("xyzzy");

        Assert.Empty(page.Data);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task Search_Prints_RequestsEveryPrintingNewestFirst()
    {
        var handler = new RecordingHandler((_, _) => Json(Page(false, null, SolRingJson)));
        using var client = Client(handler);

        await client.SearchAsync("oracleid:6ad8011d-3471-4369-9d68-b264cc027487", ScryfallUnique.Prints);

        Assert.EndsWith("&unique=prints&order=released&dir=desc", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task NextPage_OutsideTheApi_IsRejected()
    {
        var handler = new RecordingHandler((_, _) => Json(Page(true, "https://evil.example/cards", SolRingJson)));
        using var client = Client(handler);

        var first = await client.SearchAsync("sol ring");

        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetNextPageAsync(first));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task NamedFuzzy_UnknownOrAmbiguous404_IsNull()
    {
        var handler = new RecordingHandler((_, _) => Json(NotFoundJson, HttpStatusCode.NotFound));
        using var client = Client(handler);

        Assert.Null(await client.GetNamedFuzzyAsync("jace"));
        Assert.Equal("https://api.scryfall.com/cards/named?fuzzy=jace", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Card_DoubleFaced_TakesFrontFaceImageAndName()
    {
        var handler = new RecordingHandler((_, _) => Json(DelverJson));
        using var client = Client(handler);

        var card = await client.GetCardAsync(DelverId.ToUpperInvariant());

        Assert.Equal($"https://api.scryfall.com/cards/{DelverId}", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
        Assert.NotNull(card);
        Assert.Null(card.ImageUris);
        Assert.Equal("https://cards.scryfall.io/png/front/2/8/d.png", card.FrontImageUris?.Png);
        Assert.Equal("Delver of Secrets", card.FrontFaceName);
        Assert.Equal(["1", "3"], card.CardFaces!.Select(face => face.Power!));
    }

    [Fact]
    public async Task Card_InvalidId_IsRejectedWithoutARequest()
    {
        var handler = new RecordingHandler((_, _) => Json(SolRingJson));
        using var client = Client(handler);

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetCardAsync("../sets"));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Collection_MatchesByIdentity_AndOmitsNotFound()
    {
        // Scryfall's data skips not_found entries, so positions do not line up with the request.
        var handler = new RecordingHandler((_, _) => Json($$"""
            {"object":"list","not_found":[{"name":"Not A Card"}],"data":[{{DelverJson}},{{SolRingJson}}]}
            """));
        using var client = Client(handler);
        var byName = ScryfallIdentifier.ByName("sol ring");
        var missing = ScryfallIdentifier.ByName("Not A Card");
        var byPrinting = ScryfallIdentifier.ByPrinting("C21", "263");
        var byFaceName = ScryfallIdentifier.ByName("Delver of Secrets");

        var found = await client.GetCollectionAsync([byName, missing, byPrinting, byFaceName]);

        Assert.Equal(3, found.Count);
        Assert.Equal(SolRingId, found[byName].Id);
        Assert.Equal(SolRingId, found[byPrinting].Id);
        Assert.Equal(DelverId, found[byFaceName].Id);
        Assert.False(found.ContainsKey(missing));
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Request.Method);
        Assert.Equal("https://api.scryfall.com/cards/collection", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
        Assert.Equal(
            """{"identifiers":[{"name":"sol ring"},{"name":"Not A Card"},{"set":"c21","collector_number":"263"},{"name":"Delver of Secrets"}]}""",
            handler.Requests[0].Body);
    }

    [Fact]
    public async Task Collection_SendsAtMost75IdentifiersPerRequest_AfterDeduplication()
    {
        var handler = new RecordingHandler((_, _) => Json("""{"object":"list","not_found":[],"data":[]}"""));
        using var client = Client(handler);
        var names = Enumerable.Range(0, 160).Select(i => ScryfallIdentifier.ByName($"card {i}"));

        await client.GetCollectionAsync(names.Concat(names));

        Assert.Equal(
            [75, 75, 10],
            handler.Requests.Select(r => JsonDocument.Parse(r.Body!).RootElement.GetProperty("identifiers").GetArrayLength()));
    }

    [Fact]
    public async Task EveryApiRequest_SendsUserAgentWithVersion_AndAcceptJson()
    {
        var handler = new RecordingHandler((_, _) => Json(SolRingJson));
        using var client = Client(handler);

        await client.GetCardAsync(SolRingId);

        var request = handler.Requests[0].Request;
        Assert.Matches(@"^MpcOrderManager/\d+\.\d+\.\d+$", request.Headers.UserAgent.ToString());
        Assert.Equal("application/json", Assert.Single(request.Headers.Accept).MediaType);
    }

    [Fact]
    public async Task Requests_ArePacedPerScryfallLimit()
    {
        var handler = new RecordingHandler((request, _) =>
            request.RequestUri!.AbsolutePath.StartsWith("/cards/search") ? Json(Page(false, null)) : Json(SolRingJson));
        using var client = Client(handler);

        await client.SearchAsync("a");
        await client.SearchAsync("b");    // 2 req/s endpoint: waits 500 ms
        await client.GetCardAsync(SolRingId);  // separate 10 req/s budget: no wait
        await client.GetCardAsync(SolRingId);  // waits 100 ms

        Assert.Equal([TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(100)], _waits);
    }

    [Fact]
    public async Task TooManyRequests_WithoutRetryAfter_WaitsOutThe30SecondBlock()
    {
        var calls = 0;
        var handler = new RecordingHandler((_, _) => calls++ == 0
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            : Json(SolRingJson));
        using var client = Client(handler);

        var card = await client.GetCardAsync(SolRingId);

        Assert.Equal(SolRingId, card?.Id);
        Assert.Equal([TimeSpan.FromSeconds(30)], _waits);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task DownloadFrontPng_WritesIdNamedFile_AndReusesIt()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var handler = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) });
        using var client = Client(handler);
        var card = JsonSerializer.Deserialize<ScryfallCard>(DelverJson)!;

        var path = await client.DownloadFrontPngAsync(card, _root);
        var again = await client.DownloadFrontPngAsync(card, _root);

        Assert.Equal(Path.Combine(_root, DelverId + ".png"), path);
        Assert.Equal(path, again);
        Assert.Equal(png, await File.ReadAllBytesAsync(path));
        Assert.Equal("https://cards.scryfall.io/png/front/2/8/d.png", Assert.Single(handler.Requests).Request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task GetImageBytes_ReturnsCdnBytes_AndRejectsOtherHosts()
    {
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF };
        var handler = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(jpg) });
        using var client = Client(handler);

        Assert.Equal(jpg, await client.GetImageBytesAsync("https://cards.scryfall.io/normal/front/0/a/x.jpg"));
        Assert.Single(handler.Requests);

        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetImageBytesAsync("https://evil.example/x.jpg"));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetImageBytesAsync("https://notscryfall.io/x.jpg"));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetImageBytesAsync("http://cards.scryfall.io/x.jpg"));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("Sol Ring.png", "Sol Ring")]
    [InlineData("Sol Ring (Dom).png", "Sol Ring")]
    [InlineData("Sol Ring (Dom) [Borderless].JPG", "Sol Ring")]
    [InlineData("  Island [ZEN] (2)  ", "Island")]
    [InlineData("Jace, the Mind Sculptor.jpeg", "Jace, the Mind Sculptor")]
    [InlineData("Delver of Secrets // Insectile Aberration", "Delver of Secrets // Insectile Aberration")]
    [InlineData("Ach! Hans, Run!", "Ach! Hans, Run!")]
    [InlineData("Sol Ring (Dom) - alt.png", "Sol Ring (Dom) - alt")]
    public void LookupName_StripsExtensionAndTrailingBracketGroups(string input, string expected)
    {
        Assert.Equal(expected, ScryfallClient.LookupName(input));
    }
}
