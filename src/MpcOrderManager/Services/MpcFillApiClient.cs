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
    [JsonPropertyName("sourceId")] public int? SourceId { get; init; }
    [JsonPropertyName("searchq")] public string? SearchQ { get; init; }
    [JsonPropertyName("tags")] public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>The name as order XML stores it: "{name}.{extension}", e.g. "Sol Ring (Dom).png".</summary>
    [JsonIgnore]
    public string? OrderName
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Name)) return null;
            var name = Name.Trim();
            var ext = Extension?.Trim().TrimStart('.');
            if (string.IsNullOrEmpty(ext) || name.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase)) return name;
            return $"{name}.{ext}";
        }
    }
}

/// <summary>Outcome of a metadata lookup, including IDs the API did not recognise.</summary>
public sealed record CardLookupResult(
    IReadOnlyDictionary<string, MpcCardInfo> Found,
    IReadOnlyList<string> Missing);

/// <summary>One card source (contributor) as returned by <c>/2/sources/</c>.</summary>
public sealed record SourceOption(int Pk, string Name, string? SourceType);

/// <summary>One node in mpcfill.com's hierarchical tag catalogue.</summary>
public sealed record TagOption(string Name, IReadOnlyList<TagOption> Children);

/// <summary>
/// Every knob <c>/2/editorSearch/</c> and <c>/2/cardbacks/</c> accept besides the query text
/// itself. See docs/mpcfill-api-research.md for the request shape this maps onto.
/// </summary>
public sealed record SearchFilters
{
    public static readonly IReadOnlyList<string> AllCardTypes = ["CARD", "CARDBACK", "TOKEN"];
    /// <summary>Matches mpcfill.com's own frontend defaults (constants.ts).</summary>
    public static readonly SearchFilters Default = new();

    /// <summary>Card types accepted by the shared picker and loaded-card validation. Defaults to all.</summary>
    public IReadOnlyList<string> AllowedCardTypes { get; init; } = AllCardTypes;
    public int MinimumDpi { get; init; } = 0;
    public int MaximumDpi { get; init; } = 1500;
    public int MaximumSize { get; init; } = 30;
    public IReadOnlyList<string> Languages { get; init; } = [];
    public IReadOnlyList<string> IncludesTags { get; init; } = [];
    public IReadOnlyList<string> ExcludesTags { get; init; } = [];
    public bool FuzzySearch { get; init; }
    public bool FilterCardbacks { get; init; }

