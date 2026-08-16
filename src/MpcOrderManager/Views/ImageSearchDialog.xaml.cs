using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.WinUI.Controls;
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
    // Cell size a tile actually occupies in the GridView (196x274 tile + 4px margin per side).
    private const double CellWidth = 204;
    private const double CellHeight = 282;
    private const int MinColumns = 3;
    private const int MinRows = 2;

    // Curated static list — mpcfill.com doesn't expose a /2/languages/ endpoint documented in
    // docs/mpcfill-api-research.md, so this mirrors the language set MPC itself prints in,
    // matching mpc-autofill's frontend/src/common/constants.ts CardLanguages. "All" (empty
    // string) means no language filter, matching FilterSettings.languages = [].
    private static readonly (string Label, string Code)[] LanguageOptions =
    [
        ("All languages", ""),
        ("English", "EN"),
        ("German", "DE"),
        ("French", "FR"),
        ("Italian", "IT"),
        ("Spanish", "ES"),
        ("Portuguese", "PT"),
        ("Japanese", "JP"),
        ("Korean", "KO"),
        ("Chinese (Simplified)", "CS"),
        ("Chinese (Traditional)", "CT"),
        ("Russian", "RU"),
    ];

    private readonly MainViewModel _viewModel;
    private readonly ImageCache _cache;
    private readonly nint _hwnd;

    private IReadOnlyList<string> _allIds = [];
    private int _pageIndex;
    private int _pageSize = MinColumns * MinRows;
    private CancellationTokenSource? _loadCts;

    private readonly Notifier _state = new();

    public ImageSearchDialog(MainViewModel viewModel, string? seedQuery, nint hwnd, string? initialLocalFilePath = null)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _cache = viewModel.ImageCache;
        _hwnd = hwnd;

        _state.StatusText = "Search for a card to see alternate art.";
        _state.PageLabel = "Page 0 of 0";
        _state.EmptyResultsVisibility = Visibility.Visible;
        _state.SourcesSummary = "All sources";
        _state.IncludeTagsSummary = "Include tags";
        _state.ExcludeTagsSummary = "Exclude tags";

        QueryBox.Text = seedQuery ?? string.Empty;
        PendingCustomImagePath = initialLocalFilePath;

        foreach (var (label, _) in LanguageOptions)
        {
            LanguageBox.Items.Add(new ComboBoxItem { Content = label });
        }

        SeedFiltersFromViewModel();

        if (PendingCustomImagePath is not null)
        {
            EnterLocalFileMode();
        }

        Loaded += (_, _) =>
        {
            SizeGridAreaToWindow();

            if (XamlRoot is not null)
            {
                XamlRoot.Changed += OnXamlRootChanged;
            }

            _ = LoadSourceItemsAsync();
            _ = LoadTagItemsAsync();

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

    /// <summary>The local file path picked via "Use a local file instead…", or null in the ordinary Drive-picker flow.</summary>
    public string? PendingCustomImagePath { get; private set; }

    private void EnterLocalFileMode()
    {
        PrimaryButtonText = "Use as placeholder";
        // No placeholder is chosen yet at this point (a fresh search grid, nothing selected) —
        // re-disable until OnSelectionChanged picks a result, mirroring the plain Drive-picker
        // flow's own IsPrimaryButtonEnabled="False" starting state.
        IsPrimaryButtonEnabled = SelectedId is not null;
        _state.StatusText = "Search for the card this local image should pretend to be.";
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

    /// <summary>Restores the last filters used this session (see <see cref="MainViewModel.CurrentSearchFilters"/>).</summary>
    private void SeedFiltersFromViewModel()
    {
        var filters = _viewModel.CurrentSearchFilters;

        CardTypeBox.SelectedIndex = filters.CardType switch
        {
            "CARDBACK" => 1,
            "TOKEN" => 2,
            _ => 0,
        };

        DpiRangeSelector.RangeStart = filters.MinimumDpi;
        DpiRangeSelector.RangeEnd = filters.MaximumDpi;
        UpdateDpiRangeLabel();

        MaxSizeBox.Value = filters.MaximumSize;
        FuzzySearchBox.IsChecked = filters.FuzzySearch;

        var language = filters.Languages.Count > 0 ? filters.Languages[0] : "";
        var languageIndex = Array.FindIndex(LanguageOptions, o => o.Code == language);
        LanguageBox.SelectedIndex = languageIndex >= 0 ? languageIndex : 0;
    }

    private void UpdateDpiRangeLabel() =>
        _state.DpiRangeLabel = $"DPI range ({(int)DpiRangeSelector.RangeStart}–{(int)DpiRangeSelector.RangeEnd})";

    private void OnDpiRangeChanged(object sender, RangeChangedEventArgs e) => UpdateDpiRangeLabel();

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

    /// <summary>Backs the Sources flyout checklist; populated once from <see cref="LoadSourceItemsAsync"/>.</summary>
    public ObservableCollection<SourceCheckItem> SourceItems { get; } = [];

    private async Task LoadSourceItemsAsync()
    {
        IReadOnlyList<SourceOption> sources;
        try
        {
            sources = await _viewModel.GetSourcesAsync().ConfigureAwait(true);
        }
        catch (Exception)
        {
            // Source picker is a convenience filter, not required for a search to work — if the
            // fetch fails, leave the flyout empty (search still runs against every source, same
            // as ActiveSourcePks = null).
            return;
        }

        var activePks = _viewModel.CurrentSearchFilters.ActiveSourcePks;

        SourceItems.Clear();
        foreach (var source in sources)
        {
            var item = new SourceCheckItem(source.Pk, source.Name)
            {
                IsChecked = activePks is null || activePks.Contains(source.Pk),
            };
            item.PropertyChanged += (_, _) => UpdateSourcesSummary();
            SourceItems.Add(item);
        }

        UpdateSourcesSummary();
    }

    private void UpdateSourcesSummary()
    {
        if (SourceItems.Count == 0)
        {
            _state.SourcesSummary = "All sources";
            return;
        }

        var checkedCount = SourceItems.Count(s => s.IsChecked);
        _state.SourcesSummary = checkedCount == SourceItems.Count
            ? "All sources"
            : $"{checkedCount} of {SourceItems.Count} sources";
    }

    private void OnSourcesButtonClicked(object sender, RoutedEventArgs e)
    {
        // Flyout opens declaratively via Button.Flyout in XAML; this only needs to exist so the
        // Click event has a handler (Button requires one even when Flyout does all the work).
    }

    private void OnSelectAllSourcesClicked(object sender, RoutedEventArgs e)
    {
        foreach (var item in SourceItems)
        {
            item.IsChecked = true;
        }

        UpdateSourcesSummary();
    }

    private void OnSelectNoSourcesClicked(object sender, RoutedEventArgs e)
    {
        foreach (var item in SourceItems)
        {
            item.IsChecked = false;
        }

        UpdateSourcesSummary();
    }

    /// <summary>Backs the include/exclude tag flyout checklists; populated once from <see cref="LoadTagItemsAsync"/>.</summary>
    public ObservableCollection<TagCheckItem> IncludeTagItems { get; } = [];

    public ObservableCollection<TagCheckItem> ExcludeTagItems { get; } = [];

    private async Task LoadTagItemsAsync()
    {
        IReadOnlyList<string> tags;
        try
        {
            tags = await _viewModel.GetTagsAsync().ConfigureAwait(true);
        }
        catch (Exception)
        {
            // Tag pickers are a convenience filter — /2/tags/ is unverified against the live API
            // (see docs/mpcfill-api-research.md), so a fetch failure just leaves both flyouts
            // empty rather than breaking the rest of the dialog.
            return;
        }

        var filters = _viewModel.CurrentSearchFilters;
        PopulateTagItems(IncludeTagItems, tags, filters.IncludesTags, UpdateIncludeTagsSummary);
        PopulateTagItems(ExcludeTagItems, tags, filters.ExcludesTags, UpdateExcludeTagsSummary);
        UpdateIncludeTagsSummary();
        UpdateExcludeTagsSummary();
    }

    private static void PopulateTagItems(
        ObservableCollection<TagCheckItem> items,
        IReadOnlyList<string> tags,
        IReadOnlyList<string> selected,
        Action onChanged)
    {
        var selectedSet = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);

        items.Clear();
        foreach (var tag in tags)
        {
            var item = new TagCheckItem(tag) { IsChecked = selectedSet.Contains(tag) };
            item.PropertyChanged += (_, _) => onChanged();
            items.Add(item);
        }
    }

    private void UpdateIncludeTagsSummary() =>
        _state.IncludeTagsSummary = TagsSummary(IncludeTagItems, "Include tags");

    private void UpdateExcludeTagsSummary() =>
        _state.ExcludeTagsSummary = TagsSummary(ExcludeTagItems, "Exclude tags");

    private static string TagsSummary(ObservableCollection<TagCheckItem> items, string placeholder)
    {
        var checkedCount = items.Count(i => i.IsChecked);
        return checkedCount == 0 ? placeholder : $"{checkedCount} selected";
    }

    private void OnQueryBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            _ = RunSearchAsync();
        }
    }

    private void OnSearchClicked(object sender, RoutedEventArgs e) => _ = RunSearchAsync();

    /// <summary>Reads current filter control values into a <see cref="SearchFilters"/> and persists it to the view model.</summary>
    private SearchFilters BuildFiltersFromControls()
    {
        var cardType = (CardTypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "CARD";
        var languageIndex = LanguageBox.SelectedIndex >= 0 ? LanguageBox.SelectedIndex : 0;
        var language = LanguageOptions[languageIndex].Code;

        var activePks = SourceItems.Count == 0 || SourceItems.All(s => s.IsChecked)
            ? null
            : SourceItems.Where(s => s.IsChecked).Select(s => s.Pk).ToList();

        var filters = new SearchFilters
        {
            CardType = cardType,
            MinimumDpi = (int)DpiRangeSelector.RangeStart,
            MaximumDpi = (int)DpiRangeSelector.RangeEnd,
            MaximumSize = (int)(MaxSizeBox.Value is double.NaN ? 30 : MaxSizeBox.Value),
            Languages = string.IsNullOrEmpty(language) ? [] : [language],
            IncludesTags = IncludeTagItems.Where(t => t.IsChecked).Select(t => t.Tag).ToList(),
            ExcludesTags = ExcludeTagItems.Where(t => t.IsChecked).Select(t => t.Tag).ToList(),
            FuzzySearch = FuzzySearchBox.IsChecked == true,
            ActiveSourcePks = activePks,
        };

        _viewModel.CurrentSearchFilters = filters;
        return filters;
    }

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
            var filters = BuildFiltersFromControls();
            _allIds = await _viewModel.SearchImagesAsync(query, filters).ConfigureAwait(true);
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

        // ImageCache self-throttles to 8 concurrent downloads and dedupes in-flight requests, so
        // it's safe to fire every tile on the page at once instead of awaiting them one at a
        // time — that was the actual bottleneck, not the cache.
        var loads = tiles.Select(tile => LoadTileAsync(tile, token));
        await Task.WhenAll(loads).ConfigureAwait(true);
    }

    private async Task LoadTileAsync(PickerTile tile, CancellationToken token)
    {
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
