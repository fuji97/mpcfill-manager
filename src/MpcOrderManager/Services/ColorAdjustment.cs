using SkiaSharp;

namespace MpcOrderManager.Services;

/// <summary>Which system corrects print colors; only one is active at a time.</summary>
public enum ColorCorrectionMode { PrinterDefault, Driver, InApp }

/// <summary>In-app color correction applied to card images before printing.</summary>
public sealed record ColorAdjustment(
    int Brightness = 0,   // -100..100
    int Contrast = 0,     // -100..100
    int Saturation = 0,   // -100..100
    double Gamma = 1.0,   // 0.5..2.0
    int Cyan = 0,         // -50..50, positive = more cyan (less red)
    int Magenta = 0,      // -50..50, positive = more magenta (less green)
    int Yellow = 0)       // -50..50, positive = more yellow (less blue)
{
    public static ColorAdjustment None { get; } = new();
    public bool IsIdentity => this == None;

    public ColorAdjustment Clamped() => new(
        Math.Clamp(Brightness, -100, 100), Math.Clamp(Contrast, -100, 100), Math.Clamp(Saturation, -100, 100),
        double.IsFinite(Gamma) ? Math.Clamp(Gamma, 0.5, 2.0) : 1.0,
        Math.Clamp(Cyan, -50, 50), Math.Clamp(Magenta, -50, 50), Math.Clamp(Yellow, -50, 50));

    /// <summary>Rough in-app equivalent of Epson Color Controls, for the preview only.</summary>
    public static ColorAdjustment ApproximateEpson(EpsonColorSettings s) =>
        new(s.Brightness * 4, s.Contrast * 4, s.Saturation * 4, 1.0, s.Cyan * 2, s.Magenta * 2, s.Yellow * 2);
}

public static class ColorCorrection
{
    /// <summary>Corrects one color; channels are 0..1.</summary>
    public static (double R, double G, double B) Transform(ColorAdjustment a, double r, double g, double b)
    {
        r -= 0.15 * a.Cyan / 50;
        g -= 0.15 * a.Magenta / 50;
        b -= 0.15 * a.Yellow / 50;

        var lift = 0.25 * a.Brightness / 100;
        r += lift;
        g += lift;
        b += lift;

        var k = 1 + a.Contrast / 100.0;
        r = (r - 0.5) * k + 0.5;
        g = (g - 0.5) * k + 0.5;
        b = (b - 0.5) * k + 0.5;

        var s = 1 + a.Saturation / 100.0;
        var l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        r = l + (r - l) * s;
        g = l + (g - l) * s;
        b = l + (b - l) * s;

        var inverse = 1 / a.Gamma;
        return (Math.Pow(Math.Clamp(r, 0, 1), inverse),
                Math.Pow(Math.Clamp(g, 0, 1), inverse),
                Math.Pow(Math.Clamp(b, 0, 1), inverse));
    }

    /// <summary>Corrects an Rgba8888 + Unpremul bitmap in place; alpha is untouched.</summary>
    public static void Apply(SKBitmap bitmap, ColorAdjustment a)
    {
        if (a.IsIdentity) return;
        a = a.Clamped();

        var pixels = bitmap.GetPixelSpan();
        // Card art has far fewer distinct colors than pixels, so Math.Pow runs once per color.
        var cache = new Dictionary<int, int>();
        for (var i = 0; i + 3 < pixels.Length; i += 4)
        {
            var key = pixels[i] << 16 | pixels[i + 1] << 8 | pixels[i + 2];
            if (!cache.TryGetValue(key, out var corrected))
            {
                var (r, g, b) = Transform(a, pixels[i] / 255.0, pixels[i + 1] / 255.0, pixels[i + 2] / 255.0);
                corrected = ToByte(r) << 16 | ToByte(g) << 8 | ToByte(b);
                cache[key] = corrected;
            }

            pixels[i] = (byte)(corrected >> 16);
            pixels[i + 1] = (byte)(corrected >> 8);
            pixels[i + 2] = (byte)corrected;
        }
    }

    private static int ToByte(double channel) => (int)Math.Round(channel * 255);
}
