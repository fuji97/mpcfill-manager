using System.Collections.ObjectModel;
using System.Net;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using MpcOrderManager.Services;
using MpcOrderManager.ViewModels;
using Windows.Storage.Pickers;
using Windows.System;

namespace MpcOrderManager.Views;

/// <summary>
/// Searches mpcfill.com's catalogue for alternate art and lets the user pick one. The search box
/// is pre-seeded from the card's current name/query but is freely editable, since mpcfill.com is
/// a search-driven catalogue and the user may want a wholly different card, not just another
/// print of the current one.
///
/// Also doubles as the required placeholder picker for a custom local image: "Use a local file
/// instead…" (or an <paramref name="initialLocalFilePath"/> passed at construction) switches the
/// dialog into local-file mode, where the same search/select flow below is repurposed to choose
/// which card the local file "pretends to be" rather than to pick a Drive image directly. The
/// primary button then surfaces both <see cref="PendingCustomImagePath"/> and
/// <see cref="SelectedId"/>/query, and the caller applies them together.
/// </summary>
public sealed partial class ImageSearchDialog : ContentDialog
{
    // Cell size a tile actually occupies in the GridView (196x273.5 tile + 4px margin per side,
    // rounded up to whole layout pixels).
    private const double CellWidth = 204;
    private const double CellHeight = 282;
    private const int MinColumns = 3;
    private const int MinRows = 1;
    private const double MaximumDialogHeight = 1400;

    private readonly MainViewModel _viewModel;
    private readonly ImageCache _cache;
    private readonly nint _hwnd;

    private readonly PagedImagePickerController _pager;
    private readonly SearchFiltersEditor FilterEditor;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _searchDebounceTimer;
    private CancellationTokenSource? _searchCancellation;
    private int _searchGeneration;
    // These filters are a short-lived refinement for this replacement-art search. They must not
    // change CurrentSearchFilters, which governs global validation and batch imports.
    private SearchFilters _localSearchFilters;

    private readonly Notifier _state = new();

    public ImageSearchDialog(MainViewModel viewModel, string? seedQuery, nint hwnd, string? initialLocalFilePath = null)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _cache = viewModel.ImageCache;
        _hwnd = hwnd;
        // Begin each card-picker session with the persisted global filters, then keep any
        // refinements made here private to this dialog instance.
        _localSearchFilters = viewModel.CurrentSearchFilters;

        _state.StatusText = "Search for a card to see alternate art.";
        _state.PageLabel = "Page 0 of 0";
        _state.EmptyResultsVisibility = Visibility.Visible;
        _state.SourcesSummary = "All sources";
        _state.IncludeTagsSummary = "Include tags";
        _state.ExcludeTagsSummary = "Exclude tags";
        _searchDebounceTimer = DispatcherQueue.CreateTimer();
        _searchDebounceTimer.Interval = TimeSpan.FromMilliseconds(250);
        _searchDebounceTimer.Tick += OnSearchDebounceTimerTick;
        _pager = new PagedImagePickerController(_cache, PageTiles, MinColumns * MinRows,
            (label, previous, next) =>
            {
                _state.PageLabel = label;
                _state.CanGoPrevious = previous;
                _state.CanGoNext = next;
            }, () =>
            {
                SelectedId = null;
                IsPrimaryButtonEnabled = false;
            });

        QueryBox.Text = seedQuery ?? string.Empty;
        PendingCustomImagePath = initialLocalFilePath;

        // The picker flyout is deliberately narrow enough to fit above the card grid on a
        // compact dialog. Ask the shared editor to stack its sections rather than letting its
        // desktop-sized three-column layout overflow the Flyout.
        FilterEditor = new SearchFiltersEditor(viewModel, _localSearchFilters, compactLayout: true);
        FilterHost.Content = FilterEditor;

        if (PendingCustomImagePath is not null)
        {
            EnterLocalFileMode();
        }

        Loaded += (_, _) =>
        {
            SizeGridAreaToWindow();
            DispatcherQueue.TryEnqueue(SizeGridAreaToWindow);

            if (XamlRoot is not null)
            {
                XamlRoot.Changed += OnXamlRootChanged;
            }

            if (!string.IsNullOrWhiteSpace(QueryBox.Text))
            {
                StartSearchImmediately();
            }
        };

