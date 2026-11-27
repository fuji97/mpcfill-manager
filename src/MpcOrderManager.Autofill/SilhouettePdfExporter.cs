using MpcOrderManager.Models;
using MpcOrderManager.Services;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;

namespace MpcOrderManager.Autofill;

public enum SilhouettePaperSize
{
    A4,
    Letter,
}

public enum SilhouetteRegistrationMarks
{
    Three = 3,
    Four = 4,
}

public enum PdfExportType
{
    Normal,
    Silhouette,
}

/// <summary>Where back pages are placed in the exported PDF.</summary>
public enum PdfBackPlacement
{
    None,
    Alternated,
    AtEnd,
}

/// <summary>How back cards are positioned relative to their fronts.</summary>
public enum PdfBackLayout { Mirrored, Linear }

/// <summary>Options shared by the generic PDF export command.</summary>
public sealed record PrintPdfOptions(
    PdfExportType Type = PdfExportType.Normal,
    SilhouettePaperSize PaperSize = SilhouettePaperSize.A4,
    SilhouetteRegistrationMarks RegistrationMarks = SilhouetteRegistrationMarks.Three,
    PdfBackPlacement Backs = PdfBackPlacement.Alternated,
    bool BacksUpsideDown = false,
    bool ReverseBackOrder = false,
    PdfBackLayout BackLayout = PdfBackLayout.Mirrored,
    ColorAdjustment? Color = null,
    bool TestSheet = false)
{
    public bool IncludeBacks => Backs != PdfBackPlacement.None;

    /// <summary>The back settings a print flow needs; the sheet fields (type, paper, marks) are kept.</summary>
    public PrintPdfOptions WithFlow(PrintFlow flow) => flow switch
    {
        PrintFlow.FrontsOnly => this with { Backs = PdfBackPlacement.None },
        PrintFlow.AutomaticTwoSided => this with
        {
            Backs = PdfBackPlacement.Alternated,
            BackLayout = PdfBackLayout.Mirrored,
            BacksUpsideDown = Type == PdfExportType.Silhouette,
            ReverseBackOrder = false,
        },
        // Both jobs share one driver ticket, so the driver's own reverse-order setting applies to both.
        // If the user reloads the stack as it came out (top sheet first), the backs job sent in reverse
        // order always meets its fronts, whether the driver reverses or not.
        PrintFlow.ManualTwoSided => this with
        {
            Backs = PdfBackPlacement.AtEnd,
            BackLayout = PdfBackLayout.Mirrored,
            BacksUpsideDown = Type == PdfExportType.Silhouette,
            ReverseBackOrder = true,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(flow)),
    };

    public void Validate()
    {
        if (!Enum.IsDefined(Type))
            throw new ArgumentOutOfRangeException(nameof(Type));
        if (!Enum.IsDefined(PaperSize))
            throw new ArgumentOutOfRangeException(nameof(PaperSize));
        if (!Enum.IsDefined(RegistrationMarks))
            throw new ArgumentOutOfRangeException(nameof(RegistrationMarks));
        if (!Enum.IsDefined(Backs))
            throw new ArgumentOutOfRangeException(nameof(Backs));
        if (!Enum.IsDefined(BackLayout))
            throw new ArgumentOutOfRangeException(nameof(BackLayout));
    }
}

public sealed record PrintPdfResult(
    string Path,
    int Sheets,
    int Pages,
    int CardsPerSheet,
    string? CuttingTemplate);

/// <summary>
/// Options for a print-ready PDF compatible with Silhouette Card Maker's standard-card
/// cutting templates.
/// </summary>
public sealed record SilhouettePdfOptions(
    SilhouettePaperSize PaperSize = SilhouettePaperSize.A4,
    SilhouetteRegistrationMarks RegistrationMarks = SilhouetteRegistrationMarks.Three,
    PdfBackPlacement Backs = PdfBackPlacement.Alternated,
    bool BacksUpsideDown = true,
    bool ReverseBackOrder = false,
    PdfBackLayout BackLayout = PdfBackLayout.Mirrored)
{
    public void Validate()
    {
        if (!Enum.IsDefined(PaperSize))
            throw new ArgumentOutOfRangeException(nameof(PaperSize));
        if (!Enum.IsDefined(RegistrationMarks))
            throw new ArgumentOutOfRangeException(nameof(RegistrationMarks));
        if (!Enum.IsDefined(Backs))
            throw new ArgumentOutOfRangeException(nameof(Backs));
        if (!Enum.IsDefined(BackLayout))
            throw new ArgumentOutOfRangeException(nameof(BackLayout));
    }
}

