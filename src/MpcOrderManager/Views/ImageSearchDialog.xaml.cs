using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;
using Windows.System;

namespace MpcOrderManager.Views;

/// <summary>
/// Searches mpcfill.com's catalogue for alternate art and lets the user pick one. The search box
/// is pre-seeded from the card's current name/query but is freely editable, since mpcfill.com is
/// a search-driven catalogue and the user may want a wholly different card, not just another
/// print of the current one.
/// </summary>
public sealed partial class ImageSearchDialog : ContentDialog
{
    // Cell size a tile actually occupies in the GridView (196x274 tile + 4px margin per side).
    private const double CellWidth = 204;
    private const double CellHeight = 282;
    private const int MinColumns = 3;
    private const int MinRows = 2;

    private readonly MainViewModel _viewModel;
    private readonly ImageCache _cache;

    private IReadOnlyList<string> _allIds = [];
    private int _pageIndex;
    private int _pageSize = MinColumns * MinRows;
    private CancellationTokenSource? _loadCts;

    private readonly Notifier _state = new();

    public ImageSearchDialog(MainViewModel viewModel, string? seedQuery)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _cache = viewModel.ImageCache;

        _state.StatusText = "Search for a card to see alternate art.";
        _state.PageLabel = "Page 0 of 0";
        _state.EmptyResultsVisibility = Visibility.Visible;

        QueryBox.Text = seedQuery ?? string.Empty;

        Loaded += (_, _) =>
        {
            SizeGridAreaToWindow();

            if (XamlRoot is not null)
            {
                XamlRoot.Changed += OnXamlRootChanged;
            }

            if (!string.IsNullOrWhiteSpace(QueryBox.Text))
            {
                _ = RunSearchAsync();
            }
        };