        Unloaded += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Tick -= OnSearchDebounceTimerTick;
            _searchCancellation?.Cancel();
            _searchCancellation?.Dispose();
            _pager.Dispose();
            if (XamlRoot is not null)
            {
                XamlRoot.Changed -= OnXamlRootChanged;
            }
        };
    }

    /// <summary>The local file path picked via "Use a local file instead…", or null in the ordinary Drive-picker flow.</summary>
    public string? PendingCustomImagePath { get; private set; }

    private void EnterLocalFileMode()
    {
        PrimaryButtonText = "Use local image";
        IsPrimaryButtonEnabled = true;
        _state.StatusText = "The local image will be used directly; selecting search results is optional.";
        _state.IsInLocalFileMode = true;
    }

    // Set while ImageCropControl is standing in for the search grid (between "Use a local file
    // instead…" and the crop being accepted), so OnPrimaryButtonClick knows to apply the crop
    // instead of treating the click as "use selected image".
    private string? _pendingCropSourcePath;
    private string? _pendingCropDestinationPath;

    private async void OnUseLocalFileClicked(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var ext in (string[])[".png", ".jpg", ".jpeg", ".webp", ".bmp"])
        {
            picker.FileTypeFilter.Add(ext);
        }

        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        _pendingCropSourcePath = file.Path;
        _pendingCropDestinationPath = CustomImagePaths.NewCroppedFilePath();

        PrimaryButtonText = "Use this crop";
        IsPrimaryButtonEnabled = true;
        _state.IsCropping = true;
        await CropControl.LoadAsync(file.Path);
    }

    /// <summary>
    /// Applies the pending crop and enters local-file (placeholder-search) mode. Called from
    /// OnPrimaryButtonClick while IsCropping is true, instead of nesting a second ContentDialog —
    /// WinUI 3 only allows one ContentDialog open at a time, and this dialog is already open.
    /// </summary>
    private bool TryApplyPendingCrop()
    {
        if (_pendingCropSourcePath is null || _pendingCropDestinationPath is null)
        {
            return false;
        }

        if (!CropControl.ApplyCrop(_pendingCropDestinationPath))
        {
            // ApplyCrop already set CropControl.State.StatusText with the error; stay in
            // cropping mode so the user sees it and can retry or pick a different file.
            return false;
        }

        PendingCustomImagePath = _pendingCropDestinationPath;
        _pendingCropSourcePath = null;
        _pendingCropDestinationPath = null;

        _state.IsCropping = false;
        EnterLocalFileMode();
        return true;
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_state.IsCropping)
        {
            // Applying the crop is synchronous (ImageCropper.ApplyCrop) and just re-enters
            // local-file mode on success — the dialog should stay open either way, so always
            // cancel this click and let the user press the (now re-labeled) Primary button again.
            args.Cancel = true;
            TryApplyPendingCrop();
        }
    }

    // XamlRoot.Changed fires for the app window's actual resize, not for our own dialog-content
    // layout changes — this is what makes page size track "if the popup is constrained by the
    // system" without re-triggering itself off the page repopulating PageTiles.
    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => SizeGridAreaToWindow();

    /// <summary>
    /// Sizes GridArea (and derives _pageSize from it) from the available window size alone —
    /// never from GridArea's own content, which would create a resize/reload feedback loop every
    /// time a page turn repopulates PageTiles. The query controls, fixed filter command, and
    /// pagination are reserved first, so neither Next nor the dialog actions can be pushed out
    /// of the picker on a short display.
    /// </summary>
    private void SizeGridAreaToWindow()
    {
        var available = XamlRoot?.Size ?? default;
        if (available.Width <= 0 || available.Height <= 0)
        {
            return;
        }

        var dialogWidth = Math.Max(MinColumns * CellWidth + 64, Math.Min(1600, available.Width * 0.9));
        // Leave the picker close to the available window height. The previous 85% cap left the
        // result grid just short of its last row, producing an otherwise-useless tiny scrollbar.
        var dialogHeight = Math.Min(MaximumDialogHeight, available.Height * 0.95);

        Resources["ContentDialogMaxWidth"] = dialogWidth;
        Resources["ContentDialogMaxHeight"] = dialogHeight;

        var gridWidth = dialogWidth - 64;
        // The final 112px allows for ContentDialog's title, action buttons, and template chrome.
        // The filter editor is a Flyout in SearchHeader, so its open state must never be included
        // here: doing so would recalculate the page size and resize the result grid beneath it.
        var reservedHeight = Math.Max(40, SearchHeader.ActualHeight)
            + Math.Max(32, PaginationPanel.ActualHeight)
            + 112;
        var gridHeight = Math.Max(CellHeight, dialogHeight - reservedHeight);

        var columns = Math.Max(MinColumns, (int)(gridWidth / CellWidth));
        var rows = Math.Max(MinRows, (int)(gridHeight / CellHeight));

        GridArea.Width = columns * CellWidth;
        GridArea.Height = rows * CellHeight;

        _ = _pager.ResizeAsync(columns * rows);
    }

    /// <summary>The dialog's mutable display state, bound via x:Bind against this object's properties.</summary>
    public Notifier State => _state;

    public string? SelectedId { get; private set; }

    /// <summary>The search text that produced the currently selectable results.</summary>
    public string? LastSearchQuery { get; private set; }

    public ObservableCollection<PickerTile> PageTiles { get; } = [];

    private void OnQueryBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            StartSearchImmediately();
        }
    }

    private void OnQueryBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        // Match the workspace search: wait for a short pause before replacing the results, so
        // its transitions are not restarted for every keystroke. The text is local to this dialog.
        // Invalidate an in-flight request now; otherwise an older response could animate in
        // during the debounce interval for the text the user has already replaced.
        _searchGeneration++;
        _searchCancellation?.Cancel();
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void OnSearchDebounceTimerTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        _ = RunSearchAsync();
    }

    private void StartSearchImmediately()
    {
        _searchDebounceTimer.Stop();
        _ = RunSearchAsync();
    }

    private async Task RunSearchAsync()
    {
        var query = QueryBox.Text.Trim();
        var searchGeneration = ++_searchGeneration;
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        var cancellation = _searchCancellation = new CancellationTokenSource();

        if (query.Length == 0)
        {
            _state.StatusText = "Search for a card to see alternate art.";
            _state.EmptyResultsVisibility = Visibility.Visible;
            await _pager.ClearAsync().ConfigureAwait(true);
            if (searchGeneration == _searchGeneration)
            {
                _state.IsSearching = false;
            }
            return;
        }

        _state.IsSearching = true;
        SelectedId = null;
        IsPrimaryButtonEnabled = false;
        _state.EmptyResultsVisibility = Visibility.Collapsed;

        try
        {
            _localSearchFilters = FilterEditor.BuildFilters();
            var ids = await _viewModel.SearchImagesAsync(query, _localSearchFilters, cancellation.Token).ConfigureAwait(true);

            if (cancellation.IsCancellationRequested || searchGeneration != _searchGeneration)
            {
                return;
            }

            LastSearchQuery = query;

            if (ids.Count == 0)
            {
                _state.StatusText = $"No results for \"{query}\".";
                _state.EmptyResultsVisibility = Visibility.Visible;
            }

            await _pager.SetResultsAsync(ids).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // A newer query owns the result area now.
        }
        catch (Exception ex)
        {
            if (searchGeneration != _searchGeneration)
            {
                return;
            }

            _state.StatusText = ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests }
                ? "mpcfill.com is limiting searches right now. Wait a few seconds, then press Enter to search again."
                : "Search failed. Check your connection, then press Enter to try again.";
            _state.EmptyResultsVisibility = Visibility.Visible;
            await _pager.ClearAsync().ConfigureAwait(true);
        }
        finally
        {
            if (searchGeneration == _searchGeneration)
            {
                _state.IsSearching = false;
            }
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
        IsPrimaryButtonEnabled = _state.IsInLocalFileMode || SelectedId is not null;
    }

    private async void OnPreviousPage(object sender, RoutedEventArgs e)
    {
        await _pager.PreviousAsync().ConfigureAwait(true);
    }

    private async void OnNextPage(object sender, RoutedEventArgs e)
    {
        await _pager.NextAsync().ConfigureAwait(true);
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
        private string _sourcesSummary = "All sources";
        private string _dpiRangeLabel = "DPI range (0–1500)";
        private string _includeTagsSummary = "Include tags";
        private string _excludeTagsSummary = "Exclude tags";
        private bool _isInLocalFileMode;
        private bool _isCropping;

        public bool IsSearching { get => _isSearching; set => SetProperty(ref _isSearching, value); }
        public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

        public bool IsInLocalFileMode
        {
            get => _isInLocalFileMode;
            set => SetProperty(ref _isInLocalFileMode, value);
        }

        /// <summary>
        /// True while ImageCropControl is standing in for the search grid, between "Use a local
        /// file instead…" and the crop being accepted or cancelled. Drives
        /// SearchAreaVisibility/CropAreaVisibility together so exactly one of the two is shown.
        /// </summary>
        public bool IsCropping
        {
            get => _isCropping;
            set
            {
                if (SetProperty(ref _isCropping, value))
                {
                    OnPropertyChanged(nameof(SearchAreaVisibility));
                    OnPropertyChanged(nameof(CropAreaVisibility));
                }
            }
        }

        public Visibility SearchAreaVisibility => IsCropping ? Visibility.Collapsed : Visibility.Visible;
        public Visibility CropAreaVisibility => IsCropping ? Visibility.Visible : Visibility.Collapsed;
        public bool CanGoPrevious { get => _canGoPrevious; set => SetProperty(ref _canGoPrevious, value); }
        public bool CanGoNext { get => _canGoNext; set => SetProperty(ref _canGoNext, value); }
        public string PageLabel { get => _pageLabel; set => SetProperty(ref _pageLabel, value); }
        public string SourcesSummary { get => _sourcesSummary; set => SetProperty(ref _sourcesSummary, value); }
        public string DpiRangeLabel { get => _dpiRangeLabel; set => SetProperty(ref _dpiRangeLabel, value); }

        public string IncludeTagsSummary
        {
            get => _includeTagsSummary;
            set => SetProperty(ref _includeTagsSummary, value);
        }

        public string ExcludeTagsSummary
        {
            get => _excludeTagsSummary;
            set => SetProperty(ref _excludeTagsSummary, value);
        }

        public Visibility EmptyResultsVisibility
        {
            get => _emptyResultsVisibility;
            set => SetProperty(ref _emptyResultsVisibility, value);
        }
    }
}
