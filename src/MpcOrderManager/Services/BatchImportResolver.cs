using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

public sealed record ResolvedImportLine(PendingImportLine Source, CardSlot Slot);

public sealed record UnresolvedImportLine(PendingImportLine Source, string Reason);

public sealed record BatchResolveResult(
    IReadOnlyList<ResolvedImportLine> Resolved,
    IReadOnlyList<UnresolvedImportLine> Unresolved);

/// <summary>
/// Resolves parsed batch-import lines into <see cref="CardSlot"/>s by searching mpcfill.com,
/// deduping identical (query, cardType) pairs so e.g. "20x Lightning Bolt" only searches once.
/// All pairs go through <see cref="MpcFillApiClient.SearchManyAsync"/> (many query texts per
/// POST) under <see cref="RateLimitRetryPolicy.Import"/>, so a long list slows down under the
/// rate limit instead of failing.
/// </summary>
public sealed class BatchImportResolver(MpcFillApiClient api)
{
    public async Task<BatchResolveResult> ResolveAsync(
        IReadOnlyList<PendingImportLine> lines,
        SearchFilters filters,
        string sourceFile,
        IProgress<(int Done, int Total)>? progress = null,
        IProgress<TimeSpan>? rateLimitWait = null,
        CancellationToken cancellationToken = default)
    {
        var queryKeys = new HashSet<(string Query, string CardType)>();
        foreach (var line in lines)
        {
            if (line.FrontId is null && line.FrontQuery.Length > 0)
            {
                queryKeys.Add((line.FrontQuery, line.CardType));
            }

            if (line.BackId is null && line.BackQuery is { Length: > 0 } backQuery)
            {
                queryKeys.Add((backQuery, "CARD"));
            }
        }

        var searchResults = await api.SearchManyAsync(
            queryKeys,
            filters,
            RateLimitRetryPolicy.Import(rateLimitWait),
            progress,
            cancellationToken).ConfigureAwait(false);
        string? TopResult((string, string) key) =>
            searchResults.TryGetValue(key, out var ids) && ids.Count > 0 ? ids[0] : null;

        var resolved = new List<ResolvedImportLine>();
        var unresolved = new List<UnresolvedImportLine>();

        foreach (var line in lines)
        {
            var frontId = line.FrontId ?? TopResult((line.FrontQuery, line.CardType));
            if (frontId is null)
            {
                unresolved.Add(new UnresolvedImportLine(line, $"No results for \"{line.FrontQuery}\"."));
                continue;
            }

            var backId = line.BackId;
            if (backId is null && line.BackQuery is { Length: > 0 } backQuery
                && (backId = TopResult((backQuery, "CARD"))) is null)
            {
                unresolved.Add(new UnresolvedImportLine(line, $"No results for back \"{backQuery}\"."));
                continue;
            }

            for (var i = 0; i < line.Quantity; i++)
            {
                var slot = new CardSlot
                {
                    FrontId = frontId,
                    FrontName = frontId,
                    FrontQuery = line.FrontQuery,
                    BackId = backId,
                    BackName = backId,
                    BackQuery = line.BackQuery,
                    SourceFile = sourceFile,
                };

                resolved.Add(new ResolvedImportLine(line, slot));
            }
        }

        return new BatchResolveResult(resolved, unresolved);
    }
}
