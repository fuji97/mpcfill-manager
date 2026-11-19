using System.Net;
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

/// <summary>A fetched deck as import lines, plus any warnings from parsing a text export.</summary>
public sealed record DeckImportResult(string SiteName, IReadOnlyList<PendingImportLine> Lines, IReadOnlyList<string> Warnings);

/// <summary>
/// Fetches a public decklist from a supported deck-building site and turns it into the same
/// <see cref="PendingImportLine"/>s text import produces — mirroring how mpc-autofill's own
/// upstream URL import works (site → card list → normal per-line search), just implemented
/// directly against each site's own public export/API endpoint instead of a backend scraping
/// service, since mpcfill.com's live API has no equivalent endpoint. Text exports go through
/// <see cref="BatchImportParser.ParseText"/>; JSON APIs also carry each card's Scryfall printing
/// (id, or set + collector number) for the Scryfall binding.
///
/// Moxfield's public v3 endpoint returns its card lists under `boards`; commanders and mainboard
/// cards are imported, while sideboard and maybeboard cards are deliberately ignored.
/// </summary>
public static partial class DeckSiteImporter
{
    private const int MoxfieldMaxAttempts = 4;
    private static readonly TimeSpan MoxfieldMaximumRetryDelay = TimeSpan.FromSeconds(30);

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
    /// Fetches a deck and normalizes it to import lines.
    /// </summary>
    public static async Task<DeckImportResult> FetchAsync(
        HttpClient http, DeckSiteMatch match, CancellationToken cancellationToken = default)
    {
        return match.Site switch
        {
            DeckSite.Archidekt => new DeckImportResult("Archidekt", await FetchArchidektAsync(http, match.DeckId, cancellationToken).ConfigureAwait(false), []),
            DeckSite.Scryfall => FromText("Scryfall", await FetchScryfallAsync(http, match.DeckId, cancellationToken).ConfigureAwait(false)),
            DeckSite.CubeCobra => FromText("CubeCobra", await FetchCubeCobraAsync(http, match.DeckId, cancellationToken).ConfigureAwait(false)),
            DeckSite.TappedOut => FromText("TappedOut", await FetchTappedOutAsync(http, match.DeckId, cancellationToken).ConfigureAwait(false)),
            DeckSite.Moxfield => new DeckImportResult("Moxfield", await FetchMoxfieldAsync(http, match.DeckId, cancellationToken).ConfigureAwait(false), []),
            _ => throw new NotSupportedException($"Unsupported deck site: {match.Site}"),
        };
    }

    private static DeckImportResult FromText(string siteName, string text)
    {
        var parsed = BatchImportParser.ParseText(text);
        return new DeckImportResult(siteName, parsed.Lines, parsed.Warnings);
    }

    private static PendingImportLine DeckLine(
        List<PendingImportLine> lines, int quantity, string name, string? scryfallId, string? setCode, string? collectorNumber) =>
        new(quantity, name.Trim(), null, null, null, "CARD", lines.Count + 1, setCode, collectorNumber, scryfallId);

    /// <summary>A non-empty string property of a JSON object, or null.</summary>
    private static string? StringProperty(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    private static async Task<List<PendingImportLine>> FetchMoxfieldAsync(HttpClient http, string deckId, CancellationToken ct)
    {
        using var response = await SendMoxfieldRequestWithRetryAsync(http, deckId, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = GetMoxfieldRetryAfterDelay(response);
            var retryMessage = retryAfter is { } delay && delay > MoxfieldMaximumRetryDelay
                ? $" Moxfield asked to wait approximately {FormatRetryDelay(delay)} before retrying."
                : "";
            throw new HttpRequestException(
                "Moxfield is still rate-limiting requests after several retries." + retryMessage,
                inner: null,
                statusCode: response.StatusCode);
        }

        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var lines = new List<PendingImportLine>();
        if (doc.RootElement.TryGetProperty("boards", out var boards))
        {
            AddMoxfieldBoard(boards, "commanders", lines);
            AddMoxfieldBoard(boards, "mainboard", lines);
        }
        else
        {
            // Keep accepting Moxfield's older flat response shape in case a cached/proxied
            // response is supplied by a caller.
            AddMoxfieldCards(doc.RootElement, "commanders", lines);
            AddMoxfieldCards(doc.RootElement, "mainboard", lines);
        }

        return lines;
    }

    /// <summary>
    /// Moxfield throttles its public endpoint occasionally, especially when a batch contains
    /// several deck links. Respect its retry instruction when supplied and otherwise back off
    /// briefly before trying the idempotent GET again.
    /// </summary>
    private static async Task<HttpResponseMessage> SendMoxfieldRequestWithRetryAsync(
        HttpClient http,
        string deckId,
        CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MoxfieldMaxAttempts; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api2.moxfield.com/v3/decks/all/{deckId}");
            // HTTPie sends HTTP/1.1 for this endpoint. Request it explicitly: Moxfield's
            // Cloudflare edge can make different bot-management decisions for HTTP/2 clients.
            request.Version = HttpVersion.Version11;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            request.Headers.Accept.ParseAdd("application/json");

            var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt == MoxfieldMaxAttempts)
            {
                return response;
            }

            var retryAfter = GetMoxfieldRetryAfterDelay(response);
            if (retryAfter is { } specifiedDelay && specifiedDelay > MoxfieldMaximumRetryDelay)
            {
                return response;
            }

            response.Dispose();

            var fallbackDelay = TimeSpan.FromSeconds(Math.Pow(2, attempt - 1));
            var delay = retryAfter is { } retryDelay
                ? retryDelay
                : fallbackDelay;
            await Task.Delay(delay > MoxfieldMaximumRetryDelay ? MoxfieldMaximumRetryDelay : delay, ct)
                .ConfigureAwait(false);
        }

