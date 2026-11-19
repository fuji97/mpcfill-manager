using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class DeckSiteImporterTests
{
    [Theory]
    [InlineData("https://archidekt.com/decks/1234567/some-deck-name", DeckSite.Archidekt, "1234567")]
    [InlineData("https://archidekt.com/decks/1234567", DeckSite.Archidekt, "1234567")]
    [InlineData("https://scryfall.com/@someuser/decks/abcd-1234", DeckSite.Scryfall, "abcd-1234")]
    [InlineData("https://scryfall.com/decks/abcd-1234", DeckSite.Scryfall, "abcd-1234")]
    [InlineData("https://cubecobra.com/cube/overview/mycube", DeckSite.CubeCobra, "mycube")]
    [InlineData("https://cubecobra.com/cube/list/mycube", DeckSite.CubeCobra, "mycube")]
    [InlineData("https://tappedout.net/mtg-decks/some-deck-name/", DeckSite.TappedOut, "/mtg-decks/some-deck-name/")]
    [InlineData("https://www.moxfield.com/decks/abc123", DeckSite.Moxfield, "abc123")]
    public void Match_RecognisedDeckUrls_ExtractsSiteAndId(string url, DeckSite expectedSite, string expectedId)
    {
        var match = DeckSiteImporter.Match(url);

        Assert.NotNull(match);
        Assert.Equal(expectedSite, match!.Site);
        Assert.Equal(expectedId, match.DeckId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("https://example.com/some/page")]
    [InlineData("https://drive.google.com/file/d/abc123/view")]
    public void Match_UnrecognisedUrl_ReturnsNull(string url)
    {
        Assert.Null(DeckSiteImporter.Match(url));
    }

    [Fact]
    public async Task FetchAsync_Moxfield_UsesV3ApiAndImportsCommandersAndMainboard()
    {
        const string json = """
            {
              "boards": {
                "commanders": { "cards": {
                  "commander-id": { "quantity": 1, "card": { "name": "Atraxa, Praetors' Voice" } }
                } },
                "mainboard": { "cards": {
                  "sol-ring-id": { "quantity": 1, "card": { "name": "Sol Ring" } },
                  "island-id": { "quantity": 3, "card": { "name": "Island" } }
                } },
                "sideboard": { "cards": {
                  "side-id": { "quantity": 1, "card": { "name": "Negate" } }
                } }
              }
            }
            """;
        var handler = new StubHttpHandler(json);
        using var http = new HttpClient(handler);

        var result = await DeckSiteImporter.FetchAsync(http, new DeckSiteMatch(DeckSite.Moxfield, "abc123"));

        Assert.Equal("https://api2.moxfield.com/v3/decks/all/abc123", handler.RequestUri?.ToString());
        Assert.Equal("Moxfield", result.SiteName);
        Assert.Equal(["Atraxa, Praetors' Voice", "Sol Ring", "Island"], result.Lines.Select(l => l.FrontQuery));
        Assert.Equal([1, 1, 3], result.Lines.Select(l => l.Quantity));
    }

    [Fact]
    public async Task FetchAsync_Moxfield_ReadsScryfallPrintingDefensively()
    {
        // Moxfield's field names are unverified (#34): accept scryfall_id, scryfallId, or set + cn.
        const string json = """
            { "boards": { "mainboard": { "cards": {
              "a": { "quantity": 1, "card": { "name": "Sol Ring", "scryfall_id": "0afa0e33-4804-4b00-b625-c2d6b61090fc", "set": "c21", "cn": "263" } },
              "b": { "quantity": 1, "card": { "name": "Arcane Signet", "scryfallId": "f9c4dbb3-07ee-4a2c-8d5a-0c3a4b9a2b11" } },
              "c": { "quantity": 2, "card": { "name": "Command Tower", "set": "cmr", "collector_number": "350" } },
              "d": { "quantity": 1, "card": { "name": "Island", "set": "znr" } }
            } } } }
            """;
        using var http = new HttpClient(new StubHttpHandler(json));

        var lines = (await DeckSiteImporter.FetchAsync(http, new DeckSiteMatch(DeckSite.Moxfield, "abc123"))).Lines;

        Assert.Equal(4, lines.Count);
        Assert.Equal(("0afa0e33-4804-4b00-b625-c2d6b61090fc", "c21", "263"), (lines[0].ScryfallId, lines[0].SetCode, lines[0].CollectorNumber));
        Assert.Equal("f9c4dbb3-07ee-4a2c-8d5a-0c3a4b9a2b11", lines[1].ScryfallId);
        Assert.Null(lines[2].ScryfallId);
        Assert.Equal(("cmr", "350", 2), (lines[2].SetCode, lines[2].CollectorNumber, lines[2].Quantity));
        Assert.Equal("Island", lines[3].FrontQuery);
        Assert.Null(lines[3].ScryfallId);
        Assert.Null(lines[3].CollectorNumber);
    }

    [Fact]
    public async Task FetchAsync_Archidekt_CarriesUidSetAndCollectorNumber()
    {
        const string json = """
            { "id": 1234567, "name": "Test", "cards": [
              { "quantity": 1, "categories": ["Ramp"], "card": {
                  "id": 98765, "uid": "0afa0e33-4804-4b00-b625-c2d6b61090fc", "collectorNumber": "263",
                  "edition": { "editioncode": "c21", "editionname": "Commander 2021" },
                  "oracleCard": { "name": "Sol Ring" } } },
              { "quantity": 3, "card": { "oracleCard": { "name": "Island" } } }
            ] }
            """;
        var handler = new StubHttpHandler(json);
        using var http = new HttpClient(handler);

        var result = await DeckSiteImporter.FetchAsync(http, new DeckSiteMatch(DeckSite.Archidekt, "1234567"));

        Assert.Equal("https://archidekt.com/api/decks/1234567/", handler.RequestUri?.ToString());
        var solRing = result.Lines[0];
        Assert.Equal(("Sol Ring", 1), (solRing.FrontQuery, solRing.Quantity));
        Assert.Equal(("0afa0e33-4804-4b00-b625-c2d6b61090fc", "c21", "263"), (solRing.ScryfallId, solRing.SetCode, solRing.CollectorNumber));
        Assert.Equal(("Island", 3), (result.Lines[1].FrontQuery, result.Lines[1].Quantity));
        Assert.Null(result.Lines[1].ScryfallId);
    }

    [Fact]
    public async Task FetchAsync_Moxfield_RetriesTooManyRequestsUsingRetryAfter()
    {
        const string json = """
            { "boards": { "mainboard": { "cards": {
              "sol-ring-id": { "quantity": 1, "card": { "name": "Sol Ring" } }
            } } } }
            """;
        var handler = new SequenceHttpHandler(
            new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero) },
            },
            new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
        using var http = new HttpClient(handler);

        var result = await DeckSiteImporter.FetchAsync(http, new DeckSiteMatch(DeckSite.Moxfield, "abc123"));

        Assert.Equal(2, handler.RequestCount);
        Assert.Equal(System.Net.HttpVersion.Version11, handler.RequestVersion);
        Assert.Equal(HttpVersionPolicy.RequestVersionExact, handler.RequestVersionPolicy);
        Assert.Equal("Sol Ring", Assert.Single(result.Lines).FrontQuery);
    }

    [Fact]
    public async Task FetchAsync_Moxfield_DoesNotRetryBeyondMoxfieldsRequestedWait()
    {
        var handler = new SequenceHttpHandler(
            new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(31)) },
            });
        using var http = new HttpClient(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => DeckSiteImporter.FetchAsync(http, new DeckSiteMatch(DeckSite.Moxfield, "abc123")));

        Assert.Equal(System.Net.HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Equal(1, handler.RequestCount);
        Assert.Contains("31 minute(s)", exception.Message);
    }

    [Theory]
    [InlineData(DeckSite.Archidekt, "Archidekt")]
    [InlineData(DeckSite.Scryfall, "Scryfall")]
    [InlineData(DeckSite.CubeCobra, "CubeCobra")]
    [InlineData(DeckSite.TappedOut, "TappedOut")]
    [InlineData(DeckSite.Moxfield, "Moxfield")]
    public void DisplayName_KnownSites_ReturnsExpectedName(DeckSite site, string expected)
    {
        Assert.Equal(expected, DeckSiteImporter.DisplayName(site));
    }

    private sealed class StubHttpHandler(string responseBody) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody),
            });
        }
    }

    private sealed class SequenceHttpHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new(responses);

        public int RequestCount { get; private set; }
        public Version? RequestVersion { get; private set; }
        public HttpVersionPolicy? RequestVersionPolicy { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            RequestVersion = request.Version;
            RequestVersionPolicy = request.VersionPolicy;
            return Task.FromResult(_responses.Dequeue());
        }
    }
}
