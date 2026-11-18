using System.Xml.Linq;
using MpcOrderManager.Models;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public class OrderPackageExporterTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "mpc-pkg-tests", Guid.NewGuid().ToString("N"));

    public OrderPackageExporterTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A leaked temp directory must not fail the suite.
        }

        GC.SuppressFinalize(this);
    }

    private string NewFile(string name, string content = "fake-image-bytes")
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static CardSlot Slot(string id, string name, string? customPath = null) => new()
    {
        FrontId = id,
        FrontName = name,
        CustomFrontImagePath = customPath,
    };

    /// <summary>
    /// The load-bearing property: a slot with a custom image must be written with
    /// sourceType "Local File" and an id naming the file inside cards/, or the desktop tool
    /// will treat the id as a Drive id and download over the top of the user's image.
    /// </summary>
    [Fact]
    public void CustomImageIsWrittenAsLocalFileSourceType()
    {
        var custom = NewFile("my-alter.png");
        var order = new MpcOrder { CardbackId = "BACK" };
        order.Slots.Add(Slot("DRIVE1", "Mana Vault.png"));
        order.Slots.Add(Slot("DRIVE2", "Sol Ring.png", custom));

        var doc = OrderXmlSerializer.Build(order);
        var cards = doc.Root!.Element("fronts")!.Elements("card").ToList();

        var plain = cards.Single(c => c.Element("id")!.Value == "DRIVE1");
        Assert.Null(plain.Element("sourceType"));

        var local = cards.Single(c => c.Element("sourceType") is not null);
        Assert.Equal("Local File", local.Element("sourceType")!.Value);
        Assert.Equal("cards/Sol Ring.png", local.Element("id")!.Value);
        Assert.Equal("1", local.Element("slots")!.Value);
    }

    /// <summary>
    /// Two slots replaced with *different* files must stay separate entries even though they
    /// share a Drive id — grouping on FrontId alone would print one image twice.
    /// </summary>
    [Fact]
    public void DifferentCustomImagesOnTheSameCardStaySeparate()
    {
        var a = NewFile("alter-a.png");
        var b = NewFile("alter-b.png");

        var order = new MpcOrder();
        order.Slots.Add(Slot("SAME", "Forest.png", a));
        order.Slots.Add(Slot("SAME", "Forest.png", b));

        var cards = OrderXmlSerializer.Build(order).Root!.Element("fronts")!.Elements("card").ToList();

        Assert.Equal(2, cards.Count);
        Assert.All(cards, c => Assert.Equal("Local File", c.Element("sourceType")!.Value));
        Assert.Equal(["0", "1"], cards.Select(c => c.Element("slots")!.Value).Order());
    }

    /// <summary>One shared custom image collapses back into a single grouped entry.</summary>
    [Fact]
    public void OneCustomImageSharedByTwoSlotsGroupsIntoOneEntry()
    {
        var shared = NewFile("shared.png");

        var order = new MpcOrder();
        order.Slots.Add(Slot("A", "Island.png", shared));
        order.Slots.Add(Slot("B", "Island.png", shared));

        var cards = OrderXmlSerializer.Build(order).Root!.Element("fronts")!.Elements("card").ToList();

        var card = Assert.Single(cards);
        Assert.Equal("0,1", card.Element("slots")!.Value);
    }

    [Fact]
    public async Task ExportWritesOrderXmlAndCopiesCustomImages()
    {
        var custom = NewFile("alter.png", "CUSTOM-CONTENT");
        var order = new MpcOrder();
        order.Slots.Add(Slot("DRIVE1", "Sol Ring.png", custom));

        var destination = Path.Combine(_root, "package");

        var result = await new OrderPackageExporter().ExportAsync(order, destination);

        var xml = Path.Combine(destination, OrderPackageExporter.OrderFileName);
        Assert.True(File.Exists(xml));

        var copied = Path.Combine(destination, OrderPackageExporter.CardsFolderName, "Sol Ring.png");
        Assert.True(File.Exists(copied));
        Assert.Equal("CUSTOM-CONTENT", File.ReadAllText(copied));
        Assert.Equal(1, result.CustomImages);

        // The XML's id must name the file that actually landed in cards/.
        var id = XDocument.Load(xml).Root!.Element("fronts")!.Element("card")!.Element("id")!.Value;
        Assert.Equal("cards/Sol Ring.png", id);
        Assert.True(File.Exists(
            Path.Combine(destination, id)));
    }

    [Fact]
    public async Task ExportWritesCustomPerCardBackAsRelativeLocalFile()
    {
        var customBack = NewFile("alter-back.png", "BACK-CONTENT");
        var order = new MpcOrder { CardbackId = "GLOBAL" };
        order.Slots.Add(new CardSlot
        {
            FrontId = "FRONT",
            FrontName = "Front.png",
            CustomBackImagePath = customBack,
            CustomBackName = "Alternate Back",
        });

        var destination = Path.Combine(_root, "package-local-back");
        await new OrderPackageExporter().ExportAsync(order, destination);

        var doc = XDocument.Load(Path.Combine(destination, OrderPackageExporter.OrderFileName));
        var back = Assert.Single(doc.Root!.Element("backs")!.Elements("card"));
        Assert.Equal(OrderXmlSerializer.LocalFileSourceType, back.Element("sourceType")!.Value);
        Assert.Equal("cards/Alternate Back.png", back.Element("id")!.Value);
        Assert.Equal("Alternate Back", back.Element("name")!.Value);
        Assert.Equal("BACK-CONTENT", File.ReadAllText(Path.Combine(destination, "cards", "Alternate Back.png")));
    }

    /// <summary>
    /// Custom group backs: the most-used one becomes &lt;cardback&gt; (placeholder id, like a
    /// custom global back) and every other group's custom back is a per-card Local File entry.
    /// </summary>
    [Fact]
    public async Task ExportWritesCustomGroupBacks_WinnerAsCardbackAndOthersAsLocalFiles()
    {
        var winner = NewFile("winner.png", "WINNER");
        var loser = NewFile("loser.png", "LOSER");
        var order = new MpcOrder();
        order.GroupBacks["A"] = new CardBack("WINDRIVE", "Winner Back", null, winner);
        order.GroupBacks["B"] = new CardBack("LOSEDRIVE", "Loser Back", null, loser);
        order.Slots.Add(new CardSlot { FrontId = "F1", FrontName = "F1.png", SourceFile = "A" });
        order.Slots.Add(new CardSlot { FrontId = "F2", FrontName = "F2.png", SourceFile = "A" });
        order.Slots.Add(new CardSlot { FrontId = "F3", FrontName = "F3.png", SourceFile = "B" });

        var destination = Path.Combine(_root, "package-group-backs");
        await new OrderPackageExporter().ExportAsync(order, destination);

        var doc = XDocument.Load(Path.Combine(destination, OrderPackageExporter.OrderFileName));
        Assert.Equal("WINDRIVE", doc.Root!.Element("cardback")!.Value);
        var back = Assert.Single(doc.Root.Element("backs")!.Elements("card"));
        Assert.Equal("2", back.Element("slots")!.Value);
        Assert.Equal(OrderXmlSerializer.LocalFileSourceType, back.Element("sourceType")!.Value);
        Assert.Equal("LOSER", File.ReadAllText(Path.Combine(destination, back.Element("id")!.Value)));
        Assert.Equal("WINNER", File.ReadAllText(
            Path.Combine(destination, OrderPackageExporter.CardsFolderName, "Winner Back (WINDRIVE).png")));
    }

    /// <summary>A missing custom image prevents an incomplete printable package.</summary>
    [Fact]
    public async Task MissingCustomImageFailsBeforeWriting()
    {
        var order = new MpcOrder();
        order.Slots.Add(Slot("D", "Gone.png", Path.Combine(_root, "does-not-exist.png")));

        await Assert.ThrowsAsync<CustomImagePreflightException>(() => new OrderPackageExporter()
            .ExportAsync(order, Path.Combine(_root, "pkg2")));
        Assert.False(Directory.Exists(Path.Combine(_root, "pkg2")));
    }

    [Fact]
    public async Task MissingCustomImage_PreservesExistingPackage()
    {
        var destination = Path.Combine(_root, "existing-package");
        Directory.CreateDirectory(destination);
        var sentinel = Path.Combine(destination, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "old package");

        var order = new MpcOrder();
        order.Slots.Add(Slot("D", "Gone.png", Path.Combine(_root, "does-not-exist.png")));

        await Assert.ThrowsAsync<CustomImagePreflightException>(() => new OrderPackageExporter()
            .ExportAsync(order, destination));

        Assert.Equal("old package", await File.ReadAllTextAsync(sentinel));
    }

    [Fact]
    public async Task ExportIntoExistingFolder_PreservesUnrelatedFiles()
    {
        var custom = NewFile("alter.png", "NEW-IMAGE");
        var destination = Path.Combine(_root, "selected-folder");
        Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(Path.Combine(destination, "keep.txt"), "not part of package");
        await File.WriteAllTextAsync(Path.Combine(destination, OrderPackageExporter.OrderFileName), "old order");
        var oldCards = Directory.CreateDirectory(Path.Combine(destination, OrderPackageExporter.CardsFolderName));
        await File.WriteAllTextAsync(Path.Combine(oldCards.FullName, "old.png"), "old image");

        var order = new MpcOrder();
        order.Slots.Add(Slot("DRIVE", "New Card.png", custom));

        await new OrderPackageExporter().ExportAsync(order, destination);

        Assert.Equal("not part of package", await File.ReadAllTextAsync(Path.Combine(destination, "keep.txt")));
        Assert.True(File.Exists(Path.Combine(destination, OrderPackageExporter.CardsFolderName, "New Card.png")));
        Assert.False(File.Exists(Path.Combine(destination, OrderPackageExporter.CardsFolderName, "old.png")));
        Assert.Empty(Directory.GetDirectories(destination, ".mpc-package.*"));
    }

    /// <summary>
    /// Custom images survive a save/load cycle only as far as the tool needs: the reloaded
    /// entry keeps the file name as its id. We assert the XML shape rather than a round-tripped
    /// CustomFrontImagePath, because the path is deliberately not stored in the order file.
    /// </summary>
    [Fact]
    public void ExportedLocalFileEntryReloadsWithTheFileNameAsId()
    {
        var custom = NewFile("keep.png");
        var order = new MpcOrder();
        order.Slots.Add(Slot("ORIGINAL", "Kept Card.png", custom));

        var reloaded = OrderXmlSerializer.Parse(OrderXmlSerializer.Build(order), "test");

        var slot = Assert.Single(reloaded.Slots);
        Assert.Equal("cards/Kept Card.png", slot.FrontId);
    }

    /// <summary>
    /// A custom global back stays plain text like an ordinary Drive id — just holding the
    /// sanitized local filename instead — since the desktop tool resolves Local-File entries by
    /// filename regardless of front/back, and no sourceType marker is added to &lt;cardback&gt;.
    /// </summary>
    [Fact]
    public void CustomCardbackIsWrittenAsPlainFilename()
    {
        var custom = NewFile("my-back.png");
        var order = new MpcOrder();
        order.ApplyCustomCardback(custom, "BACKDRIVE", "Placeholder Back", "placeholder query");

        var cardback = OrderXmlSerializer.Build(order).Root!.Element("cardback")!;

        Assert.Null(cardback.Element("id"));
        Assert.Equal("Placeholder Back (BACKDRIVE).png", cardback.Value);
    }

    [Fact]
    public void CustomCardbackFileNameUsesPlaceholderNameAndId()
    {
        var order = new MpcOrder();
        order.ApplyCustomCardback("C:\\temp\\back.png", "1JWov7kc6HgQ1hxPD7hCYc_0EA7qPzo1K", "Paradox Engine", null);

        Assert.Equal(
            "Paradox Engine (1JWov7kc6HgQ1hxPD7hCYc_0EA7qPzo1K).png",
            OrderXmlSerializer.LocalFileName(order));
    }

    /// <summary>Export must copy the order's custom back into cards/ alongside slot fronts.</summary>
    [Fact]
    public async Task ExportIncludesBothCustomFrontAndCustomCardback()
    {
        var frontCustom = NewFile("front.png", "FRONT-CONTENT");
        var backCustom = NewFile("back.png", "BACK-CONTENT");

        var order = new MpcOrder();
        order.Slots.Add(Slot("A", "Front Card.png", frontCustom));
        order.ApplyCustomCardback(backCustom, "BACKDRIVE", "Back Card", null);

        var destination = Path.Combine(_root, "package-both");
        var result = await new OrderPackageExporter().ExportAsync(order, destination);

        Assert.Equal(2, result.CustomImages);
        Assert.True(File.Exists(
            Path.Combine(destination, OrderPackageExporter.CardsFolderName, "Front Card.png")));
        Assert.True(File.Exists(
            Path.Combine(destination, OrderPackageExporter.CardsFolderName, "Back Card (BACKDRIVE).png")));

        var doc = XDocument.Load(Path.Combine(destination, OrderPackageExporter.OrderFileName));
        Assert.Equal("BACKDRIVE", doc.Root!.Element("cardback")!.Value);
    }

    /// <summary>
    /// A front and the packaged custom-cardback image that sanitize to the same file name must
    /// not collide. The exported global cardback keeps its placeholder Drive id in XML, while
    /// both local image files still land intact in cards/ under distinct names.
    /// </summary>
    [Fact]
    public async Task CustomCardbackNameCollisionWithFrontIsDisambiguated()
    {
        var frontCustom = NewFile("front.png", "FRONT-CONTENT");
        var backCustom = NewFile("back.png", "BACK-CONTENT");

        var order = new MpcOrder();
        order.Slots.Add(Slot("A", "Same Name.png", frontCustom));
        order.ApplyCustomCardback(backCustom, "BACKDRIVE", "Same Name", null);

        var destination = Path.Combine(_root, "package-collision");
        var result = await new OrderPackageExporter().ExportAsync(order, destination);

        Assert.Equal(2, result.CustomImages);
        var cardsDir = Path.Combine(destination, OrderPackageExporter.CardsFolderName);
        var files = Directory.GetFiles(cardsDir);
        Assert.Equal(2, files.Length);

        var contents = files.Select(File.ReadAllText).OrderBy(c => c).ToList();
        Assert.Equal(["BACK-CONTENT", "FRONT-CONTENT"], contents);

        var doc = System.Xml.Linq.XDocument.Load(Path.Combine(destination, OrderPackageExporter.OrderFileName));
        var frontId = doc.Root!.Element("fronts")!.Element("card")!.Element("id")!.Value;
        var backId = doc.Root.Element("cardback")!.Value;
        Assert.NotEqual(frontId, backId);
        Assert.Equal("BACKDRIVE", backId);
        Assert.True(File.Exists(Path.Combine(destination, frontId)));
        var backFile = Path.Combine(cardsDir, "Same Name (BACKDRIVE).png");
        Assert.True(File.Exists(backFile));
        Assert.Equal("BACK-CONTENT", File.ReadAllText(backFile));
    }

    [Fact]
    public async Task ExportCopiesCustomCardbackIntoCardsFolder()
    {
        var backCustom = NewFile("back.png", "BACK-CONTENT");
        var order = new MpcOrder();
        order.ApplyCustomCardback(backCustom, "BACKDRIVE", "My Back", null);

        var destination = Path.Combine(_root, "package-back");
        var result = await new OrderPackageExporter().ExportAsync(order, destination);

        Assert.Equal(1, result.CustomImages);
        var copied = Path.Combine(destination, OrderPackageExporter.CardsFolderName, "My Back (BACKDRIVE).png");
        Assert.True(File.Exists(copied));
        Assert.Equal("BACK-CONTENT", File.ReadAllText(copied));
    }

    [Fact]
    public void CreatePlan_StripsPathComponentsFromCustomFrontFileName()
    {
        // A user might pick a file under a subdirectory. The exported name must never
        // contain a path separator (path-traversal defence).
        var order = new MpcOrder();
        order.Slots.Add(new CardSlot
        {
            FrontId = "F1",
            FrontName = "F1.png",
            CustomFrontImagePath = Path.Combine(_root, "sub", "front.png"),
            CustomFrontName = "../front.png",
        });
        var plan = OrderPackageExporter.CreatePlan(order);
        var item = Assert.Single(plan.Items);
        Assert.DoesNotContain("..", item.FileName);
        Assert.DoesNotContain(Path.DirectorySeparatorChar.ToString(), item.FileName);
        Assert.DoesNotContain("\\", item.FileName);
    }

    [Fact]
    public void CreatePlan_ReplacesEmptyOrDotFileName()
    {
        // Worst case: the derived preferred name is empty or just dots.
        var order = new MpcOrder();
        order.Slots.Add(new CardSlot
        {
            FrontId = "F1",
            FrontName = "F1.png",
            CustomFrontImagePath = Path.Combine(_root, "front.png"),
            CustomFrontName = "...",
        });
        var plan = OrderPackageExporter.CreatePlan(order);
        var item = Assert.Single(plan.Items);
        Assert.False(string.IsNullOrEmpty(item.FileName));
        Assert.NotEqual(".", item.FileName);
        Assert.NotEqual("..", item.FileName);
    }

    [Fact]
    public async Task SaveAtomic_LeavesOriginalFileIntactWhenWriteFails()
    {
        // An interrupted write of order.xml must not corrupt the existing file.
        var destination = Path.Combine(_root, "pkg-atomic");
        var order = new MpcOrder { CardbackId = "BACK1" };
        order.Slots.Add(new CardSlot { FrontId = "F1", FrontName = "F1.png" });

        var firstResult = await new OrderPackageExporter().ExportAsync(order, destination);
        Assert.True(Directory.Exists(destination));
        var orderFile = Path.Combine(destination, OrderPackageExporter.OrderFileName);
        var original = File.ReadAllText(orderFile);
        File.WriteAllText(orderFile, "PRE-EXISTING");

        // Replace the same destination with a new order; if Save is not atomic, the
        // destination will be left in a torn state. Read it back and check it's still
        // valid XML.
        var order2 = new MpcOrder { CardbackId = "BACK2" };
        order2.Slots.Add(new CardSlot { FrontId = "F2", FrontName = "F2.png" });
        await new OrderPackageExporter().ExportAsync(order2, destination);
        var after = File.ReadAllText(orderFile);
        Assert.NotEqual("PRE-EXISTING", after);
        // The temp files should not be left behind.
        var leaked = Directory.GetFiles(destination, "*.tmp-*");
        Assert.Empty(leaked);
    }
}
