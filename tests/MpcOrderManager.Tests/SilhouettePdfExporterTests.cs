using MpcOrderManager.Autofill;
using MpcOrderManager.Models;
using PdfSharp.Pdf.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class SilhouettePdfExporterTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("SilhouettePdfExporterTests").FullName;

    [Theory]
    [InlineData(SilhouettePaperSize.A4, 297, 210, 9.4, "a4-standard-v5.studio3")]
    [InlineData(SilhouettePaperSize.Letter, 279.4, 215.9, 8.04, "letter-standard-v6.studio3")]
    public void LayoutMatchesOfficialStandardCardTemplates(
        SilhouettePaperSize paper,
        double pageWidthMm,
        double pageHeightMm,
        double registrationLengthMm,
        string template)
    {
        var layout = SilhouettePdfExporter.GetLayout(paper);

        Assert.Equal(pageWidthMm, layout.PageWidthMm);
        Assert.Equal(pageHeightMm, layout.PageHeightMm);
        Assert.Equal(4, layout.Columns);
        Assert.Equal(2, layout.Rows);
        Assert.Equal(8, layout.CardsPerSheet);
        Assert.Equal(744, layout.CardWidthPx);
        Assert.Equal(1039, layout.CardHeightPx);
        Assert.Equal(15, layout.XPositionsPx[1] - layout.XPositionsPx[0] - layout.CardWidthPx);
        Assert.Equal(15, layout.YPositionsPx[1] - layout.YPositionsPx[0] - layout.CardHeightPx);
        Assert.Equal(8, layout.BleedPx);
        Assert.Equal(registrationLengthMm, layout.RegistrationLengthMm);
        Assert.Equal(template, layout.CuttingTemplate);
    }

    [Theory]
    [InlineData(SilhouetteRegistrationMarks.Three)]
    [InlineData(SilhouetteRegistrationMarks.Four)]
    public async Task ExportWritesDuplexA4PagesForEverySheet(SilhouetteRegistrationMarks registration)
    {
        var front = CreateImage("front.png", new Rgba32(220, 40, 40));
        var back = CreateImage("back.png", new Rgba32(40, 40, 220));
        var order = CreateOrder(9);
        var source = new DictionaryImageSource(new Dictionary<string, string>
        {
            ["front"] = front,
            ["back"] = back,
        });
        var output = Path.Combine(_root, $"duplex-{registration}.pdf");

        var result = await new SilhouettePdfExporter().ExportAsync(
            order,
            output,
            new SilhouettePdfOptions(RegistrationMarks: registration),
            source);

        Assert.Equal(2, result.Sheets);
        Assert.Equal(4, result.Pages);
        Assert.Equal(8, result.CardsPerSheet);
        Assert.Equal("a4-standard-v5.studio3", result.CuttingTemplate);
        Assert.Equal(["back", "front"], source.RequestedIds.Order(StringComparer.Ordinal));
        using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.Equal(4, pdf.PageCount);
        Assert.All(pdf.Pages.Cast<PdfSharp.Pdf.PdfPage>(), page =>
        {
            Assert.Equal(297 / 25.4 * 72, page.Width.Point, precision: 3);
            Assert.Equal(210 / 25.4 * 72, page.Height.Point, precision: 3);
        });
    }

    [Fact]
    public async Task FrontOnlyExportWritesOneLetterPagePerSheet()
    {
        var front = CreateImage("front-only.png", new Rgba32(20, 160, 80));
        var order = CreateOrder(8);
        var source = new DictionaryImageSource(new Dictionary<string, string> { ["front"] = front });
        var output = Path.Combine(_root, "front-only.pdf");

        var result = await new SilhouettePdfExporter().ExportAsync(
            order,
            output,
            new SilhouettePdfOptions(SilhouettePaperSize.Letter, IncludeBacks: false),
            source);

        Assert.Equal(1, result.Sheets);
        Assert.Equal(1, result.Pages);
        Assert.Equal("letter-standard-v6.studio3", result.CuttingTemplate);
        Assert.Equal(["front"], source.RequestedIds);
        using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.Single(pdf.Pages);
        Assert.Equal(11 * 72, pdf.Pages[0].Width.Point, precision: 3);
        Assert.Equal(8.5 * 72, pdf.Pages[0].Height.Point, precision: 3);
    }

    [Fact]
    public async Task NormalPdfUsesPortraitThreeByThreeSheetsWithoutTemplate()
    {
        var front = CreateImage("normal-front.png", new Rgba32(80, 120, 200));
        var order = CreateOrder(10);
        var source = new DictionaryImageSource(new Dictionary<string, string> { ["front"] = front });
        var output = Path.Combine(_root, "normal.pdf");

        var result = await new PdfExporter().ExportAsync(
            order,
            output,
            new PrintPdfOptions(PdfExportType.Normal, IncludeBacks: false),
            source);

        Assert.Equal(2, result.Sheets);
        Assert.Equal(2, result.Pages);
        Assert.Equal(9, result.CardsPerSheet);
        Assert.Null(result.CuttingTemplate);
        using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.Equal(2, pdf.PageCount);
        Assert.All(pdf.Pages.Cast<PdfSharp.Pdf.PdfPage>(), page =>
        {
            Assert.Equal(210 / 25.4 * 72, page.Width.Point, precision: 3);
            Assert.Equal(297 / 25.4 * 72, page.Height.Point, precision: 3);
        });
    }

    [Fact]
    public async Task LocalFrontAndBackImagesBypassDriveResolution()
    {
        var front = CreateImage("local-front.png", new Rgba32(120, 40, 160));
        var back = CreateImage("local-back.png", new Rgba32(20, 20, 20));
        var order = new MpcOrder { CardbackId = "global-back" };
        order.Slots.Add(new CardSlot
        {
            FrontId = "front-placeholder",
            FrontName = "Local front",
            CustomFrontImagePath = front,
            CustomBackImagePath = back,
            CustomBackName = "Local back",
        });
        var output = Path.Combine(_root, "locals.pdf");

        await new SilhouettePdfExporter().ExportAsync(
            order,
            output,
            new SilhouettePdfOptions(),
            new ThrowingImageSource());

        Assert.True(File.Exists(output));
    }

    [Fact]
    public async Task PreparationFailureLeavesExistingOutputUntouched()
    {
        var output = Path.Combine(_root, "existing.pdf");
        await File.WriteAllTextAsync(output, "previous output");
        var order = CreateOrder(1);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new SilhouettePdfExporter().ExportAsync(
                order,
                output,
                new SilhouettePdfOptions(),
                new DictionaryImageSource(new Dictionary<string, string>())));

        Assert.Equal("previous output", await File.ReadAllTextAsync(output));
        Assert.Empty(Directory.GetFiles(_root, ".existing.pdf.*.tmp"));
    }

    private MpcOrder CreateOrder(int count)
    {
        var order = new MpcOrder { CardbackId = "back", CardbackName = "Back" };
        for (var index = 0; index < count; index++)
        {
            order.Slots.Add(new CardSlot
            {
                FrontId = "front",
                FrontName = $"Front {index + 1}",
            });
        }
        return order;
    }

    private string CreateImage(string name, Rgba32 color)
    {
        var path = Path.Combine(_root, name);
        using var image = new Image<Rgba32>(MpcCardDimensions.FullBleedWidth, MpcCardDimensions.FullBleedHeight, color);
        image.SaveAsPng(path);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup for a PDF reader still unwinding on a failed assertion.
        }
    }

    private sealed class DictionaryImageSource(IReadOnlyDictionary<string, string> paths) : IAutofillImageSource
    {
        public List<string> RequestedIds { get; } = [];

        public Task<string?> ResolveAsync(
            CardSlot? slot,
            MpcOrder order,
            string imageId,
            string? displayName,
            CancellationToken cancellationToken)
        {
            lock (RequestedIds)
                RequestedIds.Add(imageId);
            return Task.FromResult(paths.TryGetValue(imageId, out var path) ? path : null);
        }
    }

    private sealed class ThrowingImageSource : IAutofillImageSource
    {
        public Task<string?> ResolveAsync(
            CardSlot? slot,
            MpcOrder order,
            string imageId,
            string? displayName,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Local images must not use Drive resolution.");
    }
}
