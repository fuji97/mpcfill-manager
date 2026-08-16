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
        Assert.Equal("1x Atraxa, Praetors' Voice\n1x Sol Ring\n3x Island", result.DeckText);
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
        Assert.Equal("1x Sol Ring", result.DeckText);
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
