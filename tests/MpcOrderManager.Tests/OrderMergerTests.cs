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

        var merged = OrderMerger.Merge([a, b], "BACK1");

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
            "BACK1");

        var built = OrderXmlSerializer.Build(merged);
        var slots = built.Root!.Element("fronts")!.Elements("card")
            .SelectMany(c => c.Element("slots")!.Value.Split(','))
            .Select(int.Parse)
            .OrderBy(i => i)
            .ToList();

        Assert.Equal(Enumerable.Range(0, 3), slots);
    }

    [Fact]
    public void FindCardbackOptions_DetectsConflictAndReportsFiles()
    {
        var options = OrderMerger.FindCardbackOptions(
        [
            MakeOrder("a", "BACK1", "X"),
            MakeOrder("b", "BACK2", "Y"),
            MakeOrder("c", "BACK1", "Z"),
        ]);

        Assert.Equal(2, options.Count);
        var back1 = options.Single(o => o.CardbackId == "BACK1");
        Assert.Equal(["a", "c"], back1.UsedByFiles);
    }

    [Fact]
    public void FindCardbackOptions_SingleBack_MeansNoConflict()
    {
        var options = OrderMerger.FindCardbackOptions(
            [MakeOrder("a", "BACK1", "X"), MakeOrder("b", "BACK1", "Y")]);

        Assert.Single(options);
    }

    [Fact]
    public void Merge_PinsOriginalBack_WhenGlobalCardbackChanges()
    {
        // b's cards relied on BACK2; merging under BACK1 must not silently reskin them.
        var merged = OrderMerger.Merge(
            [MakeOrder("a", "BACK1", "X"), MakeOrder("b", "BACK2", "Y")],
            chosenCardbackId: "BACK1");

        Assert.False(merged.Slots[0].HasCustomBack);          // already matches the global back
        Assert.Equal("BACK2", merged.Slots[1].BackId);         // preserved explicitly

        // And it must survive serialisation as a real <backs> entry.
        var rebuilt = OrderXmlSerializer.Parse(OrderXmlSerializer.Build(merged), "m");
        Assert.Equal("BACK2", rebuilt.Slots[1].BackId);
    }

    [Fact]
    public void Merge_CustomBacksAreCarriedThrough()
    {
        var a = MakeOrder("a", "BACK1", "X");
        a.Slots[0].BackId = "CUSTOM";
        a.Slots[0].BackName = "Custom.png";

        var merged = OrderMerger.Merge([a], "BACK1");

        Assert.Equal("CUSTOM", merged.Slots[0].BackId);
    }

    [Fact]
    public void Merge_UsesSuppliedDetails_OverSourceValues()
    {
        var a = MakeOrder("a", "BACK1", "X");
        a.Details.Stock = "(S30) Standard Smooth";

        var merged = OrderMerger.Merge([a], "BACK1",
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

        var merged = OrderMerger.Merge(orders, orders[0].CardbackId);

        Assert.Equal(expected, merged.Quantity);

        // Round-trip the merged order to prove a real 800+ card export stays intact.
        var rebuilt = OrderXmlSerializer.Parse(OrderXmlSerializer.Build(merged), "merged");
        Assert.Equal(expected, rebuilt.Quantity);
        for (var i = 0; i < expected; i++)
        {
            Assert.Equal(merged.Slots[i].FrontId, rebuilt.Slots[i].FrontId);
            Assert.Equal(merged.Slots[i].BackId, rebuilt.Slots[i].BackId);
        }
    }

    [Fact]
    public void Merge_StampsBackNameAndQueryFromSourceOrder()
    {
        var a = new MpcOrder { CardbackId = "BACK1", CardbackName = "Back One", CardbackQuery = "back1 query" };
        a.SourceFiles.Add("a.xml");
        a.Slots.Add(new CardSlot { FrontId = "F1", FrontName = "F1.png" });

        var b = new MpcOrder { CardbackId = "BACK2", CardbackName = "Back Two", CardbackQuery = "back2 query" };
        b.SourceFiles.Add("b.xml");
        b.Slots.Add(new CardSlot { FrontId = "F2", FrontName = "F2.png" });

        var merged = OrderMerger.Merge([a, b], "BACK1");

        // The slot from order b (which used a different cardback) must carry the source's
        // BackName and BackQuery so the per-slot override stays identifiable.
        Assert.Equal("BACK2", merged.Slots[1].BackId);
        Assert.Equal("Back Two", merged.Slots[1].BackName);
        Assert.Equal("back2 query", merged.Slots[1].BackQuery);
    }

    [Fact]
    public void FindCardbackOptions_IncludesBacklessEntry_WhenAnyOrderHasNoCardback()
    {
        var a = new MpcOrder { CardbackId = "BACK1" };
        a.SourceFiles.Add("a.xml");
        a.Slots.Add(new CardSlot { FrontId = "F1", FrontName = "F1.png" });

        var b = new MpcOrder(); // no CardbackId
        b.SourceFiles.Add("b.xml");
        b.Slots.Add(new CardSlot { FrontId = "F2", FrontName = "F2.png" });

        var options = OrderMerger.FindCardbackOptions([a, b]);
        Assert.Equal(2, options.Count);
        Assert.Contains(options, o => o.CardbackId == "BACK1" && o.UsedByFiles.Contains("a.xml"));
        var backless = Assert.Single(options, o => o.CardbackId == string.Empty);
        Assert.Contains("b.xml", backless.UsedByFiles);
    }
}
