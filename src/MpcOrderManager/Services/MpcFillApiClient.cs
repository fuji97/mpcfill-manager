using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace MpcOrderManager.Services;

/// <summary>Metadata for one card as returned by mpcfill.com.</summary>
public sealed record MpcCardInfo
{
    [JsonPropertyName("identifier")] public string Identifier { get; init; } = string.Empty;
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("cardType")] public string? CardType { get; init; }
    [JsonPropertyName("extension")] public string? Extension { get; init; }
    [JsonPropertyName("dpi")] public int? Dpi { get; init; }
    [JsonPropertyName("size")] public long? Size { get; init; }
    [JsonPropertyName("language")] public string? Language { get; init; }
    [JsonPropertyName("sourceName")] public string? SourceName { get; init; }
    [JsonPropertyName("searchq")] public string? SearchQ { get; init; }
}

/// <summary>Outcome of a metadata lookup, including IDs the API did not recognise.</summary>
public sealed record CardLookupResult(
    IReadOnlyDictionary<string, MpcCardInfo> Found,
    IReadOnlyList<string> Missing);

/// <summary>
/// Client for the mpcfill.com card API (reverse-engineered from the /explore page).
///
/// Image URLs are deterministic from the Google Drive id, so rendering the grid needs
/// no API call at all; this client exists only to enrich names/DPI and to surface
/// dead ids, which the API reports by silently omitting them from the response.
/// </summary>
public sealed class MpcFillApiClient(HttpClient? httpClient = null) : IDisposable
{
    public const string BaseUrl = "https://mpcfill.com";

    /// <summary>100 ids resolve in roughly half a second; far larger batches time out.</summary>
    public const int BatchSize = 100;

    private readonly HttpClient _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    private readonly bool _ownsHttp = httpClient is null;

    private IReadOnlyList<SourceSetting>? _sourcesCache;
    private readonly SemaphoreSlim _sourcesLock = new(1, 1);

    /// <summary>Fixed filter defaults matching mpcfill.com's own frontend (see docs/mpcfill-api-research.md).</summary>
    private static readonly FilterSettingsDto DefaultFilterSettings = new()
    {
        MinimumDpi = 0,
        MaximumDpi = 1500,
        MaximumSize = 30,
        Languages = [],
        IncludesTags = [],
        ExcludesTags = [],
    };

    public static string SmallThumbnailUrl(string driveId) =>
        $"https://drive.google.com/thumbnail?sz=w400-h400&id={driveId}";

    public static string MediumThumbnailUrl(string driveId) =>
        $"https://drive.google.com/thumbnail?sz=w800-h800&id={driveId}";

    public static string FullImageUrl(string driveId) =>
        $"https://drive.google.com/uc?export=download&id={driveId}";

    /// <summary>
    /// Resolves card metadata in batches. Ids the API omits are returned in
    /// <see cref="CardLookupResult.Missing"/> — those are dead Drive links.
    /// </summary>
    public async Task<CardLookupResult> LookupAsync(
        IEnumerable<string> identifiers,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var ids = identifiers.Distinct(StringComparer.Ordinal).ToList();
        var found = new Dictionary<string, MpcCardInfo>(StringComparer.Ordinal);

        for (var offset = 0; offset < ids.Count; offset += BatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batch = ids.Skip(offset).Take(BatchSize).ToList();

            // NOTE: the field must be camelCase "cardIdentifiers"; snake_case is rejected.
            var response = await _http.PostAsJsonAsync(
                $"{BaseUrl}/2/cards/",
                new { cardIdentifiers = batch },
                cancellationToken).ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            var payload = await response.Content
                .ReadFromJsonAsync<CardsResponse>(cancellationToken)
                .ConfigureAwait(false);

            if (payload?.Results is not null)
            {
                foreach (var (key, value) in payload.Results)
                {
                    found[key] = value;
                }
            }

            progress?.Report((Math.Min(offset + BatchSize, ids.Count), ids.Count));
        }

        var missing = ids.Where(id => !found.ContainsKey(id)).ToList();
        return new CardLookupResult(found, missing);
    }

    /// <summary>
    /// Searches mpcfill.com's catalogue for alternate art matching <paramref name="query"/>.
    /// Returns the full ranked list of Drive ids in one call — the API has no server-side
    /// pagination, so callers page over the result client-side.
    /// </summary>
    public async Task<IReadOnlyList<string>> SearchAsync(
        string query,
        string cardType = "CARD",
        CancellationToken cancellationToken = default)
    {
        var sources = await GetSourceSettingsAsync(cancellationToken).ConfigureAwait(false);

        var request = new EditorSearchRequestDto
        {
            Queries = [new SearchQueryDto { Query = query, CardType = cardType }],
            SearchSettings = BuildSearchSettings(sources),
        };

        var response = await _http.PostAsJsonAsync(
            $"{BaseUrl}/2/editorSearch/",
            request,
            cancellationToken).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        var payload = await response.Content
            .ReadFromJsonAsync<EditorSearchResponseDto>(cancellationToken)
            .ConfigureAwait(false);

        // Keyed by the literal query text, then by card type — not by any id we control.
        return payload?.Results is not null
            && payload.Results.TryGetValue(query, out var byType)
            && byType.TryGetValue(cardType, out var ids)
            ? ids
            : [];
    }

