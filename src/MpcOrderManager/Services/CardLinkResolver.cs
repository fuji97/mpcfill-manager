using System.Text.Json;
using System.Text.RegularExpressions;

namespace MpcOrderManager.Services;

/// <summary>A card link reduced to the Scryfall API path that identifies it.</summary>
/// <param name="ScryfallApiPath">Path below <c>https://api.scryfall.com/</c>.</param>
/// <param name="FallbackName">Card name guessed from the URL, used when Scryfall can't be reached; null when the URL carries none.</param>
public sealed record CardLink(string ScryfallApiPath, string? FallbackName);

/// <summary>Recognises links to a single card (Scryfall, EDHREC, Archidekt, Moxfield) and resolves them to a card name.</summary>
public static partial class CardLinkResolver
{
    [GeneratedRegex(@"scryfall\.com/card/([^/?#]+)/([^/?#]+)(?:/([^/?#]+))?", RegexOptions.IgnoreCase)]
    private static partial Regex ScryfallPageRegex();

    [GeneratedRegex(@"cards\.scryfall\.io/[^?#]*?/([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})\.", RegexOptions.IgnoreCase)]
    private static partial Regex ScryfallImageRegex();

    [GeneratedRegex(@"edhrec\.com/(?:cards|commanders)/([^/?#]+)", RegexOptions.IgnoreCase)]
    private static partial Regex EdhrecRegex();

    [GeneratedRegex(@"archidekt\.com/cards/([^/?#]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ArchidektRegex();

    [GeneratedRegex(@"moxfield\.com/cards/[A-Za-z0-9]+-([^/?#]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MoxfieldRegex();

    public static CardLink? TryParse(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        if (ScryfallPageRegex().Match(url) is { Success: true } page)
        {
            var path = $"cards/{Uri.EscapeDataString(page.Groups[1].Value)}/{Uri.EscapeDataString(page.Groups[2].Value)}";
            return new CardLink(path, page.Groups[3].Success ? Deslug(page.Groups[3].Value) : null);
        }

        if (ScryfallImageRegex().Match(url) is { Success: true } image)
            return new CardLink($"cards/{image.Groups[1].Value}", null);

        foreach (var regex in new[] { EdhrecRegex(), ArchidektRegex(), MoxfieldRegex() })
        {
            if (regex.Match(url) is { Success: true } named)
            {
                var name = Deslug(named.Groups[1].Value);
                return new CardLink($"cards/named?fuzzy={Uri.EscapeDataString(name)}", name);
            }
        }

        return null;
    }

    /// <summary>Asks Scryfall for the card's name; double-faced cards return the front face only.</summary>
    public static async Task<string> ResolveNameAsync(HttpClient http, CardLink link, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.scryfall.com/{link.ScryfallApiPath}");
        request.Headers.UserAgent.ParseAdd(ScryfallClient.UserAgent);
        request.Headers.Accept.ParseAdd("application/json");

        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        var name = doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("name", out var nameElement)
            && nameElement.ValueKind == JsonValueKind.String
                ? nameElement.GetString()
                : null;
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException("Scryfall returned no card name.");

        var split = name.IndexOf(" // ", StringComparison.Ordinal);
        return split >= 0 ? name[..split] : name;
    }

    private static string Deslug(string slug) => Uri.UnescapeDataString(slug).Replace('-', ' ');
}
