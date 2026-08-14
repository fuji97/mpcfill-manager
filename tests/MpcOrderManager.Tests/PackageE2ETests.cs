using System.Xml.Linq;
using MpcOrderManager.Models;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

/// <summary>
/// End-to-end check against a real order file: load, replace one card with a custom image,
/// export the package, and assert every image the XML references actually exists in cards/.
/// That last property is the whole point of the package format.
/// </summary>
public class PackageE2ETests
{
    [SkippableFact]
    public async Task RealOrderExportsAPackageWhoseXmlMatchesItsCardsFolder()
    {
        Skip.IfNot(RealOrderFiles.Available, "Real order corpus not present.");

        var source = RealOrderFiles.All()[0];
        var order = OrderXmlSerializer.Load(source);

        var root = Path.Combine(Path.GetTempPath(), "mpc-e2e", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            // Replace the first card with a custom image.
            var customImage = Path.Combine(root, "my alter.png");
            await File.WriteAllTextAsync(customImage, "CUSTOM");
            order.Slots[0].CustomFrontImagePath = customImage;

            var destination = Path.Combine(root, "package");
            using var cache = new ImageCache(Path.Combine(root, "cache"));
            var result = await new OrderPackageExporter(cache).ExportAsync(order, destination);

            var cardsDir = Path.Combine(destination, OrderPackageExporter.CardsFolderName);
            Assert.True(Directory.Exists(cardsDir));

            var xml = XDocument.Load(Path.Combine(destination, OrderPackageExporter.OrderFileName));

            // Every Local File entry must point at a file that is really in cards/.
            var localEntries = xml.Root!.Descendants("card")
                .Where(c => c.Element("sourceType")?.Value == OrderXmlSerializer.LocalFileSourceType)
                .ToList();

            Assert.NotEmpty(localEntries);
            foreach (var entry in localEntries)
            {
                var name = entry.Element("id")!.Value;
                Assert.True(
                    File.Exists(Path.Combine(cardsDir, name)),
                    $"XML references '{name}' but it is not in cards/.");
            }

            Assert.Equal(1, result.CustomImages);

            // Quantity must still describe the real card count after all of this.
            Assert.Equal(
                order.Slots.Count.ToString(),
                xml.Root!.Element("details")!.Element("quantity")!.Value);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