    /// <summary>Null means "every known source is active" (today's behavior).</summary>
    public IReadOnlyList<int>? ActiveSourcePks { get; init; }
}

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

    /// <summary>Queries per <c>/2/editorSearch/</c> POST in <see cref="SearchManyAsync"/>; the
    /// server rejects more than 300 (EDITOR_SEARCH_MAX_QUERIES), 50 keeps each response small.</summary>
    public const int EditorSearchChunkSize = 50;

    private readonly HttpClient _http = httpClient
        ?? new HttpClient(new RateLimitRetryHandler(new MpcFillRequestPacer(new SocketsHttpHandler())))
        {
            // RateLimitRetryHandler times each attempt; a client-wide timeout would also cover its waits.
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    private readonly bool _ownsHttp = httpClient is null;

    private IReadOnlyList<SourceOption>? _sourcesCache;
    private readonly SemaphoreSlim _sourcesLock = new(1, 1);

    private IReadOnlyList<TagOption>? _tagsCache;
    private readonly SemaphoreSlim _tagsLock = new(1, 1);

    /// <summary>Shared HTTP client, exposed so batch import's deck-site fetchers reuse the same
    /// connection pool/timeout instead of creating their own <see cref="HttpClient"/>.</summary>
    public HttpClient Http => _http;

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
    public Task<IReadOnlyList<string>> SearchAsync(
        string query,
        string cardType = "CARD",
        SearchFilters? filters = null,
        CancellationToken cancellationToken = default) =>
        SearchAsync(query, [cardType], filters, cancellationToken);

    /// <summary>
    /// Same as the single-type overload, but every card type goes in one POST (one entry in
    /// <c>queries</c> per type) so a search costs one request however many types are allowed.
    /// Ids come back in <paramref name="cardTypes"/> order, de-duplicated.
    /// </summary>
    public async Task<IReadOnlyList<string>> SearchAsync(
        string query,
        IReadOnlyList<string> cardTypes,
        SearchFilters? filters = null,
        CancellationToken cancellationToken = default)
    {
        if (cardTypes.Count == 0)
            return [];

        filters ??= SearchFilters.Default;
        var results = await PostEditorSearchAsync(
            cardTypes
                .Distinct(StringComparer.Ordinal)
                .Select(t => new SearchQueryDto { Query = query, CardType = t }),
            filters,
            retryPolicy: null,
            cancellationToken).ConfigureAwait(false);

        if (!results.TryGetValue(query, out var byType))
            return [];

        return cardTypes
            .SelectMany(t => byType.TryGetValue(t, out var ids) ? ids : [])
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Searches many (query, card type) pairs with one <c>/2/editorSearch/</c> POST per
    /// <see cref="EditorSearchChunkSize"/> distinct pairs, so a 100-card deck costs two requests,
    /// not a hundred. Every requested pair is in the result; the ones without a match map to an
    /// empty list. <paramref name="retryPolicy"/> rides on each POST for
    /// <see cref="RateLimitRetryHandler"/>.
    /// </summary>
    public async Task<IReadOnlyDictionary<(string Query, string CardType), IReadOnlyList<string>>> SearchManyAsync(
        IEnumerable<(string Query, string CardType)> queries,
        SearchFilters? filters = null,
        RateLimitRetryPolicy? retryPolicy = null,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        filters ??= SearchFilters.Default;
        var keys = queries.Distinct().ToList();
        var found = new Dictionary<(string Query, string CardType), IReadOnlyList<string>>();

        foreach (var chunk in keys.Chunk(EditorSearchChunkSize))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var results = await PostEditorSearchAsync(
                chunk.Select(k => new SearchQueryDto { Query = k.Query, CardType = k.CardType }),
                filters,
                retryPolicy,
                cancellationToken).ConfigureAwait(false);

            foreach (var key in chunk)
            {
                found[key] = results.TryGetValue(key.Query, out var byType) && byType.TryGetValue(key.CardType, out var ids)
                    ? ids
                    : [];
            }

            progress?.Report((found.Count, keys.Count));
        }

        return found;
    }

    /// <summary>Returns the response's results, keyed by the literal query text, then by card
    /// type — not by any id we control.</summary>
    private async Task<Dictionary<string, Dictionary<string, List<string>>>> PostEditorSearchAsync(
        IEnumerable<SearchQueryDto> queries,
        SearchFilters filters,
        RateLimitRetryPolicy? retryPolicy,
        CancellationToken cancellationToken)
    {
        var sources = await GetSourcesAsync(cancellationToken).ConfigureAwait(false);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/2/editorSearch/")
        {
            Content = JsonContent.Create(new EditorSearchRequestDto
            {
                Queries = queries.ToList(),
                SearchSettings = BuildSearchSettings(sources, filters),
            }),
        };
        if (retryPolicy is not null)
            request.Options.Set(RateLimitRetryHandler.PolicyOption, retryPolicy);

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var payload = await response.Content
            .ReadFromJsonAsync<EditorSearchResponseDto>(cancellationToken)
            .ConfigureAwait(false);

        return payload?.Results ?? new();
    }

    /// <summary>
    /// Returns every cardback id in mpcfill.com's catalogue. There is no query parameter —
    /// this is the full list, same as <see cref="SearchAsync"/> pagination is client-side.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetCardbacksAsync(
        SearchFilters? filters = null,
        CancellationToken cancellationToken = default)
    {
        filters ??= SearchFilters.Default;
        var sources = await GetSourcesAsync(cancellationToken).ConfigureAwait(false);

        var request = new CardbacksRequestDto { SearchSettings = BuildSearchSettings(sources, filters) };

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

    private static SearchSettingsDto BuildSearchSettings(IReadOnlyList<SourceOption> sources, SearchFilters filters)
    {
        var activePks = filters.ActiveSourcePks is { } pks ? new HashSet<int>(pks) : null;

        return new SearchSettingsDto
        {
            SearchTypeSettings = new SearchTypeSettingsDto
            {
                FuzzySearch = filters.FuzzySearch,
                FilterCardbacks = filters.FilterCardbacks,
            },
            SourceSettings = new SourceSettingsDto
            {
                Sources = sources
                    .Select(s => new object[] { s.Pk, activePks is null || activePks.Contains(s.Pk) })
                    .ToList(),
            },
            FilterSettings = new FilterSettingsDto
            {
                MinimumDpi = filters.MinimumDpi,
                MaximumDpi = filters.MaximumDpi,
                MaximumSize = filters.MaximumSize,
                Languages = filters.Languages.ToList(),
                IncludesTags = filters.IncludesTags.ToList(),
                ExcludesTags = filters.ExcludesTags.ToList(),
            },
        };
    }

    /// <summary>
    /// Fetches and caches the full source (contributor) list once per client instance —
    /// <see cref="MainViewModel"/> owns one instance for the app session, so this is
    /// effectively cached for the session without needing a static/singleton. Exposed publicly
    /// so the search dialog can populate a source picker from the same cached list used to
    /// build search requests.
    /// </summary>
    public async Task<IReadOnlyList<SourceOption>> GetSourcesAsync(CancellationToken cancellationToken = default)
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
                .Select(s => new SourceOption(s.Pk, s.Name ?? s.Key ?? $"Source {s.Pk}", s.SourceType))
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

    /// <summary>
    /// Fetches and caches mpcfill.com's hierarchical tag catalogue once per client instance, for
    /// the search dialog's include/exclude tag pickers.
    /// </summary>
    public async Task<IReadOnlyList<TagOption>> GetTagsAsync(CancellationToken cancellationToken = default)
    {
        if (_tagsCache is { } cached)
        {
            return cached;
        }

        await _tagsLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_tagsCache is { } cachedAfterWait)
            {
                return cachedAfterWait;
            }

            try
            {
                var response = await _http
                    .GetAsync($"{BaseUrl}/2/tags/", cancellationToken)
                    .ConfigureAwait(false);

                response.EnsureSuccessStatusCode();

                var payload = await response.Content
                    .ReadFromJsonAsync<TagsResponseDto>(cancellationToken)
                    .ConfigureAwait(false);

                var tags = payload?.Tags?
                    .Where(tag => string.IsNullOrWhiteSpace(tag.Name) is false)
                    .Select(TagOptionFromDto)
                    .ToList()
                    ?? [];

                _tagsCache = tags;
                return tags;
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested is false)
            {
                // Do not cache a transient startup failure. Opening a filter dialog later should
                // get another chance to populate the catalogue after connectivity recovers.
                return [];
            }
        }
        finally
        {
            _tagsLock.Release();
        }
    }

    private static TagOption TagOptionFromDto(TagDto tag) => new(
        tag.Name!,
        tag.Children
            .Where(child => string.IsNullOrWhiteSpace(child.Name) is false)
            .Select(TagOptionFromDto)
            .ToList());

    public void Dispose()
    {
        _sourcesLock.Dispose();
        _tagsLock.Dispose();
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
        [JsonPropertyName("key")] public string? Key { get; init; }
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("sourceType")] public string? SourceType { get; init; }
    }

    private sealed record SourcesResponseDto
    {
        [JsonPropertyName("results")]
        public Dictionary<string, SourceInfoDto>? Results { get; init; }
    }

    private sealed record TagsResponseDto
    {
        [JsonPropertyName("tags")]
        public List<TagDto>? Tags { get; init; }
    }

    private sealed record TagDto
    {
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("children")] public List<TagDto> Children { get; init; } = [];
    }
}
