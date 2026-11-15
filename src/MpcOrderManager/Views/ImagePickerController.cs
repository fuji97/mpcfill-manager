using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;

namespace MpcOrderManager.Views;

/// <summary>
/// Shared result list, cancellation and thumbnail loading for the image and cardback pickers.
/// Every result gets a tile; the first <see cref="EagerThumbnailCount"/> thumbnails load at once and
/// the rest load when their tile is first realized by the scrolling list.
/// Dialogs retain their search/catalogue-specific controls and selection contracts.
/// </summary>
internal sealed class ImagePickerController : IDisposable
{
    private const int EagerThumbnailCount = 200;

    private readonly ImageCache _cache;
    private readonly ObservableCollection<PickerTile> _tiles;
    private readonly Action _clearSelection;
    private readonly HashSet<PickerTile> _started = [];
    private IReadOnlyList<string> _ids = [];
    private CancellationTokenSource? _loadCts;

    public ImagePickerController(ImageCache cache, ObservableCollection<PickerTile> tiles, Action clearSelection)
    {
        _cache = cache;
        _tiles = tiles;
        _clearSelection = clearSelection;
    }

    public bool HasResults => _ids.Count > 0;

    public void SetResults(IReadOnlyList<string> ids)
    {
        _ids = ids;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        _started.Clear();
        _tiles.Clear();
        _clearSelection();
        foreach (var id in ids) _tiles.Add(new PickerTile(id));
        foreach (var tile in _tiles.Take(EagerThumbnailCount).ToList()) EnsureLoaded(tile);
    }

    public void Clear() => SetResults([]);

    /// <summary>Starts loading the tile's thumbnail once; later calls (re-realization on scroll) are no-ops.</summary>
    public void EnsureLoaded(PickerTile tile)
    {
        if (_loadCts is null || !_started.Add(tile)) return;
        _ = LoadTileAsync(tile, _loadCts.Token);
    }

    private async Task LoadTileAsync(PickerTile tile, CancellationToken token)
    {
        try
        {
            var path = await _cache.GetThumbnailAsync(tile.DriveId, token).ConfigureAwait(true);
            if (!token.IsCancellationRequested && path is not null)
                tile.Image = new BitmapImage { DecodePixelWidth = 300, UriSource = new Uri(path) };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (!token.IsCancellationRequested) tile.IsLoading = false;
        }
    }

    public void Dispose()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
    }
}
