using System.Net;
using System.Net.Http;
using MpcOrderManager.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class ImageCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mpc-image-cache-tests", Guid.NewGuid().ToString("N"));

    public ImageCacheTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task FullImageDownload_IsDeduplicatedAndCallerCancellationIsIndependent()
    {
        var handler = new BlockingImageHandler(CreatePng());
        using var client = new HttpClient(handler);
        using var cache = new ImageCache(_root, client);
        using var cancelled = new CancellationTokenSource();

        var id = "shared-" + Guid.NewGuid().ToString("N");
        var first = cache.GetFullImageAsync(id, cancelled.Token);
        var second = cache.GetFullImageAsync(id);
        cancelled.Cancel();
        handler.Release.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await first);
        var result = await second;
        Assert.NotNull(result);
        Assert.True(File.Exists(result));
        Assert.Equal(1, handler.Requests);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(result!)!, "*.tmp-*"));
    }

    [Fact]
    public async Task InvalidCachedOrDownloadedContent_IsNotPromoted()
    {
        var handler = new BlockingImageHandler([1, 2, 3]);
        handler.Release.TrySetResult();
        using var client = new HttpClient(handler);
        using var cache = new ImageCache(_root, client);
        var corruptPath = Path.Combine(_root, "bad.img");
        await File.WriteAllTextAsync(corruptPath, "not an image");

        var result = await cache.GetThumbnailAsync("bad");

        Assert.Null(result);
        Assert.False(File.Exists(corruptPath));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp-*"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    private static byte[] CreatePng()
    {
        using var image = new Image<Rgba32>(2, 2, new Rgba32(255, 0, 0));
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    private sealed class BlockingImageHandler(byte[] content) : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Started.TrySetResult();
            await Release.Task;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        }
    }
}
