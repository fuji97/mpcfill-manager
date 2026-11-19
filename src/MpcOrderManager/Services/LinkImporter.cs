using System.Text.Json;
using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

public sealed record LinkImportResult(
    IReadOnlyList<CardSlot> Slots,
    int DriveLinkCount,
    bool UsedSearch,
    int UnresolvedCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Turns pasted or dropped URLs into <see cref="CardSlot"/>s: Google Drive file links pin a
/// card directly, deck URLs and card links are flattened to "quantity name" text and resolved
/// through the same <see cref="BatchImportParser"/>/<see cref="BatchImportResolver"/> pipeline as Text mode.
/// </summary>
public static class LinkImporter
{
    public static bool IsSupported(string url) =>
        !BatchImportUrlResolver.IsFolderLink(url)
        && (BatchImportUrlResolver.TryExtractFileId(url) is not null
            || DeckSiteImporter.Match(url) is not null
            || CardLinkResolver.TryParse(url) is not null);

    public static async Task<LinkImportResult> ImportAsync(
        MpcFillApiClient api,
        SearchFilters filters,
        IReadOnlyList<string> urls,
        string groupName,
        IProgress<(int Done, int Total)>? progress = null,
        IProgress<TimeSpan>? rateLimitWait = null,
        CancellationToken ct = default)
    {
        var slots = new List<CardSlot>();
        var searchLines = new List<string>();
        var warnings = new List<string>();
        var unresolvedCount = 0;

        foreach (var url in urls)
        {
            if (BatchImportUrlResolver.IsFolderLink(url))
            {
                unresolvedCount++;
                warnings.Add(
                    "Folder links aren't supported — this would need a Google Drive API key this "
                    + "app doesn't have. Paste individual file links, or use Text/CSV import instead.");
                continue;
            }

            var driveId = BatchImportUrlResolver.TryExtractFileId(url);
            if (driveId is not null)
            {
                slots.Add(new CardSlot { FrontId = driveId, FrontName = driveId, SourceFile = groupName });
                continue;
            }

            var deckMatch = DeckSiteImporter.Match(url);
            if (deckMatch is not null)
            {
                try
                {
                    var deck = await DeckSiteImporter.FetchAsync(api.Http, deckMatch, ct).ConfigureAwait(false);
                    searchLines.Add(deck.DeckText);
                }
                catch (NotSupportedException ex)
                {
                    unresolvedCount++;
                    warnings.Add(ex.Message);
                }
                catch (HttpRequestException ex)
                {
                    unresolvedCount++;
                    warnings.Add($"Could not fetch {DeckSiteImporter.DisplayName(deckMatch.Site)} deck: {ex.Message}");
                }

                continue;
            }

            var link = CardLinkResolver.TryParse(url);
            if (link is null)
            {
                unresolvedCount++;
                warnings.Add($"Not a recognised Drive file link, card link, or supported deck URL: \"{url}\".");
                continue;
            }

            try
            {
                searchLines.Add($"1x {await CardLinkResolver.ResolveNameAsync(api.Http, link, ct).ConfigureAwait(false)}");
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException)
            {
                if (link.FallbackName is { } fallback)
                {
                    searchLines.Add($"1x {fallback}");
                }
                else
                {
                    unresolvedCount++;
                    warnings.Add($"Could not identify the card at \"{url}\": {ex.Message}");
                }
            }
        }

        var driveLinkCount = slots.Count;

        if (searchLines.Count > 0)
        {
            var parseResult = BatchImportParser.ParseText(string.Join('\n', searchLines));
            warnings.AddRange(parseResult.Warnings);

            if (parseResult.Lines.Count > 0)
            {
                var resolveResult = await new BatchImportResolver(api)
                    .ResolveAsync(parseResult.Lines, filters, groupName, progress, rateLimitWait, ct)
                    .ConfigureAwait(false);

                slots.AddRange(resolveResult.Resolved.Select(r => r.Slot));
                unresolvedCount += resolveResult.Unresolved.Count;
            }
        }

        return new LinkImportResult(slots, driveLinkCount, searchLines.Count > 0, unresolvedCount, warnings);
    }
}
