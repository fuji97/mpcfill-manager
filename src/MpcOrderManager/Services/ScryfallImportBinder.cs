using System.Text.Json;

namespace MpcOrderManager.Services;

/// <summary>
/// Gives every card a deck import created its Scryfall binding: a Scryfall id the deck site
/// supplied binds directly; otherwise the line's set + collector number, else its exact name, is
/// looked up through <c>/cards/collection</c>. Binding is best-effort — a failed lookup leaves
/// cards unbound and never fails the import.
/// </summary>
public static class ScryfallImportBinder
{
    public static async Task BindAsync(
        ScryfallClient scryfall, IReadOnlyList<ResolvedImportLine> resolved, CancellationToken cancellationToken = default)
    {
        var lookups = new List<(ResolvedImportLine Line, ScryfallIdentifier Identifier)>();
        foreach (var line in resolved)
        {
            var source = line.Source;
            if (Guid.TryParse(source.ScryfallId, out var pinned))
            {
                line.Slot.ScryfallId = pinned.ToString("D");
            }
            else if (source.CardType != "CARDBACK" && source.FrontQuery.Length > 0)
            {
                lookups.Add((line, source is { SetCode: { } set, CollectorNumber: { } number }
                    ? ScryfallIdentifier.ByPrinting(set, number)
                    : ScryfallIdentifier.ByName(source.FrontQuery)));
            }
        }

        if (lookups.Count == 0)
        {
            return;
        }

        IReadOnlyDictionary<ScryfallIdentifier, ScryfallCard> found;
        try
        {
            found = await scryfall.GetCollectionAsync(lookups.Select(l => l.Identifier), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return;
        }

        foreach (var (line, identifier) in lookups)
        {
            if (found.TryGetValue(identifier, out var card) && Guid.TryParse(card.Id, out var id))
            {
                line.Slot.ScryfallId = id.ToString("D");
            }
        }
    }
}
