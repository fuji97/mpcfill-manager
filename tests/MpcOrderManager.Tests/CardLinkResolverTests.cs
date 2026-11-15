using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class CardLinkResolverTests
{
    [Theory]
    [InlineData("https://scryfall.com/card/cmm/1/sol-ring", "cards/cmm/1", "sol ring")]
    [InlineData("https://cards.scryfall.io/large/front/a/b/0afa0e33-4804-4b00-b625-c2d6b61090fc.jpg?1700000000", "cards/0afa0e33-4804-4b00-b625-c2d6b61090fc", null)]
    [InlineData("https://edhrec.com/cards/urzas-saga", "cards/named?fuzzy=urzas%20saga", "urzas saga")]
    [InlineData("https://moxfield.com/cards/EPMQp-library-of-leng", "cards/named?fuzzy=library%20of%20leng", "library of leng")]
    [InlineData("https://archidekt.com/cards/kura-the-boundless-sky", "cards/named?fuzzy=kura%20the%20boundless%20sky", "kura the boundless sky")]
    public void TryParse_CardLinks_ReturnsApiPathAndFallback(string url, string path, string? fallback)
    {
        var link = CardLinkResolver.TryParse(url);

        Assert.NotNull(link);
        Assert.Equal(path, link!.ScryfallApiPath);
        Assert.Equal(fallback, link.FallbackName);
    }

    [Theory]
    [InlineData("https://www.moxfield.com/decks/abc123")]
    [InlineData("https://example.com/x")]
    [InlineData("")]
    public void TryParse_NonCardLinks_ReturnsNull(string url)
    {
        Assert.Null(CardLinkResolver.TryParse(url));
    }

    [Fact]
    public async Task ResolveNameAsync_DoubleFacedCard_ReturnsFrontFace()
    {
        var handler = new StubHttpHandler("""{"name":"Delver of Secrets // Insectile Aberration"}""");
        using var http = new HttpClient(handler);

        var name = await CardLinkResolver.ResolveNameAsync(http, new CardLink("cards/isd/51", null));

        Assert.Equal("Delver of Secrets", name);
        Assert.Equal("https://api.scryfall.com/cards/isd/51", handler.RequestUri?.ToString());
    }

    [Fact]
    public async Task ResolveNameAsync_MissingName_Throws()
    {
        using var http = new HttpClient(new StubHttpHandler("{}"));

        await Assert.ThrowsAsync<InvalidDataException>(
            () => CardLinkResolver.ResolveNameAsync(http, new CardLink("cards/isd/51", null)));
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
}
