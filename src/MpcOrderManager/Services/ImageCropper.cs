using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using MpcOrderManager.Models;

namespace MpcOrderManager.Services;

/// <summary>
/// Normalized crop framing for a custom local image, in source-image space: <see cref="CenterX"/>/
/// <see cref="CenterY"/> (0..1, fraction of image width/height) is the point the crop window is
/// centered on, and <see cref="Scale"/> is a zoom factor applied around that center — 1.0 means the
/// crop window is the largest MPC full-bleed-aspect-ratio (<see cref="AspectRatio"/>) rectangle that fits
/// inside the source image, and values above 1.0 zoom in (a smaller region of the source fills the
/// same output frame).
/// </summary>
public readonly record struct CropRegion(double CenterX, double CenterY, double Scale);

/// <summary>
/// Bakes a <see cref="CropRegion"/> into actual pixels: decodes the source file, crops to the
/// region, and re-encodes as a new PNG. Unlike <c>CardImage</c>'s <c>CompositeTransform</c> (a
/// display-only crop applied identically to every image at render time), this is the one place a
/// custom local image's *file bytes* are changed — the output is what
/// <c>OrderPackageExporter</c>/<c>ProjectSerializer</c> copy verbatim, so the framing the user picks
/// is what actually gets printed.
/// </summary>
public static class ImageCropper
{
    /// <summary>The complete 816x1110 print canvas, including bleed.</summary>
    public const double AspectRatio = MpcCardDimensions.FullBleedAspectRatio;

    /// <summary>
    /// Centered, unzoomed crop — the largest full-bleed-aspect-ratio rectangle that fits inside
    /// the source image, with no pan or extra zoom applied.
    /// </summary>
    public static readonly CropRegion DefaultRegion = new(0.5, 0.5, 1.0);

    public static void ApplyCrop(string sourcePath, string destinationPath, CropRegion region)
    {
        using var image = Image.Load<Rgba32>(sourcePath);

        var (cropWidth, cropHeight) = LargestAspectRect(image.Width, image.Height);

        // Values below 1 reveal more of the source. At the furthest-out scale the whole source is
        // visible and any remaining print area is filled by extending its nearest edge pixels.
        // MinimumScale is the whole-image-fit landmark used by the UI, not a hard export limit.
        // Lower zoom values intentionally frame beyond every source edge so real extra bleed can
        // be generated. Keep only a defensive non-zero floor for programmatic callers.
        var scale = Math.Max(region.Scale, 0.01);
        var windowWidth = cropWidth / scale;
        var windowHeight = cropHeight / scale;

        var centerX = region.CenterX * image.Width;
        var centerY = region.CenterY * image.Height;

        var x = ClampOrigin(centerX - windowWidth / 2, windowWidth, image.Width);
        var y = ClampOrigin(centerY - windowHeight / 2, windowHeight, image.Height);
        // Always emit MPC's canonical 300-DPI full-bleed canvas. The old source-dependent output
        // height (capped at an arbitrary 1500 px) produced files that matched neither MPC's 300-
        // nor 600-DPI template.
        var outputWidth = MpcCardDimensions.FullBleedWidth;
        var outputHeight = MpcCardDimensions.FullBleedHeight;
        using var output = RenderWithExtendedEdges(
            image, x, y, windowWidth, windowHeight, outputWidth, outputHeight);

        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Write to a temp file then move, matching ImageCache's pattern so an interrupted save can
        // never leave a truncated image that a later step treats as a valid crop result.
        var temp = destinationPath + ".tmp";
        output.SaveAsPng(temp);
        File.Move(temp, destinationPath, overwrite: true);
    }

    /// <summary>The furthest-out scale at which the complete source fits in the card frame.</summary>
    public static double MinimumScale(int width, int height)
    {
        var (cropWidth, cropHeight) = LargestAspectRect(width, height);
        return Math.Min(cropWidth / width, cropHeight / height);
    }

    /// <summary>
    /// Zoom at which the complete source fits inside the 744x1038 trim guide, leaving the
    /// canonical 36-pixel bleed margin around it. Missing bleed is generated from edge pixels.
    /// </summary>
    public static double FitSourceInsideTrimScale(int width, int height)
    {
        var (baseWidth, baseHeight) = LargestAspectRect(width, height);
        var requiredWindowWidth = width * MpcCardDimensions.FullBleedWidth /
            (double)MpcCardDimensions.TrimWidth;
        var requiredWindowHeight = height * MpcCardDimensions.FullBleedHeight /
            (double)MpcCardDimensions.TrimHeight;
        return Math.Min(baseWidth / requiredWindowWidth, baseHeight / requiredWindowHeight);
    }

