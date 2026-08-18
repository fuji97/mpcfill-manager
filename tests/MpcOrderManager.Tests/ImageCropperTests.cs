using MpcOrderManager.Services;
using MpcOrderManager.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Xunit;

namespace MpcOrderManager.Tests;

public class ImageCropperTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("ImageCropperTests").FullName;

    [Fact]
    public void DefaultRegion_IsCenteredWithNoZoom()
    {
        Assert.Equal(0.5, ImageCropper.DefaultRegion.CenterX);
        Assert.Equal(0.5, ImageCropper.DefaultRegion.CenterY);
        Assert.Equal(1.0, ImageCropper.DefaultRegion.Scale);
    }

    [Theory]
    [InlineData(1000, 1000)] // square source, wider than the card ratio
    [InlineData(587, 800)]   // MPC scan-like ratio (close to card ratio, but not exact)
    [InlineData(2000, 1200)] // much wider than tall
    public void ApplyCrop_OutputAlwaysUsesCanonicalFullBleedSize(int sourceWidth, int sourceHeight)
    {
        var source = CreateSolidImage(sourceWidth, sourceHeight);
        var destination = Path.Combine(_tempDir, "out.png");

        ImageCropper.ApplyCrop(source, destination, ImageCropper.DefaultRegion);

        using var result = Image.Load<Rgba32>(destination);
        Assert.Equal(MpcCardDimensions.FullBleedWidth, result.Width);
        Assert.Equal(MpcCardDimensions.FullBleedHeight, result.Height);
    }

    [Fact]
    public void ApplyCrop_ZoomingIn_ProducesSmallerSourceCropButSameOutputRatio()
    {
        var source = CreateSolidImage(1200, 1200);
        var unzoomed = Path.Combine(_tempDir, "unzoomed.png");
        var zoomed = Path.Combine(_tempDir, "zoomed.png");

        ImageCropper.ApplyCrop(source, unzoomed, ImageCropper.DefaultRegion);
        ImageCropper.ApplyCrop(source, zoomed, ImageCropper.DefaultRegion with { Scale = 2.0 });

        using var unzoomedImage = Image.Load<Rgba32>(unzoomed);
        using var zoomedImage = Image.Load<Rgba32>(zoomed);

        Assert.Equal(MpcCardDimensions.FullBleedWidth, unzoomedImage.Width);
        Assert.Equal(MpcCardDimensions.FullBleedHeight, unzoomedImage.Height);
        Assert.Equal(MpcCardDimensions.FullBleedWidth, zoomedImage.Width);
        Assert.Equal(MpcCardDimensions.FullBleedHeight, zoomedImage.Height);
    }

    [Fact]
    public void ApplyCrop_OffCenterRegion_CropsTheCorrectQuadrant()
    {
        // Left half red, right half blue. Centering on the far left should yield a solid-red crop;
        // centering on the far right should yield solid blue.
        var source = Path.Combine(_tempDir, "halves.png");
        using (var image = new Image<Rgba32>(800, 800))
        {
            var red = Color.Red.ToPixel<Rgba32>();
            var blue = Color.Blue.ToPixel<Rgba32>();
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    image[x, y] = x < image.Width / 2 ? red : blue;
                }
            }
            image.SaveAsPng(source);
        }

        var leftOut = Path.Combine(_tempDir, "left.png");
        var rightOut = Path.Combine(_tempDir, "right.png");

        // Zoom in tight so the crop window sits well within one half.
        ImageCropper.ApplyCrop(source, leftOut, new CropRegion(0.15, 0.5, 4.0));
        ImageCropper.ApplyCrop(source, rightOut, new CropRegion(0.85, 0.5, 4.0));

        using var leftImage = Image.Load<Rgba32>(leftOut);
        using var rightImage = Image.Load<Rgba32>(rightOut);

        AssertDominantColor(leftImage, Color.Red);
        AssertDominantColor(rightImage, Color.Blue);
    }

    [Fact]
    public void ApplyCrop_WritesDecodableFile()
    {
        var source = CreateSolidImage(500, 700);
        var destination = Path.Combine(_tempDir, "nested", "out.png");

        ImageCropper.ApplyCrop(source, destination, ImageCropper.DefaultRegion);

        Assert.True(File.Exists(destination));
        using var result = Image.Load<Rgba32>(destination);
        Assert.True(result.Width > 0 && result.Height > 0);
    }

    [Fact]
    public void ApplyCrop_ZoomedAllTheWayOut_ExtendsNearestEdgePixels()
    {
        var source = Path.Combine(_tempDir, "stripes.png");
        using (var image = new Image<Rgba32>(400, 200))
        {
            var red = Color.Red.ToPixel<Rgba32>();
            var blue = Color.Blue.ToPixel<Rgba32>();
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    image[x, y] = x < image.Width / 2 ? red : blue;
                }
            }
            image.SaveAsPng(source);
        }

        var destination = Path.Combine(_tempDir, "with-bleed.png");
        ImageCropper.ApplyCrop(source, destination,
            new CropRegion(0.5, 0.5, ImageCropper.MinimumScale(400, 200)));

        using var result = Image.Load<Rgba32>(destination);
        Assert.Equal(Color.Red.ToPixel<Rgba32>(), result[0, result.Height / 2]);
        Assert.Equal(Color.Blue.ToPixel<Rgba32>(), result[result.Width - 1, result.Height / 2]);
        Assert.Equal(Color.Red.ToPixel<Rgba32>(), result[result.Width / 4, 0]);
        Assert.Equal(Color.Blue.ToPixel<Rgba32>(), result[result.Width * 3 / 4, result.Height - 1]);
    }

    [Theory]
    [InlineData(400, 200)]
    [InlineData(200, 400)]
    [InlineData(587, 800)]
    public void MinimumScale_IsAValidZoomOutEndpoint(int width, int height)
    {
        Assert.InRange(ImageCropper.MinimumScale(width, height), 0.0, 1.0);
    }

    [Fact]
    public void RecommendedRegion_RecognizesCanonicalFullBleedArtwork()
    {
        var region = ImageCropper.RecommendedRegion(
            MpcCardDimensions.FullBleedWidth, MpcCardDimensions.FullBleedHeight);

        Assert.Equal(0.5, region.CenterX);
        Assert.Equal(0.5, region.CenterY);
        Assert.Equal(1.0, region.Scale, precision: 10);
    }

    [Fact]
    public void RecommendedRegion_FitsTrimArtworkInsideThirtySixPixelBleed()
    {
        var region = ImageCropper.RecommendedRegion(
            MpcCardDimensions.TrimWidth, MpcCardDimensions.TrimHeight);

        Assert.Equal((double)MpcCardDimensions.TrimWidth / MpcCardDimensions.FullBleedWidth,
            region.Scale, precision: 10);
    }

    [Fact]
    public void ApplyCrop_TrimArtworkIsCenteredInsideCanonicalBleed()
    {
        var source = Path.Combine(_tempDir, "trim.png");
        using (var image = new Image<Rgba32>(
            MpcCardDimensions.TrimWidth, MpcCardDimensions.TrimHeight,
            Color.Purple.ToPixel<Rgba32>()))
        {
            image.SaveAsPng(source);
        }

        var destination = Path.Combine(_tempDir, "full-bleed.png");
        ImageCropper.ApplyCrop(source, destination,
            ImageCropper.RecommendedRegion(MpcCardDimensions.TrimWidth, MpcCardDimensions.TrimHeight));

        using var result = Image.Load<Rgba32>(destination);
        var expected = Color.Purple.ToPixel<Rgba32>();
        Assert.Equal(expected, result[0, 0]);
        Assert.Equal(expected, result[MpcCardDimensions.Bleed, MpcCardDimensions.Bleed]);
        Assert.Equal(expected, result[result.Width - 1, result.Height - 1]);
    }

    [Fact]
    public void ApplyCrop_AllowsScaleBeyondWholeImageFit()
    {
        var source = CreateSolidImage(630, 880);
        var destination = Path.Combine(_tempDir, "extra-bleed.png");
        var wholeImageFit = ImageCropper.MinimumScale(630, 880);

        ImageCropper.ApplyCrop(source, destination,
            new CropRegion(0.5, 0.5, wholeImageFit / 1.10));

        using var result = Image.Load<Rgba32>(destination);
        Assert.Equal(Color.Green.ToPixel<Rgba32>(), result[0, 0]);
        Assert.Equal(Color.Green.ToPixel<Rgba32>(), result[result.Width - 1, result.Height - 1]);
    }

    [Fact]
    public void ApplyCrop_ExtraBleed_FillsTransparentRoundedCornersFromVisibleArtwork()
    {
        var source = Path.Combine(_tempDir, "transparent-corners.png");
        using (var image = new Image<Rgba32>(100, 140))
        {
            var artwork = Color.Purple.ToPixel<Rgba32>();
            var antialiasFringe = new Rgba32(0, 0, 0, 8);
            for (var y = 9; y < 131; y++)
            {
                for (var x = 9; x < 91; x++)
                {
                    image[x, y] = antialiasFringe;
                }
            }
            for (var y = 10; y < 130; y++)
            {
                for (var x = 10; x < 90; x++)
                {
                    image[x, y] = artwork;
                }
            }
            image.SaveAsPng(source);
        }

        var destination = Path.Combine(_tempDir, "filled-corners.png");
        var wholeImageFit = ImageCropper.MinimumScale(100, 140);
        ImageCropper.ApplyCrop(source, destination,
            new CropRegion(0.5, 0.5, wholeImageFit / 1.20));

        using var result = Image.Load<Rgba32>(destination);
        var expected = Color.Purple.ToPixel<Rgba32>();
        Assert.Equal(expected, result[0, 0]);
        Assert.Equal(expected, result[result.Width - 1, 0]);
        Assert.Equal(expected, result[0, result.Height - 1]);
        Assert.Equal(expected, result[result.Width - 1, result.Height - 1]);
        for (var y = 0; y < result.Height; y++)
        {
            for (var x = 0; x < result.Width; x++)
            {
                Assert.True(result[x, y].A >= 240, $"Pixel ({x}, {y}) was not filled.");
            }
        }
    }

    [Fact]
    public void ApplyCrop_ExtraBleed_PreservesInteriorTransparency()
    {
        var source = Path.Combine(_tempDir, "interior-transparency.png");
        using (var image = new Image<Rgba32>(100, 140, Color.Purple.ToPixel<Rgba32>()))
        {
            image[50, 70] = Color.Transparent.ToPixel<Rgba32>();
            image.SaveAsPng(source);
        }

        var destination = Path.Combine(_tempDir, "preserved-transparency.png");
        ImageCropper.ApplyCrop(source, destination,
            new CropRegion(0.5, 0.5, ImageCropper.MinimumScale(100, 140) / 1.20));

        using var result = Image.Load<Rgba32>(destination);
        Assert.Equal(0, result[result.Width / 2, result.Height / 2].A);
    }

    private string CreateSolidImage(int width, int height)
    {
        var path = Path.Combine(_tempDir, $"solid_{width}x{height}_{Guid.NewGuid():N}.png");
        using var image = new Image<Rgba32>(width, height, Color.Green.ToPixel<Rgba32>());
        image.SaveAsPng(path);
        return path;
    }

    private static void AssertDominantColor(Image<Rgba32> image, Color expected)
    {
        var expectedPixel = expected.ToPixel<Rgba32>();
        var sample = image[image.Width / 2, image.Height / 2];
        Assert.Equal(expectedPixel.R, sample.R);
        Assert.Equal(expectedPixel.G, sample.G);
        Assert.Equal(expectedPixel.B, sample.B);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }
}
