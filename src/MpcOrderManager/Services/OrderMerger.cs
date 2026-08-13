using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>A distinct global cardback found while merging, and which files use it.</summary>
public sealed record CardbackOption(string CardbackId, IReadOnlyList<string> UsedByFiles)
{
    public int FileCount => UsedByFiles.Count;
}

public static class OrderMerger
{
    /// <summary>
    /// Distinct global cardbacks across the given orders. More than one entry means the
    /// caller must ask the user which to keep before merging.
    /// </summary>
    public static IReadOnlyList<CardbackOption> FindCardbackOptions(IEnumerable<MpcOrder> orders) =>
        orders
            .Where(o => !string.IsNullOrWhiteSpace(o.CardbackId))
            .GroupBy(o => o.CardbackId!)
            .Select(g => new CardbackOption(
                g.Key,
                g.SelectMany(o => o.SourceFiles).Distinct().ToList()))
            .ToList();

    /// <summary>
    /// Concatenates orders in the given sequence. Duplicate images are kept as separate
    /// slots — merging two orders always yields the sum of their card counts.
    /// </summary>
    /// <param name="chosenCardbackId">
    /// Global cardback for the merged order. Slots whose back matched their own source
    /// order's cardback stay implicit; a slot that would otherwise silently change its
    /// back is pinned to an explicit override.
    /// </param>
    public static MpcOrder Merge(
        IReadOnlyList<MpcOrder> orders,
        string? chosenCardbackId,
        OrderDetails? details = null)
    {
        ArgumentNullException.ThrowIfNull(orders);

        var merged = new MpcOrder { CardbackId = chosenCardbackId };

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
                if (!copy.HasCustomBack
                    && !string.IsNullOrWhiteSpace(order.CardbackId)
                    && order.CardbackId != chosenCardbackId)
                {
                    copy.BackId = order.CardbackId;
                    copy.BackName = order.CardbackId;
                }

                merged.Slots.Add(copy);
            }
        }

        return merged;
    }
}
