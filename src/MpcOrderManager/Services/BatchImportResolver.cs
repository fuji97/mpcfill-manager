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
/// Uses the single-type <see cref="MpcFillApiClient.SearchAsync(string, string, SearchFilters?, CancellationToken)"/>
/// with bounded concurrency. Several card types for ONE query text in one POST is verified and used by
/// the <c>SearchAsync(query, cardTypes)</c> overload; many DIFFERENT query texts in one POST is still
/// unverified and not attempted here.
/// </summary>
public sealed class BatchImportResolver(MpcFillApiClient api)
{
    // Mirrors ImageCache's own concurrency cap — mpcfill.com is a shared resource and a
    // large paste shouldn't open hundreds of simultaneous requests against it.
    private const int MaxConcurrentSearches = 8;

    public async Task<BatchResolveResult> ResolveAsync(
        IReadOnlyList<PendingImportLine> lines,
        SearchFilters filters,
        string sourceFile,
        IProgress<(int Done, int Total)>? progress = null,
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

        var searchResults = new Dictionary<(string Query, string CardType), string?>();
        var semaphore = new SemaphoreSlim(MaxConcurrentSearches, MaxConcurrentSearches);
        var done = 0;
        var total = queryKeys.Count;

        var searchTasks = queryKeys.Select(async key =>
        {
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var ids = await api.SearchAsync(key.Query, key.CardType, filters, cancellationToken)
                    .ConfigureAwait(false);

                lock (searchResults)
                {
                    searchResults[key] = ids.Count > 0 ? ids[0] : null;
                }
            }
            finally
            {
                semaphore.Release();
                var completed = Interlocked.Increment(ref done);
                progress?.Report((completed, total));
            }
        });

        await Task.WhenAll(searchTasks).ConfigureAwait(false);

        var resolved = new List<ResolvedImportLine>();
        var unresolved = new List<UnresolvedImportLine>();

        foreach (var line in lines)
        {
            string? frontId = line.FrontId;
            if (frontId is null)
            {
                if (!searchResults.TryGetValue((line.FrontQuery, line.CardType), out frontId)
                    || frontId is null)
                {
                    unresolved.Add(new UnresolvedImportLine(line, $"No results for \"{line.FrontQuery}\"."));
                    continue;
                }
            }

            string? backId = line.BackId;
            if (backId is null && line.BackQuery is { Length: > 0 } backQuery)
            {
                if (!searchResults.TryGetValue((backQuery, "CARD"), out backId) || backId is null)
                {
                    unresolved.Add(new UnresolvedImportLine(line, $"No results for back \"{backQuery}\"."));
                    continue;
                }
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
