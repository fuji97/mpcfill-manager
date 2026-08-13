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

    public void Dispose()
    {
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
}