public sealed record SilhouettePdfProgress(int CompletedImages, int TotalImages, string CurrentImage);

public sealed record SilhouettePdfResult(
    string Path,
    int Sheets,
    int Pages,
    int CardsPerSheet,
    string CuttingTemplate);

/// <summary>
/// Generates the standard 63 x 88 mm layout documented by Silhouette Card Maker (SCM).
/// The implementation is native .NET so exporting does not require Python, while the page
/// geometry, 1.25 mm card spacing, registration marks, and long-edge back-page transform follow
/// SCM's published specification and official A4/Letter cutting templates.
/// </summary>
public sealed class SilhouettePdfExporter
{
    private const int LayoutPpi = 300;
    private const double CardDistanceMm = 1.25;
    private const double RegistrationInsetMm = 10;
    private const double RegistrationThicknessMm = 1;
    private const double RegistrationPaddingMm = 1.5;
    private const double DefaultRegistrationLengthMm = 5;
    private const int ExpectedRows = 2;
    private const int ExpectedColumns = 4;

    public static SilhouetteLayout GetLayout(SilhouettePaperSize paperSize)
    {
        var definition = paperSize switch
        {
            SilhouettePaperSize.A4 => new PageDefinition(297, 210, 5, 9.4),
            SilhouettePaperSize.Letter => new PageDefinition(279.4, 215.9, 6, 8.04),
            _ => throw new ArgumentOutOfRangeException(nameof(paperSize)),
        };

        var pageWidth = ToPixels(definition.WidthMm);
        var pageHeight = ToPixels(definition.HeightMm);
        var cardWidth = ToPixels(63);
        var cardHeight = ToPixels(88);
        var distance = ToPixels(CardDistanceMm);
        var inset = ToPixels(RegistrationInsetMm);
        var cornerLength = ToPixels(DefaultRegistrationLengthMm + RegistrationPaddingMm);

        var fit = SelectBestMargins(pageWidth, pageHeight, cardWidth, cardHeight, distance, inset, cornerLength);
        var gridWidth = fit.Columns * cardWidth + (fit.Columns + 1) * distance;
        var gridHeight = fit.Rows * cardHeight + (fit.Rows + 1) * distance;
        var startX = (int)Math.Round(fit.MarginX + (fit.UsableWidth - gridWidth) / 2d + distance);
        var startY = (int)Math.Round(fit.MarginY + (fit.UsableHeight - gridHeight) / 2d + distance);
        var x = Enumerable.Range(0, fit.Columns).Select(i => startX + i * (cardWidth + distance)).ToArray();
        var y = Enumerable.Range(0, fit.Rows).Select(i => startY + i * (cardHeight + distance)).ToArray();

        if (fit.Rows != ExpectedRows || fit.Columns != ExpectedColumns)
            throw new InvalidOperationException("The Silhouette standard-card layout no longer matches its official 4 x 2 cutting template.");

        return new SilhouetteLayout(
            definition.WidthMm,
            definition.HeightMm,
            cardWidth,
            cardHeight,
            x,
            y,
            Math.Max(8, (int)Math.Ceiling(distance / 2d)),
            definition.RegistrationLengthMm,
            $"{paperSize.ToString().ToLowerInvariant()}-standard-v{definition.Version}.studio3");
    }

