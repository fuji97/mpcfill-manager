using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

/// <summary>
/// The safety property that matters most when merging: no card may silently change
/// which back it prints with just because the merged order picked a different global back.
/// </summary>
public class CardbackIntegrityTests
{
    [SkippableFact]
    public void MergingFilesWithDifferentBacks_NeverChangesAnyCardsEffectiveBack()
    {
        Skip.IfNot(RealOrderFiles.Available);

        var orders = RealOrderFiles.All().Select(OrderXmlSerializer.Load).ToList();
        var options = OrderMerger.FindCardbackOptions(orders);

        // The corpus genuinely disagrees, so this exercises the real conflict path.
        Assert.True(options.Count > 1, "expected the sample orders to disagree on cardback");

        // Effective back of every card before merging.
        var expected = orders
            .SelectMany(o => o.Slots.Select(s => s.BackId ?? o.CardbackId))
            .ToList();

        var chosen = options.OrderByDescending(o => o.FileCount).First().CardbackId;
        var merged = OrderMerger.Merge(orders, chosen);

        // ...and after a full save/load cycle.
        var reloaded = OrderXmlSerializer.Parse(OrderXmlSerializer.Build(merged), "merged");
        var actual = reloaded.Slots.Select(s => s.BackId ?? reloaded.CardbackId).ToList();

        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(expected, actual);
    }

    [SkippableFact]
    public void MergingAllRealOrders_ExceedsMpcMaximum()
    {
        Skip.IfNot(RealOrderFiles.Available);

        var total = RealOrderFiles.All().Select(OrderXmlSerializer.Load).Sum(o => o.Quantity);

        // 837 cards across the corpus: the app must flag this rather than export silently.
        Assert.True(BracketCalculator.ExceedsMaxSize(total));
        Assert.Equal(BracketCalculator.ProjectMaxSize, BracketCalculator.ForQuantity(total));
    }
}
