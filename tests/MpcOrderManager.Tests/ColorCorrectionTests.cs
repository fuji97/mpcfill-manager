using MpcOrderManager.Services;
using SkiaSharp;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class ColorCorrectionTests
{
    [Fact]
    public void Identity_LeavesPixelsUnchanged()
    {
        Assert.True(ColorAdjustment.None.IsIdentity);
        using var bitmap = new SKBitmap(new SKImageInfo(2, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        byte[] original = [10, 20, 30, 255, 200, 100, 50, 128];
        original.CopyTo(bitmap.GetPixelSpan());

        ColorCorrection.Apply(bitmap, ColorAdjustment.None);

        Assert.Equal(original, bitmap.GetPixelSpan().ToArray());
    }

    [Fact]
    public void Apply_CorrectsColorsAndKeepsAlpha()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        byte[] pixel = [128, 128, 128, 77];
        pixel.CopyTo(bitmap.GetPixelSpan());

        ColorCorrection.Apply(bitmap, new ColorAdjustment(Brightness: 100));

        var result = bitmap.GetPixelSpan();
        Assert.Equal(192, result[0]);
        Assert.Equal(77, result[3]);
    }

    [Fact]
    public void FullDesaturation_MakesChannelsEqual()
    {
        var (r, g, b) = ColorCorrection.Transform(new ColorAdjustment(Saturation: -100), 1, 0, 0);

        Assert.Equal(r, g, 1e-9);
        Assert.Equal(g, b, 1e-9);
    }

    [Fact]
    public void Brightness_LiftsEveryChannel()
    {
        var (r, g, b) = ColorCorrection.Transform(new ColorAdjustment(Brightness: 100), 0.5, 0.5, 0.5);

        Assert.Equal([0.75, 0.75, 0.75], [r, g, b]);
    }

    [Fact]
    public void Cyan_LowersRedOnly()
    {
        var (r, g, b) = ColorCorrection.Transform(new ColorAdjustment(Cyan: 50), 0.5, 0.5, 0.5);

        Assert.Equal(0.35, r, 1e-9);
        Assert.Equal(0.5, g, 1e-9);
        Assert.Equal(0.5, b, 1e-9);
    }

    [Fact]
    public void Gamma_BrightensMidtones()
    {
        var (r, _, _) = ColorCorrection.Transform(new ColorAdjustment(Gamma: 2.0), 0.25, 0.25, 0.25);

        Assert.Equal(0.5, r, 1e-9);
    }

    [Fact]
    public void Clamped_LimitsRangesAndRepairsGamma()
    {
        var clamped = new ColorAdjustment(500, -500, 101, double.NaN, 99, -99, 51).Clamped();

        Assert.Equal(new ColorAdjustment(100, -100, 100, 1.0, 50, -50, 50), clamped);
        Assert.Equal(2.0, new ColorAdjustment(Gamma: 9).Clamped().Gamma);
    }
}
