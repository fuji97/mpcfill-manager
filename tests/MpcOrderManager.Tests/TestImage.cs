using System.Runtime.InteropServices;
using MpcOrderManager.Services;
using SkiaSharp;

namespace MpcOrderManager.Tests;

/// <summary>One non-premultiplied RGBA8888 pixel; field order matches the bytes SkiaSharp stores.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public static Rgba Red => new(255, 0, 0);
    public static Rgba Green => new(0, 128, 0);
    public static Rgba Blue => new(0, 0, 255);
    public static Rgba Purple => new(128, 0, 128);
    public static Rgba Transparent => new(0, 0, 0, 0);
}

/// <summary>Small pixel-addressable image for building and inspecting test fixtures.</summary>
internal sealed class TestImage : IDisposable
{
    private readonly SKBitmap _bitmap;

    /// <summary>Creates an image filled with <paramref name="fill"/> (transparent when omitted).</summary>
    public TestImage(int width, int height, Rgba fill = default)
    {
        _bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Pixels.Fill(fill);
    }

    private TestImage(SKBitmap bitmap) => _bitmap = bitmap;

    public int Width => _bitmap.Width;
    public int Height => _bitmap.Height;

    private Span<Rgba> Pixels => MemoryMarshal.Cast<byte, Rgba>(_bitmap.GetPixelSpan());

    public Rgba this[int x, int y]
    {
        get => Pixels[y * Width + x];
        set => Pixels[y * Width + x] = value;
    }

    public static TestImage Load(string path) => new(ImageCodec.Decode(path, SKAlphaType.Unpremul));

    public static TestImage Load(byte[] data)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, data);
            return Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    public void SaveAsPng(string path) => ImageCodec.SavePng(_bitmap, path);

    public void SaveAsPng(Stream stream) => ImageCodec.SavePng(_bitmap, stream);

    public void Dispose() => _bitmap.Dispose();
}
