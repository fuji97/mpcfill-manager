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
    public async Task FetchAsync_Moxfield_ThrowsNotSupportedWithExplanation()
    {
        using var http = new HttpClient();
        var match = new DeckSiteMatch(DeckSite.Moxfield, "abc123");

        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => DeckSiteImporter.FetchAsync(http, match));

        Assert.Contains("Moxfield", ex.Message);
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
}
