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
/// card directly, deck URLs and card links become <see cref="PendingImportLine"/>s resolved
/// through the same <see cref="BatchImportResolver"/> pipeline as Text mode, then (given a
/// <see cref="ScryfallClient"/>) bound to Scryfall by <see cref="ScryfallImportBinder"/>.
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
        CancellationToken ct = default,
        ScryfallClient? scryfall = null)
    {
        var slots = new List<CardSlot>();
        var searchLines = new List<PendingImportLine>();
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
                    searchLines.AddRange(deck.Lines);
                    warnings.AddRange(deck.Warnings);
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

            string name;
            try
            {
                name = await CardLinkResolver.ResolveNameAsync(api.Http, link, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException)
            {
                if (link.FallbackName is not { } fallback)
                {
                    unresolvedCount++;
                    warnings.Add($"Could not identify the card at \"{url}\": {ex.Message}");
                    continue;
                }

                name = fallback;
            }

            var parsed = BatchImportParser.ParseText($"1x {name}");
            searchLines.AddRange(parsed.Lines);
            warnings.AddRange(parsed.Warnings);
        }

        var driveLinkCount = slots.Count;

        if (searchLines.Count > 0)
        {
            var lines = CapToProjectMaximum(searchLines, warnings);
            var resolveResult = await new BatchImportResolver(api)
                .ResolveAsync(lines, filters, groupName, progress, rateLimitWait, ct)
                .ConfigureAwait(false);

            if (scryfall is not null)
            {
                await ScryfallImportBinder.BindAsync(scryfall, resolveResult.Resolved, ct).ConfigureAwait(false);
            }

            slots.AddRange(resolveResult.Resolved.Select(r => r.Slot));
            unresolvedCount += resolveResult.Unresolved.Count;
        }

        return new LinkImportResult(slots, driveLinkCount, searchLines.Count > 0, unresolvedCount, warnings);
    }

    /// <summary>Drops the lines that would take the whole import past the project maximum.</summary>
    private static List<PendingImportLine> CapToProjectMaximum(List<PendingImportLine> lines, List<string> warnings)
    {
        var total = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            total += lines[i].Quantity;
            if (total > BracketCalculator.ProjectMaxSize)
            {
                warnings.Add(
                    $"\"{lines[i].FrontQuery}\" and later cards dropped: importing would exceed the "
                    + $"{BracketCalculator.ProjectMaxSize}-card project maximum.");
                return lines.GetRange(0, i);
            }
        }

        return lines;
    }
}
