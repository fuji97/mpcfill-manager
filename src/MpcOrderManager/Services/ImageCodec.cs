using SkiaSharp;

namespace MpcOrderManager.Services;

/// <summary>
/// The single place the app touches the image library (SkiaSharp): header-only identification,
/// full decoding, and PNG encoding. Keeping it here means callers never depend on library types
/// beyond <see cref="SKBitmap"/> and the library can be swapped without touching them.
/// </summary>
public static class ImageCodec
{
    /// <summary>
    /// Reads only the header. Returns null when the file is missing, not a recognised image
    /// format, or its header is corrupt.
    /// </summary>
    public static (int Width, int Height)? Identify(string path)
    {
        using var codec = SKCodec.Create(path);
        return codec is null ? null : (codec.Info.Width, codec.Info.Height);
    }

    /// <summary>Decodes the whole image. Throws <see cref="InvalidDataException"/> when it cannot be decoded.</summary>
    /// <param name="alphaType">
    /// <see cref="SKAlphaType.Unpremul"/> keeps colours exact for per-pixel work;
    /// <see cref="SKAlphaType.Premul"/> is the right choice before resampling.
    /// </param>
    public static SKBitmap Decode(string path, SKAlphaType alphaType = SKAlphaType.Premul)
    {
        using var codec = SKCodec.Create(path)
            ?? throw new InvalidDataException($"'{Path.GetFileName(path)}' is not a supported image.");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, alphaType);
        var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bitmap.Dispose();
            throw new InvalidDataException($"'{Path.GetFileName(path)}' could not be decoded ({result}).");
        }
        return bitmap;
    }

    public static void SavePng(SKBitmap bitmap, string path)
    {
        using var stream = File.Create(path);
        SavePng(bitmap, stream);
    }

    public static void SavePng(SKBitmap bitmap, Stream stream)
    {
        if (!bitmap.Encode(stream, SKEncodedImageFormat.Png, 100))
            throw new InvalidOperationException("The image could not be encoded as PNG.");
    }

    /// <summary>
    /// Scales <paramref name="bitmap"/> down so it fits inside the given box, preserving aspect
    /// ratio. Returns the input unchanged when it already fits; otherwise a new bitmap the caller owns.
    /// </summary>
    public static SKBitmap ResizeToFit(SKBitmap bitmap, int maxWidth, int maxHeight)
    {
        if (bitmap.Width <= maxWidth && bitmap.Height <= maxHeight) return bitmap;

        int width, height;
        if ((long)bitmap.Width * maxHeight >= (long)bitmap.Height * maxWidth)
        {
            width = maxWidth;
            height = Math.Max(1, (int)Math.Round(bitmap.Height * (double)maxWidth / bitmap.Width));
        }
        else
        {
            height = maxHeight;
            width = Math.Max(1, (int)Math.Round(bitmap.Width * (double)maxHeight / bitmap.Height));
        }

        var resized = bitmap.Resize(
            new SKImageInfo(width, height, bitmap.ColorType, bitmap.AlphaType),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return resized ?? throw new InvalidOperationException("The image could not be resized.");
    }
}