    /// <summary>
    /// Returns every cardback id in mpcfill.com's catalogue. There is no query parameter —
    /// this is the full list, same as <see cref="SearchAsync"/> pagination is client-side.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetCardbacksAsync(CancellationToken cancellationToken = default)
    {
        var sources = await GetSourceSettingsAsync(cancellationToken).ConfigureAwait(false);

        var request = new CardbacksRequestDto { SearchSettings = BuildSearchSettings(sources) };

        var response = await _http.PostAsJsonAsync(
            $"{BaseUrl}/2/cardbacks/",
            request,
            cancellationToken).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        var payload = await response.Content
            .ReadFromJsonAsync<CardbacksResponseDto>(cancellationToken)
            .ConfigureAwait(false);

        return payload?.Cardbacks ?? [];
    }

    private static SearchSettingsDto BuildSearchSettings(IReadOnlyList<SourceSetting> sources) => new()
    {
        SearchTypeSettings = new SearchTypeSettingsDto { FuzzySearch = false, FilterCardbacks = false },
        SourceSettings = new SourceSettingsDto
        {
            Sources = sources.Select(s => new object[] { s.Pk, s.Active }).ToList(),
        },
        FilterSettings = DefaultFilterSettings,
    };

    /// <summary>
    /// Fetches and caches the "search everywhere" source list once per client instance —
    /// <see cref="MainViewModel"/> owns one instance for the app session, so this is
    /// effectively cached for the session without needing a static/singleton.
    /// </summary>
    private async Task<IReadOnlyList<SourceSetting>> GetSourceSettingsAsync(CancellationToken cancellationToken)
    {
        if (_sourcesCache is { } cached)
        {
            return cached;
        }

        await _sourcesLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_sourcesCache is { } cachedAfterWait)
            {
                return cachedAfterWait;
            }

            var response = await _http
                .GetAsync($"{BaseUrl}/2/sources/", cancellationToken)
                .ConfigureAwait(false);

            response.EnsureSuccessStatusCode();

            var payload = await response.Content
                .ReadFromJsonAsync<SourcesResponseDto>(cancellationToken)
                .ConfigureAwait(false);

            var sources = payload?.Results?.Values
                .Select(s => new SourceSetting(s.Pk, true))
                .ToList()
                ?? [];

            _sourcesCache = sources;
            return sources;
        }
        finally
        {
            _sourcesLock.Release();
        }
    }

    public void Dispose()
    {
        _sourcesLock.Dispose();
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private sealed record CardsResponse
    {
        [JsonPropertyName("results")]
        public Dictionary<string, MpcCardInfo>? Results { get; init; }
    }

    private readonly record struct SourceSetting(int Pk, bool Active);

    private sealed record SearchQueryDto
    {
        [JsonPropertyName("query")] public string? Query { get; init; }
        [JsonPropertyName("cardType")] public string CardType { get; init; } = "CARD";
    }

    private sealed record SearchTypeSettingsDto
    {
        [JsonPropertyName("fuzzySearch")] public bool FuzzySearch { get; init; }
        [JsonPropertyName("filterCardbacks")] public bool FilterCardbacks { get; init; }
    }

    private sealed record SourceSettingsDto
    {
        [JsonPropertyName("sources")] public List<object[]> Sources { get; init; } = [];
    }

    private sealed record FilterSettingsDto
    {
        [JsonPropertyName("minimumDPI")] public int MinimumDpi { get; init; }
        [JsonPropertyName("maximumDPI")] public int MaximumDpi { get; init; }
        [JsonPropertyName("maximumSize")] public int MaximumSize { get; init; }
        [JsonPropertyName("languages")] public List<string> Languages { get; init; } = [];
        [JsonPropertyName("includesTags")] public List<string> IncludesTags { get; init; } = [];
        [JsonPropertyName("excludesTags")] public List<string> ExcludesTags { get; init; } = [];
    }

    private sealed record SearchSettingsDto
    {
        [JsonPropertyName("searchTypeSettings")] public SearchTypeSettingsDto SearchTypeSettings { get; init; } = new();
        [JsonPropertyName("sourceSettings")] public SourceSettingsDto SourceSettings { get; init; } = new();
        [JsonPropertyName("filterSettings")] public FilterSettingsDto FilterSettings { get; init; } = new();
    }

    private sealed record EditorSearchRequestDto
    {
        [JsonPropertyName("queries")] public List<SearchQueryDto> Queries { get; init; } = [];
        [JsonPropertyName("searchSettings")] public SearchSettingsDto SearchSettings { get; init; } = new();
    }

    /// <summary>Keyed by the literal query text, then by card type: {"Lightning Bolt": {"CARD": [ids...]}}.</summary>
    private sealed record EditorSearchResponseDto
    {
        [JsonPropertyName("results")]
        public Dictionary<string, Dictionary<string, List<string>>>? Results { get; init; }
    }

    private sealed record CardbacksRequestDto
    {
        [JsonPropertyName("searchSettings")] public SearchSettingsDto SearchSettings { get; init; } = new();
    }

    private sealed record CardbacksResponseDto
    {
        [JsonPropertyName("cardbacks")] public List<string>? Cardbacks { get; init; }
    }

    private sealed record SourceInfoDto
    {
        [JsonPropertyName("pk")] public int Pk { get; init; }
    }

    private sealed record SourcesResponseDto
    {
        [JsonPropertyName("results")]
        public Dictionary<string, SourceInfoDto>? Results { get; init; }
    }
}
