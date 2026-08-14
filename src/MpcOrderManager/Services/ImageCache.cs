namespace MpcOrderManager.Services;

/// <summary>
/// Disk-backed thumbnail cache. Tiles ask for an image by Drive id; the file is served
/// from %LOCALAPPDATA% when present and fetched once otherwise, so reopening an order
/// is instant and works offline.
/// </summary>
public sealed class ImageCache : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _cacheDirectory;

    // Google Drive is a shared resource and an 800-card order would otherwise open
    // 800 simultaneous connections; keep concurrent downloads modest.
    private readonly SemaphoreSlim _downloadLimit = new(8, 8);

    // Collapses concurrent requests for the same id (a tile can be re-realised while scrolling).
    private readonly Dictionary<string, Task<string?>> _inFlight = new(StringComparer.Ordinal);
    private readonly object _inFlightLock = new();

    public ImageCache(string? cacheDirectory = null, HttpClient? httpClient = null)
    {
        _cacheDirectory = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MpcOrderManager",
            "thumbs");

        Directory.CreateDirectory(_cacheDirectory);

        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        _ownsHttp = httpClient is null;
    }

    public string CacheDirectory => _cacheDirectory;

    /// <summary>Local path for a cached thumbnail, or null if the download failed.</summary>
    public Task<string?> GetThumbnailAsync(string driveId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(driveId))
        {
            return Task.FromResult<string?>(null);
        }

        var path = PathFor(driveId);
        if (File.Exists(path))
        {
            return Task.FromResult<string?>(path);
        }

        lock (_inFlightLock)
        {
            if (_inFlight.TryGetValue(driveId, out var existing))
            {
                return existing;
            }

            var task = DownloadAsync(driveId, path, cancellationToken);
            _inFlight[driveId] = task;
            return task;
        }
    }

    /// <summary>
    /// Local path to the print-resolution image for <paramref name="driveId"/>, or null if it
    /// could not be fetched. Kept apart from the grid thumbnails: those are 400px and fine for
    /// tiles but far too small to print, so an exported package must not reuse them.
    /// </summary>
    public async Task<string?> GetFullImageAsync(string driveId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(driveId))
        {
            return null;
        }

        var directory = Path.Combine(_cacheDirectory, "..", "full");
        Directory.CreateDirectory(directory);

        var path = Path.GetFullPath(Path.Combine(directory, SafeName(driveId) + ".img"));
        if (File.Exists(path) && new FileInfo(path).Length > 0)
        {
            return path;
        }

        await _downloadLimit.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var bytes = await _http
                .GetByteArrayAsync(MpcFillApiClient.FullImageUrl(driveId), cancellationToken)
                .ConfigureAwait(false);

            if (bytes.Length == 0)
            {
                return null;
            }

            var temp = path + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            _downloadLimit.Release();
        }
    }

    private async Task<string?> DownloadAsync(string driveId, string path, CancellationToken cancellationToken)
    {
        await _downloadLimit.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var bytes = await _http
                .GetByteArrayAsync(MpcFillApiClient.SmallThumbnailUrl(driveId), cancellationToken)
                .ConfigureAwait(false);

            if (bytes.Length == 0)
            {
                return null;
            }

            // Write to a temp file then move, so a cancelled or failed write never
            // leaves a truncated image that later runs would treat as cached.
            var temp = path + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A broken image must not take the grid down; the tile shows a placeholder.
            return null;
        }
        finally
        {
            _downloadLimit.Release();
            lock (_inFlightLock)
            {
                _inFlight.Remove(driveId);
            }
        }
    }

    private string PathFor(string driveId) => Path.Combine(_cacheDirectory, SafeName(driveId) + ".img");

    /// <summary>
    /// Drive ids are case-sensitive and may contain '-' and '_', all safe for a file name,
    /// but guard anyway so a malformed id can never escape the cache directory.
    /// </summary>
    private static string SafeName(string driveId) =>
        string.Concat(driveId.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));

    public void Dispose()
    {
        _downloadLimit.Dispose();
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}
