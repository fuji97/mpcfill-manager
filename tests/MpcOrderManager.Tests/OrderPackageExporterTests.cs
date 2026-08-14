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
        Assert.Equal("Sol Ring.png", local.Element("id")!.Value);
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

        // A cache pointed at an unroutable host fails fast, so the Drive path is exercised
        // without the test ever touching the network.
        using var cache = new ImageCache(Path.Combine(_root, "cache"));
        var result = await new OrderPackageExporter(cache).ExportAsync(order, destination);

        var xml = Path.Combine(destination, OrderPackageExporter.OrderFileName);
        Assert.True(File.Exists(xml));

        var copied = Path.Combine(destination, OrderPackageExporter.CardsFolderName, "Sol Ring.png");
        Assert.True(File.Exists(copied));
        Assert.Equal("CUSTOM-CONTENT", File.ReadAllText(copied));
        Assert.Equal(1, result.CustomImages);

        // The XML's id must name the file that actually landed in cards/.
        var id = XDocument.Load(xml).Root!.Element("fronts")!.Element("card")!.Element("id")!.Value;
        Assert.Equal("Sol Ring.png", id);
        Assert.True(File.Exists(
            Path.Combine(destination, OrderPackageExporter.CardsFolderName, id)));
    }

    /// <summary>A missing custom image is reported, not thrown — the rest must still export.</summary>
    [Fact]
    public async Task MissingCustomImageIsCountedAsFailed()
    {
        var order = new MpcOrder();
        order.Slots.Add(Slot("D", "Gone.png", Path.Combine(_root, "does-not-exist.png")));

        using var cache = new ImageCache(Path.Combine(_root, "cache"));
        var result = await new OrderPackageExporter(cache)
            .ExportAsync(order, Path.Combine(_root, "pkg2"));

        Assert.Equal(1, result.FailedImages);
        Assert.Equal(0, result.CustomImages);
        Assert.True(result.HasFailures);
        Assert.True(File.Exists(Path.Combine(_root, "pkg2", OrderPackageExporter.OrderFileName)));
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
        Assert.Equal("Kept Card.png", slot.FrontId);
    }
}
