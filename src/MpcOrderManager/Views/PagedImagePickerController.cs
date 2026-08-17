using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;

namespace MpcOrderManager.Views;

/// <summary>
/// Shared paging, cancellation and thumbnail loading for the image and cardback pickers.
/// Dialogs retain their search/catalogue-specific controls and selection contracts.
/// </summary>
internal sealed class PagedImagePickerController : IDisposable
{
    private readonly ImageCache _cache;
    private readonly ObservableCollection<PickerTile> _tiles;
    private readonly Action<string, bool, bool> _setPageState;
    private readonly Action _clearSelection;
    private IReadOnlyList<string> _ids = [];
    private int _pageIndex;
    private int _pageSize;
    private CancellationTokenSource? _loadCts;

    public PagedImagePickerController(ImageCache cache, ObservableCollection<PickerTile> tiles,
        int initialPageSize, Action<string, bool, bool> setPageState, Action clearSelection)
    {
        _cache = cache;
        _tiles = tiles;
        _pageSize = initialPageSize;
        _setPageState = setPageState;
        _clearSelection = clearSelection;
        PublishPageState();
    }

    public bool HasResults => _ids.Count > 0;

    public async Task SetResultsAsync(IReadOnlyList<string> ids)
    {
        _ids = ids;
        _pageIndex = 0;
        await LoadPageAsync().ConfigureAwait(true);
    }

    public Task ClearAsync() => SetResultsAsync([]);

    public async Task ResizeAsync(int pageSize)
    {
        if (pageSize == _pageSize) return;
        var firstIdShowing = _pageIndex * _pageSize;
        _pageSize = pageSize;
        _pageIndex = _ids.Count == 0 ? 0 : firstIdShowing / _pageSize;
        if (_ids.Count > 0) await LoadPageAsync().ConfigureAwait(true);
        else PublishPageState();
    }

    public async Task PreviousAsync()
    {
        if (_pageIndex == 0) return;
        _pageIndex--;
        await LoadPageAsync().ConfigureAwait(true);
    }

    public async Task NextAsync()
    {
        if (_pageIndex >= PageCount - 1) return;
        _pageIndex++;
        await LoadPageAsync().ConfigureAwait(true);
    }

    private int PageCount => _ids.Count == 0 ? 0 : (_ids.Count + _pageSize - 1) / _pageSize;

    private async Task LoadPageAsync()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = _loadCts = new CancellationTokenSource();
        var pageTiles = _ids.Skip(_pageIndex * _pageSize).Take(_pageSize).Select(id => new PickerTile(id)).ToList();
        _tiles.Clear();
        _clearSelection();
        foreach (var tile in pageTiles) _tiles.Add(tile);
        PublishPageState();
        await Task.WhenAll(pageTiles.Select(tile => LoadTileAsync(tile, cts.Token))).ConfigureAwait(true);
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

    private void PublishPageState() =>
        _setPageState(PageCount == 0 ? "Page 0 of 0" : $"Page {_pageIndex + 1} of {PageCount}",
            _pageIndex > 0, _pageIndex < PageCount - 1);

    public void Dispose()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
    }
}
