using System.Text.Json;
using System.Text.RegularExpressions;

namespace MpcOrderManager.Services;

/// <summary>Which deck site a pasted URL belongs to, or null if unrecognised.</summary>
public enum DeckSite
{
    Archidekt,
    Scryfall,
    CubeCobra,
    TappedOut,
    Moxfield,
}

public sealed record DeckSiteMatch(DeckSite Site, string DeckId);

public sealed record DeckImportResult(string SiteName, string DeckText);

/// <summary>
/// Fetches a public decklist from a supported deck-building site and normalizes it to the same
/// "quantity name" plain-text format <see cref="BatchImportParser.ParseText"/> already accepts —
/// mirroring how mpc-autofill's own upstream URL import works (site → text list → normal per-line
/// search), just implemented directly against each site's own public export/API endpoint instead
/// of a backend scraping service, since mpcfill.com's live API has no equivalent endpoint.
///
/// Moxfield is deliberately unsupported: its `/v2/decks/all/{id}` API requires a private,
/// Moxfield-issued User-Agent granted only after manually emailing their support for per-tool
/// approval (see github.com/chilli-axe/mpc-autofill/issues/265) — there is no self-service key,
/// and no unauthenticated export/embedded-data alternative was found. Detected explicitly so the
/// dialog can surface that as a clear message rather than a generic "unrecognised URL" failure.
/// </summary>
public static partial class DeckSiteImporter
{
    /// <summary>
    /// Environment variable name for a Moxfield-issued User-Agent, once one has been obtained by
    /// emailing support@moxfield.com and been approved for this app (see the type-level remarks —
    /// there is no self-service key, and Moxfield actively blocks unapproved requests with 403s
    /// even on its plain deck page, not just the API). Set this variable and Moxfield import
    /// starts working with no further code changes needed.
    /// </summary>
    public const string MoxfieldUserAgentEnvironmentVariable = "MPCFILL_MOXFIELD_USER_AGENT";