    internal static SilhouetteLayout GetLayout(PrintPdfOptions options)
    {
        options.Validate();
        if (options.Type == PdfExportType.Silhouette)
            return GetLayout(options.PaperSize);

        var (widthMm, heightMm) = options.PaperSize switch
        {
            SilhouettePaperSize.A4 => (210d, 297d),
            SilhouettePaperSize.Letter => (215.9d, 279.4d),
            _ => throw new ArgumentOutOfRangeException(nameof(options.PaperSize)),
        };
        var pageWidth = ToPixels(widthMm);
        var pageHeight = ToPixels(heightMm);
        var cardWidth = ToPixels(63);
        var cardHeight = ToPixels(88);
        var distance = ToPixels(CardDistanceMm);
        const int columns = 3;
        const int rows = 3;
        var gridWidth = columns * cardWidth + (columns - 1) * distance;
        var gridHeight = rows * cardHeight + (rows - 1) * distance;
        var startX = (pageWidth - gridWidth) / 2;
        var startY = (pageHeight - gridHeight) / 2;

        return new SilhouetteLayout(
            widthMm,
            heightMm,
            cardWidth,
            cardHeight,
            Enumerable.Range(0, columns).Select(i => startX + i * (cardWidth + distance)).ToArray(),
            Enumerable.Range(0, rows).Select(i => startY + i * (cardHeight + distance)).ToArray(),
            Math.Max(8, (int)Math.Ceiling(distance / 2d)),
            0,
            string.Empty);
    }

    public async Task<SilhouettePdfResult> ExportAsync(
        MpcOrder order,
        string outputPath,
        SilhouettePdfOptions options,
        IAutofillImageSource imageSource,
        IProgress<SilhouettePdfProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options.Validate();
        var result = await ExportAsync(
            order,
            outputPath,
            new PrintPdfOptions(
                PdfExportType.Silhouette,
                options.PaperSize,
                options.RegistrationMarks,
                options.Backs,
                options.BacksUpsideDown,
                options.ReverseBackOrder,
                options.BackLayout),
            imageSource,
            progress,
            cancellationToken).ConfigureAwait(false);
        return new SilhouettePdfResult(
            result.Path,
            result.Sheets,
            result.Pages,
            result.CardsPerSheet,
            result.CuttingTemplate!);
    }

