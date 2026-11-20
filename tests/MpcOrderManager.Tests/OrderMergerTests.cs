using MpcOrderManager.Models;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class OrderMergerTests
{
    private static MpcOrder MakeOrder(string file, string cardback, params string[] frontIds)
    {
        var order = new MpcOrder { CardbackId = cardback };
        order.SourceFiles.Clear();
        order.SourceFiles.Add(file);
        foreach (var id in frontIds)
        {
            order.Slots.Add(new CardSlot { FrontId = id, FrontName = id + ".png", SourceFile = file });
        }

        return order;
    }

    [Fact]
    public void Merge_KeepsDuplicates_AndSumsCounts()
    {
        var a = MakeOrder("a", "BACK1", "X", "Y");
        var b = MakeOrder("b", "BACK1", "Y", "Z");   // Y appears in both

        var merged = OrderMerger.Merge([a, b], CardBack.None);

        // Per the chosen policy, duplicates are preserved as separate physical cards.
        Assert.Equal(4, merged.Quantity);
        Assert.Equal(2, merged.Slots.Count(s => s.FrontId == "Y"));
        Assert.Equal(["a", "b"], merged.SourceFiles);
    }

    [Fact]
    public void Merge_ProducesContiguousSlotsFromZero()
    {
        var merged = OrderMerger.Merge(
            [MakeOrder("a", "BACK1", "X", "Y"), MakeOrder("b", "BACK1", "Z")],
            CardBack.None);

        var built = OrderXmlSerializer.Build(merged);
        var slots = built.Root!.Element("fronts")!.Elements("card")
            .SelectMany(c => c.Element("slots")!.Value.Split(','))
            .Select(int.Parse)
            .OrderBy(i => i)
            .ToList();

        Assert.Equal(Enumerable.Range(0, 3), slots);
    }

    [Fact]
    public void Merge_EachFileBecomesAGroupWithItsOwnBack()
    {
        var merged = OrderMerger.Merge(
            [MakeOrder("a", "BACK1", "X"), MakeOrder("b", "BACK2", "Y")],
            CardBack.None);

        Assert.Equal("BACK1", merged.GroupBack("a").Id);
        Assert.Equal("BACK2", merged.GroupBack("b").Id);
        Assert.All(merged.Slots, s => Assert.False(s.HasBackOverride));
        Assert.True(merged.GlobalBack.IsEmpty);

        // And the export writes the other group's back as a real <backs> entry.
        var rebuilt = OrderXmlSerializer.Parse(OrderXmlSerializer.Build(merged), "m");
        Assert.Equal("BACK1", rebuilt.CardbackId);
        Assert.Equal("BACK2", rebuilt.Slots[1].BackId);
    }

    [Fact]
    public void Merge_CustomBacksAreCarriedThrough()
    {
        var a = MakeOrder("a", "BACK1", "X");
        a.Slots[0].BackId = "CUSTOM";
        a.Slots[0].BackName = "Custom.png";

        var merged = OrderMerger.Merge([a], CardBack.None);

        Assert.Equal("CUSTOM", merged.Slots[0].BackId);
    }

    [Fact]
    public void Merge_KeepsTheFirstOrdersSlotsFirstAndUnchanged()
    {
        var a = MakeOrder("a", "BACK1", "X", "Y");
        var b = MakeOrder("a", "BACK2", "Z"); // same group name, different back

        var merged = OrderMerger.Merge([a, b], CardBack.None);

        Assert.Equal(["X", "Y"], merged.Slots.Take(2).Select(s => s.FrontId));
        Assert.All(merged.Slots.Take(2), s =>
        {
            Assert.Equal("a", s.SourceFile);
            Assert.False(s.HasBackOverride);
        });
        Assert.Equal("Z", merged.Slots[2].FrontId);
        Assert.Equal("BACK2", merged.Slots[2].BackId);
    }

    [Fact]
    public void Merge_UsesSuppliedDetails_OverSourceValues()
    {
        var a = MakeOrder("a", "BACK1", "X");
        a.Details.Stock = "(S30) Standard Smooth";

        var merged = OrderMerger.Merge([a], CardBack.None,
            new OrderDetails { Stock = "(S33) Superior Smooth", Foil = true });

        Assert.Equal("(S33) Superior Smooth", merged.Details.Stock);
        Assert.True(merged.Details.Foil);
    }

    [SkippableFact]
    public void Merge_AllRealOrders_PreservesTotalCardCount()
    {
        Skip.IfNot(RealOrderFiles.Available);

        var orders = RealOrderFiles.All().Select(OrderXmlSerializer.Load).ToList();
        var expected = orders.Sum(o => o.Quantity);

        var merged = OrderMerger.Merge(orders, orders.Select(o => o.GlobalBack).First(b => !b.IsEmpty));

        Assert.Equal(expected, merged.Quantity);

        // Round-trip the merged order to prove a real 800+ card export stays intact.
        var rebuilt = OrderXmlSerializer.Parse(OrderXmlSerializer.Build(merged), "merged");
        Assert.Equal(expected, rebuilt.Quantity);
        for (var i = 0; i < expected; i++)
        {
            Assert.Equal(merged.Slots[i].FrontId, rebuilt.Slots[i].FrontId);
            Assert.Equal(merged.EffectiveBack(merged.Slots[i]).Key, rebuilt.EffectiveBack(rebuilt.Slots[i]).Key);
        }
    }

    [Fact]
    public void Merge_StampsBackNameAndQueryFromSourceOrder()
    {
        var a = new MpcOrder { CardbackId = "BACK1", CardbackName = "Back One", CardbackQuery = "back1 query" };
        a.SourceFiles.Add("a.xml");
        a.Slots.Add(new CardSlot { FrontId = "F1", FrontName = "F1.png", SourceFile = "Deck" });

        var b = new MpcOrder { CardbackId = "BACK2", CardbackName = "Back Two", CardbackQuery = "back2 query" };
        b.SourceFiles.Add("b.xml");
        b.Slots.Add(new CardSlot { FrontId = "F2", FrontName = "F2.png", SourceFile = "Deck" });

        var merged = OrderMerger.Merge([a, b], CardBack.None);

        // b opened into the same group with a different back: its card back override must carry
        // the source's BackName and BackQuery so it stays identifiable.
        Assert.Equal("Back One", merged.GroupBack("Deck").Name);
        Assert.Equal("BACK2", merged.Slots[1].BackId);
        Assert.Equal("Back Two", merged.Slots[1].BackName);
        Assert.Equal("back2 query", merged.Slots[1].BackQuery);
    }
}