        Unloaded += (_, _) =>
        {
            if (XamlRoot is not null)
            {
                XamlRoot.Changed -= OnXamlRootChanged;
            }
        };
    }

    // XamlRoot.Changed fires for the app window's actual resize, not for our own dialog-content
    // layout changes — this is what makes page size track "if the popup is constrained by the
    // system" without re-triggering itself off the page repopulating PageTiles.
    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => SizeGridAreaToWindow();

    /// <summary>
    /// Sizes GridArea (and derives _pageSize from it) from the available window size alone —
    /// never from GridArea's own content, which would create a resize/reload feedback loop every
    /// time a page turn repopulates PageTiles. Falls back to a minimum 3x2 grid when the window
    /// is very small (e.g. a constrained/low-res display), rather than overflowing it.
    /// </summary>
    private void SizeGridAreaToWindow()
    {
        var available = XamlRoot?.Size ?? default;
        if (available.Width <= 0 || available.Height <= 0)
        {
            return;
        }

        var dialogWidth = Math.Max(MinColumns * CellWidth + 64, Math.Min(1600, available.Width * 0.9));
        var dialogHeight = Math.Max(MinRows * CellHeight + 160, Math.Min(1200, available.Height * 0.85));

        Resources["ContentDialogMaxWidth"] = dialogWidth;
        Resources["ContentDialogMaxHeight"] = dialogHeight;

        var gridWidth = dialogWidth - 64;
        var gridHeight = dialogHeight - 160;

        var columns = Math.Max(MinColumns, (int)(gridWidth / CellWidth));
        var rows = Math.Max(MinRows, (int)(gridHeight / CellHeight));

        GridArea.Width = columns * CellWidth;
        GridArea.Height = rows * CellHeight;

        var newPageSize = columns * rows;
        if (newPageSize == _pageSize)
        {
            return;
        }

        // Keep the currently-selected item on screen across a reflow: re-derive the page index
        // from the first id of the page that was showing, using the new page size.
        var firstIdShowing = _pageIndex * _pageSize;
        _pageSize = newPageSize;
        _pageIndex = _allIds.Count == 0 ? 0 : firstIdShowing / _pageSize;

        if (_allIds.Count > 0)
        {
            _ = LoadPageAsync();
        }
    }

    /// <summary>The dialog's mutable display state, bound via x:Bind against this object's properties.</summary>
    public Notifier State => _state;

    public string? SelectedId { get; private set; }

    public ObservableCollection<PickerTile> PageTiles { get; } = [];

    private void OnQueryBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            _ = RunSearchAsync();
        }
    }

    private void OnSearchClicked(object sender, RoutedEventArgs e) => _ = RunSearchAsync();

    private async Task RunSearchAsync()
    {
        var query = QueryBox.Text.Trim();
        if (query.Length == 0)
        {
            return;
        }

        _state.IsSearching = true;
        SelectedId = null;
        IsPrimaryButtonEnabled = false;
        _state.EmptyResultsVisibility = Visibility.Collapsed;

        try
        {
            _allIds = await _viewModel.SearchImagesAsync(query).ConfigureAwait(true);
            _pageIndex = 0;

            if (_allIds.Count == 0)
            {
                _state.StatusText = $"No results for \"{query}\".";
                _state.EmptyResultsVisibility = Visibility.Visible;
            }

            await LoadPageAsync().ConfigureAwait(true);
        }
        catch (Exception)
        {
            _state.StatusText = "Search failed. Check your connection and try again.";
            _state.EmptyResultsVisibility = Visibility.Visible;
            _allIds = [];
        }
        finally
        {
            _state.IsSearching = false;
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (var tile in e.RemovedItems.OfType<PickerTile>())
        {
            tile.IsSelected = false;
        }

        var selected = ResultsGrid.SelectedItem as PickerTile;
        foreach (var tile in e.AddedItems.OfType<PickerTile>())
        {
            tile.IsSelected = true;
        }

        SelectedId = selected?.DriveId;
        IsPrimaryButtonEnabled = SelectedId is not null;
    }

    private async void OnPreviousPage(object sender, RoutedEventArgs e)
    {
        if (_pageIndex > 0)
        {
            _pageIndex--;
            await LoadPageAsync().ConfigureAwait(true);
        }
    }

    private async void OnNextPage(object sender, RoutedEventArgs e)
    {
        if (_pageIndex < PageCount - 1)
        {
            _pageIndex++;
            await LoadPageAsync().ConfigureAwait(true);
        }
    }

    private int PageCount => _allIds.Count == 0 ? 0 : (_allIds.Count + _pageSize - 1) / _pageSize;

    private async Task LoadPageAsync()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var token = _loadCts.Token;

        PageTiles.Clear();
        SelectedId = null;
        IsPrimaryButtonEnabled = false;

        var pageIds = _allIds.Skip(_pageIndex * _pageSize).Take(_pageSize).ToList();
        var tiles = pageIds.Select(id => new PickerTile(id)).ToList();
        foreach (var tile in tiles)
        {
            PageTiles.Add(tile);
        }

        _state.PageLabel = PageCount == 0 ? "Page 0 of 0" : $"Page {_pageIndex + 1} of {PageCount}";
        _state.CanGoPrevious = _pageIndex > 0;
        _state.CanGoNext = _pageIndex < PageCount - 1;

        foreach (var tile in tiles)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            var path = await _cache.GetThumbnailAsync(tile.DriveId, token).ConfigureAwait(true);
            if (token.IsCancellationRequested)
            {
                return;
            }

            if (path is not null)
            {
                tile.Image = new BitmapImage { DecodePixelWidth = 300, UriSource = new Uri(path) };
            }

            tile.IsLoading = false;
        }
    }

    /// <summary>
    /// Plain-property notifier for the dialog's display state. Deliberately avoids the
    /// [ObservableProperty] source generator — this project's CommunityToolkit.Mvvm generator
    /// has proven unreliable on classes with several partial properties added in one session,
    /// so these use hand-rolled SetProperty instead, same base type, no generation involved.
    /// </summary>
    public sealed class Notifier : ObservableObject
    {
        private bool _isSearching;
        private string _statusText = string.Empty;
        private bool _canGoPrevious;
        private bool _canGoNext;
        private string _pageLabel = string.Empty;
        private Visibility _emptyResultsVisibility;

        public bool IsSearching { get => _isSearching; set => SetProperty(ref _isSearching, value); }
        public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }
        public bool CanGoPrevious { get => _canGoPrevious; set => SetProperty(ref _canGoPrevious, value); }
        public bool CanGoNext { get => _canGoNext; set => SetProperty(ref _canGoNext, value); }
        public string PageLabel { get => _pageLabel; set => SetProperty(ref _pageLabel, value); }

        public Visibility EmptyResultsVisibility
        {
            get => _emptyResultsVisibility;
            set => SetProperty(ref _emptyResultsVisibility, value);
        }
    }
}