    /// <summary>
    /// Uses the whole image as an existing full-bleed canvas when its proportions look like MPC
    /// artwork; trim-proportioned and arbitrary art is instead fitted inside the trim guide.
    /// </summary>
    public static CropRegion RecommendedRegion(int width, int height)
    {
        var ratio = (double)width / height;
        var fullBleedDifference = Math.Abs(ratio - MpcCardDimensions.FullBleedAspectRatio);
        var trimDifference = Math.Abs(ratio - MpcCardDimensions.TrimAspectRatio);
        var scale = fullBleedDifference <= trimDifference
            ? MinimumScale(width, height)
            : FitSourceInsideTrimScale(width, height);
        return new CropRegion(0.5, 0.5, scale);
    }

    private static double ClampOrigin(double origin, double windowSize, double imageSize) =>
        windowSize <= imageSize
            ? Math.Clamp(origin, 0, imageSize - windowSize)
            : (imageSize - windowSize) / 2;

    private static Image<Rgba32> RenderWithExtendedEdges(
        Image<Rgba32> source, double sourceX, double sourceY, double sourceWidth,
        double sourceHeight, int outputWidth, int outputHeight)
    {
        var output = new Image<Rgba32>(outputWidth, outputHeight);
        var transparentEdgeFallbacks = new Dictionary<(int X, int Y, int StepX, int StepY), Rgba32>();
        output.ProcessPixelRows(source, (destinationAccessor, sourceAccessor) =>
        {
            for (var outputY = 0; outputY < outputHeight; outputY++)
            {
                var sourcePixelY = sourceY + (outputY + 0.5) * sourceHeight / outputHeight - 0.5;
                var y = Math.Clamp((int)Math.Round(sourcePixelY), 0, source.Height - 1);
                var destinationRow = destinationAccessor.GetRowSpan(outputY);
                var sourceRow = sourceAccessor.GetRowSpan(y);

                for (var outputX = 0; outputX < outputWidth; outputX++)
                {
                    var sourcePixelX = sourceX + (outputX + 0.5) * sourceWidth / outputWidth - 0.5;
                    var x = Math.Clamp((int)Math.Round(sourcePixelX), 0, source.Width - 1);
                    var pixel = sourceRow[x];

                    // Rounded PNG artwork commonly has transparent corner pixels. Blindly
                    // clamping an out-of-bounds sample to (0,0), for example, extends that
                    // transparency into a large empty corner even though the adjacent top and
                    // side bleeds are correct. Walk inward from only the crossed edge(s) until
                    // visible artwork is reached. Cache boundary results because every pixel in
                    // an extended strip resolves through the same small set of edge coordinates.
                    var stepX = sourcePixelX < 0 ? 1 : sourcePixelX >= source.Width ? -1 : 0;
                    var stepY = sourcePixelY < 0 ? 1 : sourcePixelY >= source.Height ? -1 : 0;
                    // Treat the low-alpha antialias fringe around a rounded corner as empty too.
                    // Stopping at the first A=1 pixel merely stretches that dark fringe into a
                    // quarter-circle artifact across the generated corner.
                    if (pixel.A < 240 && (stepX != 0 || stepY != 0))
                    {
                        var key = (x, y, stepX, stepY);
                        if (!transparentEdgeFallbacks.TryGetValue(key, out pixel))
                        {
                            var searchX = x;
                            var searchY = y;
                            while (pixel.A < 240)
                            {
                                var nextX = searchX + stepX;
                                var nextY = searchY + stepY;
                                if ((uint)nextX >= (uint)source.Width ||
                                    (uint)nextY >= (uint)source.Height ||
                                    (nextX == searchX && nextY == searchY))
                                {
                                    break;
                                }

                                searchX = nextX;
                                searchY = nextY;
                                pixel = sourceAccessor.GetRowSpan(searchY)[searchX];
                            }

                            transparentEdgeFallbacks[key] = pixel;
                        }

                        // Generated print bleed must be opaque. The selected source color may be
                        // an almost-opaque antialias pixel at the threshold, so discard its alpha
                        // after choosing the visible artwork color.
                        if (pixel.A >= 240)
                        {
                            pixel.A = 255;
                        }
                    }

                    destinationRow[outputX] = pixel;
                }
            }
        });
        return output;
    }

    /// <summary>
    /// Largest <see cref="AspectRatio"/> rectangle that fits inside a <paramref name="width"/> x
    /// <paramref name="height"/> source — the <see cref="CropRegion.Default"/> crop window before
    /// any zoom is applied.
    /// </summary>
    public static (double Width, double Height) LargestAspectRect(double width, double height)
    {
        var widthIfFullHeight = height * AspectRatio;
        return widthIfFullHeight <= width
            ? (widthIfFullHeight, height)
            : (width, width / AspectRatio);
    }
}
