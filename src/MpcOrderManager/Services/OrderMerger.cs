using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

public static class OrderMerger
{
    /// <summary>
    /// Concatenates orders in the given sequence into one order whose backs are group backs.
    /// Duplicate images are kept as separate slots — merging two orders always yields the sum of
    /// their card counts.
    /// </summary>
    /// <param name="defaultBack">
    /// Back for a group whose order has neither a group back nor a global &lt;cardback&gt;.
    /// </param>
    /// <remarks>
    /// A group keeps the back it first arrived with. Cards that arrive later in a same-named group
    /// with a different back get that back as an explicit card back override, so no card silently
    /// changes which back it prints with.
    /// </remarks>
    public static MpcOrder Merge(
        IReadOnlyList<MpcOrder> orders,
        CardBack defaultBack,
        OrderDetails? details = null)
    {
        ArgumentNullException.ThrowIfNull(orders);
        ArgumentNullException.ThrowIfNull(defaultBack);

        var merged = new MpcOrder();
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

            // Groups without cards (empty explicit groups) still carry their back.
            foreach (var (group, back) in order.GroupBacks)
            {
                merged.GroupBacks.TryAdd(group, back);
            }

            foreach (var slot in order.Slots)
            {
                var copy = slot.Clone();
                var ownBack = order.GroupBacks.TryGetValue(slot.SourceFile, out var groupBack) ? groupBack
                    : order.GlobalBack is { IsEmpty: false } globalBack ? globalBack
                    : defaultBack;
                if (!merged.GroupBacks.TryAdd(slot.SourceFile, ownBack)
                    && !merged.GroupBacks[slot.SourceFile].IsSameAs(ownBack)
                    && !copy.HasBackOverride)
                {
                    copy.SetBackOverride(ownBack);
                }

                merged.Slots.Add(copy);
            }
        }

        return merged;
    }
}