        throw new InvalidOperationException("The Moxfield retry loop completed without a response.");
    }

    private static TimeSpan? GetMoxfieldRetryAfterDelay(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delay)
        {
            return delay <= TimeSpan.Zero ? TimeSpan.Zero : delay;
        }

        if (retryAfter?.Date is { } retryDate)
        {
            var delayUntilDate = retryDate - DateTimeOffset.UtcNow;
            return delayUntilDate <= TimeSpan.Zero ? TimeSpan.Zero : delayUntilDate;
        }

        return null;
    }

    private static string FormatRetryDelay(TimeSpan delay) => delay.TotalHours >= 1
        ? $"{Math.Ceiling(delay.TotalHours)} hour(s)"
        : $"{Math.Ceiling(delay.TotalMinutes)} minute(s)";

    private static void AddMoxfieldBoard(JsonElement boards, string boardName, List<PendingImportLine> lines)
    {
        if (boards.TryGetProperty(boardName, out var board)
            && board.TryGetProperty("cards", out var cards))
        {
            AddMoxfieldCardEntries(cards, lines);
        }
    }

    private static void AddMoxfieldCards(JsonElement root, string boardName, List<PendingImportLine> lines)
    {
        if (root.TryGetProperty(boardName, out var cards))
        {
            AddMoxfieldCardEntries(cards, lines);
        }
    }

    /// <summary>
    /// Moxfield's Scryfall-id field is unverified (its API refuses non-browser probes), so the
    /// printing is read defensively: <c>scryfall_id</c>/<c>scryfallId</c>, else <c>set</c> +
    /// <c>cn</c>/<c>collector_number</c>; with neither, binding falls back to the card name.
    /// </summary>
    private static void AddMoxfieldCardEntries(JsonElement cards, List<PendingImportLine> lines)
    {
        if (cards.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var entry in cards.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var quantity = entry.Value.TryGetProperty("quantity", out var q) && q.TryGetInt32(out var parsedQuantity)
                ? parsedQuantity
                : 1;
            var card = entry.Value.TryGetProperty("card", out var c) ? c : default;
            var name = StringProperty(card, "name") ?? entry.Name;

            if (quantity > 0 && !string.IsNullOrWhiteSpace(name))
            {
                lines.Add(DeckLine(
                    lines,
                    quantity,
                    name,
                    StringProperty(card, "scryfall_id") ?? StringProperty(card, "scryfallId"),
                    StringProperty(card, "set"),
                    StringProperty(card, "cn") ?? StringProperty(card, "collector_number")));
            }
        }
    }

    /// <summary>Archidekt's <c>card.uid</c> is the Scryfall printing id (verified, R2).</summary>
    private static async Task<List<PendingImportLine>> FetchArchidektAsync(HttpClient http, string deckId, CancellationToken ct)
    {
        using var response = await http.GetAsync($"https://archidekt.com/api/decks/{deckId}/", ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var lines = new List<PendingImportLine>();
        if (doc.RootElement.TryGetProperty("cards", out var cards))
        {
            foreach (var entry in cards.EnumerateArray())
            {
                var quantity = entry.TryGetProperty("quantity", out var q) ? q.GetInt32() : 1;
                var card = entry.TryGetProperty("card", out var c) ? c : default;
                var name = card.ValueKind == JsonValueKind.Object
                    && card.TryGetProperty("oracleCard", out var oracle)
                    ? StringProperty(oracle, "name")
                    : null;
                var edition = card.ValueKind == JsonValueKind.Object && card.TryGetProperty("edition", out var e) ? e : default;

                if (quantity > 0 && !string.IsNullOrWhiteSpace(name))
                {
                    lines.Add(DeckLine(
                        lines,
                        quantity,
                        name,
                        StringProperty(card, "uid"),
                        StringProperty(edition, "editioncode"),
                        StringProperty(card, "collectorNumber")));
                }
            }
        }

        return lines;
    }

    private static async Task<string> FetchScryfallAsync(HttpClient http, string deckId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.scryfall.com/decks/{deckId}/export/text");
        request.Headers.UserAgent.ParseAdd(ScryfallClient.UserAgent);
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
