using MpcOrderManager.Models;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

/// <summary>
/// The safety property that matters most when merging: no card may silently change which back
/// it prints with. Each opened order becomes a group with its own back, and cards opened into a
/// same-named group that already has another back keep theirs as card back overrides.
/// </summary>
public class CardbackIntegrityTests
{
    [SkippableFact]
    public void MergingFilesWithDifferentBacks_NeverChangesAnyCardsEffectiveBack()
    {
        Skip.IfNot(RealOrderFiles.Available);

        var orders = RealOrderFiles.All().Select(OrderXmlSerializer.Load).ToList();
        var defaultBack = orders.Select(o => o.GlobalBack).First(b => !b.IsEmpty);

        // Effective back of every card before merging; an order without <cardback> takes the default.
        var expected = orders
            .SelectMany(o => o.Slots.Select(s => (s.BackOverride ?? (o.GlobalBack.IsEmpty ? defaultBack : o.GlobalBack)).Key))
            .ToList();

        var merged = OrderMerger.Merge(orders, defaultBack);

        // ...and after export (most-used back as <cardback>, <backs> for the rest) and reload.
        var reloaded = OrderXmlSerializer.Parse(OrderXmlSerializer.Build(merged), "merged");
        var actual = reloaded.Slots.Select(s => reloaded.EffectiveBack(s).Key).ToList();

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

    [Fact]
    public void OpeningIntoSameNamedGroupWithOtherBack_PinsIncomingCardsBack()
    {
        var existing = Group("Deck", new CardBack("BACK1"), "F1");
        var incoming = XmlOrder("Deck", "BACK2", "F2");

        var merged = OrderMerger.Merge([existing, incoming], CardBack.None);

        Assert.Equal("BACK1", merged.GroupBack("Deck").Id);
        Assert.False(merged.Slots[0].HasBackOverride);
        Assert.Equal("BACK2", merged.Slots[1].BackId);
        Assert.Equal(["BACK1", "BACK2"], merged.Slots.Select(s => merged.EffectiveBack(s).Id));

        var reloaded = OrderXmlSerializer.Parse(OrderXmlSerializer.Build(merged), "m");
        Assert.Equal(["BACK1", "BACK2"], reloaded.Slots.Select(s => reloaded.EffectiveBack(s).Id));
    }

    [Fact]
    public void OpeningCustomBackIntoSameNamedGroup_PinsCustomImageAsOverride()
    {
        var existing = Group("Deck", new CardBack("BACK1"), "F1");
        var incoming = XmlOrder("Deck", "PLACEHOLDER", "F2");
        incoming.CardbackName = "Placeholder Back";
        incoming.CustomCardbackImagePath = @"C:\backs\mine.png";

        var merged = OrderMerger.Merge([existing, incoming], CardBack.None);

        Assert.Equal(@"C:\backs\mine.png", merged.Slots[1].CustomBackImagePath);
        Assert.Equal("PLACEHOLDER", merged.Slots[1].BackId);

        var built = OrderXmlSerializer.Build(merged);
        Assert.Equal("BACK1", built.Root!.Element("cardback")!.Value);
        var back = Assert.Single(built.Root.Element("backs")!.Elements("card"));
        Assert.Equal("1", back.Element("slots")!.Value);
        Assert.Equal(OrderXmlSerializer.LocalFileSourceType, back.Element("sourceType")!.Value);
    }

    [Fact]
    public void OpeningIntoEmptyExplicitGroup_KeepsThatGroupsBack()
    {
        var existing = new MpcOrder();
        existing.GroupBacks["Deck"] = new CardBack("BACK1");
        var incoming = XmlOrder("Deck", "BACK2", "F1");

        var merged = OrderMerger.Merge([existing, incoming], CardBack.None);

        Assert.Equal("BACK1", merged.GroupBack("Deck").Id);
        Assert.Equal("BACK2", merged.EffectiveBack(merged.Slots[0]).Id);
    }

    [Fact]
    public void OpeningXmlWithoutCardback_TakesTheDefaultCardBack()
    {
        var merged = OrderMerger.Merge([XmlOrder("a.xml", null, "F1")], new CardBack("DEFAULT"));

        Assert.Equal("DEFAULT", merged.GroupBack("a.xml").Id);
        Assert.False(merged.Slots[0].HasBackOverride);
    }

    [Fact]
    public void OpeningXml_KeepsItsSparseBacksAsOverrides()
    {
        var incoming = XmlOrder("a.xml", "BACK1", "F1", "F2");
        incoming.Slots[1].BackId = "BACK2";

        var merged = OrderMerger.Merge([incoming], CardBack.None);

        Assert.Equal("BACK1", merged.GroupBack("a.xml").Id);
        Assert.Null(merged.Slots[0].BackOverride);
        Assert.Equal("BACK2", merged.Slots[1].BackOverride!.Id);
    }

    [Fact]
    public void Export_MostUsedBackBecomesCardback()
    {
        var order = Group("A", new CardBack("BACK1"), "F1");
        order.GroupBacks["B"] = new CardBack("BACK2");
        order.Slots.Add(Slot("F2", "B"));
        order.Slots.Add(Slot("F3", "B"));

        var root = OrderXmlSerializer.Build(order).Root!;

        Assert.Equal("BACK2", root.Element("cardback")!.Value);
        var back = Assert.Single(root.Element("backs")!.Elements("card"));
        Assert.Equal("BACK1", back.Element("id")!.Value);
        Assert.Equal("0", back.Element("slots")!.Value);
    }

    [Fact]
    public void Export_TiedBacks_EarliestGroupWins()
    {
        var order = Group("A", new CardBack("BACK1"), "F1");
        order.GroupBacks["B"] = new CardBack("BACK2");
        order.Slots.Add(Slot("F2", "B"));

        var root = OrderXmlSerializer.Build(order).Root!;

        Assert.Equal("BACK1", root.Element("cardback")!.Value);
        Assert.Equal("1", Assert.Single(root.Element("backs")!.Elements("card")).Element("slots")!.Value);
    }

    [Fact]
    public void Export_CardBackOverrideEqualToWinner_WritesNoBacksEntry()
    {
        var order = Group("A", new CardBack("BACK1"), "F1", "F2");
        order.Slots[1].SetBackOverride(new CardBack("BACK1"));

        var root = OrderXmlSerializer.Build(order).Root!;

        Assert.Null(root.Element("backs"));
        // Resolving for export never mutates the working set's override.
        Assert.True(order.Slots[1].HasBackOverride);
    }

    private static CardSlot Slot(string id, string group) =>
        new() { FrontId = id, FrontName = id + ".png", SourceFile = group };

    private static MpcOrder Group(string group, CardBack back, params string[] frontIds)
    {
        var order = new MpcOrder();
        order.GroupBacks[group] = back;
        foreach (var id in frontIds) order.Slots.Add(Slot(id, group));
        return order;
    }

    /// <summary>An order as <see cref="OrderXmlSerializer.Parse"/> returns it: one global back, no group backs.</summary>
    private static MpcOrder XmlOrder(string group, string? cardbackId, params string[] frontIds)
    {
        var order = new MpcOrder { CardbackId = cardbackId };
        order.SourceFiles.Add(group);
        foreach (var id in frontIds) order.Slots.Add(Slot(id, group));
        return order;
    }
}