    internal async Task<PrintPdfResult> ExportAsync(
        MpcOrder order,
        string outputPath,
        PrintPdfOptions options,
        IAutofillImageSource imageSource,
        IProgress<SilhouettePdfProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(imageSource);
        options.Validate();
        if (order.Quantity == 0)
            throw new InvalidOperationException("There are no cards to export.");
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("A PDF output path is required.", nameof(outputPath));
        if (!string.Equals(Path.GetExtension(outputPath), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The export path must end in .pdf.", nameof(outputPath));
        if (!options.TestSheet && options.IncludeBacks && string.IsNullOrWhiteSpace(order.CardbackId) && !order.HasCustomCardback)
            throw new InvalidOperationException("A global card back is required when back pages are included.");

        var layout = GetLayout(options);
        // Cut test sheet: one full sheet of empty cells; no images are resolved.
        IReadOnlyList<PreparedSlot> prepared = options.TestSheet
            ? Enumerable.Repeat(new PreparedSlot(string.Empty, string.Empty), layout.CardsPerSheet).ToArray()
            : await PrepareImagesAsync(order, options.IncludeBacks, imageSource, progress, cancellationToken)
                .ConfigureAwait(false);
        var fullPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("The PDF output path has no parent directory.", nameof(outputPath));
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await Task.Run(
                () => WritePdf(prepared, temporaryPath, layout, options, cancellationToken),
                cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }

        var sheets = (prepared.Count + layout.CardsPerSheet - 1) / layout.CardsPerSheet;
        return new PrintPdfResult(
            fullPath,
            sheets,
            sheets * (options.IncludeBacks ? 2 : 1),
            layout.CardsPerSheet,
            options.Type == PdfExportType.Silhouette ? layout.CuttingTemplate : null);
    }

    private static async Task<IReadOnlyList<PreparedSlot>> PrepareImagesAsync(
        MpcOrder order,
        bool includeBacks,
        IAutofillImageSource source,
        IProgress<SilhouettePdfProgress>? progress,
        CancellationToken token)
    {
        var references = new Dictionary<string, FaceReference>(StringComparer.Ordinal);
        var slots = new List<(string Front, string? Back)>(order.Quantity);

        foreach (var slot in order.Slots)
        {
            var front = AddReference(
                slot.HasCustomFrontImage ? slot.CustomFrontImagePath : null,
                slot,
                slot.FrontId,
                slot.FrontName);

            string? back = null;
            if (includeBacks)
            {
                if (slot.HasCustomBackImage)
                {
                    back = AddReference(slot.CustomBackImagePath, slot, slot.BackId ?? "local-back", slot.CustomBackName);
                }
                else if (!string.IsNullOrWhiteSpace(slot.BackId))
                {
                    back = AddReference(null, slot, slot.BackId, slot.BackName);
                }
                else
                {
                    back = AddReference(
                        order.HasCustomCardback ? order.CustomCardbackImagePath : null,
                        null,
                        order.CardbackId!,
                        order.CardbackName);
                }
            }

            slots.Add((front, back));
        }

        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        var completed = 0;
        var gate = new object();
        var tasks = references.Values.Select(async reference =>
        {
            token.ThrowIfCancellationRequested();
            var path = reference.LocalPath;
            if (path is null)
                path = await source.ResolveAsync(reference.Slot, order, reference.Id, reference.Name, token)
                    .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                throw new InvalidOperationException($"Could not prepare the full-resolution image '{reference.Name ?? reference.Id}'.");

            lock (gate)
            {
                resolved[reference.Key] = path;
                completed++;
                progress?.Report(new SilhouettePdfProgress(completed, references.Count, reference.Name ?? reference.Id));
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);

        return slots.Select(slot => new PreparedSlot(
            resolved[slot.Front],
            slot.Back is null ? null : resolved[slot.Back])).ToArray();

        string AddReference(string? localPath, CardSlot? slot, string id, string? name)
        {
            var key = localPath is null
                ? "drive:" + id
                : "local:" + Path.GetFullPath(localPath);
            references.TryAdd(key, new FaceReference(key, localPath, slot, id, name));
            return key;
        }
    }

    private static void WritePdf(
        IReadOnlyList<PreparedSlot> slots,
        string path,
        SilhouetteLayout layout,
        PrintPdfOptions options,
        CancellationToken token)
    {
        using var document = new PdfDocument();
        document.Info.Title = options.TestSheet
            ? "Silhouette cut test sheet"
            : options.Type == PdfExportType.Silhouette
                ? "Silhouette Card Maker compatible card sheets"
                : "Printable card sheets";
        document.Info.Subject = options.Type == PdfExportType.Silhouette
            ? $"Use with {layout.CuttingTemplate}; print at actual size with long-edge duplex binding."
            : "Print at actual size; use long-edge duplex binding when backs are included.";
        document.Info.Creator = "MPC Order Manager";
        using var images = new PdfImageCache(options.Color);

        var registration = options.Type == PdfExportType.Silhouette ? options.RegistrationMarks : (SilhouetteRegistrationMarks?)null;
        var sheets = new List<PreparedSlot[]>();
        for (var offset = 0; offset < slots.Count; offset += layout.CardsPerSheet)
            sheets.Add(slots.Skip(offset).Take(layout.CardsPerSheet).ToArray());

        void DrawFront(PreparedSlot[] sheet) =>
            DrawPage(document, sheet.Select(slot => slot.FrontPath).ToArray(), layout, registration,
                options.Type, isBack: false, upsideDown: false, mirror: false, options.TestSheet, images, token);
        void DrawBack(PreparedSlot[] sheet) =>
            DrawPage(document, sheet.Select(slot => slot.BackPath!).ToArray(), layout, registration,
                options.Type, isBack: true, options.BacksUpsideDown, options.BackLayout == PdfBackLayout.Mirrored,
                options.TestSheet, images, token);

        switch (options.Backs)
        {
            case PdfBackPlacement.AtEnd:
                foreach (var sheet in sheets)
                {
                    token.ThrowIfCancellationRequested();
                    DrawFront(sheet);
                }

                var backs = options.ReverseBackOrder ? Enumerable.Reverse(sheets) : sheets;
                foreach (var sheet in backs)
                {
                    token.ThrowIfCancellationRequested();
                    DrawBack(sheet);
                }

                break;
            default:
                foreach (var sheet in sheets)
                {
                    token.ThrowIfCancellationRequested();
                    DrawFront(sheet);
                    if (options.Backs == PdfBackPlacement.Alternated)
                        DrawBack(sheet);
                }

                break;
        }

        document.Save(path);
    }

    private static void DrawPage(
        PdfDocument document,
        IReadOnlyList<string> paths,
        SilhouetteLayout layout,
        SilhouetteRegistrationMarks? registration,
        PdfExportType exportType,
        bool isBack,
        bool upsideDown,
        bool mirror,
        bool testSheet,
        PdfImageCache images,
        CancellationToken token)
    {
        var page = document.AddPage();
        page.Width = XUnit.FromMillimeter(layout.PageWidthMm);
        page.Height = XUnit.FromMillimeter(layout.PageHeightMm);
        using var graphics = XGraphics.FromPdfPage(page);
        if (registration is { } marks)
            DrawRegistrationMarks(graphics, layout, marks);

        for (var index = 0; index < paths.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var (column, row) = CardCell(index, layout, exportType, isBack && mirror);

            var x = layout.XPositionsPx[column];
            var y = layout.YPositionsPx[row];
            if (testSheet)
                DrawTestCell(graphics, x, y, layout, index, rotate180: isBack && upsideDown);
            else
                DrawCard(graphics, images.Get(paths[index]), x, y, layout, rotate180: isBack && upsideDown);
        }
    }

    /// <summary>Grid cell for the card at <paramref name="index"/>; mirrored backs line up for long-edge duplex.</summary>
    internal static (int Column, int Row) CardCell(int index, SilhouetteLayout layout, PdfExportType type, bool mirrorBack)
    {
        var column = index % layout.Columns;
        var row = index / layout.Columns;
        if (mirrorBack)
        {
            if (type == PdfExportType.Silhouette)
                row = layout.Rows - row - 1;
            else
                column = layout.Columns - column - 1;
        }

        return (column, row);
    }

    private static void DrawCard(
        XGraphics graphics,
        XImage image,
        int xPx,
        int yPx,
        SilhouetteLayout layout,
        bool rotate180)
    {
        var x = ToPoints(xPx);
        var y = ToPoints(yPx);
        var trimWidth = ToPoints(layout.CardWidthPx);
        var trimHeight = ToPoints(layout.CardHeightPx);
        var bleed = ToPoints(layout.BleedPx);
        var fullWidth = trimWidth * MpcCardDimensions.FullBleedToTrimWidth;
        var fullHeight = trimHeight * MpcCardDimensions.FullBleedToTrimHeight;
        var state = graphics.Save();
        graphics.IntersectClip(new XRect(
            x - bleed,
            y - bleed,
            trimWidth + bleed * 2,
            trimHeight + bleed * 2));

        if (rotate180)
        {
            graphics.TranslateTransform(x + trimWidth / 2, y + trimHeight / 2);
            graphics.RotateTransform(180);
            graphics.DrawImage(image, -fullWidth / 2, -fullHeight / 2, fullWidth, fullHeight);
        }
        else
        {
            graphics.DrawImage(
                image,
                x - (fullWidth - trimWidth) / 2,
                y - (fullHeight - trimHeight) / 2,
                fullWidth,
                fullHeight);
        }

        graphics.Restore(state);
    }

    /// <summary>Thin-line stand-in for a card: trim outline, 2 mm reference frame, up arrow and a dot count of index + 1.</summary>
    private static void DrawTestCell(XGraphics graphics, int xPx, int yPx, SilhouetteLayout layout, int index, bool rotate180)
    {
        var x = ToPoints(xPx);
        var y = ToPoints(yPx);
        var w = ToPoints(layout.CardWidthPx);
        var h = ToPoints(layout.CardHeightPx);
        var cx = x + w / 2;
        var cy = y + h / 2;
        var state = graphics.Save();
        if (rotate180)
        {
            graphics.TranslateTransform(cx, cy);
            graphics.RotateTransform(180);
            graphics.TranslateTransform(-cx, -cy);
        }

        var pen = new XPen(XColors.Black, Millimeters(0.2));
        graphics.DrawRectangle(pen, x, y, w, h);
        var inset = Millimeters(2);
        graphics.DrawRectangle(pen, x + inset, y + inset, w - 2 * inset, h - 2 * inset);
        graphics.DrawPolygon(
            XBrushes.Black,
            [
                new XPoint(cx, y + Millimeters(4)),
                new XPoint(cx - Millimeters(2), y + Millimeters(8)),
                new XPoint(cx + Millimeters(2), y + Millimeters(8)),
            ],
            XFillMode.Winding);

        var dot = Millimeters(1);
        var pitch = Millimeters(2);
        var left = cx - ((index + 1) * pitch - (pitch - dot)) / 2;
        for (var i = 0; i <= index; i++)
            graphics.DrawEllipse(XBrushes.Black, left + i * pitch, cy - dot / 2, dot, dot);
        graphics.Restore(state);
    }

    private static void DrawRegistrationMarks(
        XGraphics graphics,
        SilhouetteLayout layout,
        SilhouetteRegistrationMarks registration)
    {
        var inset = Millimeters(RegistrationInsetMm);
        var length = Millimeters(Math.Clamp(layout.RegistrationLengthMm, 5, 20));
        var thickness = Millimeters(RegistrationThicknessMm);
        var pageWidth = Millimeters(layout.PageWidthMm);
        var pageHeight = Millimeters(layout.PageHeightMm);
        var pen = new XPen(XColors.Black, thickness);

        if (registration == SilhouetteRegistrationMarks.Three)
        {
            graphics.DrawRectangle(XBrushes.Black, inset, inset, Millimeters(5), Millimeters(5));
        }
        else
        {
            DrawCorner(inset, inset, 1, 1);
        }

        DrawCorner(inset, pageHeight - inset, 1, -1);
        DrawCorner(pageWidth - inset, inset, -1, 1);
        if (registration == SilhouetteRegistrationMarks.Four)
            DrawCorner(pageWidth - inset, pageHeight - inset, -1, -1);

        void DrawCorner(double x, double y, int horizontalDirection, int verticalDirection)
        {
            graphics.DrawLine(pen, x, y, x + horizontalDirection * (length - thickness / 2), y);
            graphics.DrawLine(pen, x, y, x, y + verticalDirection * (length - thickness / 2));
        }
    }

    private static LayoutFit SelectBestMargins(
        int pageWidth,
        int pageHeight,
        int cardWidth,
        int cardHeight,
        int distance,
        int inset,
        int cornerLength)
    {
        LayoutFit? best = null;
        var bestCount = 0;
        var strategies = new[]
        {
            (X: inset, Y: inset),
            (X: inset + cornerLength, Y: inset),
            (X: inset, Y: inset + cornerLength),
        };

        foreach (var strategy in strategies)
        {
            var usableWidth = pageWidth - 2 * strategy.X;
            var usableHeight = pageHeight - 2 * strategy.Y;
            var maxColumns = GridFit(usableWidth, cardWidth, distance);
            var maxRows = GridFit(usableHeight, cardHeight, distance);
            Record(maxColumns, maxRows);
            var clearColumns = Math.Max(0, (int)Math.Floor(
                (usableWidth - distance - 2d * (cornerLength - strategy.X + inset)) /
                (cardWidth + distance)));
            var clearRows = Math.Max(0, (int)Math.Floor(
                (usableHeight - distance - 2d * (cornerLength - strategy.Y + inset)) /
                (cardHeight + distance)));
            Record(clearColumns, maxRows);
            Record(maxColumns, clearRows);

            void Record(int columns, int rows)
            {
                if (columns <= 0 || rows <= 0)
                    return;
                var gridWidth = columns * cardWidth + (columns + 1) * distance;
                var gridHeight = rows * cardHeight + (rows + 1) * distance;
                var gapX = strategy.X + (usableWidth - gridWidth) / 2d - inset;
                var gapY = strategy.Y + (usableHeight - gridHeight) / 2d - inset;
                if (gapX < cornerLength && gapY < cornerLength)
                    return;
                var count = columns * rows;
                if (count <= bestCount)
                    return;
                bestCount = count;
                best = new LayoutFit(columns, rows, strategy.X, strategy.Y, usableWidth, usableHeight);
            }
        }

        return best ?? throw new InvalidOperationException("No Silhouette card layout fits on the selected paper size.");
    }

    private static int GridFit(int usable, int card, int distance) =>
        usable <= 0 ? 0 : Math.Max(0, (int)Math.Floor((usable + distance) / (double)(card + distance)));

    private static int ToPixels(double millimeters) =>
        (int)Math.Round(millimeters / 25.4 * LayoutPpi, MidpointRounding.ToEven);

    private static double ToPoints(int pixels) => pixels * 72d / LayoutPpi;

    private static double Millimeters(double value) => value / 25.4 * 72;

    private sealed record PageDefinition(double WidthMm, double HeightMm, int Version, double RegistrationLengthMm);
    private sealed record LayoutFit(int Columns, int Rows, int MarginX, int MarginY, int UsableWidth, int UsableHeight);
    private sealed record FaceReference(string Key, string? LocalPath, CardSlot? Slot, string Id, string? Name);
    private sealed record PreparedSlot(string FrontPath, string? BackPath);

    private sealed class PdfImageCache(ColorAdjustment? color) : IDisposable
    {
        private readonly Dictionary<string, XImage> _images = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Stream> _backingStreams = [];

        public XImage Get(string path)
        {
            if (_images.TryGetValue(path, out var cached))
                return cached;

            try
            {
                cached = color is { IsIdentity: false } ? FromCorrected(path, color) : XImage.FromFile(path);
            }
            catch (Exception firstError) when (color is not { IsIdentity: false })
            {
                try
                {
                    using var decoded = MpcOrderManager.Services.ImageCodec.Decode(path);
                    var stream = new MemoryStream();
                    MpcOrderManager.Services.ImageCodec.SavePng(decoded, stream);
                    stream.Position = 0;
                    cached = XImage.FromStream(stream);
                    _backingStreams.Add(stream);
                }
                catch (Exception conversionError)
                {
                    throw new InvalidOperationException($"Could not embed image '{path}' in the PDF.",
                        new AggregateException(firstError, conversionError));
                }
            }

            _images[path] = cached;
            return cached;
        }

        private XImage FromCorrected(string path, ColorAdjustment adjustment)
        {
            try
            {
                using var decoded = MpcOrderManager.Services.ImageCodec.Decode(path, SKAlphaType.Unpremul);
                MpcOrderManager.Services.ColorCorrection.Apply(decoded, adjustment);
                var stream = new MemoryStream();
                MpcOrderManager.Services.ImageCodec.SavePng(decoded, stream);
                stream.Position = 0;
                var image = XImage.FromStream(stream);
                _backingStreams.Add(stream);
                return image;
            }
            catch (Exception error)
            {
                throw new InvalidOperationException($"Could not embed image '{path}' in the PDF.", error);
            }
        }

        public void Dispose()
        {
            foreach (var image in _images.Values)
                image.Dispose();
            foreach (var stream in _backingStreams)
                stream.Dispose();
        }
    }
}

public sealed record SilhouetteLayout(
    double PageWidthMm,
    double PageHeightMm,
    int CardWidthPx,
    int CardHeightPx,
    IReadOnlyList<int> XPositionsPx,
    IReadOnlyList<int> YPositionsPx,
    int BleedPx,
    double RegistrationLengthMm,
    string CuttingTemplate)
{
    public int Columns => XPositionsPx.Count;
    public int Rows => YPositionsPx.Count;
    public int CardsPerSheet => Columns * Rows;
}

/// <summary>
/// Type-driven PDF exporter used by the desktop UI. The legacy Silhouette-specific surface stays
/// available for callers that need the cutting-template contract directly.
/// </summary>
public sealed class PdfExporter
{
    private readonly SilhouettePdfExporter _engine = new();

    public static SilhouetteLayout GetLayout(PrintPdfOptions options) =>
        SilhouettePdfExporter.GetLayout(options);

    public Task<PrintPdfResult> ExportAsync(
        MpcOrder order,
        string outputPath,
        PrintPdfOptions options,
        IAutofillImageSource imageSource,
        IProgress<SilhouettePdfProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        _engine.ExportAsync(order, outputPath, options, imageSource, progress, cancellationToken);
}
