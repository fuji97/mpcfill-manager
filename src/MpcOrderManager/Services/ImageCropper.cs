using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace MpcOrderManager.Services;

/// <summary>
/// Normalized crop framing for a custom local image, in source-image space: <see cref="CenterX"/>/
/// <see cref="CenterY"/> (0..1, fraction of image width/height) is the point the crop window is
/// centered on, and <see cref="Scale"/> is a zoom factor applied around that center — 1.0 means the
/// crop window is the largest MPC-aspect-ratio (<see cref="AspectRatio"/>) rectangle that fits
/// inside the source image, and values above 1.0 zoom in (a smaller region of the source fills the
/// same output frame). This mirrors how <c>CardImage</c>'s fixed 1.073 crop is a zoom applied after
/// an initial <c>Stretch="Uniform"</c> fit, just made per-image and interactive instead of global
/// and hardcoded.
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
    /// <summary>Card aspect ratio, width:height, per MPC's 63mm x 88mm card size.</summary>
    public const double AspectRatio = 63.0 / 88.0;

    /// <summary>
    /// Centered, unzoomed crop — the largest card-aspect-ratio rectangle that fits inside the
    /// source image, no pan or extra zoom applied. Reproduces the same framing every other card
    /// already gets from <c>CardImage</c>'s fixed display-time crop, so a picker that opens with
    /// this region and is accepted without any interaction looks consistent with the rest of the
    /// grid.
    /// </summary>
    public static readonly CropRegion DefaultRegion = new(0.5, 0.5, 1.0);

    // Long edge of the output image. Print-resolution scans in the wild run well above this, but
    // there's no reason to preserve arbitrarily large sources verbatim — this keeps exported
    // packages a predictable, still print-quality, size.
    private const int MaxOutputHeight = 1500;

    public static void ApplyCrop(string sourcePath, string destinationPath, CropRegion region)
    {
        using var image = Image.Load<Rgba32>(sourcePath);

        var (cropWidth, cropHeight) = LargestAspectRect(image.Width, image.Height);

        // Values below 1 reveal more of the source. At the furthest-out scale the whole source is
        // visible and any remaining print area is filled by extending its nearest edge pixels.
        var scale = Math.Max(region.Scale, MinimumScale(image.Width, image.Height));
        var windowWidth = cropWidth / scale;
        var windowHeight = cropHeight / scale;

        var centerX = region.CenterX * image.Width;
        var centerY = region.CenterY * image.Height;

        var x = ClampOrigin(centerX - windowWidth / 2, windowWidth, image.Width);
        var y = ClampOrigin(centerY - windowHeight / 2, windowHeight, image.Height);
        var outputHeight = Math.Min(MaxOutputHeight, Math.Max(1, (int)Math.Round(windowHeight)));
        var outputWidth = Math.Max(1, (int)Math.Round(outputHeight * AspectRatio));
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

    private static double ClampOrigin(double origin, double windowSize, double imageSize) =>
        windowSize <= imageSize
            ? Math.Clamp(origin, 0, imageSize - windowSize)
            : (imageSize - windowSize) / 2;

    private static Image<Rgba32> RenderWithExtendedEdges(
        Image<Rgba32> source, double sourceX, double sourceY, double sourceWidth,
        double sourceHeight, int outputWidth, int outputHeight)
    {
        var output = new Image<Rgba32>(outputWidth, outputHeight);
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
                    destinationRow[outputX] = sourceRow[x];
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
    private static (double Width, double Height) LargestAspectRect(int width, int height)
    {
        var widthIfFullHeight = height * AspectRatio;
        return widthIfFullHeight <= width
            ? (widthIfFullHeight, height)
            : (width, width / AspectRatio);
    }
}
