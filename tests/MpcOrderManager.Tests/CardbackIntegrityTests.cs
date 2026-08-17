using MpcOrderManager.Models;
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

    private static CardSlot Slot(string id, string name) => new() { FrontId = id, FrontName = name };

    /// <summary>
    /// When the order carrying a custom local cardback wins the merge, its custom image and
    /// placeholder identity carry over onto the merged order untouched, and none of its own
    /// cards get a spurious per-slot override (they already agree with the chosen back).
    /// </summary>
    [Fact]
    public void MergingWithCustomCardbackWinner_CarriesCustomImageThrough()
    {
        var custom = new MpcOrder { SourceFiles = { "custom.xml" } };
        custom.ApplyCustomCardback(@"C:\temp\back.png", "BACKDRIVE", "Placeholder Back", "query");
        custom.Slots.Add(Slot("A", "Card A.png"));

        var plain = new MpcOrder { CardbackId = "PLAINBACK", SourceFiles = { "plain.xml" } };
        plain.Slots.Add(Slot("B", "Card B.png"));

        var merged = OrderMerger.Merge([custom, plain], chosenCardbackId: "BACKDRIVE");

        Assert.True(merged.HasCustomCardback);
        Assert.Equal(@"C:\temp\back.png", merged.CustomCardbackImagePath);
        Assert.Equal("Placeholder Back", merged.CardbackName);
        Assert.Equal("query", merged.CardbackQuery);

        // custom.xml's own card already agreed with the chosen back — no override needed.
        Assert.False(merged.Slots[0].HasCustomBack);
        // plain.xml's card relied on a different back and must get an explicit override.
        Assert.True(merged.Slots[1].HasCustomBack);
        Assert.Equal("PLAINBACK", merged.Slots[1].BackId);
    }

    /// <summary>
    /// An order with a custom local cardback has no lossless way to express "this card's back
    /// is a custom local image" as a per-slot override if it loses the merge — CardSlot.BackId
    /// is Drive-id-only. The merge must refuse rather than silently print the wrong art.
    /// </summary>
    [Fact]
    public void MergingWithCustomCardbackLoser_ThrowsRatherThanCorrupting()
    {
        var custom = new MpcOrder { SourceFiles = { "custom.xml" } };
        custom.ApplyCustomCardback(@"C:\temp\back.png", "BACKDRIVE", "Placeholder Back", null);
        custom.Slots.Add(Slot("A", "Card A.png"));

        var plain = new MpcOrder { CardbackId = "PLAINBACK", SourceFiles = { "plain.xml" } };
        plain.Slots.Add(Slot("B", "Card B.png"));

        var ex = Assert.Throws<UnsupportedCardbackMergeException>(
            () => OrderMerger.Merge([custom, plain], chosenCardbackId: "PLAINBACK"));

        Assert.Contains("custom.xml", ex.Message);
    }

    /// <summary>
    /// Two orders with different custom-local backs that happen to share a placeholder id must
    /// still be treated as distinct options — otherwise one custom image would silently be
    /// discarded as "the same" as the other during conflict resolution.
    /// </summary>
    [Fact]
    public void FindCardbackOptions_DistinguishesCustomBacksSharingAPlaceholderId()
    {
        var first = new MpcOrder { SourceFiles = { "one.xml" } };
        first.ApplyCustomCardback(@"C:\temp\back1.png", "SHAREDID", "Placeholder", null);
        first.Slots.Add(Slot("A", "Card A.png"));

        var second = new MpcOrder { SourceFiles = { "two.xml" } };
        second.ApplyCustomCardback(@"C:\temp\back2.png", "SHAREDID", "Placeholder", null);
        second.Slots.Add(Slot("B", "Card B.png"));

        var options = OrderMerger.FindCardbackOptions([first, second]);

        Assert.Equal(2, options.Count);
    }

    [Fact]
    public void Merge_CustomBacksWithSharedPlaceholder_PreservesOnlySelectedImage()
    {
        var first = new MpcOrder { SourceFiles = { "one.xml" } };
        first.ApplyCustomCardback(@"C:\temp\back1.png", "SHAREDID", "One", null);
        first.Slots.Add(Slot("A", "Card A.png"));
        var second = new MpcOrder { SourceFiles = { "two.xml" } };
        second.ApplyCustomCardback(@"C:\temp\back2.png", "SHAREDID", "Two", null);
        second.Slots.Add(Slot("B", "Card B.png"));

        var option = Assert.Single(OrderMerger.FindCardbackOptions([first, second]), o => o.CustomCardbackImagePath == first.CustomCardbackImagePath);
        Assert.Throws<UnsupportedCardbackMergeException>(() => OrderMerger.Merge([first, second], option));
    }
}
