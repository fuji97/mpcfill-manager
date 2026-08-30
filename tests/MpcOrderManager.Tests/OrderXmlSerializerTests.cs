using System.Xml.Linq;
using MpcOrderManager.Models;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class OrderXmlSerializerTests
{
    [SkippableTheory]
    [ClassData(typeof(AllRealOrdersData))]
    public void RoundTrip_PreservesEveryRealOrder(string path)
    {
        Skip.IfNot(RealOrderFiles.Available);

        var original = OrderXmlSerializer.Load(path);
        var reloaded = OrderXmlSerializer.Parse(
            OrderXmlSerializer.Build(original),
            Path.GetFileNameWithoutExtension(path));

        Assert.Equal(original.Quantity, reloaded.Quantity);
        Assert.Equal(original.CardbackId, reloaded.CardbackId);
        Assert.Equal(original.Details.Stock, reloaded.Details.Stock);
        Assert.Equal(original.Details.Foil, reloaded.Details.Foil);

        // Slot-by-slot: the front image and any custom back must land on the same index.
        for (var i = 0; i < original.Quantity; i++)
        {
            Assert.Equal(original.Slots[i].FrontId, reloaded.Slots[i].FrontId);
            Assert.Equal(original.Slots[i].FrontName, reloaded.Slots[i].FrontName);
            Assert.Equal(original.Slots[i].BackId, reloaded.Slots[i].BackId);
        }
    }

    [SkippableTheory]
    [ClassData(typeof(AllRealOrdersData))]
    public void Load_ProducesContiguousSlotsMatchingDeclaredQuantity(string path)
    {
        Skip.IfNot(RealOrderFiles.Available);

        var doc = XDocument.Load(path);
        var declared = (int?)doc.Root!.Element("details")!.Element("quantity");

        var order = OrderXmlSerializer.Load(path);

        // The corpus invariant: quantity == number of physical slots == max index + 1.
        Assert.Equal(declared, order.Quantity);
    }

    [SkippableFact]
    public void SparseBacks_SurviveRoundTrip()
    {
        Skip.IfNot(RealOrderFiles.Available);

        // mishra.xml: 23 fronts, exactly one custom back (Boggart Bog) at slot 20.
        var order = OrderXmlSerializer.Load(RealOrderFiles.Path("mishra.xml"));

        Assert.Equal(23, order.Quantity);
        var withBacks = order.Slots.Where(s => s.HasCustomBack).ToList();
        var single = Assert.Single(withBacks);
        Assert.Equal(20, order.Slots.IndexOf(single));
        Assert.Equal("1E3KZH5uCzG02nfl7nj4Z5egtDa88nXob", single.BackId);

        var rebuilt = OrderXmlSerializer.Parse(OrderXmlSerializer.Build(order), "mishra");
        Assert.Equal("1E3KZH5uCzG02nfl7nj4Z5egtDa88nXob", rebuilt.Slots[20].BackId);
        Assert.All(rebuilt.Slots.Where((_, i) => i != 20), s => Assert.False(s.HasCustomBack));
    }

    [Fact]
    public void CommaSeparatedSlots_ExpandAndRecollapse()
    {
        var xml = XDocument.Parse("""
            <order>
              <details><quantity>4</quantity><bracket>18</bracket><stock>(S33) Superior Smooth</stock><foil>false</foil></details>
              <fronts>
                <card><id>AAA</id><slots>0</slots><name>Alpha.png</name><query>alpha</query></card>
                <card><id>BBB</id><slots>1,2,3</slots><name>Beta.png</name><query>beta</query></card>
              </fronts>
              <cardback>BACK1</cardback>
            </order>
            """);

        var order = OrderXmlSerializer.Parse(xml, "test");

        Assert.Equal(4, order.Quantity);
        Assert.Equal("AAA", order.Slots[0].FrontId);
        Assert.All(order.Slots.Skip(1), s => Assert.Equal("BBB", s.FrontId));

        // The three BBB slots must regroup into a single entry, not three.
        var rebuilt = OrderXmlSerializer.Build(order);
        var cards = rebuilt.Root!.Element("fronts")!.Elements("card").ToList();
        Assert.Equal(2, cards.Count);
        Assert.Equal("1,2,3", cards[1].Element("slots")!.Value);
    }

    [Fact]
    public void Parse_RejectsQuantityThatDoesNotMatchSlots()
    {
        // An input quantity is part of the order invariant, not an advisory value to rewrite.
        var xml = XDocument.Parse("""
            <order>
              <details><quantity>99</quantity><bracket>612</bracket><stock>(S30) Standard Smooth</stock><foil>true</foil></details>
              <fronts>
                <card><id>AAA</id><slots>0</slots><name>Alpha.png</name></card>
                <card><id>BBB</id><slots>1</slots><name>Beta.png</name></card>
              </fronts>
              <cardback>BACK1</cardback>
            </order>
            """);

        Assert.Throws<InvalidDataException>(() => OrderXmlSerializer.Parse(xml, "test"));
    }

    [Fact]
    public void TypographicCharactersInNames_ArePreserved()
    {
        // Real corpus contains "The One Ring (Yuna’s Pilgrimage).png" (U+2019).
        const string name = "The One Ring (Yuna’s Pilgrimage).png";
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(new CardSlot { FrontId = "AAA", FrontName = name });

        var path = Path.Combine(Path.GetTempPath(), $"mpc_{Guid.NewGuid():N}.xml");
        try
        {
            OrderXmlSerializer.Save(order, path);
            Assert.Equal(name, OrderXmlSerializer.Load(path).Slots[0].FrontName);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MalformedXml_ThrowsInvalidData()
    {
        var notAnOrder = XDocument.Parse("<deck><card/></deck>");
        Assert.Throws<InvalidDataException>(() => OrderXmlSerializer.Parse(notAnOrder, "x"));
    }

    [Fact]
    public void BackWithoutMatchingFront_IsRejected()
    {
        var xml = XDocument.Parse("""
            <order>
              <details><quantity>1</quantity><bracket>18</bracket><stock>s</stock><foil>false</foil></details>
              <fronts><card><id>AAA</id><slots>0</slots><name>Alpha</name></card></fronts>
              <backs><card><id>ZZZ</id><slots>7</slots><name>Orphan</name></card></backs>
              <cardback>BACK1</cardback>
            </order>
            """);

        Assert.Throws<InvalidDataException>(() => OrderXmlSerializer.Parse(xml, "test"));
    }

    /// <summary>With no custom cardback, &lt;cardback&gt; stays plain text — unchanged from before this feature.</summary>
    [Fact]
    public void Build_PlainCardbackId_StaysPlainText()
    {
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(new CardSlot { FrontId = "AAA", FrontName = "Alpha.png" });

        var cardback = OrderXmlSerializer.Build(order).Root!.Element("cardback")!;

        Assert.False(cardback.HasElements);
        Assert.Equal("BACK1", cardback.Value);
    }

    /// <summary>A custom local cardback is exported as plain text holding the sanitized filename.</summary>
    [Fact]
    public void Build_CustomCardback_WritesPlainSanitizedFilename()
    {
        var order = new MpcOrder();
        order.ApplyCustomCardback(@"C:\temp\my-back.png", "BACKDRIVE", "Placeholder Back", "query");
        order.Slots.Add(new CardSlot { FrontId = "AAA", FrontName = "Alpha.png" });

        var cardback = OrderXmlSerializer.Build(order).Root!.Element("cardback")!;

        Assert.False(cardback.HasElements);
        Assert.Equal("Placeholder Back (BACKDRIVE).png", cardback.Value);
    }

    /// <summary>
    /// A user-facing XML export names the custom global back by its placeholder Drive id. The
    /// local filename form remains reserved for the self-contained project archive.
    /// </summary>
    [Fact]
    public void Save_CustomCardback_WritesPlaceholderDriveId()
    {
        var order = new MpcOrder();
        order.ApplyCustomCardback(@"C:\temp\my-back.png", "BACKDRIVE", "Placeholder Back", "query");
        order.Slots.Add(new CardSlot { FrontId = "AAA", FrontName = "Alpha.png" });

        var path = Path.Combine(Path.GetTempPath(), $"mpc_{Guid.NewGuid():N}.xml");
        try
        {
            OrderXmlSerializer.Save(order, path, useCustomCardbackPlaceholderId: true);
            Assert.Equal("BACKDRIVE", XDocument.Load(path).Root!.Element("cardback")!.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SparseBackWithNonContiguousDuplicateSlots_IsValid()
    {
        var order = new MpcOrder { CardbackId = "DEFAULT" };
        for (var i = 0; i < 570; i++)
            order.Slots.Add(new CardSlot { FrontId = $"FRONT-{i}", FrontName = $"Front {i}.png" });

        foreach (var index in new[] { 84, 453 })
        {
            order.Slots[index].BackId = "FELL-MIRE";
            order.Slots[index].BackName = "Fell Mire.png";
        }

        var document = OrderXmlSerializer.Build(order);
        var back = Assert.Single(document.Root!.Element("backs")!.Elements("card"));
        Assert.Equal("84,453", back.Element("slots")!.Value);

        var reloaded = OrderXmlSerializer.Parse(document, "test");
        Assert.Equal(570, reloaded.Quantity);
        Assert.Equal("FELL-MIRE", reloaded.Slots[84].BackId);
        Assert.Equal("FELL-MIRE", reloaded.Slots[453].BackId);
    }

    /// <summary>
    /// Parse never resolves a custom cardback's local path back from plain XML — same rule as
    /// a custom front image, since a bare filename isn't a real path outside a .mpcproj.
    /// </summary>
    [Fact]
    public void Parse_NeverResolvesCustomCardbackImagePath()
    {
        var order = new MpcOrder();
        order.ApplyCustomCardback(@"C:\temp\my-back.png", "BACKDRIVE", "Placeholder Back", "query");
        order.Slots.Add(new CardSlot { FrontId = "AAA", FrontName = "Alpha.png" });

        var reloaded = OrderXmlSerializer.Parse(OrderXmlSerializer.Build(order), "test");

        Assert.Equal("Placeholder Back (BACKDRIVE).png", reloaded.CardbackId);
        Assert.Null(reloaded.CustomCardbackImagePath);
        Assert.False(reloaded.HasCustomCardback);
    }

    [Fact]
    public void StrictParse_DuplicateBackSlot_Throws()
    {
        // Two <backs> entries both claiming slot 0 must throw on the strict path.
        var xml = XDocument.Parse("""
            <order>
              <details><quantity>1</quantity></details>
              <fronts>
                <card><id>F1</id><slots>0</slots><name>F1.png</name></card>
              </fronts>
              <backs>
                <card><id>B1</id><slots>0</slots><name>B1.png</name></card>
                <card><id>B2</id><slots>0</slots><name>B2.png</name></card>
              </backs>
              <cardback>BACK1</cardback>
            </order>
            """);
        var ex = Assert.Throws<InvalidDataException>(() => OrderXmlSerializer.Parse(xml, "test"));
        Assert.Contains("Back slot 0 is declared more than once", ex.Message);
    }

    [Fact]
    public void LenientParse_DuplicateBackSlot_CompactsToOne()
    {
        // On the lenient path, a duplicate back-slot reference is dropped, not overwritten.
        var xml = XDocument.Parse("""
            <order>
              <details><quantity>1</quantity></details>
              <fronts>
                <card><id>F1</id><slots>0</slots><name>F1.png</name></card>
              </fronts>
              <backs>
                <card><id>B1</id><slots>0</slots><name>B1.png</name></card>
                <card><id>B2</id><slots>0</slots><name>B2.png</name></card>
              </backs>
              <cardback>BACK1</cardback>
            </order>
            """);
        var result = OrderXmlSerializer.ParseSkippingInvalidSlots(xml, "test");
        Assert.Equal(1, result.SkippedSlotReferences);
        // First-seen wins.
        Assert.Equal("B1", result.Order.Slots[0].BackId);
    }

    [Fact]
    public void StrictParse_MissingIdOnFrontCard_Throws()
    {
        var xml = XDocument.Parse("""
            <order>
              <details><quantity>1</quantity></details>
              <fronts>
                <card><slots>0</slots><name>Anon.png</name></card>
              </fronts>
              <cardback>BACK1</cardback>
            </order>
            """);
        var ex = Assert.Throws<InvalidDataException>(() => OrderXmlSerializer.Parse(xml, "test"));
        Assert.Contains("missing its <id>", ex.Message);
    }

    [Fact]
    public void StrictParse_MissingIdOnBackCard_Throws()
    {
        var xml = XDocument.Parse("""
            <order>
              <details><quantity>1</quantity></details>
              <fronts>
                <card><id>F1</id><slots>0</slots><name>F1.png</name></card>
              </fronts>
              <backs>
                <card><slots>0</slots><name>Anon.png</name></card>
              </backs>
              <cardback>BACK1</cardback>
            </order>
            """);
        Assert.Throws<InvalidDataException>(() => OrderXmlSerializer.Parse(xml, "test"));
    }

    [Fact]
    public void StrictParse_MissingSlots_Throws()
    {
        var xml = XDocument.Parse("""
            <order>
              <details><quantity>1</quantity></details>
              <fronts>
                <card><id>F1</id><name>F1.png</name></card>
              </fronts>
              <cardback>BACK1</cardback>
            </order>
            """);
        var ex = Assert.Throws<InvalidDataException>(() => OrderXmlSerializer.Parse(xml, "test"));
        Assert.Contains("<slots>", ex.Message);
    }

    [Fact]
    public void StrictParse_MissingDetailsElement_Throws()
    {
        var xml = XDocument.Parse("""
            <order>
              <fronts>
                <card><id>F1</id><slots>0</slots><name>F1.png</name></card>
              </fronts>
              <cardback>BACK1</cardback>
            </order>
            """);
        var ex = Assert.Throws<InvalidDataException>(() => OrderXmlSerializer.Parse(xml, "test"));
        Assert.Contains("<details>", ex.Message);
    }

    [Fact]
    public void RoundTrip_BackOverride_IdMatchingCustomCardbackPlaceholder_IsPreserved()
    {
        // When the order's custom cardback has a placeholder id, a per-slot back override whose
        // id is identical to that placeholder id must still be emitted (the old code dropped it
        // because x.BackId == order.CardbackId).
        var order = new MpcOrder { CardbackId = "BACKID", CustomCardbackImagePath = "back.png" };
        order.ApplyCustomCardback("back.png", "BACKID", "Back.png", "back");
        order.Slots.Add(new CardSlot
        {
            FrontId = "F1",
            FrontName = "F1.png",
            BackId = "BACKID",
            BackName = "Back.png",
        });

        var path = Path.Combine(Path.GetTempPath(), $"mpc_{Guid.NewGuid():N}.xml");
        try
        {
            OrderXmlSerializer.Save(order, path);
            // The per-slot override is preserved as a <backs> entry even though
            // x.BackId == order.CardbackId, because the order uses a custom cardback.
            var xmlText = File.ReadAllText(path);
            Assert.Contains("<backs>", xmlText);
            Assert.Contains("BACKID", xmlText);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
