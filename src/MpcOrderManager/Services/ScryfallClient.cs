using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MpcOrderManager.Services;

public sealed record ScryfallImageUris
{
    [JsonPropertyName("small")] public string? Small { get; init; }
    [JsonPropertyName("normal")] public string? Normal { get; init; }
    [JsonPropertyName("png")] public string? Png { get; init; }
}

/// <summary>One face of a multi-face card (double-faced, split, flip, adventure…).</summary>
public sealed record ScryfallCardFace
{
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("mana_cost")] public string? ManaCost { get; init; }
    [JsonPropertyName("type_line")] public string? TypeLine { get; init; }
    [JsonPropertyName("oracle_text")] public string? OracleText { get; init; }
    [JsonPropertyName("power")] public string? Power { get; init; }
    [JsonPropertyName("toughness")] public string? Toughness { get; init; }
    [JsonPropertyName("loyalty")] public string? Loyalty { get; init; }
    [JsonPropertyName("image_uris")] public ScryfallImageUris? ImageUris { get; init; }
}

/// <summary>One Scryfall printing (a "card object").</summary>
public sealed record ScryfallCard
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("oracle_id")] public string? OracleId { get; init; }
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("mana_cost")] public string? ManaCost { get; init; }
    [JsonPropertyName("type_line")] public string? TypeLine { get; init; }
    [JsonPropertyName("oracle_text")] public string? OracleText { get; init; }
    [JsonPropertyName("power")] public string? Power { get; init; }
    [JsonPropertyName("toughness")] public string? Toughness { get; init; }
    [JsonPropertyName("loyalty")] public string? Loyalty { get; init; }
    [JsonPropertyName("set")] public string? Set { get; init; }
    [JsonPropertyName("set_name")] public string? SetName { get; init; }
    [JsonPropertyName("collector_number")] public string? CollectorNumber { get; init; }
    [JsonPropertyName("rarity")] public string? Rarity { get; init; }
    [JsonPropertyName("artist")] public string? Artist { get; init; }
    [JsonPropertyName("scryfall_uri")] public string? ScryfallUri { get; init; }
    [JsonPropertyName("image_uris")] public ScryfallImageUris? ImageUris { get; init; }
    [JsonPropertyName("card_faces")] public IReadOnlyList<ScryfallCardFace>? CardFaces { get; init; }

    /// <summary>Double-faced cards have no top-level image; their front face carries it.</summary>
    [JsonIgnore]
    public ScryfallImageUris? FrontImageUris => ImageUris ?? (CardFaces is [var front, ..] ? front.ImageUris : null);

    /// <summary>"Delver of Secrets" for "Delver of Secrets // Insectile Aberration".</summary>
    [JsonIgnore]
    public string FrontFaceName => CardFaces is [{ Name.Length: > 0 } front, ..] ? front.Name : Name;
}

public sealed record ScryfallSearchPage
{
    public static readonly ScryfallSearchPage Empty = new();

    [JsonPropertyName("data")] public IReadOnlyList<ScryfallCard> Data { get; init; } = [];
    [JsonPropertyName("has_more")] public bool HasMore { get; init; }
    [JsonPropertyName("next_page")] public string? NextPage { get; init; }
}

/// <summary>One <c>/cards/collection</c> identifier; build with the factory methods.</summary>
public sealed record ScryfallIdentifier
{
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("set")] public string? Set { get; init; }
    [JsonPropertyName("collector_number")] public string? CollectorNumber { get; init; }

    public static ScryfallIdentifier ByName(string name) => new() { Name = name };

    public static ScryfallIdentifier ByPrinting(string set, string collectorNumber) =>
        new() { Set = set.ToLowerInvariant(), CollectorNumber = collectorNumber };

    /// <summary>Scryfall omits unmatched identifiers from <c>data</c>, so results are matched by
    /// identity, never by position.</summary>
    public bool Matches(ScryfallCard card)
    {
        if (Set is not null)
            return string.Equals(card.Set, Set, StringComparison.OrdinalIgnoreCase)
                && string.Equals(card.CollectorNumber, CollectorNumber, StringComparison.OrdinalIgnoreCase);
        return Name is not null
            && (string.Equals(card.Name, Name, StringComparison.OrdinalIgnoreCase)
                || card.CardFaces?.Any(face => string.Equals(face.Name, Name, StringComparison.OrdinalIgnoreCase)) == true);
    }
}