    [GeneratedRegex(@"archidekt\.com/decks/([^/?#]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ArchidektPattern();

    [GeneratedRegex(@"scryfall\.com/(?:@[^/]+/)?decks/([^/?#]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ScryfallPattern();

    [GeneratedRegex(@"cubecobra\.com/cube/(?:overview|list|playtest)?/?([^/?#]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CubeCobraPattern();

    [GeneratedRegex(@"tappedout\.net(/mtg-decks/[^/?#]+/?)", RegexOptions.IgnoreCase)]
    private static partial Regex TappedOutPattern();

    [GeneratedRegex(@"moxfield\.com/decks/([^/?#]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MoxfieldPattern();

    /// <summary>Identifies which site a pasted deck URL belongs to, or null if unrecognised.</summary>
    public static DeckSiteMatch? Match(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var archidekt = ArchidektPattern().Match(url);
        if (archidekt.Success)
        {
            return new DeckSiteMatch(DeckSite.Archidekt, archidekt.Groups[1].Value);
        }

        var scryfall = ScryfallPattern().Match(url);
        if (scryfall.Success)
        {
            return new DeckSiteMatch(DeckSite.Scryfall, scryfall.Groups[1].Value);
        }

        var cubeCobra = CubeCobraPattern().Match(url);
        if (cubeCobra.Success)
        {
            return new DeckSiteMatch(DeckSite.CubeCobra, cubeCobra.Groups[1].Value);
        }

        var tappedOut = TappedOutPattern().Match(url);
        if (tappedOut.Success)
        {
            return new DeckSiteMatch(DeckSite.TappedOut, tappedOut.Groups[1].Value);
        }

        var moxfield = MoxfieldPattern().Match(url);
        if (moxfield.Success)
        {
            return new DeckSiteMatch(DeckSite.Moxfield, moxfield.Groups[1].Value);
        }

        return null;
    }

    public static string DisplayName(DeckSite site) => site switch
    {
        DeckSite.Archidekt => "Archidekt",
        DeckSite.Scryfall => "Scryfall",
        DeckSite.CubeCobra => "CubeCobra",
        DeckSite.TappedOut => "TappedOut",
        DeckSite.Moxfield => "Moxfield",
        _ => site.ToString(),
    };

    /// <summary>
    /// Fetches and normalizes a deck to plain "quantity name" lines. Throws
    /// <see cref="NotSupportedException"/> for <see cref="DeckSite.Moxfield"/> — see the type-level
    /// remarks for why that site can't be supported without a manually-approved credential.
    /// </summary>
    public static async Task<DeckImportResult> FetchAsync(
        HttpClient http, DeckSiteMatch match, CancellationToken cancellationToken = default)
    {
        return match.Site switch
        {
            DeckSite.Archidekt => new DeckImportResult("Archidekt", await FetchArchidektAsync(http, match.DeckId, cancellationToken).ConfigureAwait(false)),
            DeckSite.Scryfall => new DeckImportResult("Scryfall", await FetchScryfallAsync(http, match.DeckId, cancellationToken).ConfigureAwait(false)),
            DeckSite.CubeCobra => new DeckImportResult("CubeCobra", await FetchCubeCobraAsync(http, match.DeckId, cancellationToken).ConfigureAwait(false)),
            DeckSite.TappedOut => new DeckImportResult("TappedOut", await FetchTappedOutAsync(http, match.DeckId, cancellationToken).ConfigureAwait(false)),
            DeckSite.Moxfield => new DeckImportResult("Moxfield", await FetchMoxfieldAsync(http, match.DeckId, cancellationToken).ConfigureAwait(false)),
            _ => throw new NotSupportedException($"Unsupported deck site: {match.Site}"),
        };
    }

    private static async Task<string> FetchMoxfieldAsync(HttpClient http, string deckId, CancellationToken ct)
    {
        var userAgent = Environment.GetEnvironmentVariable(MoxfieldUserAgentEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            throw new NotSupportedException(
                "Moxfield isn't supported yet — its deck API requires a private access token that "
                + "Moxfield only grants after manually emailing support@moxfield.com for approval, "
                + "with no self-service option. Once you have one, set the "
                + $"{MoxfieldUserAgentEnvironmentVariable} environment variable to it. Until then, "
                + "export the deck as text from Moxfield yourself and paste it into Text import.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.moxfield.com/v2/decks/all/{deckId}");
        request.Headers.UserAgent.ParseAdd(userAgent);

        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var lines = new List<string>();
        if (doc.RootElement.TryGetProperty("mainboard", out var mainboard))
        {
            foreach (var entry in mainboard.EnumerateObject())
            {
                var quantity = entry.Value.TryGetProperty("quantity", out var q) ? q.GetInt32() : 1;
                var name = entry.Value.TryGetProperty("card", out var card)
                    && card.TryGetProperty("name", out var n)
                    ? n.GetString()
                    : entry.Name;

                if (!string.IsNullOrWhiteSpace(name))
                {
                    lines.Add($"{quantity}x {name}");
                }
            }
        }

        return string.Join('\n', lines);
    }

    private static async Task<string> FetchArchidektAsync(HttpClient http, string deckId, CancellationToken ct)
    {
        using var response = await http.GetAsync($"https://archidekt.com/api/decks/{deckId}/", ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var lines = new List<string>();
        if (doc.RootElement.TryGetProperty("cards", out var cards))
        {
            foreach (var card in cards.EnumerateArray())
            {
                var quantity = card.TryGetProperty("quantity", out var q) ? q.GetInt32() : 1;
                var name = card.TryGetProperty("card", out var c)
                    && c.TryGetProperty("oracleCard", out var oracle)
                    && oracle.TryGetProperty("name", out var n)
                    ? n.GetString()
                    : null;

                if (!string.IsNullOrWhiteSpace(name))
                {
                    lines.Add($"{quantity}x {name}");
                }
            }
        }

        return string.Join('\n', lines);
    }

    private static async Task<string> FetchScryfallAsync(HttpClient http, string deckId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.scryfall.com/decks/{deckId}/export/text");
        request.Headers.UserAgent.ParseAdd("MpcOrderManager/1.0");
        request.Headers.Accept.ParseAdd("application/json");

        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return StripAfterMarker(text, "// Sideboard");
    }

    private static async Task<string> FetchCubeCobraAsync(HttpClient http, string cubeId, CancellationToken ct)
    {
        var url = $"https://cubecobra.com/cube/download/plaintext/{cubeId}"
            + "?primary=Color%20Category&secondary=Types-Multicolor&tertiary=Mana%20Value&quaternary=Alphabetical&showother=false";

        var text = await http.GetStringAsync(url, ct).ConfigureAwait(false);
        var lines = text.Split('\n').Where(l => !l.TrimStart().StartsWith('#'));
        return string.Join('\n', lines);
    }

    private static async Task<string> FetchTappedOutAsync(HttpClient http, string deckPath, CancellationToken ct)
    {
        var text = await http.GetStringAsync($"https://tappedout.net{deckPath}?fmt=txt", ct).ConfigureAwait(false);
        return StripAfterMarker(text, "Sideboard:");
    }

    private static string StripAfterMarker(string text, string marker)
    {
        var index = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? text : text[..index];
    }
}
