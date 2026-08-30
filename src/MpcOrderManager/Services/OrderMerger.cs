using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>A distinct global cardback found while merging, and which files use it.</summary>
public sealed record CardbackOption(
    string CardbackId,
    IReadOnlyList<string> UsedByFiles,
    string? CustomCardbackImagePath = null)
{
    public int FileCount => UsedByFiles.Count;

    public bool HasCustomCardback => !string.IsNullOrWhiteSpace(CustomCardbackImagePath);
}

/// <summary>
/// Thrown by <see cref="OrderMerger.Merge"/> when an order using a custom local cardback would
/// lose the merge's cardback conflict — there is no way to express "this card's back is a custom
/// local image" as a per-slot override (<see cref="CardSlot.BackId"/> is Drive-id-only), so
/// silently falling back would risk a card printing with the wrong art.
/// </summary>
public sealed class UnsupportedCardbackMergeException(string message) : Exception(message);

public static class OrderMerger
{
    /// <summary>
    /// Distinct global cardbacks across the given orders. More than one entry means the
    /// caller must ask the user which to keep before merging. Grouped by (id, custom image path)
    /// rather than id alone, so two orders with different custom-local backs that happen to
    /// share a placeholder id are never treated as "the same option".
    /// </summary>
    public static IReadOnlyList<CardbackOption> FindCardbackOptions(IEnumerable<MpcOrder> orders)
    {
        var list = orders
            .Where(o => !string.IsNullOrWhiteSpace(o.CardbackId))
            .GroupBy(o => (o.CardbackId!, o.CustomCardbackImagePath))
            .Select(g => new CardbackOption(
                g.Key.Item1,
                g.SelectMany(o => o.SourceFiles).Distinct().ToList(),
                g.Key.CustomCardbackImagePath))
            .ToList();

        var backlessFiles = orders
            .Where(o => string.IsNullOrWhiteSpace(o.CardbackId))
            .SelectMany(o => o.SourceFiles)
            .Distinct()
            .ToList();
        if (backlessFiles.Count > 0)
        {
            list.Add(new CardbackOption(
                string.Empty,
                backlessFiles,
                CustomCardbackImagePath: null));
        }
        return list;
    }

    /// <summary>
    /// Concatenates orders in the given sequence. Duplicate images are kept as separate
    /// slots — merging two orders always yields the sum of their card counts.
    /// </summary>
    /// <param name="chosenCardback">
    /// Global cardback for the merged order. Slots whose back matched their own source
    /// order's cardback stay implicit; a slot that would otherwise silently change its
    /// back is pinned to an explicit override.
    /// </param>
    public static MpcOrder Merge(
        IReadOnlyList<MpcOrder> orders,
        CardbackOption? chosenCardback,
        OrderDetails? details = null)
    {
        ArgumentNullException.ThrowIfNull(orders);

        // An order whose custom local cardback would lose this merge has no lossless per-slot
        // fallback (CardSlot.BackId is Drive-id-only) — refuse rather than risk the wrong art
        // silently printing on a card. This mirrors the "cardback safety property" already
        // enforced below for ordinary Drive-id conflicts.
        foreach (var order in orders)
        {
            if (order.HasCustomCardback && !Matches(order, chosenCardback))
            {
                var files = string.Join(", ", order.SourceFiles);
                throw new UnsupportedCardbackMergeException(
                    $"'{files}' uses a custom local card back, which can't be preserved as a "
                    + "per-card override. Pick that order's back as the merge target, or remove "
                    + "it from the merge.");
            }
        }

        var merged = new MpcOrder { CardbackId = chosenCardback?.CardbackId };

        // The winning order's custom cardback (if any) carries over onto the merged order —
        // found by matching chosenCardbackId back to its source order, since callers only pass
        // the chosen id/string, not the full CardbackOption.
        var winner = orders.FirstOrDefault(o => o.HasCustomCardback && Matches(o, chosenCardback));
        if (winner is not null)
        {
            merged.CustomCardbackImagePath = winner.CustomCardbackImagePath;
            merged.CardbackName = winner.CardbackName;
            merged.CardbackQuery = winner.CardbackQuery;
        }

        if (details is not null)
        {
            merged.Details.Stock = details.Stock;
            merged.Details.Foil = details.Foil;
        }
        else if (orders.Count > 0)
        {
            merged.Details.Stock = orders[0].Details.Stock;
            merged.Details.Foil = orders[0].Details.Foil;
        }

        foreach (var order in orders)
        {
            foreach (var file in order.SourceFiles)
            {
                if (!merged.SourceFiles.Contains(file))
                {
                    merged.SourceFiles.Add(file);
                }
            }

            foreach (var slot in order.Slots)
            {
                var copy = slot.Clone();

                // A slot that relied on its own order's cardback would silently change
                // appearance under a different global back — make its original back explicit.
                if (!copy.HasBackOverride
                    && !string.IsNullOrWhiteSpace(order.CardbackId)
                    && !Matches(order, chosenCardback))
                {
                    copy.BackId = order.CardbackId;
                    copy.BackName = order.CardbackName ?? order.CardbackId;
                    copy.BackQuery = order.CardbackQuery;
                }

                merged.Slots.Add(copy);
            }
        }

        return merged;
    }

    /// <summary>Compatibility overload for non-custom Drive-id-only callers.</summary>
    public static MpcOrder Merge(IReadOnlyList<MpcOrder> orders, string? chosenCardbackId, OrderDetails? details = null)
    {
        var options = FindCardbackOptions(orders);
        var matching = options.Where(o => o.CardbackId == chosenCardbackId).ToList();
        if (matching.Count > 1)
            throw new UnsupportedCardbackMergeException("A placeholder id identifies multiple custom card backs; select a complete cardback option.");
        return Merge(orders, matching.SingleOrDefault(), details);
    }

    private static bool Matches(MpcOrder order, CardbackOption? option) =>
        option is not null
        && string.Equals(order.CardbackId, option.CardbackId, StringComparison.Ordinal)
        && string.Equals(order.CustomCardbackImagePath, option.CustomCardbackImagePath, StringComparison.OrdinalIgnoreCase);
}