public enum ScryfallUnique
{
    /// <summary>One result per card (oracle identity).</summary>
    Cards,

    /// <summary>Every printing, newest first.</summary>
    Prints,
}

/// <summary>
/// Client for <c>api.scryfall.com</c>. Scryfall requires an accurate User-Agent and Accept header
/// and limits <c>/cards/search|named|collection</c> to 2 requests/s and everything else to 10/s;
/// a 429 blocks the client for 30 s and repeated overload gets it banned. Requests are spaced
/// accordingly before they are sent, and a 429 waits out the block through
/// <see cref="RateLimitRetryHandler"/>. Image downloads (<c>*.scryfall.io</c>) are not limited.
/// </summary>
public sealed partial class ScryfallClient : IDisposable
{
    public const string BaseUrl = "https://api.scryfall.com/";
    public const int CollectionBatchSize = 75;
    public static readonly TimeSpan SearchInterval = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan CardByIdInterval = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan RateLimitedWait = TimeSpan.FromSeconds(30);

    public static readonly string UserAgent =
        $"MpcOrderManager/{typeof(ScryfallClient).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"}";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly RequestRateLimiter _searchLimiter;
    private readonly RequestRateLimiter _cardByIdLimiter;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public ScryfallClient(
        HttpMessageHandler? handler = null,
        TimeProvider? time = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _delay = delay ?? ((wait, ct) => Task.Delay(wait, ct));
        _http = new HttpClient(new RateLimitRetryHandler(
            handler ?? new SocketsHttpHandler(), delay: _delay, fallbackDelay: RateLimitedWait))
        {
            // RateLimitRetryHandler times each attempt; a client-wide timeout would also cover its waits.
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        _searchLimiter = new RequestRateLimiter(1, SearchInterval, time);
        _cardByIdLimiter = new RequestRateLimiter(1, CardByIdInterval, time);
    }

    /// <summary>First page of a Scryfall-syntax search; no match is an empty page, not an error.</summary>
    public Task<ScryfallSearchPage> SearchAsync(
        string query, ScryfallUnique unique = ScryfallUnique.Cards, CancellationToken cancellationToken = default)
    {
        var uniqueQuery = unique == ScryfallUnique.Prints ? "prints&order=released&dir=desc" : "cards";
        return GetPageAsync($"{BaseUrl}cards/search?q={Uri.EscapeDataString(query)}&unique={uniqueQuery}", cancellationToken);
    }

    public Task<ScryfallSearchPage> GetNextPageAsync(ScryfallSearchPage page, CancellationToken cancellationToken = default)
    {
        if (!page.HasMore || page.NextPage is not { } next)
            return Task.FromResult(ScryfallSearchPage.Empty);
        if (!next.StartsWith(BaseUrl, StringComparison.Ordinal))
            throw new InvalidDataException($"Scryfall returned a next page outside {BaseUrl}.");
        return GetPageAsync(next, cancellationToken);
    }

    /// <summary>The card a fuzzy name resolves to, or null when Scryfall finds none or several.</summary>
    public Task<ScryfallCard?> GetNamedFuzzyAsync(string name, CancellationToken cancellationToken = default) =>
        SendAsync<ScryfallCard>(
            HttpMethod.Get, $"{BaseUrl}cards/named?fuzzy={Uri.EscapeDataString(name)}", null, _searchLimiter, cancellationToken);

    public Task<ScryfallCard?> GetCardAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(id, out var guid))
            throw new ArgumentException($"\"{id}\" is not a Scryfall id.", nameof(id));
        return SendAsync<ScryfallCard>(HttpMethod.Get, $"{BaseUrl}cards/{guid:D}", null, _cardByIdLimiter, cancellationToken);
    }

    /// <summary>
    /// Looks up many cards through <c>/cards/collection</c>, <see cref="CollectionBatchSize"/>
    /// identifiers per request. Unmatched identifiers are absent from the result.
    /// </summary>
    public async Task<IReadOnlyDictionary<ScryfallIdentifier, ScryfallCard>> GetCollectionAsync(
        IEnumerable<ScryfallIdentifier> identifiers, CancellationToken cancellationToken = default)
    {
        var found = new Dictionary<ScryfallIdentifier, ScryfallCard>();
        foreach (var batch in identifiers.Distinct().Chunk(CollectionBatchSize))
        {
            var response = await SendAsync<CollectionResponse>(
                HttpMethod.Post, $"{BaseUrl}cards/collection", new CollectionRequest(batch), _searchLimiter, cancellationToken)
                .ConfigureAwait(false);
            foreach (var identifier in batch)
            {
                if (response?.Data.FirstOrDefault(identifier.Matches) is { } card)
                    found[identifier] = card;
            }
        }

        return found;
    }

    /// <summary>
    /// Downloads the card's front PNG to <c>&lt;directory&gt;/&lt;id&gt;.png</c> (reused when already
    /// there) and returns its path.
    /// </summary>
    public async Task<string> DownloadFrontPngAsync(
        ScryfallCard card, string directory, CancellationToken cancellationToken = default)
    {
        // The id names a local file: parse it rather than trust response text as a path.
        var path = Path.Combine(directory, $"{Guid.Parse(card.Id):D}.png");
        if (File.Exists(path))
            return path;

        if (card.FrontImageUris?.Png is null)
            throw new InvalidDataException($"Scryfall has no PNG image for {card.Name}.");

        var bytes = await GetImageBytesAsync(card.FrontImageUris.Png, cancellationToken).ConfigureAwait(false);
        Directory.CreateDirectory(directory);
        AtomicFile.Replace(path, temp => File.WriteAllBytes(temp, bytes));
        return path;
    }

    /// <summary>Image bytes from Scryfall's CDN (*.scryfall.io, not rate limited); other hosts are rejected.</summary>
    public async Task<byte[]> GetImageBytesAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !(uri.Host.Equals("scryfall.io", StringComparison.OrdinalIgnoreCase)
                 || uri.Host.EndsWith(".scryfall.io", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"Not a Scryfall image URL: {url}");

        return await _http.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The name to fuzzy-search for a card named like an MPC image: drops a trailing image
    /// extension and trailing "(…)"/"[…]" groups, e.g. "Sol Ring (Dom) [Borderless].png" → "Sol Ring".
    /// </summary>
    public static string LookupName(string cardName)
    {
        var name = ImageExtension().Replace(cardName.Trim(), string.Empty).Trim();
        string previous;
        do
        {
            previous = name;
            name = TrailingBracketGroup().Replace(name, string.Empty).Trim();
        }
        while (name != previous);

        return name;
    }

    public void Dispose() => _http.Dispose();

    private async Task<ScryfallSearchPage> GetPageAsync(string url, CancellationToken cancellationToken) =>
        await SendAsync<ScryfallSearchPage>(HttpMethod.Get, url, null, _searchLimiter, cancellationToken).ConfigureAwait(false)
        ?? ScryfallSearchPage.Empty;

    /// <summary>Paced API request; 404 (Scryfall's "no such card / no results") is null.</summary>
    private async Task<T?> SendAsync<T>(
        HttpMethod method, string url, object? body, RequestRateLimiter limiter, CancellationToken cancellationToken)
        where T : class
    {
        var wait = limiter.Reserve();
        if (wait > TimeSpan.Zero)
            await _delay(wait, cancellationToken).ConfigureAwait(false);

        using var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType(), options: JsonOptions);

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    private sealed record CollectionRequest(
        [property: JsonPropertyName("identifiers")] IReadOnlyList<ScryfallIdentifier> Identifiers);

    private sealed record CollectionResponse
    {
        [JsonPropertyName("data")] public IReadOnlyList<ScryfallCard> Data { get; init; } = [];
    }

    [GeneratedRegex(@"\.(png|jpe?g|webp|gif|bmp|tiff?)$", RegexOptions.IgnoreCase)]
    private static partial Regex ImageExtension();

    [GeneratedRegex(@"\s*(\([^()]*\)|\[[^\[\]]*\])$")]
    private static partial Regex TrailingBracketGroup();
}
