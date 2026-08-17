using SixLabors.ImageSharp;

namespace MpcOrderManager.Services;

/// <summary>
/// Disk-backed image cache. A single network transfer is shared by every caller interested in
/// an id, while each caller can independently cancel only its own wait.
/// </summary>
public sealed class ImageCache : IDisposable
{
    private const long MaxThumbnailBytes = 10L * 1024 * 1024;
    private const long MaxFullImageBytes = 50L * 1024 * 1024;
    private const long MaxImagePixels = 100_000_000;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _cacheDirectory;
    private readonly SemaphoreSlim _downloadLimit = new(8, 8);
    private readonly Dictionary<string, Task<string?>> _inFlight = new(StringComparer.Ordinal);
    private readonly object _inFlightLock = new();
    private int _disposed;

    public ImageCache(string? cacheDirectory = null, HttpClient? httpClient = null)
    {
        _cacheDirectory = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MpcOrderManager", "thumbs");
        Directory.CreateDirectory(_cacheDirectory);
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        _ownsHttp = httpClient is null;
    }

    public string CacheDirectory => _cacheDirectory;

    public Task<string?> GetThumbnailAsync(string driveId, CancellationToken cancellationToken = default) =>
        GetAsync(driveId, _cacheDirectory, MpcFillApiClient.SmallThumbnailUrl, MaxThumbnailBytes, cancellationToken);

    public Task<string?> GetFullImageAsync(string driveId, CancellationToken cancellationToken = default) =>
        GetAsync(driveId, Path.GetFullPath(Path.Combine(_cacheDirectory, "..", "full")),
            MpcFillApiClient.FullImageUrl, MaxFullImageBytes, cancellationToken);

    private Task<string?> GetAsync(string driveId, string directory, Func<string, string> url,
        long byteLimit, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return Task.FromResult<string?>(null);

        if (string.IsNullOrWhiteSpace(driveId) || SafeName(driveId).Length == 0)
            return Task.FromResult<string?>(null);

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, SafeName(driveId) + ".img");
        if (File.Exists(path) && IsValidImage(path))
            return Task.FromResult<string?>(path);

        if (File.Exists(path))
            File.Delete(path);

        var key = directory + "|" + driveId;
        Task<string?> shared;
        lock (_inFlightLock)
        {
            if (!_inFlight.TryGetValue(key, out shared!))
            {
                // A caller's token never reaches this shared task: cancelling one wait must
                // not cancel the download needed by other visible tiles.
                shared = DownloadAndPromoteAsync(key, path, url(driveId), byteLimit);
                _inFlight[key] = shared;
            }
        }

        return WaitForCallerAsync(shared, cancellationToken);
    }

    private static async Task<string?> WaitForCallerAsync(Task<string?> shared, CancellationToken cancellationToken) =>
        await shared.WaitAsync(cancellationToken).ConfigureAwait(false);

    private async Task<string?> DownloadAndPromoteAsync(string key, string path, string url, long byteLimit)
    {
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await _downloadLimit.WaitAsync().ConfigureAwait(false);
            try
            {
                using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode
                    || response.Content.Headers.ContentLength is long length && length > byteLimit)
                    return null;

                await using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    long copied = 0;
                    while (true)
                    {
                        var read = await input.ReadAsync(buffer).ConfigureAwait(false);
                        if (read == 0) break;
                        copied = checked(copied + read);
                        if (copied > byteLimit) return null;
                        await output.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                _downloadLimit.Release();
            }

            if (!IsValidImage(temp))
                return null;

            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            lock (_inFlightLock) _inFlight.Remove(key);
        }
    }

    private static string SafeName(string driveId) =>
        string.Concat(driveId.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));

    private static bool IsValidImage(string path)
    {
        try
        {
            var info = Image.Identify(path);
            return info is not null && (long)info.Width * info.Height <= MaxImagePixels;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // In-flight shared downloads can still be unwinding. Do not dispose the semaphore they
        // release in finally; the owned HttpClient is enough to stop any pending response.
        if (_ownsHttp) _http.Dispose();
    }
}
