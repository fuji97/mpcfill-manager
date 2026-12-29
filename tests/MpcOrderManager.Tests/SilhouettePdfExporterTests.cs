using MpcOrderManager.Autofill;
using MpcOrderManager.Models;
using MpcOrderManager.Services;
using PdfSharp.Pdf.IO;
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
    [InlineData(PdfExportType.Normal, true, 2, 0)]
    [InlineData(PdfExportType.Normal, false, 0, 0)]
    [InlineData(PdfExportType.Silhouette, true, 0, 1)]
    [InlineData(PdfExportType.Silhouette, false, 0, 0)]
    public void CardCellMirrorsOnlyMirroredBacks(PdfExportType type, bool mirror, int column, int row)
    {
        var layout = PdfExporter.GetLayout(new PrintPdfOptions(type));

        Assert.Equal((column, row), PdfExporter.GetCardCell(0, layout, type, mirror));
    }

    [Fact]
    public void UndefinedBackLayoutIsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new PrintPdfOptions(BackLayout: (PdfBackLayout)99).Validate());

    [Fact]
    public void WithFlow_SetsBackSettingsPerFlow()
    {
        var manual = new PrintPdfOptions(PdfExportType.Normal).WithFlow(PrintFlow.ManualTwoSided);
        Assert.Equal(
            (PdfBackPlacement.AtEnd, PdfBackLayout.MirroredPositions, false, true),
            (manual.Backs, manual.BackLayout, manual.BacksUpsideDown, manual.ReverseBackOrder));

        var automatic = new PrintPdfOptions(PdfExportType.Silhouette).WithFlow(PrintFlow.AutomaticTwoSided);
        Assert.Equal(
            (PdfBackPlacement.Alternated, PdfBackLayout.MirroredPositions, true, false),
            (automatic.Backs, automatic.BackLayout, automatic.BacksUpsideDown, automatic.ReverseBackOrder));

        var fronts = new PrintPdfOptions(PdfExportType.Silhouette, SilhouettePaperSize.Letter,
            SilhouetteRegistrationMarks.Four).WithFlow(PrintFlow.FrontsOnly);
        Assert.Equal(
            (PdfBackPlacement.None, SilhouettePaperSize.Letter, SilhouetteRegistrationMarks.Four),
            (fronts.Backs, fronts.PaperSize, fronts.RegistrationMarks));
    }

    [Theory]
    [InlineData(SilhouetteRegistrationMarks.Three)]
    [InlineData(SilhouetteRegistrationMarks.Four)]
    public async Task ExportWritesDuplexA4PagesForEverySheet(SilhouetteRegistrationMarks registration)
    {
        var front = CreateImage("front.png", new Rgba(220, 40, 40));
        var back = CreateImage("back.png", new Rgba(40, 40, 220));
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
        var front = CreateImage("front-only.png", new Rgba(20, 160, 80));
        var order = CreateOrder(8);
        var source = new DictionaryImageSource(new Dictionary<string, string> { ["front"] = front });
        var output = Path.Combine(_root, "front-only.pdf");

        var result = await new SilhouettePdfExporter().ExportAsync(
            order,
            output,
            new SilhouettePdfOptions(SilhouettePaperSize.Letter, Backs: PdfBackPlacement.None),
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
        var front = CreateImage("normal-front.png", new Rgba(80, 120, 200));
        var order = CreateOrder(10);
        var source = new DictionaryImageSource(new Dictionary<string, string> { ["front"] = front });
        var output = Path.Combine(_root, "normal.pdf");

        var result = await new PdfExporter().ExportAsync(
            order,
            output,
            new PrintPdfOptions(PdfExportType.Normal, Backs: PdfBackPlacement.None),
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
    public async Task ColorCorrectedExportStillProducesTheSameSheets()
    {
        var front = CreateImage("color-front.png", new Rgba(80, 120, 200));
        var order = CreateOrder(3);
        var source = new DictionaryImageSource(new Dictionary<string, string> { ["front"] = front });
        var options = new PrintPdfOptions(PdfExportType.Normal, Backs: PdfBackPlacement.None);

        var plain = await new PdfExporter().ExportAsync(order, Path.Combine(_root, "plain.pdf"), options, source);
        var corrected = await new PdfExporter().ExportAsync(
            order, Path.Combine(_root, "corrected.pdf"), options with { Color = new ColorAdjustment(Brightness: 100) }, source);

        Assert.Equal(plain.Pages, corrected.Pages);
        using var pdf = PdfReader.Open(Path.Combine(_root, "corrected.pdf"), PdfDocumentOpenMode.Import);
        Assert.Equal(corrected.Pages, pdf.PageCount);
    }

    [Fact]
    public async Task LocalFrontAndBackImagesBypassDriveResolution()
    {
        var front = CreateImage("local-front.png", new Rgba(120, 40, 160));
        var back = CreateImage("local-back.png", new Rgba(20, 20, 20));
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

    [Theory]
    [InlineData(PdfBackPlacement.None, false, "F1 F2")]
    [InlineData(PdfBackPlacement.Alternated, false, "F1 B1 F2 B2")]
    [InlineData(PdfBackPlacement.AtEnd, false, "F1 F2 B1 B2")]
    [InlineData(PdfBackPlacement.AtEnd, true, "F1 F2 B2 B1")]
    public async Task BackPlacementAndReverseOrderControlPageSequence(
        PdfBackPlacement backs,
        bool reverse,
        string expected)
    {
        var source = new DictionaryImageSource(new Dictionary<string, string>
        {
            ["front-1"] = CreateImage("seq-front-1.png", new Rgba(220, 40, 40)),
            ["front-2"] = CreateImage("seq-front-2.png", new Rgba(220, 140, 40)),
            ["back-1"] = CreateImage("seq-back-1.png", new Rgba(40, 220, 40)),
            ["back-2"] = CreateImage("seq-back-2.png", new Rgba(40, 40, 220)),
            ["back"] = CreateImage("seq-global.png", new Rgba(1, 1, 1)),
        });
        var order = CreateOrder(10);
        for (var index = 0; index < order.Slots.Count; index++)
        {
            order.Slots[index].FrontId = index < 8 ? "front-1" : "front-2";
            order.Slots[index].BackId = index < 8 ? "back-1" : "back-2";
        }
        var output = Path.Combine(_root, $"seq-{backs}-{reverse}.pdf");

        var result = await new SilhouettePdfExporter().ExportAsync(
            order,
            output,
            new SilhouettePdfOptions(Backs: backs, ReverseBackOrder: reverse),
            source);

        using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.Equal(result.Pages, pdf.PageCount);
        Assert.Equal(expected, string.Join(' ', pdf.Pages.Cast<PdfSharp.Pdf.PdfPage>().Select(PageLabel)));
    }

    [Fact]
    public async Task SelectedPdfPagesKeepPreviewOrderAndResolveOnlySelectedSides()
    {
        var source = new DictionaryImageSource(new Dictionary<string, string>
        {
            ["front-2"] = CreateImage("selected-front-2.png", new Rgba(220, 140, 40)),
            ["back-2"] = CreateImage("selected-back-2.png", new Rgba(40, 40, 220)),
        });
        var order = CreateOrder(10);
        foreach (var slot in order.Slots.Skip(8))
        {
            slot.FrontId = "front-2";
            slot.BackId = "back-2";
        }

        var output = Path.Combine(_root, "selected.pdf");
        var result = await new PdfExporter().ExportAsync(
            order,
            output,
            new PrintPdfOptions(PdfExportType.Silhouette, Backs: PdfBackPlacement.AtEnd, ReverseBackOrder: true),
            source,
            pageNumbers: new HashSet<int> { 3, 2 });

        Assert.Equal(1, result.Sheets);
        Assert.Equal(2, result.Pages);
        Assert.Equal(["back-2", "front-2"], source.RequestedIds.Order(StringComparer.Ordinal));
        using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.Equal(["F2", "B2"], pdf.Pages.Cast<PdfSharp.Pdf.PdfPage>().Select(PageLabel));
    }

    [Fact]
    public async Task SelectedFrontCanBeSavedWithoutACardback()
    {
        var order = CreateOrder(1);
        order.CardbackId = null;
        var source = new DictionaryImageSource(new Dictionary<string, string>
        {
            ["front"] = CreateImage("only-front.png", new Rgba(220, 140, 40)),
        });
        var output = Path.Combine(_root, "only-front.pdf");
        await new PdfExporter().ExportAsync(order, output, new PrintPdfOptions(), source,
            pageNumbers: new HashSet<int> { 1 });

        using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.Equal(1, pdf.PageCount);
        Assert.Equal(["front"], source.RequestedIds);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(3)]
    public async Task InvalidSelectedPagesLeaveExistingOutputUntouched(int? invalidPage)
    {
        var output = Path.Combine(_root, "invalid-selection.pdf");
        await File.WriteAllTextAsync(output, "previous output");
        var selected = new HashSet<int>();
        if (invalidPage is int page)
            selected.Add(page);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("pageNumbers", () => new PdfExporter().ExportAsync(
            CreateOrder(1), output, new PrintPdfOptions(), new ThrowingImageSource(), pageNumbers: selected));

        Assert.Equal("previous output", await File.ReadAllTextAsync(output));
    }

    [Theory]
    [InlineData(PdfExportType.Silhouette, true, true)]
    [InlineData(PdfExportType.Silhouette, false, false)]
    [InlineData(PdfExportType.Normal, true, true)]
    [InlineData(PdfExportType.Normal, false, false)]
    public async Task UpsideDownRotatesOnlyBackPages(PdfExportType type, bool upsideDown, bool expectRotation)
    {
        var source = new DictionaryImageSource(new Dictionary<string, string>
        {
            ["front"] = CreateImage("rot-front.png", new Rgba(220, 40, 40)),
            ["back"] = CreateImage("rot-back.png", new Rgba(40, 40, 220)),
        });
        var output = Path.Combine(_root, $"rot-{type}-{upsideDown}.pdf");

        await new PdfExporter().ExportAsync(
            CreateOrder(4),
            output,
            new PrintPdfOptions(type, BacksUpsideDown: upsideDown),
            source);

        using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.False(HasHalfTurn(pdf.Pages[0]));
        Assert.Equal(expectRotation, HasHalfTurn(pdf.Pages[1]));
    }

    [Theory]
    [InlineData(PdfExportType.Normal, false, -1, 1)]
    [InlineData(PdfExportType.Normal, true, 1, -1)]
    [InlineData(PdfExportType.Silhouette, false, 1, -1)]
    [InlineData(PdfExportType.Silhouette, true, -1, 1)]
    public async Task MirroredReflectsOnlyBackArtAlongTheLayoutAxis(PdfExportType type, bool turn, int x, int y)
    {
        var source = new DictionaryImageSource(new Dictionary<string, string>
        {
            ["front"] = CreateImage("mirror-front.png", new Rgba(220, 40, 40)),
            ["back"] = CreateImage("mirror-back.png", new Rgba(40, 40, 220)),
        });
        var output = Path.Combine(_root, "mirrored.pdf");
        await new PdfExporter().ExportAsync(CreateOrder(1), output,
            new PrintPdfOptions(type, BacksUpsideDown: turn, BackLayout: PdfBackLayout.Mirrored), source);

        using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.False(HasArtTransform(pdf.Pages[0], -1, 1));
        Assert.False(HasArtTransform(pdf.Pages[0], 1, -1));
        Assert.True(HasArtTransform(pdf.Pages[1], x, y));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CutTestSheetPrintsOneImageFreeSheetWithBacks(bool onlyBack)
    {
        var order = CreateOrder(20);
        order.CardbackId = null;
        var output = Path.Combine(_root, "cut-test.pdf");

        var result = await new PdfExporter().ExportAsync(
            order,
            output,
            new PrintPdfOptions(PdfExportType.Silhouette, Backs: PdfBackPlacement.Alternated, BacksUpsideDown: true, TestSheet: true),
            new ThrowingImageSource(),
            pageNumbers: onlyBack ? new HashSet<int> { 2 } : null);

        Assert.Equal(1, result.Sheets);
        Assert.Equal(onlyBack ? 1 : 2, result.Pages);
        Assert.Equal("a4-standard-v5.studio3", result.CuttingTemplate);
        using var pdf = PdfReader.Open(output, PdfDocumentOpenMode.Import);
        Assert.Equal(result.Pages, pdf.PageCount);
        foreach (var page in pdf.Pages.Cast<PdfSharp.Pdf.PdfPage>())
        {
            var xObjects = page.Resources.Elements.GetDictionary("/XObject");
            Assert.True(xObjects is null || xObjects.Elements.Count == 0);
        }

        if (!onlyBack)
            Assert.False(HasHalfTurn(pdf.Pages[0]));
        Assert.True(HasHalfTurn(pdf.Pages[pdf.PageCount - 1]));
    }

    private static readonly (string Label, Rgba Color)[] SequenceColors =
    [
        ("F1", new Rgba(220, 40, 40)),
        ("F2", new Rgba(220, 140, 40)),
        ("B1", new Rgba(40, 220, 40)),
        ("B2", new Rgba(40, 40, 220)),
    ];

    /// <summary>Identifies a page by the colour of its single embedded source image (JPEG-tolerant).</summary>
    private static string PageLabel(PdfSharp.Pdf.PdfPage page)
    {
        var xObjects = page.Resources.Elements.GetDictionary("/XObject")
            ?? throw new InvalidOperationException("Page has no XObject resources.");
        var stream = xObjects.Elements.Values
            .Select(value => (value as PdfSharp.Pdf.Advanced.PdfReference)?.Value as PdfSharp.Pdf.PdfDictionary)
            .Single(dictionary => dictionary?.Stream is not null)!;
        var bytes = stream.Elements.GetName("/Filter") == "/DCTDecode"
            ? DecodeJpeg(stream.Stream.Value)
            : stream.Stream.UnfilteredValue[..3];
        var (r, g, b) = (bytes[0], bytes[1], bytes[2]);
        return SequenceColors
            .OrderBy(entry => Math.Abs(entry.Color.R - r) + Math.Abs(entry.Color.G - g) + Math.Abs(entry.Color.B - b))
            .First().Label;

        static byte[] DecodeJpeg(byte[] data)
        {
            using var image = TestImage.Load(data);
            var pixel = image[0, 0];
            return [pixel.R, pixel.G, pixel.B];
        }
    }

    /// <summary>True when any content-stream matrix is a 180° rotation (a = d = -1, b = c = 0).</summary>
    private static bool HasHalfTurn(PdfSharp.Pdf.PdfPage page) => HasArtTransform(page, -1, -1);

    private static bool HasArtTransform(PdfSharp.Pdf.PdfPage page, int scaleX, int scaleY)
    {
        var content = System.Text.Encoding.ASCII.GetString(page.Contents.CreateSingleContent().Stream.UnfilteredValue);
        return System.Text.RegularExpressions.Regex.Matches(content, @"([-\d.Ee+]+) ([-\d.Ee+]+) ([-\d.Ee+]+) ([-\d.Ee+]+) [-\d.Ee+]+ [-\d.Ee+]+ cm")
            .Any(match =>
            {
                var v = Enumerable.Range(1, 4).Select(i => double.Parse(match.Groups[i].Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                return Math.Abs(v[0] - scaleX) < 1e-6 && Math.Abs(v[3] - scaleY) < 1e-6 && Math.Abs(v[1]) < 1e-6 && Math.Abs(v[2]) < 1e-6;
            });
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

    private string CreateImage(string name, Rgba color)
    {
        var path = Path.Combine(_root, name);
        using var image = new TestImage(MpcCardDimensions.FullBleedWidth, MpcCardDimensions.FullBleedHeight, color);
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
